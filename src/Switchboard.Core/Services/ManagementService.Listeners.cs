#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Management API for listeners (read only; they come from the settings file) and for the instance's own readiness
    /// (drain and undrain).
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// Supplies the configured listeners with their runtime state (bound, in flight), in configuration order. Set by
        /// the daemon. When null, the listener routes describe <c>Listeners</c> from the live settings with
        /// <see cref="ListenerInfo.Bound"/> false.
        /// </summary>
        public Func<List<ListenerInfo>>? ListenerSource { get; set; } = null;

        /// <summary>
        /// The instance's readiness, read by <c>GET /instance</c> and changed by <c>POST /instance/drain</c> and
        /// <c>POST /instance/undrain</c>. Set by the daemon. When null, those routes answer 409.
        /// </summary>
        public InstanceReadiness? Readiness { get; set; } = null;

        #endregion

        #region Private-Methods-ListenerRoutes

        private void InitializeListenerRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/listeners", GetListenersAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/listeners/enumerate", GetListenersAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/listeners/{id}", GetListenerAsync);

            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/instance", GetInstanceAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/instance/drain", DrainInstanceAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/instance/undrain", UndrainInstanceAsync);
        }

        private async Task GetListenersAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<EnumerationQuery, ListenerInfo>(ctx, EnumerateListenersAsync).ConfigureAwait(false);
        }

        // Listeners live in the settings file and in memory, so they are filtered, ordered, and paged here with the same
        // semantics as origin health. They have no creation time or name: every ordering sorts by Id (Created and Name
        // orderings alike, ascending or descending), and the created-time filters do not apply.
        private Task<EnumerationResult<ListenerInfo>> EnumerateListenersAsync(EnumerationQuery query, CancellationToken token)
        {
            System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            List<ListenerInfo> listeners = DescribeListeners();

            if (!String.IsNullOrEmpty(query.Search))
            {
                string term = query.Search;
                listeners = listeners
                    .Where(l => l.Id.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || l.Address.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || l.Type.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            bool descending = query.Ordering == EnumerationOrderEnum.CreatedDescending || query.Ordering == EnumerationOrderEnum.NameDescending;
            listeners.Sort((a, b) =>
            {
                int c = String.CompareOrdinal(a.Id, b.Id);
                return descending ? -c : c;
            });

            int start = query.Skip;
            int skipReported = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                string id = ContinuationTokenCodec.Decode(query.ContinuationToken);
                int index = listeners.FindIndex(l => String.Equals(l.Id, id, StringComparison.Ordinal));
                if (index < 0)
                    throw new EnumerationQueryException("continuationToken", "Invalid 'continuationToken': the record it refers to no longer exists; restart the enumeration.");
                start = index + 1;
                skipReported = 0;
            }

            List<ListenerInfo> page = listeners.Skip(start).Take(query.MaxResults).ToList();
            long remaining = Math.Max(0, listeners.Count - start - page.Count);
            string? next = page.Count > 0 ? ContinuationTokenCodec.Encode(page[page.Count - 1].Id) : null;
            EnumerationResult<ListenerInfo> result = EnumerationResult<ListenerInfo>.Build(
                query, skipReported, listeners.Count, remaining, page, next);
            result.TotalMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2);
            return Task.FromResult(result);
        }

        private async Task GetListenerAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? id = ctx.Request.Url.Parameters["id"];
                ListenerInfo? listener = DescribeListeners()
                    .FirstOrDefault(l => String.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));
                if (listener == null) { await SendNotFound(ctx, "Listener not found").ConfigureAwait(false); return; }

                await SendOk(ctx, listener).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private List<ListenerInfo> DescribeListeners()
        {
            Func<List<ListenerInfo>>? source = ListenerSource;
            if (source != null) return source() ?? new List<ListenerInfo>();
            return DescribeListeners(_SwitchboardSettings, null, null);
        }

        /// <summary>
        /// Describe the configured listeners in configuration order (HTTP listeners, then TCP listeners).
        /// </summary>
        /// <param name="settings">Live settings; null returns an empty list.</param>
        /// <param name="httpListeners">The running HTTP listeners, matched to the settings by identifier; null or a
        /// missing entry reports the listener as not bound.</param>
        /// <param name="drainables">Registered drainables, searched for an <see cref="IListenerHost"/> per TCP listener;
        /// may be null.</param>
        /// <returns>Listeners. Never null.</returns>
        public static List<ListenerInfo> DescribeListeners(
            SwitchboardSettings? settings,
            IReadOnlyList<GatewayListener>? httpListeners,
            DrainableRegistry? drainables)
        {
            List<ListenerInfo> result = new List<ListenerInfo>();
            if (settings?.Listeners == null) return result;

            List<ApiEndpoint> endpoints = (settings.Endpoints ?? new List<ApiEndpoint>()).Where(e => e != null).ToList();
            foreach (HttpListenerSettings http in settings.Listeners.Http.ToList())
            {
                if (http == null) continue;
                string id = http.Id ?? "";
                List<string> served = endpoints.Where(e => e.ServesListener(id)).Select(e => e.Identifier).ToList();
                GatewayListener? running = httpListeners?.FirstOrDefault(l => String.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));
                result.Add(new ListenerInfo
                {
                    Id = id,
                    Type = ListenerTypeEnum.Http,
                    Address = http.Hostname ?? "",
                    Port = http.Port,
                    Tls = http.Ssl != null && http.Ssl.Enable,
                    Bound = running != null && running.IsBound,
                    EndpointCount = served.Count,
                    Endpoints = served.Take(ListenerInfo.MaxEndpoints).ToList(),
                    InFlight = running?.InFlightRequests ?? 0,
                    History = http.History
                });
            }

            foreach (TcpListenerSettings tcp in settings.Listeners.Tcp.ToList())
            {
                if (tcp == null) continue;
                string id = tcp.Id ?? "";
                IListenerHost? host = drainables?.FindListenerHost(id);
                result.Add(new ListenerInfo
                {
                    Id = id,
                    Type = ListenerTypeEnum.Tcp,
                    Address = tcp.IpAddress,
                    Port = tcp.Port,
                    Tls = false,
                    Bound = host != null && host.IsBound,
                    EndpointCount = host?.EndpointCount ?? 0,
                    InFlight = host?.ActiveCount ?? 0,
                    History = tcp.History
                });
            }

            return result;
        }

        private async Task GetInstanceAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                InstanceReadiness? readiness = Readiness;
                if (readiness == null)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "Readiness is not available: the management API is not hosted by a Switchboard daemon").ConfigureAwait(false);
                    return;
                }
                await SendOk(ctx, readiness.ToStatus()).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private Task DrainInstanceAsync(HttpContextBase ctx)
        {
            return ChangeDrainAsync(ctx, true);
        }

        private Task UndrainInstanceAsync(HttpContextBase ctx)
        {
            return ChangeDrainAsync(ctx, false);
        }

        private async Task ChangeDrainAsync(HttpContextBase ctx, bool drain)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot drain or undrain the instance").ConfigureAwait(false); return; }
                InstanceReadiness? readiness = Readiness;
                if (readiness == null)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "Readiness is not available: the management API is not hosted by a Switchboard daemon").ConfigureAwait(false);
                    return;
                }

                bool changed = drain ? readiness.Drain() : readiness.Undrain();
                if (!changed)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "The instance is shutting down; its readiness can no longer change").ConfigureAwait(false);
                    return;
                }

                _Logging.Info(_Header + (drain
                    ? "instance drained through the management API: readiness reports 503, traffic is still served"
                    : "instance undrained through the management API: readiness reports ready"));
                await SendOk(ctx, readiness.ToStatus()).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion
    }
}
