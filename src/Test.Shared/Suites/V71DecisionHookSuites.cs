namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    using AuthenticationResultEnum = Switchboard.Core.AuthenticationResultEnum;
    using AuthorizationResultEnum = Switchboard.Core.AuthorizationResultEnum;

    /// <summary>
    /// v7.1.0 plan item E3: the request decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/>), the endpoint
    /// <c>Hooks</c> policy, request history tags, and the legacy denial status.
    /// </summary>
    public static class V71DecisionHookSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get
            {
                return new List<TestSuiteDescriptor> { UnitSuite() };
            }
        }

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor> { IntegrationSuite() };
            }
        }

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_DecisionHook";
        private const string IntSuiteId = "V71Int_DecisionHook";
        private const string Handler = "tenant-gate";
        private const string AdminToken = "sbadmin";

        private static readonly HttpClient _Shared = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "HooksPolicyDefaults", "EndpointHooksPolicy defaults change nothing and its setters clamp", () =>
                {
                    EndpointHooksPolicy p = new EndpointHooksPolicy();
                    Check.True(p.DecisionHandler == null, "no decision handler");
                    Check.True(p.DecisionTimeoutMs == null, "timeout inherits");
                    Check.Equal(0L, p.DecisionBodyLimitBytes, "no body buffering");
                    Check.Equal(0, p.DecisionBodyRoutes.Count, "every route");
                    Check.True(p.WebSocketInterceptor == null, "no interceptor");
                    Check.Equal(1024 * 1024, p.WebSocketMaxMessageBytes, "1 MiB");
                    p.DecisionTimeoutMs = 5;
                    Check.Equal(100, p.DecisionTimeoutMs!.Value, "timeout minimum");
                    p.DecisionTimeoutMs = 999999;
                    Check.Equal(60000, p.DecisionTimeoutMs!.Value, "timeout maximum");
                    p.DecisionBodyLimitBytes = Int64.MaxValue;
                    // SB-5 (7.2.0) raised the maximum from 16 MiB to 256 MiB (plan item SB-5, an approved change).
                    Check.Equal(256L * 1024 * 1024, p.DecisionBodyLimitBytes, "body limit maximum");
                    p.WebSocketMaxMessageBytes = Int32.MaxValue;
                    // SB-5 (7.2.0) raised the maximum from 64 MiB to 256 MiB.
                    Check.Equal(256 * 1024 * 1024, p.WebSocketMaxMessageBytes, "message maximum");
                    p.DecisionHandler = "   ";
                    Check.True(p.DecisionHandler == null, "blank key is null");
                    p.DecisionHandler = " gate ";
                    Check.Equal("gate", p.DecisionHandler, "key trimmed");
                    p.DecisionBodyRoutes = null!;
                    Check.True(p.DecisionBodyRoutes != null, "routes never null");
                    ApiEndpoint ep = new ApiEndpoint();
                    ep.Hooks = null!;
                    Check.True(ep.Hooks != null, "endpoint Hooks never null");
                }),

                PolicyTestKit.Case(s, "HooksPolicyValidation", "PolicyValidator rejects bad keys, methods, route patterns, and too many patterns", () =>
                {
                    Check.Equal(0, PolicyValidator.ValidateHooks(new EndpointHooksPolicy { DecisionHandler = "tenant-gate.v1:a_b" }).Count, "valid key");
                    Check.True(PolicyValidator.ValidateHooks(new EndpointHooksPolicy { DecisionHandler = "bad key" }).Count > 0, "space in key");
                    Check.True(PolicyValidator.ValidateHooks(new EndpointHooksPolicy { WebSocketInterceptor = new string('a', 129) }).Count > 0, "key too long");
                    EndpointHooksPolicy routes = new EndpointHooksPolicy();
                    routes.DecisionBodyRoutes["POST"] = new List<string> { "/rpc", "/v1/{*rest}" };
                    Check.Equal(0, PolicyValidator.ValidateHooks(routes).Count, "valid routes");
                    routes.DecisionBodyRoutes["PO ST"] = new List<string> { "/x" };
                    Check.True(PolicyValidator.ValidateHooks(routes).Count > 0, "bad method");
                    EndpointHooksPolicy relative = new EndpointHooksPolicy();
                    relative.DecisionBodyRoutes["POST"] = new List<string> { "rpc" };
                    Check.True(PolicyValidator.ValidateHooks(relative).Count > 0, "relative pattern");
                    EndpointHooksPolicy many = new EndpointHooksPolicy();
                    many.DecisionBodyRoutes["POST"] = Enumerable.Range(0, 65).Select(i => "/r" + i).ToList();
                    Check.True(PolicyValidator.ValidateHooks(many).Count > 0, "65 patterns");
                    ApiEndpoint ep = new ApiEndpoint();
                    ep.Hooks.DecisionHandler = "bad key";
                    Check.True(PolicyValidator.ValidateEndpoint(ep).Any(e => e.Contains("Hooks.DecisionHandler", StringComparison.Ordinal)), "endpoint validation includes Hooks");
                }),

                PolicyTestKit.Case(s, "HooksPolicyPersistence", "Hooks round-trips through policies_json and PolicyCloner and changes the signature", () =>
                {
                    ApiEndpointConfig config = new ApiEndpointConfig("e1");
                    config.Hooks.DecisionHandler = Handler;
                    config.Hooks.DecisionTimeoutMs = 750;
                    config.Hooks.DecisionBodyLimitBytes = 4096;
                    config.Hooks.DecisionBodyRoutes["POST"] = new List<string> { "/rpc" };
                    config.Hooks.WebSocketInterceptor = "ws-filter";
                    config.Hooks.WebSocketMaxMessageBytes = 2048;
                    string json = EndpointPolicySet.ToJson(config);
                    ApiEndpoint restored = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson(json, restored);
                    Check.Equal(Handler, restored.Hooks.DecisionHandler, "handler");
                    Check.Equal(750, restored.Hooks.DecisionTimeoutMs!.Value, "timeout");
                    Check.Equal(4096L, restored.Hooks.DecisionBodyLimitBytes, "body limit");
                    Check.Equal("/rpc", restored.Hooks.DecisionBodyRoutes["POST"][0], "routes");
                    Check.Equal("ws-filter", restored.Hooks.WebSocketInterceptor, "interceptor");
                    Check.Equal(2048, restored.Hooks.WebSocketMaxMessageBytes, "message limit");
                    ApiEndpoint copy = new ApiEndpoint();
                    PolicyCloner.CopyEndpointPolicies(restored, copy);
                    Check.Equal(Handler, copy.Hooks.DecisionHandler, "cloned");
                    Check.False(Object.ReferenceEquals(restored.Hooks, copy.Hooks), "deep copy");
                    string before = PolicyCloner.EndpointSignature(copy);
                    copy.Hooks.DecisionHandler = "other";
                    Check.False(before == PolicyCloner.EndpointSignature(copy), "signature covers Hooks");
                    ApiEndpoint legacy = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson("{}", legacy);
                    Check.True(legacy.Hooks != null && legacy.Hooks.DecisionHandler == null, "7.0 policies_json reads as no hooks");
                }),

                PolicyTestKit.Case(s, "CallbacksDefaults", "SwitchboardCallbacks additions default to the 7.0 behavior and HookTimeoutMs clamps", () =>
                {
                    SwitchboardCallbacks c = new SwitchboardCallbacks();
                    Check.True(c.DecideRequest == null, "no decision hook");
                    Check.False(c.DecideUnmatchedRequests, "unmatched not decided");
                    Check.Equal(LegacyDenialStatusEnum.AlwaysUnauthorized, c.LegacyDenialStatus, "legacy status");
                    Check.Equal(5000, c.HookTimeoutMs, "timeout default");
                    c.HookTimeoutMs = 1;
                    Check.Equal(100, c.HookTimeoutMs, "minimum");
                    c.HookTimeoutMs = 600000;
                    Check.Equal(60000, c.HookTimeoutMs, "maximum");
                }),

                PolicyTestKit.Case(s, "DecisionFactories", "Continue changes nothing; Respond sets the answer and refuses statuses outside 200 to 599", () =>
                {
                    GatewayDecision c = GatewayDecision.Continue();
                    Check.Equal(GatewayDecisionKindEnum.Continue, c.Kind, "continue");
                    Check.Equal(0, c.Validate().Count, "continue valid");
                    GatewayDecision r = GatewayDecision.Respond(403, "application/json", "{\"error\":\"denied\"}");
                    Check.Equal(GatewayDecisionKindEnum.Respond, r.Kind, "respond");
                    Check.Equal(403, r.ResponseStatusCode, "status");
                    Check.Equal("{\"error\":\"denied\"}", Encoding.UTF8.GetString(r.ResponseBody!), "body");
                    Check.Equal(0, r.Validate().Count, "respond valid");
                    Check.Throws<ArgumentOutOfRangeException>(() => GatewayDecision.Respond(101, "text/plain", Array.Empty<byte>()), "101 refused");
                    Check.Throws<ArgumentOutOfRangeException>(() => GatewayDecision.Respond(600, "text/plain", Array.Empty<byte>()), "600 refused");
                    GatewayDecision manual = new GatewayDecision { Kind = GatewayDecisionKindEnum.Respond, ResponseStatusCode = 199 };
                    Check.True(manual.Validate().Count > 0, "199 invalid");
                    Check.Equal("a=1", new GatewayDecision { RewriteQuery = "?a=1" }.RewriteQuery, "leading ? removed");
                    Check.Equal(GatewayResponseModeEnum.None, c.ResponseMode, "response mode default");
                    Check.Equal(1024L * 1024, c.ResponseBufferLimitBytes, "buffer limit default");
                    Check.Equal(UnbufferableResponseEnum.PassThrough, c.OnUnbufferableResponse, "unbufferable default");
                }),

                PolicyTestKit.Case(s, "DecisionRewriteValidation", "RewritePath must be absolute with no dot segments (decoded), query, fragment, or control characters", () =>
                {
                    Check.Equal(0, new GatewayDecision { RewritePath = "/v1.0/projects/p-0abc123def456" }.Validate().Count, "valid path");
                    Check.Equal(0, new GatewayDecision { RewritePath = "/a%20b/c" }.Validate().Count, "encoded space allowed");
                    foreach (string bad in new[] { "relative", "/a/../b", "/a/%2e%2e/b", "/a/%2E%2E", "/a/./b", "/a?b=1", "/a#f", "/a\r\nX-Injected: 1", "/a%0d%0ab", "/a\\..\\b", "" })
                        Check.True(new GatewayDecision { RewritePath = bad }.Validate().Count > 0, "rejected: " + bad.Replace("\r", "\\r").Replace("\n", "\\n"));
                    Check.True(new GatewayDecision { RewriteQuery = "a=1#frag" }.Validate().Count > 0, "query fragment");
                    Check.True(new GatewayDecision { RewriteQuery = "a=1\nb" }.Validate().Count > 0, "query control character");
                }),

                PolicyTestKit.Case(s, "DecisionHeaderValidation", "SetHeaders refuses Host, framing headers, bad names, and line breaks; ResponseHeaders refuses Content-Type", () =>
                {
                    Check.Equal(0, GatewayDecision.Continue().SetHeader("x-tenant", "acme").RemoveHeader("x-drop").Validate().Count, "valid");
                    foreach (string name in new[] { "Host", "Content-Length", "Transfer-Encoding", "Connection", "bad name" })
                        Check.True(GatewayDecision.Continue().SetHeader(name, "v").Validate().Count > 0, "set " + name);
                    Check.True(GatewayDecision.Continue().SetHeader("x-a", "v\r\nx-b: 1").Validate().Count > 0, "header injection");
                    Check.True(GatewayDecision.Continue().RemoveHeader("bad name").Validate().Count > 0, "remove bad name");
                    NameValueCollection headers = new NameValueCollection { { "Content-Type", "text/plain" } };
                    Check.True(GatewayDecision.Respond(200, "text/plain", "ok", headers).Validate().Count > 0, "response Content-Type");
                    NameValueCollection good = new NameValueCollection { { "WWW-Authenticate", "Bearer" } };
                    Check.Equal(0, GatewayDecision.Respond(401, "application/json", "{}", good).Validate().Count, "response header ok");
                }),

                PolicyTestKit.Case(s, "DecisionIdentityAndTags", "Identity, claims, and history tags are bounded; problems never echo values", () =>
                {
                    Check.Equal(0, new GatewayDecision { Identity = "user-7", Claims = new Dictionary<string, string> { ["tenant"] = "acme" } }.Validate().Count, "valid identity");
                    Check.True(new GatewayDecision { Identity = new string('a', 1025) }.Validate().Count > 0, "identity too long");
                    Check.True(new GatewayDecision { Identity = "a\nb" }.Validate().Count > 0, "identity control character");
                    Check.True(new GatewayDecision { Claims = new Dictionary<string, string> { ["c"] = "x\ny" } }.Validate().Count > 0, "claim line break");
                    GatewayDecision tags = GatewayDecision.Continue();
                    for (int i = 0; i < 8; i++) tags.AddHistoryTag("k" + i, "v");
                    Check.Equal(0, tags.Validate().Count, "8 tags");
                    tags.AddHistoryTag("k8", "v");
                    Check.True(tags.Validate().Count > 0, "9 tags");
                    Check.True(GatewayDecision.Continue().AddHistoryTag("bad key", "v").Validate().Count > 0, "bad key");
                    Check.True(GatewayDecision.Continue().AddHistoryTag(new string('k', 33), "v").Validate().Count > 0, "key too long");
                    Check.True(GatewayDecision.Continue().AddHistoryTag("k", new string('v', 129)).Validate().Count > 0, "value too long");
                    List<string> problems = GatewayDecision.Continue().AddHistoryTag("k", "secret-value\n").Validate();
                    Check.True(problems.Count > 0 && problems.All(p => !p.Contains("secret-value", StringComparison.Ordinal)), "value not echoed");
                }),

                PolicyTestKit.Case(s, "DecisionJson", "GatewayDecision and GatewayDecisionContext serialize to JSON; State is never serialized", () =>
                {
                    GatewayDecision d = GatewayDecision.Respond(403, "application/json", "{}", new NameValueCollection { { "X-Reason", "plan" } });
                    d.State = new object();
                    d.AddHistoryTag("tenant", "acme");
                    d.SetHeader("x-a", "1");
                    string json = JsonSerializer.Serialize(d);
                    Check.False(json.Contains("\"State\"", StringComparison.Ordinal), "State not serialized");
                    Check.Contains(json, "\"X-Reason\":\"plan\"", "headers as an object");
                    GatewayDecision back = JsonSerializer.Deserialize<GatewayDecision>(json)!;
                    Check.Equal(GatewayDecisionKindEnum.Respond, back.Kind, "kind");
                    Check.Equal("plan", back.ResponseHeaders!.Get("x-reason"), "headers back, case-insensitive");
                    Check.Equal("acme", back.HistoryTags!["tenant"], "tags back");
                    Check.Equal("1", back.SetHeaders!.Get("X-A"), "set headers back");
                    GatewayDecisionContext ctx = new GatewayDecisionContext { RequestId = "r1", Method = "POST", EndpointId = "e1" };
                    ctx.Headers.Add("x-multi", "a");
                    ctx.Headers.Add("x-multi", "b");
                    string ctxJson = JsonSerializer.Serialize(ctx);
                    Check.Contains(ctxJson, "\"x-multi\":[\"a\",\"b\"]", "multi-value header");
                    GatewayDecisionContext ctxBack = JsonSerializer.Deserialize<GatewayDecisionContext>(ctxJson)!;
                    Check.Equal("e1", ctxBack.EndpointId, "context back");
                    Check.Equal(2, ctxBack.Headers.GetValues("X-MULTI")!.Length, "values back");
                }),

                PolicyTestKit.Case(s, "TagFilterParsing", "The tags query-string filter parses key:value terms, keys alone, and rejects bad terms", () =>
                {
                    Check.True(RequestHistoryEnumerationQuery.TryParseTags("tenant:acme, plan , region:eu:west", out Dictionary<string, string?>? tags, out string? error), "valid");
                    Check.True(error == null, "no error");
                    Check.Equal("acme", tags!["tenant"], "value");
                    Check.True(tags.ContainsKey("plan") && tags["plan"] == null, "key only");
                    Check.Equal("eu:west", tags["region"], "colon in value");
                    Check.True(RequestHistoryEnumerationQuery.TryParseTags(null, out Dictionary<string, string?>? none, out _) && none == null, "null");
                    Check.False(RequestHistoryEnumerationQuery.TryParseTags("bad key:v", out _, out error), "bad key");
                    Check.True(error != null && error.Contains("tags", StringComparison.Ordinal), "message names the filter");
                    Check.False(RequestHistoryEnumerationQuery.TryParseTags(String.Join(",", Enumerable.Range(0, 9).Select(i => "k" + i)), out _, out _), "9 terms");
                    Check.False(RequestHistoryEnumerationQuery.TryParseTags("k:" + new string('v', 129), out _, out _), "value too long");
                }),

                PolicyTestKit.Case(s, "HookAnalyticsSource", "A hook answer is recorded with response source Hook and a hook timeout as Timeout", () =>
                {
                    Check.Equal(ResponseSourceEnum.Hook, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.HookRespond), "respond");
                    Check.Equal(ResponseSourceEnum.Timeout, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.HookTimeout), "timeout");
                    Check.Equal(ResponseSourceEnum.NoOrigin, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.HookError), "error");
                    Check.Equal(ResponseSourceEnum.NoOrigin, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.HookNotRegistered), "not registered");
                    Check.Contains(JsonSerializer.Serialize(ResponseSourceEnum.Hook), "Hook", "serialized by name");
                }),

                PolicyTestKit.Case(s, "HandlerNotRegisteredWarning", "HookHandlerValidator reports a named decision handler only while DecideRequest is unassigned", () =>
                {
                    ApiEndpointConfig ep = new ApiEndpointConfig("e1");
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.True(HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep) == null, "no key, no warning");
                    ep.Hooks.DecisionHandler = Handler;
                    Check.Equal(Handler, HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep), "unresolved");
                    Check.Equal(Handler, HookHandlerValidator.UnresolvedDecisionHandler(null, ep), "no callbacks");
                    callbacks.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Continue());
                    Check.True(HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep) == null, "resolved");
                    Check.Contains(HookHandlerValidator.DecisionMessage("e1", Handler), "503", "message says what happens");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 request decision hook (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "AcceptanceForbidAndRewrite", "Acceptance: 403 with a JSON body for one caller; /v1.0/projects/images rewritten to /v1.0/projects/p-0abc123def456 for another, exactly as the origin sees it",
                    Projects, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = ProjectsHook;
                        await AcceptanceAsync(h, false).ConfigureAwait(false);
                    }),

                Case(s, "AcceptanceOverHttp2", "The acceptance scenario over HTTP/2 (cleartext, prior knowledge)",
                    settings =>
                    {
                        Projects(settings);
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    }, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = ProjectsHook;
                        await AcceptanceAsync(h, true).ConfigureAwait(false);
                    }),

                Case(s, "ContextFacts", "The context carries the endpoint, handler key, listener, route parameters, request ID, client address, and copies of headers and query",
                    Projects, async h =>
                    {
                        GatewayDecisionContext? seen = null;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            seen = c;
                            return Task.FromResult(GatewayDecision.Continue());
                        };
                        Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images?x=1&y=2"), "X-Caller", "acme").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "proxied");
                        Check.True(seen != null, "hook ran");
                        Check.Equal("test-endpoint", seen!.EndpointId, "endpoint");
                        Check.Equal(Handler, seen.HandlerKey, "handler key");
                        Check.Equal("default", seen.ListenerId, "listener");
                        Check.Equal("images", seen.RouteParameters.Get("name"), "route parameter");
                        Check.Equal("GET", seen.Method, "method");
                        Check.Equal("/v1.0/projects/images", seen.Path, "path");
                        Check.Equal("x=1&y=2", seen.QueryString, "query string");
                        Check.Equal("2", seen.Query.Get("y"), "query copy");
                        Check.Equal("acme", seen.Headers.Get("x-caller"), "header copy");
                        Check.Equal("127.0.0.1", seen.ClientIp, "client address");
                        Check.Equal(r.Header("x-sb-request-id"), seen.RequestId, "request ID matches the response header");
                        Check.Equal(GatewayBodyStateEnum.None, seen.BodyState, "no body");
                        Check.True(seen.LegacyAuth == null, "unauthenticated route");
                    }),

                Case(s, "HeaderCopyChangesNothing", "Changing the context's header copy does not change what the origin receives",
                    Projects, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            c.Headers.Set("x-caller", "changed");
                            return Task.FromResult(GatewayDecision.Continue());
                        };
                        Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images"), "X-Caller", "acme").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "proxied");
                        Check.Equal("acme", h.Origins[0].LastRequestHeader("x-caller"), "origin sees the client's value");
                    }),

                Case(s, "RewriteQueryAndHeaders", "RewriteQuery, SetHeaders, and RemoveHeaders reach the origin; a blocked header beats SetHeaders; RewritePath beats RewriteUrls",
                    Projects, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue().SetHeader("x-tenant", "acme").SetHeader("x-blocked-secret", "leak").RemoveHeader("x-remove-me");
                            d.RewriteQuery = "tenant=acme&page=2";
                            if (c.Path.StartsWith("/api/v2/users/", StringComparison.Ordinal)) d.RewritePath = "/v9/override";
                            return Task.FromResult(d);
                        };
                        Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images?drop=me"), "X-Remove-Me", "1").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "proxied");
                        Check.Equal("/v1.0/projects/images?tenant=acme&page=2", h.Origins[0].LastRequestUrl, "query replaced");
                        Check.Equal("acme", h.Origins[0].LastRequestHeader("x-tenant"), "header set");
                        Check.True(h.Origins[0].LastRequestHeader("x-remove-me") == null, "header removed");
                        Check.True(h.Origins[0].LastRequestHeader("x-blocked-secret") == null, "blocked header not sent");

                        Reply v2 = await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/v2/users/42")).ConfigureAwait(false);
                        Check.Equal(200, v2.Status, "proxied");
                        Check.Equal("/v9/override?tenant=acme&page=2", h.Origins[0].LastRequestUrl, "RewritePath replaces the static rewrite");
                    }),

                Case(s, "RewritesSurviveRetry", "Rewrites and header changes apply to every attempt: the retried origin sees the rewritten request",
                    settings =>
                    {
                        Projects(settings);
                        ApiEndpoint ep = settings.Endpoints[0];
                        ep.OriginBindings = new List<OriginBinding> { new OriginBinding("o1") { Priority = 0 }, new OriginBinding("o2") { Priority = 1 } };
                        ep.MaxRetries = 1;
                        ep.RetryOn5xx = true;
                    }, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = ProjectsHook;
                        h.Origins[0].ForcedStatusCode = 503;
                        Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images"), "X-Caller", "acme").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "retried to o2");
                        Check.Equal("o2", r.Header(Constants.OriginServerHeader), "served by o2");
                        Check.Equal("/v1.0/projects/p-0abc123def456", h.Origins[0].LastRequestUrl, "first attempt rewritten");
                        Check.Equal("/v1.0/projects/p-0abc123def456", h.Origins[1].LastRequestUrl, "retry rewritten");
                        Check.Equal("acme", h.Origins[1].LastRequestHeader("x-tenant"), "retry carries the header");
                    }, origins: new[] { "o1", "o2" }),

                Case(s, "AuthenticatedAndUnauthenticatedRoutes", "The hook runs on Unauthenticated routes and, after the legacy callback allows, on Authenticated routes; a legacy denial ends the request first",
                    Projects, async h =>
                    {
                        int calls = 0;
                        AuthContext? legacy = null;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            Interlocked.Increment(ref calls);
                            legacy = c.LegacyAuth;
                            return Task.FromResult(GatewayDecision.Continue());
                        };
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users")).ConfigureAwait(false)).Status, "unauthenticated route");
                        Check.Equal(1, calls, "hook ran on the unauthenticated route");
                        Check.Equal(401, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/authenticated")).ConfigureAwait(false)).Status, "legacy denial");
                        Check.Equal(1, calls, "hook did not run after a legacy denial");
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/authenticated"), "Authorization", "Bearer x").ConfigureAwait(false)).Status, "legacy allows");
                        Check.Equal(2, calls, "hook ran after the legacy callback");
                        Check.True(legacy != null && legacy.Authentication.Result == AuthenticationResultEnum.Success, "LegacyAuth handed to the hook");
                    }),

                Case(s, "FailClosed", "Exceptions, null and invalid decisions answer 500, a timeout 504; the origin is never contacted",
                    settings =>
                    {
                        Projects(settings);
                        settings.Endpoints[0].Hooks.DecisionTimeoutMs = 300;
                    }, async h =>
                    {
                        string mode = "";
                        h.Daemon!.Callbacks.DecideRequest = async (c, t) =>
                        {
                            switch (mode)
                            {
                                case "throw": throw new InvalidOperationException("secret detail");
                                case "null": return null!;
                                case "invalid": return new GatewayDecision { RewritePath = "/a/../b" };
                                case "body": return GatewayDecision.Continue().ReplaceBody(new byte[] { 1 });
                                case "slow":
                                    await Task.Delay(5000, CancellationToken.None).ConfigureAwait(false);
                                    return GatewayDecision.Continue();
                                default: return GatewayDecision.Continue();
                            }
                        };
                        int before = h.Origins[0].RequestCount;
                        foreach (string m in new[] { "throw", "null", "invalid", "body" })
                        {
                            mode = m;
                            Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images")).ConfigureAwait(false);
                            Check.Equal(500, r.Status, m);
                            Check.False(r.Body.Contains("secret detail", StringComparison.Ordinal), m + ": no exception detail in the response");
                            Check.True(!String.IsNullOrEmpty(r.Header("x-sb-request-id")), m + ": request ID");
                        }
                        mode = "slow";
                        DateTime started = DateTime.UtcNow;
                        Reply slow = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images")).ConfigureAwait(false);
                        Check.Equal(504, slow.Status, "timeout");
                        Check.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4), "answered at the timeout, not when the hook finished");
                        Check.Equal(before, h.Origins[0].RequestCount, "origin never contacted");
                    }),

                Case(s, "NotRegistered", "An endpoint naming a handler with no DecideRequest assigned answers 503; /config/validate warns HookHandlerNotRegistered until one is assigned",
                    Projects, async h =>
                    {
                        Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images")).ConfigureAwait(false);
                        Check.Equal(503, r.Status, "fail closed");
                        Check.Contains(r.Body, "ServiceUnavailable", "error code");

                        ConfigValidationRequest request = new ConfigValidationRequest
                        {
                            Origins = new List<OriginServerConfig> { new OriginServerConfig("o1") { Hostname = "localhost", Port = 1 } },
                            Endpoints = new List<ApiEndpointConfig> { new ApiEndpointConfig("e1") },
                            Routes = new List<EndpointRoute> { new EndpointRoute("e1", "GET", "/x") },
                            Mappings = new List<EndpointOriginMapping> { new EndpointOriginMapping("e1", "o1") }
                        };
                        request.Endpoints[0].Hooks.DecisionHandler = Handler;
                        Reply validate = await ManagementAsync(h, HttpMethod.Post, "/_sb/v1.0/config/validate", JsonSerializer.Serialize(request)).ConfigureAwait(false);
                        Check.Equal(200, validate.Status, "validate");
                        Check.Contains(validate.Body, "HookHandlerNotRegistered", "warning code");
                        using (JsonDocument doc = JsonDocument.Parse(validate.Body))
                        {
                            JsonElement warning = doc.RootElement.GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("code").GetString() == "HookHandlerNotRegistered");
                            Check.Equal(Handler, warning.GetProperty("handler").GetString(), "handler named");
                            Check.Equal("e1", warning.GetProperty("endpoint").GetString(), "endpoint named");
                            Check.Equal("Decision", warning.GetProperty("hook").GetString(), "hook named");
                        }

                        h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Continue());
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images")).ConfigureAwait(false)).Status, "registered");
                        Reply after = await ManagementAsync(h, HttpMethod.Post, "/_sb/v1.0/config/validate", JsonSerializer.Serialize(request)).ConfigureAwait(false);
                        Check.False(after.Body.Contains("HookHandlerNotRegistered", StringComparison.Ordinal), "warning gone");
                    }, management: true),

                Case(s, "IdentityDrivesRateLimit", "An identity set by the decision drives a rate limit keyed on AuthIdentity",
                    settings =>
                    {
                        Projects(settings);
                        settings.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 2, WindowSeconds = 3600, KeySource = RequestKeySourceEnum.AuthIdentity };
                    }, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(new GatewayDecision { Identity = "caller-" + (c.Headers.Get("x-caller") ?? "none") });
                        for (int i = 0; i < 2; i++)
                            Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users"), "X-Caller", "a").ConfigureAwait(false)).Status, "a " + i);
                        Check.Equal(429, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users"), "X-Caller", "a").ConfigureAwait(false)).Status, "a limited");
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users"), "X-Caller", "b").ConfigureAwait(false)).Status, "b has its own bucket");
                    }),

                Case(s, "IdentityAndClaimsReachOrigin", "Identity and Claims reach the origin in the authentication context header, merged over the legacy result",
                    Projects, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(new GatewayDecision
                        {
                            Identity = "user-7",
                            Claims = new Dictionary<string, string> { ["tenant"] = "acme" }
                        });
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users")).ConfigureAwait(false)).Status, "unauthenticated route");
                        AuthContext sent = AuthContext.FromBase64String(h.Origins[0].LastRequestHeader(Constants.AuthContextHeader)!);
                        Check.Equal("user-7", sent.Identity, "identity");
                        Check.Equal("acme", sent.Claims["tenant"], "claim");
                        Check.Equal(AuthenticationResultEnum.Success, sent.Authentication.Result, "authenticated by the hook");

                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/authenticated"), "Authorization", "Bearer x").ConfigureAwait(false)).Status, "authenticated route");
                        AuthContext merged = AuthContext.FromBase64String(h.Origins[0].LastRequestHeader(Constants.AuthContextHeader)!);
                        Check.Equal("user-7", merged.Identity, "decision identity wins");
                        Check.Equal(AuthorizationResultEnum.Success, merged.Authorization.Result, "legacy result kept");
                    }),

                Case(s, "RespondDecorations", "A Respond answer carries x-sb-request-id, CORS, response header rules, and compression, and never reaches the origin",
                    settings =>
                    {
                        Projects(settings);
                        ApiEndpoint ep = settings.Endpoints[0];
                        ep.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example" } };
                        ep.HeaderRules.Add(new HeaderRule { Phase = HeaderRulePhaseEnum.Response, Action = HeaderRuleActionEnum.Set, Name = "X-Rule", Value = "applied" });
                        ep.Compression.Enabled = true;
                    }, async h =>
                    {
                        string big = "{\"items\":[" + String.Join(",", Enumerable.Range(0, 400).Select(i => "\"item-" + i + "\"")) + "]}";
                        h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Respond(401, "application/json", big, new NameValueCollection { { "WWW-Authenticate", "Bearer realm=\"hook\"" } }));
                        int before = h.Origins[0].RequestCount;
                        using HttpClient http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None });
                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url("/v1.0/projects/images"));
                        req.Headers.TryAddWithoutValidation("Origin", "https://app.example");
                        req.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
                        using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
                        Check.Equal(401, (int)resp.StatusCode, "status");
                        Check.Equal("https://app.example", HeaderOf(resp, "Access-Control-Allow-Origin"), "CORS");
                        Check.Equal("applied", HeaderOf(resp, "X-Rule"), "response header rule");
                        Check.Equal("Bearer realm=\"hook\"", HeaderOf(resp, "WWW-Authenticate"), "decision header");
                        Check.True(!String.IsNullOrEmpty(HeaderOf(resp, "x-sb-request-id")), "request ID");
                        Check.Equal("gzip", HeaderOf(resp, "Content-Encoding"), "compressed");
                        using (System.IO.Stream raw = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (System.IO.Compression.GZipStream gz = new System.IO.Compression.GZipStream(raw, System.IO.Compression.CompressionMode.Decompress))
                        using (System.IO.StreamReader reader = new System.IO.StreamReader(gz))
                            Check.Equal(big, await reader.ReadToEndAsync().ConfigureAwait(false), "body");
                        Check.Equal(before, h.Origins[0].RequestCount, "origin not contacted");
                    }),

                Case(s, "HistoryTags", "History tags persist with their record, filter enumeration (typed, query string, management API), and are deleted with the record; CaptureBodies false drops bodies",
                    settings =>
                    {
                        Projects(settings);
                        settings.RequestHistory.Enable = true;
                        settings.RequestHistory.CaptureRequestBody = true;
                    }, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            string caller = c.Headers.Get("x-caller") ?? "none";
                            GatewayDecision d = GatewayDecision.Continue().AddHistoryTag("tenant", caller).AddHistoryTag("plan", "pro");
                            if (caller == "private") d.CaptureBodies = false;
                            return Task.FromResult(d);
                        };
                        foreach (string caller in new[] { "acme", "acme", "globex", "private" })
                        {
                            Reply r = await SendAsync(Http11(), HttpMethod.Post, h.Url("/api/users"), "X-Caller", caller, "{\"secret\":\"" + caller + "\"}").ConfigureAwait(false);
                            Check.Equal(201, r.Status, "proxied " + caller);
                        }
                        Check.True(await HistoryService(h).FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");

                        Switchboard.Core.Client.SwitchboardClient client = h.Daemon.Client;
                        EnumerationResult<RequestHistory> acme = await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["tenant"] = "acme" } }).ConfigureAwait(false);
                        Check.Equal(2, acme.Objects.Count, "typed filter");
                        Check.True(acme.Objects.All(o => o.Tags["tenant"] == "acme" && o.Tags["plan"] == "pro"), "tags read back");
                        EnumerationResult<RequestHistory> any = await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["tenant"] = null, ["plan"] = "pro" } }).ConfigureAwait(false);
                        Check.Equal(4, any.Objects.Count, "key with any value, ANDed");
                        EnumerationResult<RequestHistory> nothing = await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["tenant"] = "initech" } }).ConfigureAwait(false);
                        Check.Equal(0, nothing.Objects.Count, "no match");

                        RequestHistory privateRecord = (await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["tenant"] = "private" } }).ConfigureAwait(false)).Objects.Single();
                        Check.True(privateRecord.RequestBody == null, "CaptureBodies false dropped the body");
                        RequestHistory globex = (await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["tenant"] = "globex" } }).ConfigureAwait(false)).Objects.Single();
                        Check.Contains(globex.RequestBody ?? "", "globex", "body captured otherwise");

                        Reply api = await ManagementAsync(h, HttpMethod.Get, "/_sb/v1.0/history?tags=tenant:acme,plan", null).ConfigureAwait(false);
                        Check.Equal(200, api.Status, "GET with tags");
                        using (JsonDocument doc = JsonDocument.Parse(api.Body))
                        {
                            JsonElement objects = doc.RootElement.GetProperty("Objects");
                            Check.Equal(2, objects.GetArrayLength(), "query-string filter");
                            Check.Equal("acme", objects[0].GetProperty("Tags").GetProperty("tenant").GetString(), "Tags in the response");
                        }
                        Reply bad = await ManagementAsync(h, HttpMethod.Get, "/_sb/v1.0/history?tags=bad%20key:v", null).ConfigureAwait(false);
                        Check.Equal(400, bad.Status, "invalid tag filter");
                        Reply posted = await ManagementAsync(h, HttpMethod.Post, "/_sb/v1.0/history/enumerate", "{\"Tags\":{\"tenant\":\"globex\"}}").ConfigureAwait(false);
                        Check.Equal(200, posted.Status, "POST enumerate");
                        using (JsonDocument doc = JsonDocument.Parse(posted.Body))
                            Check.Equal(1, doc.RootElement.GetProperty("Objects").GetArrayLength(), "typed filter in the body");

                        Reply single = await ManagementAsync(h, HttpMethod.Get, "/_sb/v1.0/history/" + globex.GUID, null).ConfigureAwait(false);
                        Check.Equal(200, single.Status, "GET one");
                        Check.Contains(single.Body, "\"globex\"", "Tags on a single record");

                        List<string> ids = any.Objects.Select(o => o.RequestId.ToString()).ToList();
                        await client.RequestHistory.DeleteByGuidAsync(globex.GUID).ConfigureAwait(false);
                        Dictionary<string, Dictionary<string, string>> afterDelete = await client.Database.ReadRequestHistoryTagsAsync(ids).ConfigureAwait(false);
                        Check.False(afterDelete.ContainsKey(globex.RequestId.ToString()), "single delete removed its tags");
                        Check.Equal(3, afterDelete.Count, "other tags kept");

                        await client.RequestHistory.DeleteOldestBeyondAsync(1).ConfigureAwait(false);
                        Check.Equal(1, (await client.Database.ReadRequestHistoryTagsAsync(ids).ConfigureAwait(false)).Count, "MaxRecords trim removed tags");
                        await client.RequestHistory.DeleteOlderThanAsync(DateTime.UtcNow.AddMinutes(5)).ConfigureAwait(false);
                        Check.Equal(0, (await client.Database.ReadRequestHistoryTagsAsync(ids).ConfigureAwait(false)).Count, "retention cleanup removed tags");
                    }, management: true),

                Case(s, "RespondRecordedInHistory", "A Respond answer is recorded in history with its status and tags",
                    settings =>
                    {
                        Projects(settings);
                        settings.RequestHistory.Enable = true;
                    }, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Respond(403, "application/json", "{\"error\":\"denied\"}").AddHistoryTag("decision", "deny"));
                        Check.Equal(403, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images")).ConfigureAwait(false)).Status, "denied");
                        Check.True(await HistoryService(h).FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        RequestHistory record = (await h.Daemon.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["decision"] = "deny" } }).ConfigureAwait(false)).Objects.Single();
                        Check.Equal(403, record.StatusCode, "status recorded");
                        Check.True(record.OriginIdentifier == null, "no origin");
                    }),

                Case(s, "RespondSuccessIsNotRejection", "A Respond answer below 400 is a completed request, not a gateway rejection; a 4xx Respond counts under policy hook_respond",
                    Projects, async h =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            int status = c.Headers.Get("x-status") == "403" ? 403 : 200;
                            return Task.FromResult(GatewayDecision.Respond(status, "text/plain", status == 200 ? "issued" : "no"));
                        };
                        string endpointId = h.Settings.Endpoints[0].Identifier;
                        List<string> rejections = new List<string>();
                        object sync = new object();
                        using (System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener())
                        {
                            listener.InstrumentPublished = (instrument, l) =>
                            {
                                if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_gateway_rejections_total")
                                    l.EnableMeasurementEvents(instrument);
                            };
                            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                            {
                                string? endpoint = null;
                                string? policy = null;
                                foreach (KeyValuePair<string, object?> tag in tags)
                                {
                                    if (tag.Key == "endpoint") endpoint = tag.Value?.ToString();
                                    if (tag.Key == "policy") policy = tag.Value?.ToString();
                                }
                                if (endpoint == endpointId) lock (sync) rejections.Add(policy ?? "");
                            });
                            listener.Start();

                            Reply ok = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images")).ConfigureAwait(false);
                            Check.Equal(200, ok.Status, "hook answered 200");
                            Check.Equal("issued", ok.Body, "hook body");
                            lock (sync) Check.Equal(0, rejections.Count, "a 200 answer is not a rejection");

                            Reply denied = await SendAsync(Http11(), HttpMethod.Get, h.Url("/v1.0/projects/images"), "X-Status", "403").ConfigureAwait(false);
                            Check.Equal(403, denied.Status, "hook answered 403");
                            lock (sync)
                            {
                                Check.Equal(1, rejections.Count, "a 403 answer is one rejection");
                                Check.Equal(TelemetryLabels.Policy.HookRespond, rejections[0], "policy hook_respond");
                            }
                        }
                    }),

                Case(s, "LegacyDenialStatus", "Authentication Success with authorization Denied is allowed by default (7.0) and answered 403 with DistinguishForbidden",
                    null, async h =>
                    {
                        h.Daemon!.Callbacks.AuthenticateAndAuthorize = _ =>
                        {
                            AuthContext a = new AuthContext();
                            a.Authentication.Result = AuthenticationResultEnum.Success;
                            a.Authorization.Result = AuthorizationResultEnum.Denied;
                            return Task.FromResult(a);
                        };
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/authenticated")).ConfigureAwait(false)).Status, "default keeps the OR semantics");
                        h.Daemon.Callbacks.LegacyDenialStatus = LegacyDenialStatusEnum.DistinguishForbidden;
                        Reply r = await SendAsync(Http11(), HttpMethod.Get, h.Url("/authenticated")).ConfigureAwait(false);
                        Check.Equal(403, r.Status, "forbidden");
                        Check.Contains(r.Body, "Forbidden", "error code");
                        h.Daemon.Callbacks.AuthenticateAndAuthorize = AuthCallbacks.AuthenticateAndAuthorize;
                        Check.Equal(401, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/authenticated")).ConfigureAwait(false)).Status, "an unauthenticated caller is still 401");
                    }),

                Case(s, "UnmatchedRequests", "With DecideUnmatchedRequests the hook answers requests that match no endpoint; Continue falls through to 400",
                    null, async h =>
                    {
                        int calls = 0;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            Interlocked.Increment(ref calls);
                            Check.True(c.EndpointId == null && c.HandlerKey == null, "no endpoint");
                            if (c.Path == "/token") return Task.FromResult(GatewayDecision.Respond(200, "text/plain", "issued"));
                            return Task.FromResult(GatewayDecision.Continue());
                        };
                        Check.Equal(400, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/token")).ConfigureAwait(false)).Status, "off by default");
                        Check.Equal(0, calls, "not called by default");
                        h.Daemon.Callbacks.DecideUnmatchedRequests = true;
                        Reply token = await SendAsync(Http11(), HttpMethod.Get, h.Url("/token")).ConfigureAwait(false);
                        Check.Equal(200, token.Status, "answered by the hook");
                        Check.Equal("issued", token.Body, "body");
                        Check.Equal(400, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/nope")).ConfigureAwait(false)).Status, "Continue falls through");
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users")).ConfigureAwait(false)).Status, "an endpoint without a handler key is untouched");
                        Check.Equal(2, calls, "called only for unmatched requests");
                    }),

                Case(s, "NoHookUnchanged", "An endpoint without a handler key never calls an assigned hook",
                    null, async h =>
                    {
                        int calls = 0;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            Interlocked.Increment(ref calls);
                            return Task.FromResult(GatewayDecision.Respond(418, "text/plain", "no"));
                        };
                        Check.Equal(200, (await SendAsync(Http11(), HttpMethod.Get, h.Url("/api/users")).ConfigureAwait(false)).Status, "proxied");
                        Check.Equal(0, calls, "not called");
                    })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 request decision hook (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body, string[]? origins = null, bool management = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync: async ct =>
            {
                using (ProxyHarness h = new ProxyHarness(origins ?? new[] { "o1" }, enableManagement: management, configure: configure))
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    await body(h).ConfigureAwait(false);
                }
            });
        }

        // The acceptance endpoint: test-endpoint names the handler and serves /v1.0/projects/{name}.
        private static void Projects(SwitchboardSettings settings)
        {
            ApiEndpoint ep = settings.Endpoints[0];
            ep.Hooks.DecisionHandler = Handler;
            ep.Unauthenticated.ParameterizedUrls["GET"].Add("/v1.0/projects/{name}");
        }

        // Caller "blocked" gets a 403 JSON answer; caller "acme" asking for the images alias is sent to its project.
        private static Task<GatewayDecision> ProjectsHook(GatewayDecisionContext c, CancellationToken token)
        {
            string caller = c.Headers.Get("x-caller") ?? "";
            if (caller == "blocked")
                return Task.FromResult(GatewayDecision.Respond(403, "application/json", "{\"error\":\"tenant suspended\"}"));
            GatewayDecision d = GatewayDecision.Continue();
            if (caller == "acme" && c.Path == "/v1.0/projects/images")
            {
                d.RewritePath = "/v1.0/projects/p-0abc123def456";
                d.SetHeader("x-tenant", "acme");
            }
            return Task.FromResult(d);
        }

        private static async Task AcceptanceAsync(ProxyHarness h, bool http2)
        {
            HttpClient http = http2 ? Http2() : Http11();
            try
            {
                int before = h.Origins[0].RequestCount;
                Reply denied = await SendAsync(http, HttpMethod.Get, h.Url("/v1.0/projects/images"), "X-Caller", "blocked").ConfigureAwait(false);
                Check.Equal(403, denied.Status, "403 for the blocked caller");
                Check.Equal("application/json", denied.ContentType, "JSON content type");
                using (JsonDocument doc = JsonDocument.Parse(denied.Body))
                    Check.Equal("tenant suspended", doc.RootElement.GetProperty("error").GetString(), "JSON body");
                Check.True(!String.IsNullOrEmpty(denied.Header("x-sb-request-id")), "request ID");
                Check.Equal(before, h.Origins[0].RequestCount, "origin not contacted for the blocked caller");

                Reply ok = await SendAsync(http, HttpMethod.Get, h.Url("/v1.0/projects/images"), "X-Caller", "acme").ConfigureAwait(false);
                Check.Equal(200, ok.Status, "proxied for acme");
                Check.Equal(before + 1, h.Origins[0].RequestCount, "one origin request");
                Check.Equal("/v1.0/projects/p-0abc123def456", h.Origins[0].LastRequestUrl, "origin sees exactly the rewritten path");
                Check.Equal("acme", h.Origins[0].LastRequestHeader("x-tenant"), "and the header the decision set");
            }
            finally
            {
                if (http2) http.Dispose();
            }
        }

        // One shared HTTP/1.1 client; HttpClient is thread-safe and pooling avoids a socket per request.
        private static HttpClient Http11()
        {
            return _Shared;
        }

        private static HttpClient Http2()
        {
            return new HttpClient
            {
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Timeout = TimeSpan.FromSeconds(30)
            };
        }

        private static async Task<Reply> SendAsync(HttpClient http, HttpMethod method, string url, string? headerName = null, string? headerValue = null, string? body = null)
        {
            using HttpRequestMessage req = new HttpRequestMessage(method, url) { Version = http.DefaultRequestVersion, VersionPolicy = http.DefaultVersionPolicy };
            if (headerName != null) req.Headers.TryAddWithoutValidation(headerName, headerValue);
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
            if (http.DefaultRequestVersion == HttpVersion.Version20) Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
            return await Reply.FromAsync(resp).ConfigureAwait(false);
        }

        private static async Task<Reply> ManagementAsync(ProxyHarness h, HttpMethod method, string path, string? body)
        {
            HttpClient http = Http11();
            using HttpRequestMessage req = new HttpRequestMessage(method, h.ManagementUrl(path));
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
            return await Reply.FromAsync(resp).ConfigureAwait(false);
        }

        private static string? HeaderOf(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return String.Join(",", content);
            return null;
        }

        private static RequestHistoryCaptureService HistoryService(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(h.Daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        private sealed class Reply
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public string? ContentType { get; set; }

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }

            public static async Task<Reply> FromAsync(HttpResponseMessage resp)
            {
                Reply r = new Reply { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                r.ContentType = resp.Content.Headers.ContentType?.MediaType;
                foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers) r.Headers[kvp.Key] = String.Join(",", kvp.Value);
                foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Content.Headers) r.Headers[kvp.Key] = String.Join(",", kvp.Value);
                return r;
            }
        }

        #endregion
    }
}
