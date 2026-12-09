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
    using Switchboard.Core.Policies;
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
        /// New identifiers of running listeners renamed since startup, shared with the gateway and the TCP proxy. A rename
        /// saved through <c>PUT /settings</c> is recorded here once it commits, so the running listener keeps serving the
        /// endpoints that now name its new identifier until a restart. Default is an empty map; null is ignored.
        /// </summary>
        public ListenerAliasMap ListenerAliases
        {
            get => _ListenerAliases;
            set => _ListenerAliases = value ?? _ListenerAliases;
        }

        /// <summary>
        /// The instance's readiness, read by <c>GET /instance</c> and changed by <c>POST /instance/drain</c> and
        /// <c>POST /instance/undrain</c>. Set by the daemon. When null, those routes answer 409.
        /// </summary>
        public InstanceReadiness? Readiness { get; set; } = null;

        #endregion

        #region Private-Members-ListenerRoutes

        private ListenerAliasMap _ListenerAliases = new ListenerAliasMap();

        #endregion

        #region Private-Methods-ListenerRoutes

        private void InitializeListenerRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/listeners", GetListenersAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/listeners/enumerate", GetListenersAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/listeners/{id}", GetListenerAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/listeners/{id}/references", GetListenerReferencesAsync);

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

                // A listener renamed since startup is also found by the identifier it runs under, until the restart.
                string? id = ctx.Request.Url.Parameters["id"];
                List<ListenerInfo> listeners = DescribeListeners();
                ListenerInfo? listener = listeners.FirstOrDefault(l => String.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase))
                    ?? listeners.FirstOrDefault(l => l.RenamedFrom != null && String.Equals(l.RenamedFrom, id, StringComparison.OrdinalIgnoreCase));
                if (listener == null) { await SendNotFound(ctx, "Listener not found").ConfigureAwait(false); return; }

                await SendOk(ctx, listener).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // What a rename of the listener would change (and what would block it), for a client to show before saving.
        private async Task GetListenerReferencesAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? id = ctx.Request.Url.Parameters["id"];
                List<HttpListenerSettings> http = _SwitchboardSettings?.Listeners?.Http ?? new List<HttpListenerSettings>();
                List<TcpListenerSettings> tcp = _SwitchboardSettings?.Listeners?.Tcp ?? new List<TcpListenerSettings>();
                string? listenerId = http.Where(l => l != null).Select(l => l.Id)
                    .Concat(tcp.Where(l => l != null).Select(l => l.Id))
                    .FirstOrDefault(l => String.Equals(l, id, StringComparison.OrdinalIgnoreCase));
                if (listenerId == null) { await SendNotFound(ctx, "Listener not found").ConfigureAwait(false); return; }

                // With ?to=, the conflicts reported are those a rename to that Id would meet; without it, those that do
                // not depend on the new Id.
                string? to = ctx.Request.Query.Elements["to"];
                ListenerReferences references = await FindListenerReferencesAsync(listenerId, ctx.Token).ConfigureAwait(false);
                ListenerValidationIssue? conflict = await FindListenerRenameConflictAsync(references, String.IsNullOrWhiteSpace(to) ? null : to.Trim(), ctx.Token).ConfigureAwait(false);
                if (conflict != null) references.RenameConflicts.Add(conflict.Code + ": " + conflict.Message);
                await SendOk(ctx, references).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // The endpoints and TCP endpoints that name a listener (compared without regard to case): stored ones, split by
        // whether they come from the settings file, plus settings-file ones only in the running configuration.
        private async Task<ListenerReferences> FindListenerReferencesAsync(string listenerId, CancellationToken token)
        {
            ListenerReferences references = new ListenerReferences { ListenerId = listenerId };
            HashSet<string> fileEndpoints = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> fileTcpEndpoints = new HashSet<string>(StringComparer.Ordinal);

            List<ApiEndpointConfig> endpoints = await LoadAllAsync<EnumerationQuery, ApiEndpointConfig>(_Client.ApiEndpoints.EnumerateAsync, token).ConfigureAwait(false);
            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                if (String.IsNullOrEmpty(endpoint.Identifier) || !NamesListener(endpoint.Listeners, listenerId)) continue;
                if (IsFromSettingsFile(IsSettingsFileEndpoint, endpoint.Identifier)) fileEndpoints.Add(endpoint.Identifier);
                else references.Endpoints.Add(endpoint.Identifier);
            }

            List<TcpEndpointConfig> tcpEndpoints = await LoadAllAsync<EnumerationQuery, TcpEndpointConfig>(_Client.TcpEndpoints.EnumerateAsync, token).ConfigureAwait(false);
            foreach (TcpEndpointConfig endpoint in tcpEndpoints)
            {
                if (String.IsNullOrEmpty(endpoint.Identifier) || !String.Equals(endpoint.Listener, listenerId, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsFromSettingsFile(IsSettingsFileTcpEndpoint, endpoint.Identifier)) fileTcpEndpoints.Add(endpoint.Identifier);
                else references.TcpEndpoints.Add(endpoint.Identifier);
            }

            if (_SwitchboardSettings != null)
            {
                foreach (ApiEndpoint endpoint in (_SwitchboardSettings.Endpoints ?? new List<ApiEndpoint>()).ToList())
                {
                    if (endpoint == null || !IsFromSettingsFile(IsSettingsFileEndpoint, endpoint.Identifier)) continue;
                    if (NamesListener(endpoint.Listeners, listenerId)) fileEndpoints.Add(endpoint.Identifier);
                }
                foreach (TcpEndpoint endpoint in (_SwitchboardSettings.TcpEndpoints ?? new List<TcpEndpoint>()).ToList())
                {
                    if (endpoint == null || !IsFromSettingsFile(IsSettingsFileTcpEndpoint, endpoint.Identifier)) continue;
                    if (String.Equals(endpoint.Listener, listenerId, StringComparison.OrdinalIgnoreCase)) fileTcpEndpoints.Add(endpoint.Identifier);
                }
            }

            references.Endpoints.Sort(StringComparer.Ordinal);
            references.TcpEndpoints.Sort(StringComparer.Ordinal);
            references.SettingsFileEndpoints = fileEndpoints.OrderBy(i => i, StringComparer.Ordinal).ToList();
            references.SettingsFileTcpEndpoints = fileTcpEndpoints.OrderBy(i => i, StringComparer.Ordinal).ToList();
            return references;
        }

        // Renames that cannot be applied through the API (409). A settings-file endpoint or TCP endpoint that names the
        // listener is renamed in the settings file in the same write, so it blocks a rename only when this instance has no
        // settings file it can write (settings given in code). A TCP listener has at most one TCP endpoint, so a rename
        // onto an Id another TCP endpoint names is refused.
        private async Task<List<ListenerValidationIssue>> FindListenerRenameConflictsAsync(IReadOnlyList<ListenerRename> renames, CancellationToken token)
        {
            List<ListenerValidationIssue> conflicts = new List<ListenerValidationIssue>();
            foreach (ListenerRename rename in renames)
            {
                ListenerReferences references = await FindListenerReferencesAsync(rename.From, token).ConfigureAwait(false);
                ListenerValidationIssue? conflict = await FindListenerRenameConflictAsync(references, rename.To, token).ConfigureAwait(false);
                if (conflict != null) conflicts.Add(conflict);
            }
            return conflicts;
        }

        // The reason one rename of the listener the references describe would be refused, or null. With a null or empty
        // newId, only the reasons that do not depend on the new Id are checked.
        private async Task<ListenerValidationIssue?> FindListenerRenameConflictAsync(ListenerReferences references, string? newId, CancellationToken token)
        {
            string from = references.ListenerId;
            string to = String.IsNullOrEmpty(newId) ? "?" : newId;
            if ((references.SettingsFileEndpoints.Count > 0 || references.SettingsFileTcpEndpoints.Count > 0) && !HasSettingsFile())
            {
                List<string> named = new List<string>();
                if (references.SettingsFileEndpoints.Count > 0)
                    named.Add("endpoint(s) " + OriginValidator.NameSome(references.SettingsFileEndpoints));
                if (references.SettingsFileTcpEndpoints.Count > 0)
                    named.Add("TCP endpoint(s) " + OriginValidator.NameSome(references.SettingsFileTcpEndpoints));
                return new ListenerValidationIssue(
                    ListenerValidator.CodeRenameSettingsFileReference,
                    "Listener '" + from + "' cannot be renamed to '" + to + "' through the API: configuration "
                        + String.Join(" and ", named) + " name it, and this instance has no settings file to rename them in.",
                    from,
                    null);
            }

            List<string> tcpEndpoints = references.TcpEndpoints.Concat(references.SettingsFileTcpEndpoints).Distinct(StringComparer.Ordinal).ToList();
            if (!String.IsNullOrEmpty(newId) && tcpEndpoints.Count > 0 && !String.Equals(from, newId, StringComparison.OrdinalIgnoreCase))
            {
                ListenerReferences target = await FindListenerReferencesAsync(newId, token).ConfigureAwait(false);
                List<string> holders = target.TcpEndpoints.Concat(target.SettingsFileTcpEndpoints).Distinct(StringComparer.Ordinal).ToList();
                if (holders.Count > 0)
                {
                    return new ListenerValidationIssue(
                        ListenerValidator.CodeRenameTcpEndpointConflict,
                        "Listener '" + from + "' cannot be renamed to '" + newId + "': TCP endpoint(s) "
                            + OriginValidator.NameSome(tcpEndpoints) + " name '" + from + "' and TCP endpoint(s) "
                            + OriginValidator.NameSome(holders) + " already name '" + newId + "'; a TCP listener has at most one TCP endpoint.",
                        from,
                        null);
                }
            }
            return null;
        }

        private static bool NamesListener(List<string>? listeners, string listenerId)
        {
            return listeners != null && listeners.Any(l => String.Equals(l, listenerId, StringComparison.OrdinalIgnoreCase));
        }

        private List<ListenerInfo> DescribeListeners()
        {
            Func<List<ListenerInfo>>? source = ListenerSource;
            if (source != null) return source() ?? new List<ListenerInfo>();
            return DescribeListeners(_SwitchboardSettings, null, null, _ListenerAliases);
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
            return DescribeListeners(settings, httpListeners, drainables, null);
        }

        /// <summary>
        /// Describe the configured listeners in configuration order (HTTP listeners, then TCP listeners). A listener
        /// renamed since startup is matched to the running listener it was renamed from through the alias map and
        /// reported with that listener's state and <see cref="ListenerInfo.RenamedFrom"/>.
        /// </summary>
        /// <param name="settings">Live settings; null returns an empty list.</param>
        /// <param name="httpListeners">The running HTTP listeners, matched to the settings by identifier; null or a
        /// missing entry reports the listener as not bound.</param>
        /// <param name="drainables">Registered drainables, searched for an <see cref="IListenerHost"/> per TCP listener;
        /// may be null.</param>
        /// <param name="aliases">Renames since startup; null when there are none.</param>
        /// <returns>Listeners. Never null.</returns>
        public static List<ListenerInfo> DescribeListeners(
            SwitchboardSettings? settings,
            IReadOnlyList<GatewayListener>? httpListeners,
            DrainableRegistry? drainables,
            ListenerAliasMap? aliases)
        {
            List<ListenerInfo> result = new List<ListenerInfo>();
            if (settings?.Listeners == null) return result;

            List<ApiEndpoint> endpoints = (settings.Endpoints ?? new List<ApiEndpoint>()).Where(e => e != null).ToList();
            foreach (HttpListenerSettings http in settings.Listeners.Http.ToList())
            {
                if (http == null) continue;
                string id = http.Id ?? "";
                string? runningId = RunningIdOf(aliases, id);
                string? renamedFrom = RenamedFromOf(runningId, id);
                List<string> served = endpoints
                    .Where(e => e.ServesListener(id) || (renamedFrom != null && e.ServesListener(renamedFrom)))
                    .Select(e => e.Identifier).ToList();
                GatewayListener? running = runningId == null
                    ? null
                    : httpListeners?.FirstOrDefault(l => String.Equals(l.Id, runningId, StringComparison.OrdinalIgnoreCase));
                result.Add(new ListenerInfo
                {
                    Id = id,
                    Type = ListenerTypeEnum.Http,
                    Address = http.Hostname ?? "",
                    Port = http.Port,
                    Tls = http.Ssl != null && http.Ssl.Enable,
                    Bound = running != null && running.IsBound,
                    RenamedFrom = renamedFrom,
                    KeepAlive = http.IO == null || http.IO.EnableKeepAlive,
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
                string? runningId = RunningIdOf(aliases, id);
                IListenerHost? host = runningId == null ? null : drainables?.FindListenerHost(runningId);
                result.Add(new ListenerInfo
                {
                    Id = id,
                    Type = ListenerTypeEnum.Tcp,
                    Address = tcp.IpAddress,
                    Port = tcp.Port,
                    Tls = false,
                    Bound = host != null && host.IsBound,
                    RenamedFrom = RenamedFromOf(runningId, id),
                    KeepAlive = tcp.KeepAlive,
                    EndpointCount = host?.EndpointCount ?? 0,
                    InFlight = host?.ActiveCount ?? 0,
                    History = tcp.History,
                    AcceptProxyProtocol = tcp.AcceptProxyProtocol
                });
            }

            return result;
        }

        // The running listener a configured identifier now refers to (itself when nothing was renamed).
        private static string? RunningIdOf(ListenerAliasMap? aliases, string id)
        {
            return aliases == null ? id : aliases.RunningIdFor(id);
        }

        // The running identifier when it differs from the configured one (a rename since startup), else null.
        private static string? RenamedFromOf(string? runningId, string id)
        {
            if (runningId == null || String.Equals(runningId, id, StringComparison.Ordinal)) return null;
            return runningId;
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
