#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.2.0 plan item SB-5: the raised inspection ceilings (256 MiB), the hook buffer budget
    /// (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>, <see cref="GatewayBodyStateEnum.OverBudget"/>, close code
    /// 1013), <c>Hooks.DecisionBodyBufferUnknownLength</c>, the budget metrics, and the <c>LargeHookBuffer</c> warning.
    /// </summary>
    public static class V72HookBuffersSuites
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

        private const string UnitSuiteId = "V72Unit_HookBuffers";
        private const string IntSuiteId = "V72Int_HookBuffers";
        private const string Handler = "buffers";
        private const string WsKey = "buffers-ws";
        private const long KiB = 1024;
        private const long MiB = 1024 * KiB;

        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "MaximaRaised", "The three ceilings are 256 MiB: values above the 7.1.0 maxima now take effect and larger ones clamp at 256 MiB", () =>
                {
                    Check.Equal(256L * MiB, EndpointHooksPolicy.MaxDecisionBodyLimitBytes, "decision body maximum");
                    Check.Equal((int)(256 * MiB), EndpointHooksPolicy.MaxWebSocketMaxMessageBytes, "WebSocket message maximum");
                    Check.Equal(256L * MiB, GatewayDecision.MaxResponseBufferLimitBytes, "response buffer maximum");

                    EndpointHooksPolicy hooks = new EndpointHooksPolicy();
                    hooks.DecisionBodyLimitBytes = 100 * MiB;
                    Check.Equal(100 * MiB, hooks.DecisionBodyLimitBytes, "100 MiB decision body limit kept (was clamped to 16 MiB)");
                    hooks.DecisionBodyLimitBytes = Int64.MaxValue;
                    Check.Equal(256 * MiB, hooks.DecisionBodyLimitBytes, "decision body limit clamped at 256 MiB");
                    hooks.WebSocketMaxMessageBytes = (int)(128 * MiB);
                    Check.Equal((int)(128 * MiB), hooks.WebSocketMaxMessageBytes, "128 MiB message limit kept (was clamped to 64 MiB)");
                    hooks.WebSocketMaxMessageBytes = Int32.MaxValue;
                    Check.Equal((int)(256 * MiB), hooks.WebSocketMaxMessageBytes, "message limit clamped at 256 MiB");

                    GatewayDecision d = GatewayDecision.Continue();
                    d.ResponseBufferLimitBytes = 200 * MiB;
                    Check.Equal(200 * MiB, d.ResponseBufferLimitBytes, "200 MiB response limit kept (was clamped to 64 MiB)");
                    d.ResponseBufferLimitBytes = Int64.MaxValue;
                    Check.Equal(256 * MiB, d.ResponseBufferLimitBytes, "response limit clamped at 256 MiB");
                    d.StreamItemLimitBytes = Int64.MaxValue;
                    Check.Equal(256 * MiB, d.StreamItemLimitBytes!.Value, "item limit clamped at 256 MiB");
                    d.ResponseBufferLimitBytes = 1;
                    Check.Equal(1024L, d.ResponseBufferLimitBytes, "minimum unchanged");
                }),

                PolicyTestKit.Case(s, "Defaults", "Every new member defaults to 7.1.0 behavior: no budget, no unknown-length buffering; OverBudget is appended to GatewayBodyStateEnum", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    Check.Equal(0L, settings.HookBuffers.MaxTotalBytes, "no budget by default");
                    settings.HookBuffers = null!;
                    Check.True(settings.HookBuffers != null, "null assigns the defaults");
                    HookBufferSettings hb = new HookBufferSettings { MaxTotalBytes = -5 };
                    Check.Equal(0L, hb.MaxTotalBytes, "minimum 0");
                    hb.MaxTotalBytes = Int64.MaxValue;
                    Check.Equal(64L * 1024 * MiB, hb.MaxTotalBytes, "maximum 64 GiB");
                    Check.Equal(64L * 1024 * MiB, HookBufferSettings.MaxMaxTotalBytes, "maximum constant");

                    EndpointHooksPolicy hooks = new EndpointHooksPolicy();
                    Check.False(hooks.DecisionBodyBufferUnknownLength, "unknown-length buffering off");
                    Check.Equal(0L, hooks.DecisionBodyLimitBytes, "decision body default");
                    Check.Equal(EndpointHooksPolicy.DefaultWebSocketMaxMessageBytes, hooks.WebSocketMaxMessageBytes, "message default");
                    Check.Equal(GatewayDecision.DefaultResponseBufferLimitBytes, GatewayDecision.Continue().ResponseBufferLimitBytes, "response default");

                    GatewayBodyStateEnum[] values = (GatewayBodyStateEnum[])Enum.GetValues(typeof(GatewayBodyStateEnum));
                    Check.Equal(GatewayBodyStateEnum.OverBudget, values.Last(), "OverBudget is the last value");
                    Check.Equal(4, (int)GatewayBodyStateEnum.OverBudget, "appended, earlier values unchanged");
                    Check.Contains(JsonSerializer.Serialize(new GatewayDecisionContext { BodyState = GatewayBodyStateEnum.OverBudget }), "\"OverBudget\"", "serialized by name");
                }),

                PolicyTestKit.Case(s, "PolicyAndSettingsJson", "DecisionBodyBufferUnknownLength survives the stored policy JSON and the clone; HookBuffers round-trips through settings JSON", () =>
                {
                    EndpointHooksPolicy hooks = new EndpointHooksPolicy { DecisionHandler = "k", DecisionBodyLimitBytes = 100 * MiB, DecisionBodyBufferUnknownLength = true };
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e", Name = "e", Hooks = hooks };
                    ApiEndpointConfig config = new ApiEndpointConfig("e");
                    PolicyCloner.CopyEndpointPolicies(ep, config);
                    Check.True(config.Hooks.DecisionBodyBufferUnknownLength, "cloned");
                    Check.Equal(100 * MiB, config.Hooks.DecisionBodyLimitBytes, "100 MiB cloned unclamped");
                    string json = JsonSerializer.Serialize(hooks);
                    EndpointHooksPolicy back = JsonSerializer.Deserialize<EndpointHooksPolicy>(json)!;
                    Check.True(back.DecisionBodyBufferUnknownLength, "JSON round trip");

                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.HookBuffers.MaxTotalBytes = 512 * MiB;
                    string settingsJson = JsonSerializer.Serialize(settings);
                    Check.Contains(settingsJson, "\"HookBuffers\"", "written to the settings file");
                    SwitchboardSettings read = JsonSerializer.Deserialize<SwitchboardSettings>(settingsJson)!;
                    Check.Equal(512 * MiB, read.HookBuffers.MaxTotalBytes, "read back");
                }),

                PolicyTestKit.Case(s, "BudgetLeases", "Leases reserve against the maximum, refuse what does not fit, shrink, and release everything once; a maximum of 0 refuses nothing", () =>
                {
                    HookBufferBudget budget = new HookBufferBudget(100);
                    HookBufferLease a = budget.Lease(HookBufferTelemetry.Kind.DecisionBody);
                    HookBufferLease b = budget.Lease(HookBufferTelemetry.Kind.Response);
                    Check.True(a.TryResize(60), "60 of 100");
                    Check.False(b.TryResize(50), "50 more does not fit");
                    Check.True(b.Refused, "refusal recorded");
                    Check.Equal(0L, b.Bytes, "the refused lease holds nothing");
                    Check.True(b.TryGrow(40), "40 fits exactly");
                    Check.Equal(100L, budget.ReservedBytes, "full");
                    Check.True(a.TryResize(10), "shrinking always succeeds");
                    Check.Equal(50L, budget.ReservedBytes, "50 after shrinking");
                    a.Dispose();
                    a.Dispose();
                    Check.Equal(40L, budget.ReservedBytes, "disposing twice releases once");
                    b.Dispose();
                    Check.Equal(0L, budget.ReservedBytes, "back to zero");

                    HookBufferBudget unlimited = new HookBufferBudget(0);
                    using (HookBufferLease big = unlimited.Lease(HookBufferTelemetry.Kind.WebSocket))
                    {
                        Check.True(big.TryResize(256 * MiB), "no limit");
                        Check.Equal(256 * MiB, unlimited.ReservedBytes, "still counted");
                    }
                    Check.Equal(0L, unlimited.ReservedBytes, "released on dispose");

                    HookBufferBudget shared = new HookBufferBudget(1000);
                    Parallel.For(0, 64, i =>
                    {
                        for (int n = 0; n < 200; n++)
                        {
                            using HookBufferLease l = shared.Lease(HookBufferTelemetry.Kind.Event);
                            if (l.TryResize(1 + (i % 50))) Check.True(shared.ReservedBytes <= 1000, "never over the maximum");
                        }
                    });
                    Check.Equal(0L, shared.ReservedBytes, "concurrent leases all released");
                }),

                PolicyTestKit.AsyncCase(s, "Metrics", "switchboard_hook_buffer_bytes moves with reservations and returns to zero; refusals count in switchboard_hook_buffer_rejections_total by kind", async () =>
                {
                    using MetricSink sink = new MetricSink();
                    HookBufferBudget budget = new HookBufferBudget(1000);
                    using (HookBufferLease a = budget.Lease(HookBufferTelemetry.Kind.Line))
                    {
                        a.TryResize(700);
                        Check.Equal(700L, sink.Sum("switchboard_hook_buffer_bytes"), "gauge up");
                        using HookBufferLease b = budget.Lease(HookBufferTelemetry.Kind.Line);
                        Check.False(b.TryResize(400), "refused");
                        Check.False(b.TryResize(500), "refused again");
                    }
                    Check.Equal(0L, sink.Sum("switchboard_hook_buffer_bytes"), "gauge back to zero");
                    Check.Equal(2L, sink.Sum("switchboard_hook_buffer_rejections_total", "kind", "line"), "two line rejections");
                    Check.Equal(0L, sink.Sum("switchboard_hook_buffer_rejections_total", "kind", "event"), "none of another kind");
                    await Task.CompletedTask.ConfigureAwait(false);
                }),

                PolicyTestKit.AsyncCase(s, "UnknownLengthResponseBudget", "A response read for BufferUnknownLength stops when the budget refuses the next read, and the replay is still byte for byte", async () =>
                {
                    byte[] body = Pattern(50000);
                    HookBufferBudget budget = new HookBufferBudget(20000);
                    using HookBufferLease lease = budget.Lease(HookBufferTelemetry.Kind.Response);
                    UnknownLengthBody read = await UnknownLengthBody.ReadAsync(new StreamContent(new MemoryStream(body)), 100000, lease, CancellationToken.None).ConfigureAwait(false);
                    Check.False(read.Complete, "not complete");
                    Check.True(read.OverBudget, "over budget");
                    Check.True(read.Body.Length > 0 && read.Body.Length <= 20000, "held at most the budget");
                    Check.Equal((long)read.Body.Length, lease.Bytes, "the lease holds what was read");
                    using MemoryStream replayed = new MemoryStream();
                    await read.Replay().CopyToAsync(replayed).ConfigureAwait(false);
                    Check.True(replayed.ToArray().AsSpan().SequenceEqual(body), "replay byte for byte");

                    HookBufferBudget roomy = new HookBufferBudget(1 * MiB);
                    using HookBufferLease fits = roomy.Lease(HookBufferTelemetry.Kind.Response);
                    UnknownLengthBody whole = await UnknownLengthBody.ReadAsync(new StreamContent(new MemoryStream(body)), 100000, fits, CancellationToken.None).ConfigureAwait(false);
                    Check.True(whole.Complete, "complete within the budget");
                    Check.Equal((long)body.Length, fits.Bytes, "the lease holds the body exactly");
                }),

                PolicyTestKit.Case(s, "LargeHookBufferWarning", "LargeHookBuffer warns for an endpoint limit above 64 MiB without a budget, and not at 64 MiB, with a budget, or for a limit no hook uses", () =>
                {
                    ApiEndpointConfig body = new ApiEndpointConfig("e1");
                    body.Hooks.DecisionHandler = "k";
                    body.Hooks.DecisionBodyLimitBytes = 100 * MiB;
                    ApiEndpointConfig ws = new ApiEndpointConfig("e2");
                    ws.Hooks.WebSocketInterceptor = "w";
                    ws.Hooks.WebSocketMaxMessageBytes = (int)(128 * MiB);
                    ApiEndpointConfig exact = new ApiEndpointConfig("e3");
                    exact.Hooks.DecisionHandler = "k";
                    exact.Hooks.DecisionBodyLimitBytes = 64 * MiB;
                    ApiEndpointConfig unused = new ApiEndpointConfig("e4");
                    unused.Hooks.WebSocketMaxMessageBytes = (int)(200 * MiB);

                    SwitchboardSettings noBudget = new SwitchboardSettings();
                    List<ConfigurationIssue> issues = Validate(noBudget, body, ws, exact, unused);
                    List<ConfigurationIssue> large = issues.Where(i => i.Code == "LargeHookBuffer").ToList();
                    Check.Equal(2, large.Count, "two endpoints warned");
                    Check.True(large.All(i => i.IsWarning), "warnings");
                    Check.True(large.Any(i => i.Endpoint == "e1" && i.Message.Contains("Hooks.DecisionBodyLimitBytes")), "decision body limit named");
                    Check.True(large.Any(i => i.Endpoint == "e2" && i.Message.Contains("Hooks.WebSocketMaxMessageBytes")), "message limit named");
                    Check.True(Validate(null, body).Any(i => i.Code == "LargeHookBuffer"), "no settings counts as no budget");

                    SwitchboardSettings budget = new SwitchboardSettings();
                    budget.HookBuffers.MaxTotalBytes = 512 * MiB;
                    Check.False(Validate(budget, body, ws).Any(i => i.Code == "LargeHookBuffer"), "a budget silences it");
                }),

                PolicyTestKit.Case(s, "SettingsRestartRequired", "HookBuffers is listed among the restart-required settings", () =>
                {
                    System.Reflection.FieldInfo field = typeof(ManagementService).GetField("_RestartRequiredSettings", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                    string[] paths = (string[])field.GetValue(null)!;
                    Check.True(paths.Contains("HookBuffers"), "restart required");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.2 hook buffer ceilings and budget (unit)", cases: cases);
        }

        private static List<ConfigurationIssue> Validate(SwitchboardSettings? settings, params ApiEndpointConfig[] endpoints)
        {
            return ConfigurationValidator.Validate(
                endpoints.ToList(),
                new List<OriginServerConfig> { new OriginServerConfig("o1") { Hostname = "127.0.0.1", Port = 1 } },
                endpoints.Select(e => new EndpointRoute(e.Identifier, "GET", "/" + e.Identifier)).ToList(),
                endpoints.Select(e => new EndpointOriginMapping(e.Identifier, "o1")).ToList(),
                new List<TcpEndpointConfig>(),
                settings,
                null);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "DecisionBody40MiB", "A 40 MiB body is shown to the hook with a 48 MiB limit and reaches the origin byte for byte; the reservation is held during the hook and returns to zero",
                    (settings, lb, sc, ws) => lb.Hooks.DecisionBodyLimitBytes = 48 * MiB,
                    async rig =>
                    {
                        long size = 40 * MiB;
                        long heldDuringHook = -1;
                        bool patternOk = false;
                        GatewayBodyStateEnum state = GatewayBodyStateEnum.None;
                        rig.Decide((c, t) =>
                        {
                            state = c.BodyState;
                            heldDuringHook = rig.Budget.ReservedBytes;
                            patternOk = c.Body.Length == size && IsPattern(c.Body.Span, 0);
                            return Task.FromResult(GatewayDecision.Continue());
                        });
                        (int status, string text) = await UploadAsync(rig, "/upload/big", size, false).ConfigureAwait(false);
                        Check.Equal(200, status, "status");
                        Check.Equal("received " + size + " ok", text, "origin received every byte in order");
                        Check.Equal(GatewayBodyStateEnum.Buffered, state, "Buffered");
                        Check.True(patternOk, "the hook saw the whole body");
                        Check.True(heldDuringHook >= size, "reserved while the hook ran (" + heldDuringHook + ")");
                        await rig.WaitZeroAsync("after a 40 MiB body").ConfigureAwait(false);
                    }),

                Rig(s, "ConcurrentBodiesOverBudget", "With a 32 MiB budget, two concurrent 24 MiB bodies give one Buffered and one OverBudget; the unread one still streams to the origin byte for byte, and both return the budget",
                    (settings, lb, sc, ws) =>
                    {
                        settings.HookBuffers.MaxTotalBytes = 32 * MiB;
                        lb.Hooks.DecisionBodyLimitBytes = 32 * MiB;
                        lb.Hooks.DecisionTimeoutMs = 60000;
                    },
                    async rig =>
                    {
                        ConcurrentQueue<GatewayBodyStateEnum> states = new ConcurrentQueue<GatewayBodyStateEnum>();
                        TaskCompletionSource overBudgetSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        rig.Decide(async (c, t) =>
                        {
                            states.Enqueue(c.BodyState);
                            if (c.BodyState == GatewayBodyStateEnum.OverBudget)
                            {
                                // A host may answer 503 here; this one lets the body through to show it streams unread.
                                overBudgetSeen.TrySetResult();
                                return GatewayDecision.Continue();
                            }
                            // Hold the buffered body until the other request has been refused.
                            await Task.WhenAny(overBudgetSeen.Task, Task.Delay(30000, t)).ConfigureAwait(false);
                            return GatewayDecision.Continue();
                        });
                        Task<(int, string)> first = UploadAsync(rig, "/upload/a", 24 * MiB, false);
                        Task<(int, string)> second = UploadAsync(rig, "/upload/b", 24 * MiB, false);
                        (int, string)[] results = await Task.WhenAll(first, second).ConfigureAwait(false);
                        Check.Equal(1, states.Count(x => x == GatewayBodyStateEnum.Buffered), "one Buffered");
                        Check.Equal(1, states.Count(x => x == GatewayBodyStateEnum.OverBudget), "one OverBudget");
                        Check.Equal(2, results.Count(r => r.Item1 == 200 && r.Item2 == "received " + (24 * MiB) + " ok"), "both reached the origin byte for byte");
                        await rig.WaitZeroAsync("after both").ConfigureAwait(false);
                    }),

                Rig(s, "ChunkedWithinLimit", "With DecisionBodyBufferUnknownLength a chunked body within the limit is Buffered, the hook may replace it, and the origin receives it byte for byte with a Content-Length",
                    (settings, lb, sc, ws) =>
                    {
                        lb.Hooks.DecisionBodyLimitBytes = 1 * MiB;
                        lb.Hooks.DecisionBodyBufferUnknownLength = true;
                    },
                    async rig =>
                    {
                        long size = 300000;
                        GatewayBodyStateEnum state = GatewayBodyStateEnum.None;
                        bool patternOk = false;
                        byte[] replacement = Encoding.UTF8.GetBytes("{\"replaced\":true}");
                        rig.Decide((c, t) =>
                        {
                            state = c.BodyState;
                            patternOk = c.Body.Length == size && IsPattern(c.Body.Span, 0);
                            GatewayDecision d = GatewayDecision.Continue();
                            if (c.Headers.Get("x-replace") != null) d.ReplaceBody(replacement, "application/json");
                            return Task.FromResult(d);
                        });
                        (int status, string text) = await UploadAsync(rig, "/upload/chunked", size, true).ConfigureAwait(false);
                        Check.Equal(200, status, "status");
                        Check.Equal("received " + size + " ok", text, "byte for byte");
                        Check.Equal(GatewayBodyStateEnum.Buffered, state, "Buffered");
                        Check.True(patternOk, "the hook saw the whole body");
                        Check.False(rig.Lb.LastUploadChunked, "sent from memory, not chunked");
                        Check.Equal(size.ToString(), rig.Lb.LastUploadContentLength, "with its Content-Length");

                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, rig.Harness.Url("/echo/replace")) { Content = new PatternContent(size, true) };
                        req.Headers.TryAddWithoutValidation("x-replace", "1");
                        using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
                        Check.Equal("{\"replaced\":true}", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "replacement forwarded");
                        Check.Equal(replacement.Length.ToString(), Header(resp, "X-Got-Content-Length"), "replacement Content-Length");
                        await rig.WaitZeroAsync("after chunked bodies").ConfigureAwait(false);
                    }),

                Rig(s, "ChunkedOverLimit", "A chunked body over the limit is TooLarge and still reaches the origin byte for byte, chunked; without the flag it is Streamed as in 7.1.0",
                    (settings, lb, sc, ws) =>
                    {
                        lb.Hooks.DecisionBodyLimitBytes = 1 * MiB;
                        lb.Hooks.DecisionBodyBufferUnknownLength = true;
                    },
                    async rig =>
                    {
                        long size = 3 * MiB + 17;
                        ConcurrentQueue<GatewayBodyStateEnum> states = new ConcurrentQueue<GatewayBodyStateEnum>();
                        rig.Decide((c, t) =>
                        {
                            states.Enqueue(c.BodyState);
                            Check.True(c.Body.IsEmpty, "no body shown");
                            return Task.FromResult(GatewayDecision.Continue());
                        });
                        (int status, string text) = await UploadAsync(rig, "/upload/over", size, true).ConfigureAwait(false);
                        Check.Equal(200, status, "status");
                        Check.Equal("received " + size + " ok", text, "prefix and rest byte for byte");
                        Check.Equal(GatewayBodyStateEnum.TooLarge, states.Last(), "TooLarge");
                        Check.True(rig.Lb.LastUploadChunked, "streamed chunked");
                        await rig.WaitZeroAsync("after chunked bodies").ConfigureAwait(false);
                    }),

                Rig(s, "ChunkedWithoutFlagStreamed", "Default unchanged: without DecisionBodyBufferUnknownLength a chunked body is Streamed, nothing is reserved, and it reaches the origin chunked",
                    (settings, lb, sc, ws) => lb.Hooks.DecisionBodyLimitBytes = 1 * MiB,
                    async rig =>
                    {
                        GatewayBodyStateEnum state = GatewayBodyStateEnum.None;
                        long held = -1;
                        rig.Decide((c, t) =>
                        {
                            state = c.BodyState;
                            held = rig.Budget.ReservedBytes;
                            return Task.FromResult(GatewayDecision.Continue());
                        });
                        (int status, string text) = await UploadAsync(rig, "/upload/off", 200000, true).ConfigureAwait(false);
                        Check.Equal("received 200000 ok", text, "streamed");
                        Check.Equal(GatewayBodyStateEnum.Streamed, state, "Streamed");
                        Check.Equal(0L, held, "nothing reserved");
                        Check.True(rig.Lb.LastUploadChunked, "chunked to the origin");
                    }),

                Rig(s, "ChunkedOverBudget", "A chunked body that passes the budget while it is read is OverBudget and reaches the origin byte for byte",
                    (settings, lb, sc, ws) =>
                    {
                        settings.HookBuffers.MaxTotalBytes = 256 * KiB;
                        lb.Hooks.DecisionBodyLimitBytes = 4 * MiB;
                        lb.Hooks.DecisionBodyBufferUnknownLength = true;
                    },
                    async rig =>
                    {
                        long size = 2 * MiB + 3;
                        GatewayBodyStateEnum state = GatewayBodyStateEnum.None;
                        rig.Decide((c, t) =>
                        {
                            state = c.BodyState;
                            return Task.FromResult(GatewayDecision.Continue());
                        });
                        (int status, string text) = await UploadAsync(rig, "/upload/budget", size, true).ConfigureAwait(false);
                        Check.Equal(GatewayBodyStateEnum.OverBudget, state, "OverBudget");
                        Check.Equal(200, status, "status");
                        Check.Equal("received " + size + " ok", text, "byte for byte");
                        await rig.WaitZeroAsync("after an over-budget body").ConfigureAwait(false);
                    }),

                Rig(s, "GaugeAfterClientAbortDecisionBody", "A client that goes away while its chunked body is read for the hook leaves nothing reserved, and the hook never runs",
                    (settings, lb, sc, ws) =>
                    {
                        lb.Hooks.DecisionBodyLimitBytes = 8 * MiB;
                        lb.Hooks.DecisionBodyBufferUnknownLength = true;
                    },
                    async rig =>
                    {
                        int calls = 0;
                        rig.Decide((c, t) =>
                        {
                            Interlocked.Increment(ref calls);
                            return Task.FromResult(GatewayDecision.Continue());
                        });
                        using CancellationTokenSource abort = new CancellationTokenSource();
                        AbortingContent content = new AbortingContent(512 * KiB, abort.Token);
                        Task send = _Http.PostAsync(rig.Harness.Url("/upload/abort"), content, abort.Token);
                        await WaitForAsync(() => rig.Budget.ReservedBytes > 0, "the body is being read and reserved").ConfigureAwait(false);
                        abort.Cancel();
                        try { await send.ConfigureAwait(false); } catch (Exception) { }
                        await rig.WaitZeroAsync("after the client went away").ConfigureAwait(false);
                        Check.Equal(0, Volatile.Read(ref calls), "the hook never ran");
                    }),

                Rig(s, "GaugeAfterSuccess", "A response buffered for the transform is reserved while the transform runs and released once it is sent",
                    (settings, lb, sc, ws) => { },
                    async rig =>
                    {
                        long held = -1;
                        rig.Decide((c, t) => Task.FromResult(Buffered(4 * MiB, UnbufferableResponseEnum.Fail502)));
                        rig.Callbacks.ResponseTransforms[Handler] = (c, t) =>
                        {
                            held = rig.Budget.ReservedBytes;
                            return Task.CompletedTask;
                        };
                        (int status, byte[] body) = await GetAsync(rig, "/sized/2000000").ConfigureAwait(false);
                        Check.Equal(200, status, "status");
                        Check.True(body.Length == 2000000 && IsPattern(body, 0), "body relayed");
                        Check.True(held >= 2000000, "reserved during the transform (" + held + ")");
                        await rig.WaitZeroAsync("after success").ConfigureAwait(false);
                    }),

                Rig(s, "GaugeAfterOriginFailure", "An origin that closes in the middle of a buffered body leaves nothing reserved",
                    (settings, lb, sc, ws) => { },
                    async rig =>
                    {
                        rig.Decide((c, t) => Task.FromResult(Buffered(4 * MiB, UnbufferableResponseEnum.Fail502)));
                        rig.Callbacks.ResponseTransforms[Handler] = (c, t) => Task.CompletedTask;
                        (int status, byte[] _) = await GetAsync(rig, "/truncated/2000000").ConfigureAwait(false);
                        Check.True(status >= 500, "an error status (" + status + ")");
                        await rig.WaitZeroAsync("after an origin failure").ConfigureAwait(false);
                    }),

                Rig(s, "GaugeAfterClientAbortResponse", "A client that goes away while a buffered response is read leaves nothing reserved once the read ends",
                    (settings, lb, sc, ws) => { },
                    async rig =>
                    {
                        rig.Decide((c, t) => Task.FromResult(Buffered(4 * MiB, UnbufferableResponseEnum.Fail502)));
                        rig.Callbacks.ResponseTransforms[Handler] = (c, t) => Task.CompletedTask;
                        using CancellationTokenSource abort = new CancellationTokenSource();
                        Task<HttpResponseMessage> get = _Http.GetAsync(rig.Harness.Url("/gated/2000000"), abort.Token);
                        await WaitForAsync(() => rig.Budget.ReservedBytes >= 2000000, "the response is reserved").ConfigureAwait(false);
                        abort.Cancel();
                        try { (await get.ConfigureAwait(false)).Dispose(); } catch (Exception) { }
                        rig.Lb.ReleaseGate();
                        await rig.WaitZeroAsync("after the client went away").ConfigureAwait(false);
                    }),

                Rig(s, "GaugeAfterTransformFailure", "A response transform that throws is answered 500 and leaves nothing reserved",
                    (settings, lb, sc, ws) => { },
                    async rig =>
                    {
                        rig.Decide((c, t) => Task.FromResult(Buffered(4 * MiB, UnbufferableResponseEnum.Fail502)));
                        rig.Callbacks.ResponseTransforms[Handler] = (c, t) => throw new InvalidOperationException("transform failed");
                        (int status, byte[] _) = await GetAsync(rig, "/sized/1500000").ConfigureAwait(false);
                        Check.Equal(500, status, "500");
                        await rig.WaitZeroAsync("after a transform failure").ConfigureAwait(false);
                    }),

                Rig(s, "ResponseOverBudget", "A buffered response the budget cannot hold follows OnUnbufferableResponse: 502 with Fail502, unchanged with PassThrough",
                    (settings, lb, sc, ws) => settings.HookBuffers.MaxTotalBytes = 64 * KiB,
                    async rig =>
                    {
                        UnbufferableResponseEnum mode = UnbufferableResponseEnum.Fail502;
                        ConcurrentQueue<GatewayResponseModeEnum> modes = new ConcurrentQueue<GatewayResponseModeEnum>();
                        rig.Decide((c, t) => Task.FromResult(Buffered(4 * MiB, mode)));
                        rig.Callbacks.ResponseTransforms[Handler] = (c, t) =>
                        {
                            modes.Enqueue(c.Mode);
                            if (c.Mode == GatewayResponseModeEnum.Buffered) c.ReplaceBodyText("rewritten");
                            return Task.CompletedTask;
                        };

                        (int status, byte[] small) = await GetAsync(rig, "/sized/30000").ConfigureAwait(false);
                        Check.Equal("rewritten", Encoding.UTF8.GetString(small), "a body within the budget is transformed");

                        (status, _) = await GetAsync(rig, "/sized/200000").ConfigureAwait(false);
                        Check.Equal(502, status, "Fail502");

                        mode = UnbufferableResponseEnum.PassThrough;
                        (status, byte[] passed) = await GetAsync(rig, "/sized/200000").ConfigureAwait(false);
                        Check.Equal(200, status, "PassThrough");
                        Check.True(passed.Length == 200000 && IsPattern(passed, 0), "relayed unchanged");
                        Check.Equal(GatewayResponseModeEnum.HeadersOnly, modes.Last(), "the transform saw the head only");
                        await rig.WaitZeroAsync("after over-budget responses").ConfigureAwait(false);
                    }),

                Rig(s, "UnknownLengthResponseOverBudget", "A chunked response read for BufferUnknownLength that passes the budget is relayed byte for byte with PassThrough, and answered 502 with Fail502",
                    (settings, lb, sc, ws) => settings.HookBuffers.MaxTotalBytes = 64 * KiB,
                    async rig =>
                    {
                        byte[] payload = Pattern(300000);
                        ScriptedResponse r = new ScriptedResponse { Chunked = true };
                        r.Headers.Add(new KeyValuePair<string, string>("Content-Type", "application/octet-stream"));
                        for (int i = 0; i < payload.Length; i += 10000) r.Pieces.Add(payload.AsSpan(i, Math.Min(10000, payload.Length - i)).ToArray());
                        rig.Sc.Map("/sc/chunked", r);
                        UnbufferableResponseEnum mode = UnbufferableResponseEnum.PassThrough;
                        rig.Decide((c, t) =>
                        {
                            GatewayDecision d = Buffered(1 * MiB, mode);
                            d.BufferUnknownLength = true;
                            return Task.FromResult(d);
                        });
                        rig.Callbacks.ResponseTransforms[Handler] = (c, t) => Task.CompletedTask;
                        (int status, byte[] body) = await GetAsync(rig, "/sc/chunked").ConfigureAwait(false);
                        Check.Equal(200, status, "status");
                        Check.Equal(Sha(payload), Sha(body), "byte for byte");
                        mode = UnbufferableResponseEnum.Fail502;
                        (status, _) = await GetAsync(rig, "/sc/chunked").ConfigureAwait(false);
                        Check.Equal(502, status, "Fail502");
                        await rig.WaitZeroAsync("after unknown-length responses").ConfigureAwait(false);
                    }),

                Rig(s, "LineOverBudget", "A line the budget cannot hold fails the Lines stream as one over the item limit (502 before any byte); short lines pass",
                    (settings, lb, sc, ws) => settings.HookBuffers.MaxTotalBytes = 32 * KiB,
                    async rig =>
                    {
                        ScriptedResponse longLine = new ScriptedResponse { Chunked = true };
                        longLine.Headers.Add(new KeyValuePair<string, string>("Content-Type", "application/x-ndjson"));
                        longLine.Pieces.Add(Encoding.UTF8.GetBytes("{\"a\":\"" + new string('x', 100000) + "\"}\n"));
                        rig.Sc.Map("/sc/long", longLine);
                        ScriptedResponse shortLines = new ScriptedResponse { Chunked = true };
                        shortLines.Headers.Add(new KeyValuePair<string, string>("Content-Type", "application/x-ndjson"));
                        shortLines.Pieces.Add(Encoding.UTF8.GetBytes("{\"a\":1}\n{\"a\":2}\n"));
                        rig.Sc.Map("/sc/short", shortLines);
                        rig.Decide((c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.Stream;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                            d.StreamItemLimitBytes = 1 * MiB;
                            return Task.FromResult(d);
                        });
                        rig.Callbacks.ChunkTransforms[Handler] = (c, t) => Task.CompletedTask;
                        (int status, byte[] _) = await GetAsync(rig, "/sc/long").ConfigureAwait(false);
                        Check.Equal(502, status, "failed as over the item limit");
                        (status, byte[] ok) = await GetAsync(rig, "/sc/short").ConfigureAwait(false);
                        Check.Equal(200, status, "short lines pass");
                        Check.Equal("{\"a\":1}\n{\"a\":2}\n", Encoding.UTF8.GetString(ok), "unchanged");
                        await rig.WaitZeroAsync("after line streams").ConfigureAwait(false);
                    }),

                Rig(s, "EventOverBudget", "An event the budget cannot hold fails the event stream as one over the item limit (502 before any byte); small events pass",
                    (settings, lb, sc, ws) => settings.HookBuffers.MaxTotalBytes = 32 * KiB,
                    async rig =>
                    {
                        rig.Sc.Map("/sc/bigevent", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: " + new string('e', 100000) + "\n\n") }, 0));
                        rig.Sc.Map("/sc/events", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: one\n\n"), Encoding.UTF8.GetBytes("data: two\n\n") }, 0));
                        rig.Decide((c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.EventStream;
                            d.StreamItemLimitBytes = 1 * MiB;
                            return Task.FromResult(d);
                        });
                        rig.Callbacks.EventTransforms[Handler] = (c, t) => Task.CompletedTask;
                        (int status, byte[] _) = await GetAsync(rig, "/sc/bigevent").ConfigureAwait(false);
                        Check.Equal(502, status, "failed as over the item limit");
                        (status, byte[] ok) = await GetAsync(rig, "/sc/events").ConfigureAwait(false);
                        Check.Equal(200, status, "small events pass");
                        Check.Equal("data: one\n\ndata: two\n\n", Encoding.UTF8.GetString(ok), "unchanged");
                        await rig.WaitZeroAsync("after event streams").ConfigureAwait(false);
                    }),

                Rig(s, "WebSocket100MiB", "A 100 MiB WebSocket message reaches the interceptor whole with a 128 MiB limit, and its buffer is released afterwards",
                    (settings, lb, sc, ws) => ws.Hooks.WebSocketMaxMessageBytes = (int)(128 * MiB),
                    async rig =>
                    {
                        byte[] message = Pattern((int)(100 * MiB));
                        string expected = message.Length + ":" + Sha(message);
                        rig.Callbacks.WebSocketInterceptors[WsKey] = new InterceptorFactory(m =>
                        {
                            // Answered here, so the 100 MiB is not echoed through the origin as well.
                            return WebSocketVerdict.Reply(m.Length + ":" + Convert.ToHexString(SHA256.HashData(m.Payload.Span)));
                        });
                        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                        using (ClientWebSocket socket = await rig.ConnectAsync(cts.Token).ConfigureAwait(false))
                        {
                            await socket.SendAsync(message, WebSocketMessageType.Binary, true, cts.Token).ConfigureAwait(false);
                            V6WebSocketIntegrationSuites.WsMessage reply = await V6WebSocketIntegrationSuites.ReceiveAsync(socket, cts.Token).ConfigureAwait(false);
                            Check.Equal(expected, reply.Text, "the interceptor saw the whole message");
                            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
                        }
                        message = Array.Empty<byte>();
                        await rig.WaitZeroAsync("after the connection closed", 60).ConfigureAwait(false);
                    }),

                Rig(s, "WebSocketOverBudget1013", "A WebSocket message the budget cannot hold closes the connection with 1013 (not 1009); small messages pass before it",
                    (settings, lb, sc, ws) =>
                    {
                        settings.HookBuffers.MaxTotalBytes = 64 * KiB;
                        ws.Hooks.WebSocketMaxMessageBytes = (int)(1 * MiB);
                    },
                    async rig =>
                    {
                        int seen = 0;
                        rig.Callbacks.WebSocketInterceptors[WsKey] = new InterceptorFactory(m =>
                        {
                            Interlocked.Increment(ref seen);
                            return WebSocketVerdict.Forward();
                        });
                        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                        using (ClientWebSocket socket = await rig.ConnectAsync(cts.Token).ConfigureAwait(false))
                        {
                            await socket.SendAsync(Encoding.UTF8.GetBytes("hello"), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
                            Check.Equal("hello", (await V6WebSocketIntegrationSuites.ReceiveAsync(socket, cts.Token).ConfigureAwait(false)).Text, "a small message passes");
                            await socket.SendAsync(new byte[512 * KiB], WebSocketMessageType.Binary, true, cts.Token).ConfigureAwait(false);
                            V6WebSocketIntegrationSuites.WsMessage close = await V6WebSocketIntegrationSuites.ReceiveAsync(socket, cts.Token).ConfigureAwait(false);
                            Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                            Check.Equal(1013, (int)(socket.CloseStatus ?? 0), "1013 try again later");
                            Check.Equal(1, Volatile.Read(ref seen), "the interceptor saw only the small message");
                        }
                        await rig.WaitZeroAsync("after the connection closed", 60).ConfigureAwait(false);
                    })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.2 hook buffer ceilings and budget (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        /// <summary>
        /// One daemon with three endpoints: <c>lb</c> (a <see cref="LargeBodyOrigin"/> on <c>/upload</c>, <c>/echo</c>,
        /// <c>/sized</c>, <c>/truncated</c>, <c>/gated</c>), <c>sc</c> (a <see cref="ScriptedOrigin"/> on <c>/sc</c>), both
        /// with decision handler <see cref="Handler"/>, and <c>ws</c> (a WebSocket echo origin on <c>/ws</c>) with
        /// interceptor <see cref="WsKey"/>.
        /// </summary>
        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<SwitchboardSettings, ApiEndpoint, ApiEndpoint, ApiEndpoint> configure,
            Func<HookRig, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                HookRig rig = new HookRig();
                try
                {
                    rig.Lb = new LargeBodyOrigin("lb-origin");
                    rig.Sc = new ScriptedOrigin("sc-origin");
                    rig.Ws = new V6WebSocketOriginHost("ws-origin");
                    rig.Ws.Start();
                    rig.Harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint lb = V6IntKit.Endpoint("lb", rig.Lb.Name, "/sized/{*rest}", "/truncated/{*rest}", "/gated/{*rest}");
                        V6IntKit.Routes(lb, "POST", "/upload/{*rest}");
                        V6IntKit.Routes(lb, "POST", "/echo/{*rest}");
                        lb.Hooks.DecisionHandler = Handler;
                        lb.MaxRequestBodySize = 0;
                        lb.TimeoutMs = 300000;
                        ApiEndpoint sc = V6IntKit.Endpoint("sc", rig.Sc.Name, "/sc/{*rest}");
                        sc.Hooks.DecisionHandler = Handler;
                        ApiEndpoint ws = V6WebSocketIntegrationSuites.BuildEndpoint("ws", new[] { rig.Ws });
                        ws.Hooks.WebSocketInterceptor = WsKey;
                        configure(settings, lb, sc, ws);
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(lb);
                        settings.Endpoints.Add(sc);
                        settings.Endpoints.Add(ws);
                        settings.Origins.Add(OriginFor(rig.Lb.Name, rig.Lb.Port));
                        settings.Origins.Add(OriginFor(rig.Sc.Name, rig.Sc.Port));
                        settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(rig.Ws));
                    });
                    await rig.Harness.StartAsync(ct).ConfigureAwait(false);
                    await body(rig).ConfigureAwait(false);
                }
                finally
                {
                    rig.Dispose();
                }
            });
        }

        private static OriginServer OriginFor(string name, int port)
        {
            return new OriginServer
            {
                Identifier = name,
                Name = name,
                Hostname = "127.0.0.1",
                Port = port,
                Ssl = false,
                HealthCheckIntervalMs = 60000,
                UnhealthyThreshold = 2,
                HealthyThreshold = 1,
                MaxParallelRequests = 100,
                RateLimitRequestsThreshold = 1000
            };
        }

        private static GatewayDecision Buffered(long limit, UnbufferableResponseEnum onUnbufferable)
        {
            GatewayDecision d = GatewayDecision.Continue();
            d.ResponseMode = GatewayResponseModeEnum.Buffered;
            d.ResponseBufferLimitBytes = limit;
            d.OnUnbufferableResponse = onUnbufferable;
            return d;
        }

        private static async Task<(int, string)> UploadAsync(HookRig rig, string path, long size, bool chunked)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, rig.Harness.Url(path)) { Content = new PatternContent(size, chunked) };
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        private static async Task<(int, byte[])> GetAsync(HookRig rig, string path)
        {
            using HttpResponseMessage resp = await _Http.GetAsync(rig.Harness.Url(path)).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
        }

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return String.Join(",", content);
            return null;
        }

        private static bool IsPattern(ReadOnlySpan<byte> data, long offset)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != LargeBodyOrigin.PatternByte(offset + i)) return false;
            }
            return true;
        }

        private static byte[] Pattern(int size)
        {
            byte[] data = new byte[size];
            LargeBodyOrigin.FillPattern(data, size, 0);
            return data;
        }

        private static string Sha(byte[] data)
        {
            return Convert.ToHexString(SHA256.HashData(data));
        }

        private static async Task WaitForAsync(Func<bool> condition, string what, int seconds = 30)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException("Timed out waiting: " + what);
                await Task.Delay(25).ConfigureAwait(false);
            }
        }

        private sealed class HookRig : IDisposable
        {
            public ProxyHarness Harness = null!;
            public LargeBodyOrigin Lb = null!;
            public ScriptedOrigin Sc = null!;
            public V6WebSocketOriginHost Ws = null!;

            public SwitchboardDaemon Daemon
            {
                get { return Harness.Daemon!; }
            }

            public SwitchboardCallbacks Callbacks
            {
                get { return Daemon.Callbacks; }
            }

            public HookBufferBudget Budget
            {
                get { return Daemon.HookBufferBudget!; }
            }

            public void Decide(Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> decide)
            {
                Callbacks.DecisionHandlers[Handler] = decide;
            }

            public async Task WaitZeroAsync(string what, int seconds = 30)
            {
                await WaitForAsync(() => Budget.ReservedBytes == 0, "hook buffers back to zero " + what + " (now " + Budget.ReservedBytes + ")", seconds).ConfigureAwait(false);
            }

            public async Task<ClientWebSocket> ConnectAsync(CancellationToken ct)
            {
                ClientWebSocket socket = new ClientWebSocket();
                try
                {
                    await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + Harness.ProxyPort + "/ws/echo"), ct).ConfigureAwait(false);
                    return socket;
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                Harness?.Dispose();
                Lb?.Dispose();
                Sc?.Dispose();
                Ws?.Dispose();
            }
        }

        private sealed class InterceptorFactory : IWebSocketInterceptorFactory, IWebSocketInterceptor
        {
            private readonly Func<WebSocketMessage, WebSocketVerdict> _OnClient;

            public InterceptorFactory(Func<WebSocketMessage, WebSocketVerdict> onClient)
            {
                _OnClient = onClient;
            }

            public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
            {
                return this;
            }

            public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return Task.FromResult(_OnClient(message));
            }

            public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return Task.FromResult(WebSocketVerdict.Forward());
            }
        }

        /// <summary>
        /// Request content that writes the <see cref="LargeBodyOrigin"/> pattern without holding it in memory, with a
        /// Content-Length or chunked.
        /// </summary>
        private sealed class PatternContent : HttpContent
        {
            private readonly long _Length;
            private readonly bool _Chunked;

            public PatternContent(long length, bool chunked)
            {
                _Length = length;
                _Chunked = chunked;
                Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                byte[] buffer = new byte[65536];
                long written = 0;
                while (written < _Length)
                {
                    int len = (int)Math.Min(buffer.Length, _Length - written);
                    LargeBodyOrigin.FillPattern(buffer, len, written);
                    await stream.WriteAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                    written += len;
                }
                await stream.FlushAsync().ConfigureAwait(false);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _Chunked ? -1 : _Length;
                return !_Chunked;
            }
        }

        /// <summary>
        /// Chunked request content that writes some bytes and then waits until the token is cancelled, so the request
        /// is aborted in the middle of its body.
        /// </summary>
        private sealed class AbortingContent : HttpContent
        {
            private readonly long _Before;
            private readonly CancellationToken _Token;

            public AbortingContent(long before, CancellationToken token)
            {
                _Before = before;
                _Token = token;
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                byte[] buffer = new byte[16384];
                long written = 0;
                while (written < _Before)
                {
                    int len = (int)Math.Min(buffer.Length, _Before - written);
                    LargeBodyOrigin.FillPattern(buffer, len, written);
                    await stream.WriteAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    written += len;
                }
                await Task.Delay(Timeout.Infinite, _Token).ConfigureAwait(false);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = -1;
                return false;
            }
        }

        // Sums long measurements of the Switchboard meter by instrument name (and one label) while alive.
        private sealed class MetricSink : IDisposable
        {
            private readonly MeterListener _Listener = new MeterListener();
            private readonly ConcurrentQueue<(string Name, long Value, Dictionary<string, string> Labels)> _Seen = new ConcurrentQueue<(string, long, Dictionary<string, string>)>();

            public MetricSink()
            {
                _Listener.InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.Meter.Name && instrument.Name.StartsWith("switchboard_hook_buffer", StringComparison.Ordinal))
                        listener.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, object?> tag in tags) labels[tag.Key] = tag.Value?.ToString() ?? "";
                    _Seen.Enqueue((instrument.Name, value, labels));
                });
                _Listener.Start();
            }

            public long Sum(string name, string? key = null, string? value = null)
            {
                return _Seen.Where(e => e.Name == name && (key == null || (e.Labels.TryGetValue(key, out string? v) && v == value))).Sum(e => e.Value);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        #endregion
    }
}
