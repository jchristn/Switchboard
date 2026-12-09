#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.2.0 plan item SB-4: decision hooks, response transforms, and event transforms keyed by the endpoint's
    /// <c>Hooks.DecisionHandler</c> (<see cref="SwitchboardCallbacks.DecisionHandlers"/>,
    /// <see cref="SwitchboardCallbacks.ResponseTransforms"/>, <see cref="SwitchboardCallbacks.EventTransforms"/>).
    /// </summary>
    public static class V72KeyedTransformsSuites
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

        private const string UnitSuiteId = "V72Unit_KeyedTransforms";
        private const string IntSuiteId = "V72Int_KeyedTransforms";
        private const string Alpha = "alpha";
        private const string Beta = "beta";
        private const string AdminToken = "sbadmin";

        private static readonly HttpClient _Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "The three registries are empty, never null, concurrent, and compare keys ordinally (case-sensitive)", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.Equal(0, callbacks.DecisionHandlers.Count, "DecisionHandlers empty");
                    Check.Equal(0, callbacks.ResponseTransforms.Count, "ResponseTransforms empty");
                    Check.Equal(0, callbacks.EventTransforms.Count, "EventTransforms empty");
                    Check.True(callbacks.DecisionHandlers is ConcurrentDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>>, "DecisionHandlers concurrent");
                    Check.True(callbacks.ResponseTransforms is ConcurrentDictionary<string, Func<GatewayResponseContext, CancellationToken, Task>>, "ResponseTransforms concurrent");
                    Check.True(callbacks.EventTransforms is ConcurrentDictionary<string, Func<GatewayEventStreamContext, CancellationToken, Task>>, "EventTransforms concurrent");

                    callbacks.DecisionHandlers[Alpha] = DecideStatus(200);
                    callbacks.ResponseTransforms[Alpha] = (c, t) => Task.CompletedTask;
                    callbacks.EventTransforms[Alpha] = (c, t) => Task.CompletedTask;
                    Check.False(callbacks.DecisionHandlers.ContainsKey("ALPHA"), "decision keys are case-sensitive");
                    Check.False(callbacks.ResponseTransforms.ContainsKey("Alpha"), "response keys are case-sensitive");
                    Check.False(callbacks.EventTransforms.ContainsKey("aLpha"), "event keys are case-sensitive");
                    Check.True(callbacks.ResolveDecision("ALPHA") == null, "a key in another case does not resolve");
                }),

                PolicyTestKit.Case(s, "KeyedBeatsGlobal", "The entry under the key wins over the single delegate for decisions, responses, and events", () =>
                {
                    SwitchboardCallbacks callbacks = Both(out Delegates d);
                    Check.True(ReferenceEquals(d.KeyedDecision, callbacks.ResolveDecision(Alpha)), "decision");
                    Check.True(ReferenceEquals(d.KeyedResponse, callbacks.ResolveResponseTransform(Alpha)), "response");
                    Check.True(ReferenceEquals(d.KeyedEvent, callbacks.ResolveEventTransform(Alpha)), "event");
                }),

                PolicyTestKit.Case(s, "GlobalWhenNoKey", "The single delegate serves a key with no entry, a null entry, and no key at all (a request that matches no endpoint)", () =>
                {
                    SwitchboardCallbacks callbacks = Both(out Delegates d);
                    foreach (string? key in new[] { Beta, null, "" })
                    {
                        string label = key == null ? "(null)" : "'" + key + "'";
                        Check.True(ReferenceEquals(d.GlobalDecision, callbacks.ResolveDecision(key)), "decision for " + label);
                        Check.True(ReferenceEquals(d.GlobalResponse, callbacks.ResolveResponseTransform(key)), "response for " + label);
                        Check.True(ReferenceEquals(d.GlobalEvent, callbacks.ResolveEventTransform(key)), "event for " + label);
                    }

                    callbacks.DecisionHandlers[Beta] = null!;
                    callbacks.ResponseTransforms[Beta] = null!;
                    callbacks.EventTransforms[Beta] = null!;
                    Check.True(ReferenceEquals(d.GlobalDecision, callbacks.ResolveDecision(Beta)), "a null decision entry falls back");
                    Check.True(ReferenceEquals(d.GlobalResponse, callbacks.ResolveResponseTransform(Beta)), "a null response entry falls back");
                    Check.True(ReferenceEquals(d.GlobalEvent, callbacks.ResolveEventTransform(Beta)), "a null event entry falls back");
                }),

                PolicyTestKit.Case(s, "NeitherResolves", "With neither an entry nor the single delegate nothing resolves, which is the 7.1.0 fail-closed case", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.True(callbacks.ResolveDecision(Alpha) == null, "decision");
                    Check.True(callbacks.ResolveResponseTransform(Alpha) == null, "response");
                    Check.True(callbacks.ResolveEventTransform(Alpha) == null, "event");
                    callbacks.ResponseTransforms[Alpha] = (c, t) => Task.CompletedTask;
                    Check.True(callbacks.ResolveEventTransform(Alpha) == null, "a response entry does not serve events");
                    Check.True(callbacks.ResolveDecision(Alpha) == null, "a transform entry does not serve decisions");
                }),

                PolicyTestKit.Case(s, "ChangesApplyNextRead", "Adding, replacing, and removing an entry changes the next resolution", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> first = DecideStatus(201);
                    Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> second = DecideStatus(202);
                    callbacks.DecisionHandlers[Alpha] = first;
                    Check.True(ReferenceEquals(first, callbacks.ResolveDecision(Alpha)), "added");
                    callbacks.DecisionHandlers[Alpha] = second;
                    Check.True(ReferenceEquals(second, callbacks.ResolveDecision(Alpha)), "replaced");
                    callbacks.DecisionHandlers.Remove(Alpha);
                    Check.True(callbacks.ResolveDecision(Alpha) == null, "removed");
                }),

                PolicyTestKit.Case(s, "HandlerNotRegisteredWarning", "HookHandlerNotRegistered treats a decision key as resolved when DecisionHandlers has it or DecideRequest is assigned; transforms play no part", () =>
                {
                    ApiEndpointConfig ep = new ApiEndpointConfig("e1");
                    ep.Hooks.DecisionHandler = Alpha;
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.Equal(Alpha, HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep), "nothing registered");

                    callbacks.ResponseTransforms[Alpha] = (c, t) => Task.CompletedTask;
                    callbacks.EventTransforms[Alpha] = (c, t) => Task.CompletedTask;
                    Check.Equal(Alpha, HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep), "transform entries do not resolve a decision key");

                    callbacks.DecisionHandlers[Beta] = DecideStatus(200);
                    Check.Equal(Alpha, HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep), "an entry under another key");
                    callbacks.DecisionHandlers["ALPHA"] = DecideStatus(200);
                    Check.Equal(Alpha, HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep), "an entry in another case");
                    callbacks.DecisionHandlers[Alpha] = null!;
                    Check.Equal(Alpha, HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep), "a null entry");

                    callbacks.DecisionHandlers[Alpha] = DecideStatus(200);
                    Check.True(HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep) == null, "resolved by the registry");
                    callbacks.DecisionHandlers.Remove(Alpha);
                    callbacks.DecideRequest = DecideStatus(200);
                    Check.True(HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep) == null, "resolved by DecideRequest, unchanged from 7.1.0");

                    string message = HookHandlerValidator.DecisionMessage("e1", Alpha);
                    Check.Contains(message, "DecisionHandlers", "the message names the registry");
                    Check.Contains(message, "DecideRequest", "and the single delegate");
                    Check.Contains(message, "503", "and says what happens");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.2 keyed decision and transform delegates (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "KeyedBeatsGlobal", "With both registered, the keyed decision, response transform, and event transform run and the single delegates never do",
                    async (h, o) =>
                    {
                        int globalCalls = 0;
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        cb.DecideRequest = (c, t) => { Interlocked.Increment(ref globalCalls); return Task.FromResult(GatewayDecision.Respond(418, "text/plain", "global")); };
                        cb.TransformResponse = (c, t) => { Interlocked.Increment(ref globalCalls); c.Headers.Set("X-By", "global"); return Task.CompletedTask; };
                        cb.TransformEvent = (c, t) => { Interlocked.Increment(ref globalCalls); c.Event.Data = "global"; return Task.CompletedTask; };
                        cb.DecisionHandlers[Alpha] = DecideMode(Alpha);
                        cb.ResponseTransforms[Alpha] = Tag("keyed-" + Alpha);
                        cb.EventTransforms[Alpha] = EventTag("keyed-" + Alpha);

                        Reply json = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Check.Equal(200, json.Status, "keyed decision let the request through");
                        Check.Equal("keyed-alpha", json.Header("X-By"), "keyed response transform");
                        Check.Equal("{\"v\":\"keyed-alpha\"}", json.Text, "keyed transform replaced the body");

                        Reply sse = await GetAsync(h, "/a/events").ConfigureAwait(false);
                        Check.Equal(200, sse.Status, "event stream");
                        Check.Equal("data: keyed-alpha:one\n\ndata: keyed-alpha:two\n\n", sse.Text, "keyed event transform");
                        Check.Equal(0, globalCalls, "no single delegate ran");
                    }),

                Rig(s, "GlobalWhenNoKey", "An endpoint whose key has no entries uses DecideRequest, TransformResponse, and TransformEvent, exactly as in 7.1.0",
                    async (h, o) =>
                    {
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        cb.DecideRequest = DecideMode("global");
                        cb.TransformResponse = Tag("global");
                        cb.TransformEvent = EventTag("global");
                        cb.DecisionHandlers[Alpha] = DecideMode(Alpha);
                        cb.ResponseTransforms[Alpha] = Tag("keyed-" + Alpha);
                        cb.EventTransforms[Alpha] = EventTag("keyed-" + Alpha);

                        Reply json = await GetAsync(h, "/b/json").ConfigureAwait(false);
                        Check.Equal(200, json.Status, "single decision let the request through");
                        Check.Equal("global", json.Header("X-By"), "single response transform");
                        Check.Equal("global", json.Header("X-Decided-By"), "single decision hook");
                        Reply sse = await GetAsync(h, "/b/events").ConfigureAwait(false);
                        Check.Equal("data: global:one\n\ndata: global:two\n\n", sse.Text, "single event transform");

                        Reply keyed = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Check.Equal("keyed-alpha", keyed.Header("X-By"), "the other endpoint still uses its entries");
                    }),

                Rig(s, "MixedKeyedDecisionGlobalTransform", "A keyed decision with no keyed transform uses the single transform, and a single decision uses a keyed transform",
                    async (h, o) =>
                    {
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        cb.DecisionHandlers[Alpha] = DecideMode(Alpha);
                        cb.TransformResponse = Tag("global");
                        Reply a = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Check.Equal(Alpha, a.Header("X-Decided-By"), "keyed decision");
                        Check.Equal("global", a.Header("X-By"), "single transform");

                        cb.DecideRequest = DecideMode("global");
                        cb.ResponseTransforms[Beta] = Tag("keyed-" + Beta);
                        Reply b = await GetAsync(h, "/b/json").ConfigureAwait(false);
                        Check.Equal("global", b.Header("X-Decided-By"), "single decision");
                        Check.Equal("keyed-beta", b.Header("X-By"), "keyed transform");
                    }),

                Rig(s, "NeitherFailsClosed", "With neither an entry nor the single delegate, a decision answers 503 and a needed transform 500, before the origin is contacted",
                    async (h, o) =>
                    {
                        Reply none = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Check.Equal(503, none.Status, "no decision delegate: 503");
                        Check.Contains(none.Text, "ServiceUnavailable", "error code");
                        Check.Equal(0, o.Count("/a/json"), "origin not contacted");

                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        cb.DecisionHandlers[Alpha] = DecideMode(Alpha);
                        cb.ResponseTransforms[Beta] = Tag("keyed-" + Beta);
                        cb.EventTransforms[Beta] = EventTag("keyed-" + Beta);
                        Reply buffered = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Check.Equal(500, buffered.Status, "Buffered with no response transform for the key: 500");
                        Check.Equal(0, o.Count("/a/json"), "origin not contacted for the response");
                        Reply events = await GetAsync(h, "/a/events").ConfigureAwait(false);
                        Check.Equal(500, events.Status, "EventStream with no event transform for the key: 500");
                        Check.Equal(0, o.Count("/a/events"), "origin not contacted for the events");

                        cb.ResponseTransforms[Alpha] = null!;
                        Check.Equal(500, (await GetAsync(h, "/a/json").ConfigureAwait(false)).Status, "a null entry is no entry");
                    }),

                Rig(s, "RegisteredAfterStart", "Entries added, replaced, and removed after StartAsync take effect on the next request",
                    async (h, o) =>
                    {
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        Check.Equal(503, (await GetAsync(h, "/a/json").ConfigureAwait(false)).Status, "nothing registered yet");

                        cb.DecisionHandlers[Alpha] = DecideMode(Alpha);
                        cb.ResponseTransforms[Alpha] = Tag("first");
                        Reply first = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Check.Equal(200, first.Status, "registered after start");
                        Check.Equal("first", first.Header("X-By"), "transform registered after start");

                        cb.ResponseTransforms[Alpha] = Tag("second");
                        Check.Equal("second", (await GetAsync(h, "/a/json").ConfigureAwait(false)).Header("X-By"), "replaced");

                        cb.DecisionHandlers.Remove(Alpha);
                        Check.Equal(503, (await GetAsync(h, "/a/json").ConfigureAwait(false)).Status, "removed: fails closed again");
                    }),

                Rig(s, "TwoEndpointsTwoKeys", "Two endpoints with different keys get different decisions, response transforms, and event transforms",
                    async (h, o) =>
                    {
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        foreach (string key in new[] { Alpha, Beta })
                        {
                            cb.DecisionHandlers[key] = DecideMode(key);
                            cb.ResponseTransforms[key] = Tag("keyed-" + key);
                            cb.EventTransforms[key] = EventTag("keyed-" + key);
                        }

                        Reply a = await GetAsync(h, "/a/json").ConfigureAwait(false);
                        Reply b = await GetAsync(h, "/b/json").ConfigureAwait(false);
                        Check.Equal(Alpha, a.Header("X-Decided-By"), "alpha decision");
                        Check.Equal(Beta, b.Header("X-Decided-By"), "beta decision");
                        Check.Equal("keyed-alpha", a.Header("X-By"), "alpha response transform");
                        Check.Equal("keyed-beta", b.Header("X-By"), "beta response transform");
                        Check.Equal("{\"v\":\"keyed-alpha\"}", a.Text, "alpha body");
                        Check.Equal("{\"v\":\"keyed-beta\"}", b.Text, "beta body");

                        Reply ae = await GetAsync(h, "/a/events").ConfigureAwait(false);
                        Reply be = await GetAsync(h, "/b/events").ConfigureAwait(false);
                        Check.Equal("data: keyed-alpha:one\n\ndata: keyed-alpha:two\n\n", ae.Text, "alpha events");
                        Check.Equal("data: keyed-beta:one\n\ndata: keyed-beta:two\n\n", be.Text, "beta events");
                    }),

                Rig(s, "UnmatchedUsesDecideRequestOnly", "A request that matches no endpoint has no key: DecisionHandlers never sees it, and DecideUnmatchedRequests needs DecideRequest",
                    async (h, o) =>
                    {
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        int keyed = 0;
                        cb.DecideUnmatchedRequests = true;
                        cb.DecisionHandlers[Alpha] = (c, t) => { Interlocked.Increment(ref keyed); return Task.FromResult(GatewayDecision.Respond(299, "text/plain", "keyed")); };
                        Check.Equal(400, (await GetAsync(h, "/nowhere").ConfigureAwait(false)).Status, "no DecideRequest: the usual 400");
                        cb.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Respond(298, "text/plain", "global"));
                        Reply r = await GetAsync(h, "/nowhere").ConfigureAwait(false);
                        Check.Equal(298, r.Status, "DecideRequest answers the unmatched request");
                        Check.Equal(0, keyed, "the keyed decision never ran");
                    }),

                Rig(s, "ValidateWarning", "POST /config/validate reports HookHandlerNotRegistered until a DecisionHandlers entry is registered under the key",
                    async (h, o) =>
                    {
                        ConfigValidationRequest request = new ConfigValidationRequest
                        {
                            Origins = new List<OriginServerConfig> { new OriginServerConfig("o1") { Hostname = "127.0.0.1", Port = 1 } },
                            Endpoints = new List<ApiEndpointConfig> { new ApiEndpointConfig("e1") },
                            Routes = new List<EndpointRoute> { new EndpointRoute("e1", "GET", "/x") },
                            Mappings = new List<EndpointOriginMapping> { new EndpointOriginMapping("e1", "o1") }
                        };
                        request.Endpoints[0].Hooks.DecisionHandler = Alpha;
                        string body = JsonSerializer.Serialize(request);

                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        cb.ResponseTransforms[Alpha] = Tag("x");
                        string before = await ValidateAsync(h, body).ConfigureAwait(false);
                        Check.Contains(before, "HookHandlerNotRegistered", "a transform entry does not resolve the key");

                        cb.DecisionHandlers[Alpha] = DecideMode(Alpha);
                        string after = await ValidateAsync(h, body).ConfigureAwait(false);
                        Check.False(after.Contains("HookHandlerNotRegistered", StringComparison.Ordinal), "the keyed entry resolves it");
                    }, management: true)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.2 keyed decision and transform delegates (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        /// <summary>
        /// One scripted origin behind two endpoints: <c>ka</c> (<c>/a/...</c>, key <see cref="Alpha"/>) and <c>kb</c>
        /// (<c>/b/...</c>, key <see cref="Beta"/>). Each serves <c>json</c> (a small JSON body) and <c>events</c> (two
        /// server-sent events). No callbacks are assigned before the body runs.
        /// </summary>
        private static TestCaseDescriptor Rig(string suiteId, string caseId, string name, Func<ProxyHarness, ScriptedOrigin, Task> body, bool management = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                ScriptedOrigin origin = new ScriptedOrigin("o1");
                foreach (string prefix in new[] { "/a", "/b" })
                {
                    origin.Map(prefix + "/json", ScriptedResponse.Text(200, "application/json", "{\"v\":\"origin\"}"));
                    origin.Map(prefix + "/events", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: one\n\n"), Encoding.UTF8.GetBytes("data: two\n\n") }, 5));
                }
                ProxyHarness? harness = null;
                try
                {
                    harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: management, configure: settings =>
                    {
                        ApiEndpoint a = V6IntKit.Endpoint("ka", origin.Name, "/a/{*rest}");
                        a.Hooks.DecisionHandler = Alpha;
                        ApiEndpoint b = V6IntKit.Endpoint("kb", origin.Name, "/b/{*rest}");
                        b.Hooks.DecisionHandler = Beta;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(a);
                        settings.Endpoints.Add(b);
                        settings.Origins.Add(new OriginServer
                        {
                            Identifier = origin.Name,
                            Name = origin.Name,
                            Hostname = "127.0.0.1",
                            Port = origin.Port,
                            Ssl = false,
                            HealthCheckIntervalMs = 60000,
                            UnhealthyThreshold = 2,
                            HealthyThreshold = 1,
                            MaxParallelRequests = 100,
                            RateLimitRequestsThreshold = 1000
                        });
                    });
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    await body(harness, origin).ConfigureAwait(false);
                }
                finally
                {
                    harness?.Dispose();
                    origin.Dispose();
                }
            });
        }

        /// <summary>
        /// A decision that continues with <c>Buffered</c> for <c>json</c> and <c>EventStream</c> for <c>events</c>, and
        /// says who decided in the <c>X-Decided-By</c> header sent to the origin (echoed back by the transform).
        /// </summary>
        private static Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> DecideMode(string by)
        {
            return (c, t) =>
            {
                GatewayDecision d = GatewayDecision.Continue();
                d.ResponseMode = c.Path.EndsWith("/events", StringComparison.Ordinal) ? GatewayResponseModeEnum.EventStream : GatewayResponseModeEnum.Buffered;
                d.State = by;
                return Task.FromResult(d);
            };
        }

        private static Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> DecideStatus(int status)
        {
            return (c, t) => Task.FromResult(GatewayDecision.Respond(status, "text/plain", "x"));
        }

        /// <summary>
        /// A response transform that sets <c>X-By</c> to <paramref name="tag"/>, <c>X-Decided-By</c> to the decision's
        /// state, and, in Buffered mode, the body to <c>{"v":"tag"}</c>.
        /// </summary>
        private static Func<GatewayResponseContext, CancellationToken, Task> Tag(string tag)
        {
            return (c, t) =>
            {
                c.Headers.Set("X-By", tag);
                if (c.State is string by) c.Headers.Set("X-Decided-By", by);
                if (c.Mode == GatewayResponseModeEnum.Buffered) c.ReplaceBodyText("{\"v\":\"" + tag + "\"}");
                return Task.CompletedTask;
            };
        }

        private static Func<GatewayEventStreamContext, CancellationToken, Task> EventTag(string tag)
        {
            return (c, t) =>
            {
                c.Event.Data = tag + ":" + c.Event.Data;
                return Task.CompletedTask;
            };
        }

        private static SwitchboardCallbacks Both(out Delegates d)
        {
            d = new Delegates();
            SwitchboardCallbacks callbacks = new SwitchboardCallbacks
            {
                DecideRequest = d.GlobalDecision,
                TransformResponse = d.GlobalResponse,
                TransformEvent = d.GlobalEvent
            };
            callbacks.DecisionHandlers[Alpha] = d.KeyedDecision;
            callbacks.ResponseTransforms[Alpha] = d.KeyedResponse;
            callbacks.EventTransforms[Alpha] = d.KeyedEvent;
            return callbacks;
        }

        private static async Task<Reply> GetAsync(ProxyHarness h, string path)
        {
            using HttpResponseMessage resp = await _Http.GetAsync(h.Url(path)).ConfigureAwait(false);
            Reply reply = new Reply { Status = (int)resp.StatusCode, Text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
            foreach (KeyValuePair<string, IEnumerable<string>> header in resp.Headers.Concat(resp.Content.Headers))
                reply.Headers[header.Key] = String.Join(",", header.Value);
            return reply;
        }

        private static async Task<string> ValidateAsync(ProxyHarness h, string body)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/config/validate"));
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            Check.Equal(200, (int)resp.StatusCode, "validate status");
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        private sealed class Delegates
        {
            public Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> GlobalDecision { get; } = DecideStatus(201);

            public Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> KeyedDecision { get; } = DecideStatus(202);

            public Func<GatewayResponseContext, CancellationToken, Task> GlobalResponse { get; } = Tag("global");

            public Func<GatewayResponseContext, CancellationToken, Task> KeyedResponse { get; } = Tag("keyed");

            public Func<GatewayEventStreamContext, CancellationToken, Task> GlobalEvent { get; } = EventTag("global");

            public Func<GatewayEventStreamContext, CancellationToken, Task> KeyedEvent { get; } = EventTag("keyed");
        }

        private sealed class Reply
        {
            public int Status { get; set; }

            public string Text { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        #endregion
    }
}
