namespace SampleGateway
{
    using System;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// The sample's decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/>). It authenticates the bearer
    /// token, answers 401 and 403 itself, maps the tenant's public project name to the origin's internal name in the
    /// path, the query, or the JSON body, and asks for the response transforms that map the names back. Requests
    /// that match no endpoint go to <see cref="AdminRoutes"/>. Thread safe.
    /// </summary>
    public sealed class TenantGate
    {
        #region Public-Members

        /// <summary>
        /// The handler key the <c>tenant-api</c> endpoint names in <c>Hooks.DecisionHandler</c>.
        /// </summary>
        public const string HandlerKey = "tenant-gate";

        #endregion

        #region Private-Members

        private readonly AdminRoutes _Admin;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="admin">Routes for requests that match no endpoint.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="admin"/> is null.</exception>
        public TenantGate(AdminRoutes admin)
        {
            _Admin = admin ?? throw new ArgumentNullException(nameof(admin));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decide one request. Assign this method to <see cref="SwitchboardCallbacks.DecideRequest"/>.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="token">The request's cancellation token, linked to the hook timeout.</param>
        /// <returns>The decision.</returns>
        public Task<GatewayDecision> DecideAsync(GatewayDecisionContext ctx, CancellationToken token)
        {
            // guide:begin decision-authenticate
            // Requests that match no endpoint arrive here because Callbacks.DecideUnmatchedRequests is true.
            if (ctx.EndpointId == null) return _Admin.HandleAsync(ctx, token);

            // Browsers cannot set headers on a WebSocket, so an upgrade may carry the token as ?access_token=.
            string? presented = TenantDirectory.BearerToken(ctx.Headers) ?? (ctx.IsWebSocketUpgrade ? ctx.Query["access_token"] : null);
            Tenant? tenant = TenantDirectory.FindByToken(presented);
            if (tenant == null)
            {
                NameValueCollection challenge = new NameValueCollection { { "WWW-Authenticate", "Bearer" } };
                return Task.FromResult(GatewayDecision.Respond(401, "application/json", "{\"error\":\"missing or unknown token\"}", challenge));
            }

            if (tenant.Suspended) return Task.FromResult(Refuse(tenant, 403, "tenant suspended"));
            // guide:end decision-authenticate

            if (ctx.Method == "POST" && ctx.Path == "/v1/search") return Task.FromResult(DecideSearch(ctx, tenant));
            return Task.FromResult(DecideProject(ctx, tenant));
        }

        #endregion

        #region Private-Methods

        // guide:begin decision-helpers
        private static GatewayDecision Refuse(Tenant tenant, int status, string error)
        {
            GatewayDecision refusal = GatewayDecision.Respond(status, "application/json", "{\"error\":\"" + error + "\"}");
            refusal.State = tenant;   // the completion callback counts the refusal against the tenant
            return refusal;
        }

        private static GatewayDecision ContinueFor(Tenant tenant)
        {
            GatewayDecision decision = GatewayDecision.Continue();
            decision.Identity = tenant.Id;                  // rate limits, affinity, and the completion summary key on it
            decision.State = tenant;                        // handed to the transforms, the interceptor, and RequestCompleted
            decision.AddHistoryTag("tenant", tenant.Id);
            decision.RemoveHeader("Authorization");         // the origin never sees the tenant's token
            decision.SetHeader("X-Tenant-Id", tenant.Id);
            return decision;
        }
        // guide:end decision-helpers

        // guide:begin decision-rewrite
        private static GatewayDecision DecideProject(GatewayDecisionContext ctx, Tenant tenant)
        {
            string? internalName = tenant.ToInternal(ctx.RouteParameters["project"]);
            if (internalName == null) return Refuse(tenant, 404, "no such project");

            GatewayDecision decision = ContinueFor(tenant);
            if (ctx.IsWebSocketUpgrade)
            {
                // GET /v1/projects/images/socket becomes GET /socket?project=p-7f3a91 (the new query also drops an
                // access_token); the interceptor takes over after the 101.
                decision.RewritePath = "/socket";
                decision.RewriteQuery = "project=" + internalName;
            }
            else if (ctx.Path.EndsWith("/events", StringComparison.Ordinal))
            {
                decision.RewritePath = "/projects/" + internalName + "/events";
                decision.ResponseMode = GatewayResponseModeEnum.EventStream;
            }
            else
            {
                decision.RewritePath = "/projects/" + internalName;
                decision.ResponseMode = GatewayResponseModeEnum.Buffered;
                decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;   // never leak an untransformed body
            }
            return decision;
        }
        // guide:end decision-rewrite

        // guide:begin decision-body
        private static GatewayDecision DecideSearch(GatewayDecisionContext ctx, Tenant tenant)
        {
            if (ctx.BodyState == GatewayBodyStateEnum.TooLarge)
                return Refuse(tenant, 413, "search body too large");
            if (ctx.BodyState != GatewayBodyStateEnum.Buffered)
                return Refuse(tenant, 400, "send a JSON body with a Content-Length");

            JsonObject? search = JsonNames.TryParse(Encoding.UTF8.GetString(ctx.Body.Span)) as JsonObject;
            if (search == null) return Refuse(tenant, 400, "the body is not a JSON object");

            if (!JsonNames.RenameProperty(search, "project", "project", tenant.ToInternal))
                return Refuse(tenant, 404, "no such project");

            GatewayDecision decision = ContinueFor(tenant);
            decision.RewritePath = "/search";
            decision.ReplaceBody(Encoding.UTF8.GetBytes(search.ToJsonString()), "application/json");
            decision.CaptureBodies = false;   // search terms stay out of request history
            decision.ResponseMode = GatewayResponseModeEnum.Buffered;
            decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
            return decision;
        }
        // guide:end decision-body

        #endregion
    }
}
