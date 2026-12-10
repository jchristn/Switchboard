namespace SampleGateway
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;

    /// <summary>
    /// The sample's own administration routes, served by the decision hook for requests that match no endpoint
    /// (<see cref="SwitchboardCallbacks.DecideUnmatchedRequests"/>). The management API is off, so these stand in for
    /// the parts of it the sample needs: usage, origin status, drain and undrain through
    /// <see cref="SwitchboardDaemon.Origins"/>, and closing a tenant's WebSocket connections. Every route needs
    /// <c>Authorization: Bearer </c><see cref="AdminToken"/>. Thread safe.
    /// </summary>
    public sealed class AdminRoutes
    {
        #region Public-Members

        /// <summary>
        /// The administrator's bearer token. A sample value; a real host keeps its secret out of source code.
        /// </summary>
        public const string AdminToken = "admin-secret";

        /// <summary>
        /// The drain deadline, in milliseconds: affinity pins move, and TCP sessions and WebSockets on the origin close,
        /// this long after the drain starts (7.2.0).
        /// </summary>
        public const int DrainDeadlineMs = 2000;

        /// <summary>
        /// Longest time a drain waits for the origin to go idle before it answers, in milliseconds: the deadline plus a
        /// margin for the closes to finish.
        /// </summary>
        public const int DrainWaitMs = 3000;

        /// <summary>
        /// The daemon the routes act on. Set by <see cref="SampleGatewayHost"/> once the daemon exists; until then
        /// every route answers 503.
        /// </summary>
        public SwitchboardDaemon? Daemon { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { WriteIndented = true };
        private readonly UsageMeter _Usage;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="usage">The usage meter <c>GET /admin/usage</c> reports.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="usage"/> is null.</exception>
        public AdminRoutes(UsageMeter usage)
        {
            _Usage = usage ?? throw new ArgumentNullException(nameof(usage));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Answer a request that matched no endpoint. Paths outside <c>/admin/</c> continue to Switchboard's own 400.
        /// Assigned to <see cref="SwitchboardCallbacks.DecideRequest"/>, which also serves an endpoint whose handler key
        /// has no <see cref="SwitchboardCallbacks.DecisionHandlers"/> entry; such a request is refused with 503, as it
        /// would be with no delegate at all.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="token">Cancellation token, linked to the hook timeout.</param>
        /// <returns>The decision.</returns>
        public async Task<GatewayDecision> HandleAsync(GatewayDecisionContext ctx, CancellationToken token)
        {
            // guide:begin decision-fallback
            // DecideRequest also runs for an endpoint whose key has no DecisionHandlers entry: fail closed there.
            if (ctx.EndpointId != null) return Error(503, "no handler registered for " + ctx.HandlerKey);
            // guide:end decision-fallback

            if (!ctx.Path.StartsWith("/admin/", StringComparison.Ordinal)) return GatewayDecision.Continue();
            if (TenantDirectory.BearerToken(ctx.Headers) != AdminToken) return Error(401, "admin token required");

            SwitchboardDaemon? daemon = Daemon;
            if (daemon == null) return Error(503, "starting");

            string[] parts = ctx.Path.Trim('/').Split('/');

            if (ctx.Method == "GET" && ctx.Path == "/admin/usage") return Json(200, _Usage.Snapshot());
            if (ctx.Method == "GET" && ctx.Path == "/admin/origins") return Json(200, daemon.Origins.List().Select(Describe).ToList());

            if (ctx.Method == "POST" && parts.Length == 4 && parts[1] == "origins")
            {
                try
                {
                    if (parts[3] == "drain") return Json(200, await DrainAsync(daemon, parts[2], token).ConfigureAwait(false));
                    if (parts[3] == "undrain") return Json(200, await daemon.Origins.UndrainAsync(parts[2], token).ConfigureAwait(false));
                }
                catch (KeyNotFoundException)
                {
                    return Error(404, "no such origin");
                }
            }

            if (ctx.Method == "POST" && parts.Length == 4 && parts[1] == "tenants" && parts[3] == "disconnect")
            {
                int closed = await DisconnectAsync(daemon, parts[2], token).ConfigureAwait(false);
                return Json(200, new Dictionary<string, int> { { "closed", closed } });
            }

            return Error(404, "no such admin route");
        }

        #endregion

        #region Private-Methods

        // guide:begin drain
        private static async Task<OriginDrainStatus> DrainAsync(SwitchboardDaemon daemon, string originId, CancellationToken token)
        {
            // One deadline for everything on the origin: pins move, and TCP sessions and WebSockets close, at DrainDeadlineMs.
            OriginDrainOptions options = new OriginDrainOptions { DeadlineMs = DrainDeadlineMs, CloseWebSockets = true };
            OriginDrainStatus status = await daemon.Origins.DrainAsync(originId, options, token).ConfigureAwait(false);

            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(DrainWaitMs);
                try
                {
                    status = await daemon.Origins.WaitForIdleAsync(originId, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    // Still busy after DrainWaitMs: report what is in flight; the drain stays in force.
                    status = await daemon.Origins.GetDrainStatusAsync(originId, token).ConfigureAwait(false) ?? status;
                }
            }

            return status;
        }
        // guide:end drain

        // guide:begin websocket-close
        private static async Task<int> DisconnectAsync(SwitchboardDaemon daemon, string tenantId, CancellationToken token)
        {
            List<Task> closing = new List<Task>();
            foreach (IWebSocketConnectionHandle connection in daemon.GetWebSocketConnections(SampleGatewayHost.ApiEndpointId))
            {
                if (connection.Identity == tenantId) closing.Add(connection.CloseAsync(4001, "disconnected by the administrator", token));
            }

            try
            {
                // CloseAsync returns once both close handshakes finished; do not hold the admin request for a slow client.
                await Task.WhenAll(closing).WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The close frames are sent; Switchboard aborts a side that does not answer within 5 seconds.
            }
            return closing.Count;
        }
        // guide:end websocket-close

        private static Dictionary<string, object?> Describe(OriginStatus origin)
        {
            return new Dictionary<string, object?>
            {
                { "identifier", origin.Identifier },
                { "healthy", origin.Health.IsHealthy },
                { "draining", origin.Drain.Draining },
                { "inFlightRequests", origin.Drain.InFlightRequests },
                { "tcpConnections", origin.Drain.TcpConnections }
            };
        }

        private static GatewayDecision Json(int status, object value)
        {
            return GatewayDecision.Respond(status, "application/json", JsonSerializer.Serialize(value, _Json));
        }

        private static GatewayDecision Error(int status, string message)
        {
            return Json(status, new Dictionary<string, string> { { "error", message } });
        }

        #endregion
    }
}
