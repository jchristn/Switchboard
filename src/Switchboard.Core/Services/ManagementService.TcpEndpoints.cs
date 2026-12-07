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
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Management API: TCP endpoints (v7). Every route is admin-only (reads included): <c>GET /tcp-endpoints</c>,
    /// <c>POST /tcp-endpoints/enumerate</c>, <c>POST /tcp-endpoints</c>, <c>GET</c>/<c>PUT</c>/<c>DELETE
    /// /tcp-endpoints/{id}</c> (a GUID or the identifier), and the live state at <c>GET /tcp-endpoints/status</c> and
    /// <c>POST /tcp-endpoints/status/enumerate</c>.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members-TcpEndpoints

        /// <summary>
        /// The TCP proxy, for live connection counts in <c>GET /tcp-endpoints/status</c>. Null when the host runs no
        /// TCP proxy (counts are then zero).
        /// </summary>
        public TcpProxyService? TcpProxy { get; set; } = null;

        #endregion

        #region Private-Methods-TcpEndpoints

        private void InitializeTcpEndpointRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tcp-endpoints", GetTcpEndpointsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tcp-endpoints/enumerate", GetTcpEndpointsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tcp-endpoints/status", GetTcpEndpointStatusAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tcp-endpoints/status/enumerate", GetTcpEndpointStatusAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tcp-endpoints", CreateTcpEndpointAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/tcp-endpoints/{guid}", GetTcpEndpointAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/tcp-endpoints/{guid}", UpdateTcpEndpointAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/tcp-endpoints/{guid}", DeleteTcpEndpointAsync);
        }

        private async Task GetTcpEndpointsAsync(HttpContextBase ctx)
        {
            if (!await RequireAdminReadAsync(ctx, "read TCP endpoints").ConfigureAwait(false)) return;
            await SendEnumerationAsync<EnumerationQuery, TcpEndpointConfig>(ctx, _Client.TcpEndpoints.EnumerateAsync).ConfigureAwait(false);
        }

        private async Task GetTcpEndpointStatusAsync(HttpContextBase ctx)
        {
            if (!await RequireAdminReadAsync(ctx, "read TCP endpoints").ConfigureAwait(false)) return;
            await SendEnumerationAsync<EnumerationQuery, TcpEndpointStatus>(ctx, EnumerateTcpEndpointStatusAsync).ConfigureAwait(false);
        }

        private async Task GetTcpEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (!await RequireAdminReadAsync(ctx, "read TCP endpoints").ConfigureAwait(false)) return;

                TcpEndpointConfig? config = await FindTcpEndpointAsync(ctx).ConfigureAwait(false);
                if (config == null) { await SendNotFound(ctx, "TCP endpoint not found").ConfigureAwait(false); return; }
                await SendOk(ctx, config).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task CreateTcpEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "create TCP endpoints").ConfigureAwait(false) == null) return;

                TcpEndpointConfig? config = await ReadBody<TcpEndpointConfig>(ctx).ConfigureAwait(false);
                if (config == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                if (!String.IsNullOrWhiteSpace(config.Identifier)
                    && await _Client.TcpEndpoints.ExistsByIdentifierAsync(config.Identifier, ctx.Token).ConfigureAwait(false))
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict,
                        TcpEndpointValidator.CodeExists + ": a TCP endpoint with identifier '" + config.Identifier + "' already exists.").ConfigureAwait(false);
                    return;
                }

                if (!await ValidateTcpEndpointAsync(ctx, config).ConfigureAwait(false)) return;

                TcpEndpointConfig created = await _Client.TcpEndpoints.CreateAsync(config, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created TCP endpoint " + created.Identifier);
                await SendCreated(ctx, created).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateTcpEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "update TCP endpoints").ConfigureAwait(false) == null) return;

                TcpEndpointConfig? existing = await FindTcpEndpointAsync(ctx).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "TCP endpoint not found").ConfigureAwait(false); return; }

                TcpEndpointConfig? config = await ReadBody<TcpEndpointConfig>(ctx).ConfigureAwait(false);
                if (config == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                // The identifier is the primary key; the URL identifies the record to update.
                config.Identifier = existing.Identifier;
                if (!await ValidateTcpEndpointAsync(ctx, config).ConfigureAwait(false)) return;

                TcpEndpointConfig updated = await _Client.TcpEndpoints.UpdateAsync(config, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "updated TCP endpoint " + updated.Identifier);
                await SendOk(ctx, updated).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteTcpEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "delete TCP endpoints").ConfigureAwait(false) == null) return;

                TcpEndpointConfig? existing = await FindTcpEndpointAsync(ctx).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "TCP endpoint not found").ConfigureAwait(false); return; }

                // Open connections drain: the next configuration reload removes the endpoint, the listener takes no new
                // connections for it, and the TCP proxy closes the open ones after DrainTimeoutMs.
                await _Client.TcpEndpoints.DeleteByIdentifierAsync(existing.Identifier, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted TCP endpoint " + existing.Identifier + "; its connections drain for up to " + existing.DrainTimeoutMs + "ms");
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // Admin-only read: read-only administrator credentials are allowed.
        private async Task<bool> RequireAdminReadAsync(HttpContextBase ctx, string action)
        {
            ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx).ConfigureAwait(false);
            if (principal == null)
            {
                await SendUnauthorized(ctx).ConfigureAwait(false);
                return false;
            }

            if (principal.MustChangePassword)
            {
                await SendPasswordChangeRequired(ctx).ConfigureAwait(false);
                return false;
            }

            if (!principal.IsAdmin)
            {
                await SendForbidden(ctx, "Only administrators can " + action + ".").ConfigureAwait(false);
                return false;
            }

            return true;
        }

        // {guid} is a GUID or an identifier.
        private async Task<TcpEndpointConfig?> FindTcpEndpointAsync(HttpContextBase ctx)
        {
            string? raw = ctx.Request.Url.Parameters["guid"];
            if (String.IsNullOrWhiteSpace(raw)) return null;
            string value = Uri.UnescapeDataString(raw);
            if (Guid.TryParse(value, out Guid guid))
            {
                TcpEndpointConfig? byGuid = await _Client.TcpEndpoints.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (byGuid != null) return byGuid;
            }
            return await _Client.TcpEndpoints.GetByIdentifierAsync(value, ctx.Token).ConfigureAwait(false);
        }

        // Runs every rule; the first error is returned as 400 with its code. A listener this instance does not run is an
        // error here (the API caller can fix it), unlike /config/validate, where it is a warning (D15).
        private async Task<bool> ValidateTcpEndpointAsync(HttpContextBase ctx, TcpEndpointConfig config)
        {
            List<OriginServerConfig> origins = await LoadAllAsync<EnumerationQuery, OriginServerConfig>(_Client.OriginServers.EnumerateAsync, ctx.Token).ConfigureAwait(false);
            Dictionary<string, OriginTypeEnum> originTypes = new Dictionary<string, OriginTypeEnum>(StringComparer.Ordinal);
            foreach (OriginServerConfig origin in origins) originTypes[origin.Identifier] = origin.Type;
            if (_SwitchboardSettings?.Origins != null)
            {
                foreach (OriginServer origin in _SwitchboardSettings.Origins.ToList())
                {
                    if (origin != null && !String.IsNullOrEmpty(origin.Identifier) && !originTypes.ContainsKey(origin.Identifier))
                        originTypes[origin.Identifier] = origin.Type;
                }
            }

            List<TcpEndpointConfig> others = await LoadAllAsync<EnumerationQuery, TcpEndpointConfig>(_Client.TcpEndpoints.EnumerateAsync, ctx.Token).ConfigureAwait(false);
            List<ListenerValidationIssue> issues = TcpEndpointValidator.Validate(config, _SwitchboardSettings?.Listeners, originTypes, others, false);
            ListenerValidationIssue? error = issues.FirstOrDefault(i => !i.IsWarning);
            if (error == null) return true;

            if (error.Code == TcpEndpointValidator.CodeListenerInUse)
                await SendError(ctx, 409, ApiErrorEnum.Conflict, error.Code + ": " + error.Message).ConfigureAwait(false);
            else
                await SendBadRequest(ctx, error.Code + ": " + error.Message).ConfigureAwait(false);
            return false;
        }

        private async Task<List<string>> TcpEndpointsUsingOriginAsync(string originIdentifier, CancellationToken token)
        {
            List<TcpEndpointConfig> all = await LoadAllAsync<EnumerationQuery, TcpEndpointConfig>(_Client.TcpEndpoints.EnumerateAsync, token).ConfigureAwait(false);
            return all
                .Where(t => t.OriginServers.Contains(originIdentifier, StringComparer.Ordinal))
                .Select(t => t.Identifier)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
        }

        // Live state is in memory, so it is filtered, ordered, and paged here with the semantics of the stored
        // collections (as for origin health): the Created orderings sort by identifier.
        private async Task<EnumerationResult<TcpEndpointStatus>> EnumerateTcpEndpointStatusAsync(EnumerationQuery query, CancellationToken token)
        {
            System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            List<TcpEndpointConfig> stored = await LoadAllAsync<EnumerationQuery, TcpEndpointConfig>(_Client.TcpEndpoints.EnumerateAsync, token).ConfigureAwait(false);
            TcpProxyService? proxy = TcpProxy;
            List<TcpListenerSettings> listeners = _SwitchboardSettings?.Listeners?.Tcp ?? new List<TcpListenerSettings>();

            List<TcpEndpointStatus> statuses = new List<TcpEndpointStatus>();
            foreach (TcpEndpointConfig t in stored)
            {
                statuses.Add(new TcpEndpointStatus
                {
                    Identifier = t.Identifier,
                    GUID = t.GUID,
                    Name = t.Name,
                    Listener = t.Listener,
                    ListenerActive = proxy != null && listeners.Any(l => l != null && String.Equals(l.Id, t.Listener, StringComparison.OrdinalIgnoreCase)),
                    ActiveConnections = proxy?.CountForEndpoint(t.Identifier) ?? 0,
                    DrainingConnections = proxy?.DrainingForEndpoint(t.Identifier) ?? 0
                });
            }

            if (!String.IsNullOrEmpty(query.Search))
            {
                string term = query.Search;
                statuses = statuses
                    .Where(s => s.Identifier.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || (s.Name != null && s.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                        || (s.Listener != null && s.Listener.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            bool byName = query.Ordering == EnumerationOrderEnum.NameAscending || query.Ordering == EnumerationOrderEnum.NameDescending;
            bool descending = query.Ordering == EnumerationOrderEnum.CreatedDescending || query.Ordering == EnumerationOrderEnum.NameDescending;
            statuses.Sort((a, b) =>
            {
                int c = byName ? String.CompareOrdinal(a.Name ?? "", b.Name ?? "") : 0;
                if (c == 0) c = String.CompareOrdinal(a.Identifier, b.Identifier);
                return descending ? -c : c;
            });

            int start = query.Skip;
            int skipReported = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                string identifier = ContinuationTokenCodec.Decode(query.ContinuationToken);
                int index = statuses.FindIndex(s => String.Equals(s.Identifier, identifier, StringComparison.Ordinal));
                if (index < 0)
                    throw new EnumerationQueryException("continuationToken", "Invalid 'continuationToken': the record it refers to no longer exists; restart the enumeration.");
                start = index + 1;
                skipReported = 0;
            }

            List<TcpEndpointStatus> page = statuses.Skip(start).Take(query.MaxResults).ToList();
            long remaining = Math.Max(0, statuses.Count - start - page.Count);
            string? next = page.Count > 0 ? ContinuationTokenCodec.Encode(page[page.Count - 1].Identifier) : null;
            EnumerationResult<TcpEndpointStatus> result = EnumerationResult<TcpEndpointStatus>.Build(query, skipReported, statuses.Count, remaining, page, next);
            result.TotalMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2);
            return result;
        }

        #endregion
    }
}
