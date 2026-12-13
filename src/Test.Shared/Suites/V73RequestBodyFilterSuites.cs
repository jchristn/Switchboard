#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.3.0 SB-12: request body filters. A decision on an endpoint with <c>Hooks.RequestBodyFilter</c> asks for
    /// <see cref="GatewayDecision.RequestBodyFilterMode"/>; the application's filter (<see cref="SwitchboardCallbacks.RequestBodyFilters"/>)
    /// wraps the client's body as it is forwarded, may hold back, change (<c>Transform</c>), or reject it
    /// (<see cref="GatewayRequestBodyRejectedException"/>), and a rejection aborts the upstream request so the origin never
    /// receives a complete body. Bodies already in memory are filtered before any origin is contacted.
    /// </summary>
    public static class V73RequestBodyFilterSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V73Unit_RequestBodyFilter";
        private const string IntSuiteId = "V73Int_RequestBodyFilter";
        private const string Handler = "body";
        private const long KiB = 1024;
        private const long MiB = 1024 * 1024;
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.3.0 request body filters (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Every new member defaults to off: no filter on the endpoint, no routes, mode None on a decision", () =>
                {
                    EndpointHooksPolicy hooks = new EndpointHooksPolicy();
                    Check.False(hooks.RequestBodyFilter, "RequestBodyFilter off");
                    Check.Equal(0, hooks.RequestBodyFilterRoutes.Count, "no routes");
                    hooks.RequestBodyFilterRoutes = null!;
                    Check.True(hooks.RequestBodyFilterRoutes != null, "null sets an empty dictionary");
                    Check.Equal(GatewayRequestBodyFilterModeEnum.None, GatewayDecision.Continue().RequestBodyFilterMode, "mode None");
                    Check.Equal(0, (int)GatewayRequestBodyFilterModeEnum.None, "None is 0");
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.True(callbacks.FilterRequestBody == null, "no single filter");
                    Check.Equal(0, callbacks.RequestBodyFilters.Count, "no keyed filters");
                    Check.False(GatewayDecision.Continue().RewritesRequest, "a plain decision rewrites nothing");
                    GatewayDecision filtered = GatewayDecision.Continue();
                    filtered.RequestBodyFilterMode = GatewayRequestBodyFilterModeEnum.Inspect;
                    Check.True(filtered.RewritesRequest, "a filter bypasses the cache like ReplaceBody");
                }),

                PolicyTestKit.Case(s, "PolicyJsonAndClone", "RequestBodyFilter and RequestBodyFilterRoutes survive the stored policy JSON and the clone; the mode serializes by name", () =>
                {
                    EndpointHooksPolicy hooks = new EndpointHooksPolicy
                    {
                        DecisionHandler = "k",
                        RequestBodyFilter = true,
                        RequestBodyFilterRoutes = new Dictionary<string, List<string>> { { "PUT", new List<string> { "/v1/{bucket}/{*key}" } } }
                    };
                    string json = JsonSerializer.Serialize(hooks);
                    Check.Contains(json, "\"RequestBodyFilter\":true", "written");
                    EndpointHooksPolicy back = JsonSerializer.Deserialize<EndpointHooksPolicy>(json)!;
                    Check.True(back.RequestBodyFilter, "read back");
                    Check.Equal("/v1/{bucket}/{*key}", back.RequestBodyFilterRoutes["PUT"][0], "routes read back");

                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e", Name = "e", Hooks = hooks };
                    ApiEndpointConfig config = new ApiEndpointConfig("e");
                    PolicyCloner.CopyEndpointPolicies(ep, config);
                    Check.True(config.Hooks.RequestBodyFilter, "cloned");
                    Check.Equal(1, config.Hooks.RequestBodyFilterRoutes.Count, "routes cloned");
                    Check.Contains(JsonSerializer.Serialize(GatewayRequestBodyFilterModeEnum.Transform), "Transform", "enum by name");
                }),

                PolicyTestKit.Case(s, "DecisionValidation", "A defined mode is valid; an undefined one is not; a filter with ReplaceBody is not", () =>
                {
                    GatewayDecision ok = GatewayDecision.Continue();
                    ok.RequestBodyFilterMode = GatewayRequestBodyFilterModeEnum.Transform;
                    Check.Equal(0, ok.Validate().Count, "Transform valid");
                    GatewayDecision undefined = GatewayDecision.Continue();
                    undefined.RequestBodyFilterMode = (GatewayRequestBodyFilterModeEnum)9;
                    Check.True(undefined.Validate().Any(p => p.Contains("RequestBodyFilterMode")), "undefined value");
                    GatewayDecision both = GatewayDecision.Continue().ReplaceBody(new byte[] { 1 });
                    both.RequestBodyFilterMode = GatewayRequestBodyFilterModeEnum.Inspect;
                    Check.True(both.Validate().Any(p => p.Contains("ReplaceBody")), "with ReplaceBody");
                }),

                PolicyTestKit.Case(s, "RejectionValidation", "A rejection needs a status from 400 to 599, no Content-Type header, no framing or hop-by-hop header, and no control characters", () =>
                {
                    Check.Equal(0, new GatewayRequestBodyRejectedException(403, "application/xml", "<Error/>", PolicyTestKit.Nvc("x-reason", "sig")).Validate().Count, "valid");
                    Check.Equal(0, new GatewayRequestBodyRejectedException(400, null, (byte[]?)null).Validate().Count, "valid without body");
                    Check.True(new GatewayRequestBodyRejectedException(200, "text/plain", "ok").Validate().Count > 0, "200 refused");
                    Check.True(new GatewayRequestBodyRejectedException(399, "text/plain", "x").Validate().Count > 0, "399 refused");
                    Check.True(new GatewayRequestBodyRejectedException(600, "text/plain", "x").Validate().Count > 0, "600 refused");
                    Check.True(new GatewayRequestBodyRejectedException(400, "text/plain", "x", PolicyTestKit.Nvc("Content-Type", "a/b")).Validate().Count > 0, "Content-Type header refused");
                    Check.True(new GatewayRequestBodyRejectedException(400, "text/plain", "x", PolicyTestKit.Nvc("Transfer-Encoding", "chunked")).Validate().Count > 0, "framing header refused");
                    Check.True(new GatewayRequestBodyRejectedException(400, "text/plain\r\n", "x").Validate().Count > 0, "control characters refused");
                    GatewayRequestBodyRejectedException e = new GatewayRequestBodyRejectedException(403, "application/json", "{}");
                    Check.Equal(403, e.StatusCode, "status");
                    Check.Equal("{}", Encoding.UTF8.GetString(e.ResponseBody), "body");
                    Check.False(e.Message.Contains("{}"), "the message carries nothing the filter said");
                }),

                PolicyTestKit.Case(s, "PolicyValidation", "RequestBodyFilter without a DecisionHandler and bad RequestBodyFilterRoutes are InvalidEndpointPolicy errors", () =>
                {
                    List<string> noHandler = PolicyValidator.ValidateHooks(new EndpointHooksPolicy { RequestBodyFilter = true });
                    Check.True(noHandler.Any(e => e.Contains("Hooks.RequestBodyFilter needs Hooks.DecisionHandler")), "needs a handler");
                    Check.Equal(0, PolicyValidator.ValidateHooks(new EndpointHooksPolicy { DecisionHandler = "k", RequestBodyFilter = true }).Count, "valid with a handler");
                    List<string> badRoutes = PolicyValidator.ValidateHooks(new EndpointHooksPolicy
                    {
                        DecisionHandler = "k",
                        RequestBodyFilter = true,
                        RequestBodyFilterRoutes = new Dictionary<string, List<string>> { { "P UT", new List<string> { "/ok" } }, { "PUT", new List<string> { "nope" } } }
                    });
                    Check.True(badRoutes.Any(e => e.Contains("Hooks.RequestBodyFilterRoutes method")), "bad method");
                    Check.True(badRoutes.Any(e => e.Contains("Hooks.RequestBodyFilterRoutes PUT pattern 'nope' must start with '/'")), "bad pattern");
                    Dictionary<string, List<string>> many = new Dictionary<string, List<string>> { { "PUT", Enumerable.Range(0, 65).Select(i => "/r" + i).ToList() } };
                    Check.True(PolicyValidator.ValidateHooks(new EndpointHooksPolicy { DecisionHandler = "k", RequestBodyFilterRoutes = many }).Any(e => e.Contains("RequestBodyFilterRoutes has 65 entries")), "too many patterns");
                }),

                PolicyTestKit.Case(s, "HandlerNotRegistered", "An endpoint with RequestBodyFilter whose key has neither a keyed filter nor FilterRequestBody is reported; either one resolves it; without RequestBodyFilter nothing is checked", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e", Name = "e" };
                    ep.Hooks.DecisionHandler = "k";
                    ep.Hooks.RequestBodyFilter = true;
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.Equal("k", HookHandlerValidator.UnresolvedRequestBodyFilter(callbacks, ep), "unresolved");
                    Check.Equal("k", HookHandlerValidator.UnresolvedRequestBodyFilter(null, ep), "no callbacks");
                    callbacks.RequestBodyFilters["k"] = (c, s2) => s2;
                    Check.True(HookHandlerValidator.UnresolvedRequestBodyFilter(callbacks, ep) == null, "keyed entry resolves");
                    SwitchboardCallbacks single = new SwitchboardCallbacks { FilterRequestBody = (c, s2) => s2 };
                    Check.True(HookHandlerValidator.UnresolvedRequestBodyFilter(single, ep) == null, "single delegate resolves");
                    ep.Hooks.RequestBodyFilter = false;
                    Check.True(HookHandlerValidator.UnresolvedRequestBodyFilter(new SwitchboardCallbacks(), ep) == null, "not checked without RequestBodyFilter");
                    Check.Contains(HookHandlerValidator.RequestBodyFilterMessage("e", "k"), "Callbacks.RequestBodyFilters", "message names the registry");
                    Check.Equal("RequestBodyFilter", HookHandlerValidator.RequestBodyFilterHook, "hook value");
                }),

                PolicyTestKit.AsyncCase(s, "PassThrough", "Inspect pass-through: the origin gets the client's bytes, in order; outcome pass; the declared length is kept", async () =>
                {
                    byte[] body = Pattern(300000);
                    (byte[] sent, Exception? error, RequestBodyFilterRun run, ClientBodyContent content) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new PassFilter(inner), knownLength: body.Length).ConfigureAwait(false);
                    Check.True(error == null, "no error (" + error?.GetType().Name + ")");
                    Check.True(sent.AsSpan().SequenceEqual(body), "identical bytes");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Pass, run.Outcome, "pass");
                    Check.Equal((long)body.Length, run.BytesIn, "bytes in");
                    Check.Equal((long)body.Length, run.BytesOut, "bytes out");
                    Check.True(content.Completed, "completed");
                    Check.Equal((long?)body.Length, content.Headers.ContentLength, "Content-Length kept");
                }),

                PolicyTestKit.AsyncCase(s, "HoldBackThenRelease", "A filter that holds the last 16 KiB until the end and then releases them passes the body unchanged", async () =>
                {
                    byte[] body = Pattern(200000);
                    (byte[] sent, Exception? error, RequestBodyFilterRun run, _) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new HoldTailFilter(inner, 16384, false)).ConfigureAwait(false);
                    Check.True(error == null, "no error");
                    Check.True(sent.AsSpan().SequenceEqual(body), "identical bytes");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Pass, run.Outcome, "pass");
                }),

                PolicyTestKit.AsyncCase(s, "InspectLonger", "An Inspect filter that returns more than it read fails with invalid_length and never hands on the extra bytes", async () =>
                {
                    byte[] body = Pattern(5000);
                    (byte[] sent, Exception? error, RequestBodyFilterRun run, _) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new ExtraByteFilter(inner)).ConfigureAwait(false);
                    Check.True(error != null, "the send failed");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Error, run.Outcome, "error");
                    Check.Equal(HookTelemetry.Reason.InvalidLength, run.ErrorReason, "invalid_length");
                    Check.True(sent.Length <= body.Length, "no more than was read reached the origin (" + sent.Length + ")");
                }),

                PolicyTestKit.AsyncCase(s, "InspectShorter", "An Inspect filter that drops bytes (ends early) fails with invalid_length", async () =>
                {
                    byte[] body = Pattern(100000);
                    (_, Exception? error, RequestBodyFilterRun run, ClientBodyContent content) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new TruncateFilter(inner, 50000)).ConfigureAwait(false);
                    Check.True(error != null, "the send failed");
                    Check.Equal(HookTelemetry.Reason.InvalidLength, run.ErrorReason, "invalid_length");
                    Check.False(content.Completed, "not completed");
                }),

                PolicyTestKit.AsyncCase(s, "TransformShorterIsFine", "A Transform filter may end early and return fewer bytes; the content has no length", async () =>
                {
                    byte[] body = Pattern(100000);
                    (byte[] sent, Exception? error, RequestBodyFilterRun run, ClientBodyContent content) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Transform, (c, inner) => new TruncateFilter(inner, 50000)).ConfigureAwait(false);
                    Check.True(error == null, "no error");
                    Check.Equal(50000, sent.Length, "first 50000 bytes");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Pass, run.Outcome, "pass");
                    Check.True(content.Headers.ContentLength == null, "no Content-Length");
                }),

                PolicyTestKit.AsyncCase(s, "Rejection", "A rejection mid-body stops the send: outcome reject, the rejection kept, nothing past it reaches the origin, and the exception carries nothing the filter said", async () =>
                {
                    byte[] body = Pattern(500000);
                    (byte[] sent, Exception? error, RequestBodyFilterRun run, ClientBodyContent content) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new RejectAfterFilter(inner, 100000)).ConfigureAwait(false);
                    Check.True(error != null, "the send failed");
                    Check.False(AllMessages(error!).Contains("secret"), "no filter text in the exception chain");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Reject, run.Outcome, "reject");
                    Check.Equal(403, run.Rejection!.StatusCode, "rejection kept");
                    Check.True(sent.Length < body.Length, "the origin never got the whole body (" + sent.Length + ")");
                    Check.False(content.Completed, "not completed");
                }),

                PolicyTestKit.AsyncCase(s, "FilterException", "Any other exception, from the delegate or a read, is a filter error with reason exception; a rejection thrown from the delegate is a rejection (7.3.1)", async () =>
                {
                    byte[] body = Pattern(1000);
                    (_, Exception? error, RequestBodyFilterRun run, _) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new ThrowFilter(inner)).ConfigureAwait(false);
                    Check.True(error != null, "failed");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Error, run.Outcome, "error from a read");
                    Check.Equal(HookTelemetry.Reason.Exception, run.ErrorReason, "exception");
                    Check.Equal(nameof(InvalidOperationException), run.ExceptionType, "type recorded for the log");

                    (_, Exception? error2, RequestBodyFilterRun run2, _) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => throw new InvalidOperationException("secret")).ConfigureAwait(false);
                    Check.True(error2 != null, "failed");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Error, run2.Outcome, "error from the delegate");

                    (_, Exception? error3, RequestBodyFilterRun run3, _) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => null!).ConfigureAwait(false);
                    Check.True(error3 != null, "failed");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Error, run3.Outcome, "a null stream is an error");

                    // 7.3.1: a rejection thrown from the delegate is a rejection, as from a read: outcome reject, the
                    // rejection kept, nothing sent, and nothing the filter said in the exception chain.
                    (byte[] sent4, Exception? error4, RequestBodyFilterRun run4, ClientBodyContent content4) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => throw new GatewayRequestBodyRejectedException(503, "application/json", "{\"error\":\"secret\"}", PolicyTestKit.Nvc("Retry-After", "1"))).ConfigureAwait(false);
                    Check.True(error4 != null, "failed");
                    Check.True(Chain(error4!).Any(e => e is RequestBodyFilterException), "stopped as a filter failure");
                    Check.False(AllMessages(error4!).Contains("secret"), "no filter text in the exception chain");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Reject, run4.Outcome, "a rejection from the delegate is a reject");
                    Check.True(run4.ErrorReason == null, "no error reason");
                    Check.True(run4.ExceptionType == null, "no exception type");
                    Check.Equal(503, run4.Rejection!.StatusCode, "rejection kept");
                    Check.True(run4.Failed, "Failed");
                    Check.Equal(0, sent4.Length, "nothing sent");
                    Check.Equal(0L, run4.BytesOut, "no output");
                    Check.False(content4.Completed, "not completed");

                    // The same rejection, filtering a body in memory.
                    RequestBodyFilterRun run5 = NewRun(GatewayRequestBodyFilterModeEnum.Transform, (c, inner) => throw new GatewayRequestBodyRejectedException(403, "text/plain", "no"));
                    run5.InMemory = true;
                    MemoryStream kept = new MemoryStream();
                    Exception? error5 = null;
                    try
                    {
                        await run5.RunAsync(new RequestBodyFilterInput(body), (data, t) => { kept.Write(data.Span); return ValueTask.CompletedTask; }, true, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        error5 = e;
                    }
                    Check.True(error5 is RequestBodyFilterException, "stopped as a filter failure (in memory)");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Reject, run5.Outcome, "reject (in memory)");
                    Check.Equal(403, run5.Rejection!.StatusCode, "rejection kept (in memory)");
                    Check.Equal(0L, kept.Length, "nothing kept (in memory)");

                    // A rejection from the delegate whose response breaks the Respond rules is a filter error.
                    (_, Exception? error6, RequestBodyFilterRun run6, _) = await SerializeAsync(body, GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => throw new GatewayRequestBodyRejectedException(200, "text/plain", "ok")).ConfigureAwait(false);
                    Check.True(error6 != null, "failed");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Error, run6.Outcome, "an invalid rejection is an error");
                    Check.Equal(HookTelemetry.Reason.InvalidResponse, run6.ErrorReason, "invalid_response");
                    Check.Equal(200, run6.Rejection!.StatusCode, "the invalid rejection kept for the log");

                    // A rejection from the delegate after it reserved a buffer: the reservation is released.
                    HookBufferBudget budget = new HookBufferBudget(64 * KiB);
                    RequestBodyFilterRun run7 = NewRun(GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) =>
                    {
                        c.TryReserveBuffer(16 * KiB);
                        if (c.TryReserveBuffer(64 * KiB) == null) throw new GatewayRequestBodyRejectedException(503, "application/json", "{\"error\":\"busy, retry\"}");
                        return new PassFilter(inner);
                    }, budget);
                    ClientBodyContent content7 = new ClientBodyContent(ChunkReader(body, 1000)) { Filter = run7 };
                    Exception? error7 = await CopyAsync(content7, new MemoryStream()).ConfigureAwait(false);
                    Check.True(error7 != null, "failed");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Reject, run7.Outcome, "a refused reservation rejected from the delegate");
                    Check.Equal(503, run7.Rejection!.StatusCode, "503 kept");
                    Check.Equal(0L, budget.ReservedBytes, "reservations released");
                }),

                PolicyTestKit.AsyncCase(s, "InnerExceptionPassesThrough", "An exception from the client's body passes through untouched even when the filter wraps it: outcome cancelled, not a filter error", async () =>
                {
                    int calls = 0;
                    Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> reader = t =>
                    {
                        if (++calls > 2) throw new IOException("client went away");
                        return Task.FromResult<(byte[]?, bool)>((Pattern(1000), false));
                    };
                    ClientBodyContent content = new ClientBodyContent(reader);
                    RequestBodyFilterRun run = NewRun(GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new WrapErrorsFilter(inner));
                    content.Filter = run;
                    Exception? error = await CopyAsync(content, new MemoryStream()).ConfigureAwait(false);
                    Check.True(error != null, "failed");
                    Check.True(Chain(error!).Any(e => e is IOException && e.Message == "client went away"), "the client's IOException came through");
                    Check.False(Chain(error!).Any(e => e is RequestBodyFilterException), "not turned into a filter failure");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Cancelled, run.Outcome, "cancelled");
                    Check.True(run.ErrorReason == null, "no error reason");
                }),

                PolicyTestKit.AsyncCase(s, "LimitCountsClientBytes", "MaxRequestBodySize counts the client's bytes, not the filter's output: a Transform that halves the body still stops at the limit", async () =>
                {
                    byte[] body = Pattern(10000);
                    ClientBodyContent content = new ClientBodyContent(ChunkReader(body, 1000), maxBytes: 5000);
                    RequestBodyFilterRun run = NewRun(GatewayRequestBodyFilterModeEnum.Transform, (c, inner) => new HalveFilter(inner));
                    content.Filter = run;
                    Exception? error = await CopyAsync(content, new MemoryStream()).ConfigureAwait(false);
                    Check.True(error != null, "failed");
                    Check.True(content.LimitExceeded, "LimitExceeded");
                    Check.Equal(RequestBodyFilterOutcomeEnum.Cancelled, run.Outcome, "not the filter's fault");
                }),

                PolicyTestKit.AsyncCase(s, "TransformOutputLimit", "A Transform whose output passes MaxRequestBodySize is stopped as a body over the limit", async () =>
                {
                    byte[] body = Pattern(6000);
                    ClientBodyContent content = new ClientBodyContent(ChunkReader(body, 1000), maxBytes: 0);
                    RequestBodyFilterRun run = NewRun(GatewayRequestBodyFilterModeEnum.Transform, (c, inner) => new DoubleFilter(inner));
                    run.MaxOutputBytes = 10000;
                    content.Filter = run;
                    MemoryStream sink = new MemoryStream();
                    Exception? error = await CopyAsync(content, sink).ConfigureAwait(false);
                    Check.True(error != null, "failed");
                    Check.True(content.LimitExceeded, "LimitExceeded");
                    Check.True(run.OutputLimitExceeded, "output limit");
                    Check.True(sink.Length <= 10000, "no more than the limit sent (" + sink.Length + ")");
                }),

                PolicyTestKit.AsyncCase(s, "DecodedInput", "With request decompression the filter sees the decoded bytes", async () =>
                {
                    byte[] plain = Encoding.UTF8.GetBytes(String.Concat(Enumerable.Repeat("hello filter ", 5000)));
                    byte[] gz;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        using (GZipStream z = new GZipStream(ms, CompressionLevel.Fastest, true)) z.Write(plain);
                        gz = ms.ToArray();
                    }
                    ClientBodyContent content = new ClientBodyContent(RequestDecompressor.Streamed(ChunkReader(gz, 700), new List<CompressionEncodingEnum> { CompressionEncodingEnum.Gzip }), 0);
                    byte[]? seen = null;
                    RequestBodyFilterRun run = NewRun(GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) => new CaptureFilter(inner, b => seen = b));
                    content.Filter = run;
                    MemoryStream sink = new MemoryStream();
                    Exception? error = await CopyAsync(content, sink).ConfigureAwait(false);
                    Check.True(error == null, "no error");
                    Check.True(seen != null && seen.AsSpan().SequenceEqual(plain), "the filter saw the decoded body");
                    Check.True(sink.ToArray().AsSpan().SequenceEqual(plain), "the origin got the decoded body");
                }),

                PolicyTestKit.AsyncCase(s, "ReserveBuffer", "TryReserveBuffer reserves from the hook buffer budget, returns null when it is full, and everything is released when the run ends", async () =>
                {
                    HookBufferBudget budget = new HookBufferBudget(64 * KiB);
                    IDisposable? first = null;
                    IDisposable? second = null;
                    long heldDuring = 0;
                    RequestBodyFilterRun run = NewRun(GatewayRequestBodyFilterModeEnum.Inspect, (c, inner) =>
                    {
                        first = c.TryReserveBuffer(48 * KiB);
                        second = c.TryReserveBuffer(32 * KiB);
                        heldDuring = budget.ReservedBytes;
                        return new PassFilter(inner);
                    }, budget);
                    ClientBodyContent content = new ClientBodyContent(ChunkReader(Pattern(1000), 1000)) { Filter = run };
                    Exception? error = await CopyAsync(content, new MemoryStream()).ConfigureAwait(false);
                    Check.True(error == null, "no error");
                    Check.True(first != null, "48 KiB of 64 KiB granted");
                    Check.True(second == null, "32 KiB more refused");
                    Check.Equal(48 * KiB, heldDuring, "held while the filter ran");
                    Check.Equal(0L, budget.ReservedBytes, "released when the run ended");
                    Check.True(new GatewayRequestBodyContext().TryReserveBuffer(1 * MiB) != null, "a context built by a host always grants");
                })
            });
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.3.0 request body filters (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                Rig(s, "LargeInspectPassThrough", "64 MiB through a pass-through Inspect filter, with a Content-Length and chunked: the origin gets identical bytes and the same framing", null, async rig =>
                {
                    rig.Mode = GatewayRequestBodyFilterModeEnum.Inspect;
                    rig.Filter = (c, inner) => new PassFilter(inner);
                    long size = 64 * MiB;
                    (int status, string text) = await UploadAsync(rig, "/upload/cl", size, false).ConfigureAwait(false);
                    Check.Equal(200, status, "status");
                    Check.Equal("received " + size + " ok", text, "every byte in order");
                    Check.Equal(size.ToString(CultureInfo.InvariantCulture), rig.O1.LastUploadContentLength, "Content-Length kept");
                    (status, text) = await UploadAsync(rig, "/upload/chunked", size, true).ConfigureAwait(false);
                    Check.Equal(200, status, "status (chunked)");
                    Check.Equal("received " + size + " ok", text, "every byte in order (chunked)");
                    Check.True(rig.O1.LastUploadChunked, "still chunked");
                    Check.Equal(2, rig.FilterCalls, "one filter per body");
                }),

                Rig(s, "RejectMidStreamContentLength", "HTTP/1.1, Content-Length: a rejection at 4 MiB of 16 MiB gives the client the filter's status, body, headers, and x-sb-request-id; the origin never gets a complete body", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 4 * MiB);
                    RawResult r = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/rej-cl", 16 * MiB, false).ConfigureAwait(false);
                    Check.Equal(403, r.Status, "the filter's status (" + r.Note + ")");
                    Check.Equal("<Error>denied</Error>", r.Body, "the filter's body");
                    Check.Equal("sig", r.Header("x-reject-reason"), "the filter's header");
                    Check.Equal("application/xml", r.Header("Content-Type"), "the filter's content type");
                    Check.True(r.Header("x-sb-request-id") != null, "decorated with x-sb-request-id");
                    Check.Equal("close", r.Header("Connection")?.ToLowerInvariant(), "HTTP/1.1 connection closed after the response");
                    await Task.Delay(300).ConfigureAwait(false);
                    Check.Equal(0, rig.O1.CompletedUploads, "the origin never got a complete body");
                    Check.True(rig.O1.UploadBytesReceived < 16 * MiB, "the origin got less than the body (" + rig.O1.UploadBytesReceived + ")");
                }),

                Rig(s, "RejectMidStreamChunked", "HTTP/1.1, chunked: a rejection mid-body gives the client the filter's response; the origin never gets the terminal chunk", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 4 * MiB);
                    RawResult r = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/rej-chunked", 16 * MiB, true).ConfigureAwait(false);
                    Check.Equal(403, r.Status, "the filter's status (" + r.Note + ")");
                    await Task.Delay(300).ConfigureAwait(false);
                    Check.Equal(0, rig.O1.CompletedUploads, "the origin never got a complete body");
                    Check.True(rig.O1.LastUploadChunked, "the origin saw a chunked upload");
                }),

                Rig(s, "RejectAtStartAndEnd", "A rejection on the first read, and one at the very end (the filter holds the last 64 KiB and rejects when the body ends): the origin never gets a complete body", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 0);
                    RawResult start = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/rej-start", 4 * MiB, false).ConfigureAwait(false);
                    Check.Equal(403, start.Status, "rejected at the start (" + start.Note + ")");

                    rig.Filter = (c, inner) => new HoldTailFilter(inner, 64 * (int)KiB, true);
                    (int status, string text) = await UploadAsync(rig, "/upload/rej-end", 8 * MiB, false).ConfigureAwait(false);
                    Check.Equal(400, status, "rejected at the end");
                    Check.Equal("checksum mismatch", text, "the filter's body");
                    await Task.Delay(300).ConfigureAwait(false);
                    Check.Equal(0, rig.O1.CompletedUploads, "the origin never got a complete body");
                    Check.True(rig.O1.UploadBytesReceived <= 8 * MiB - 64 * KiB, "the held tail never left (" + rig.O1.UploadBytesReceived + ")");
                }),

                Rig(s, "SmallBodyNoOriginContact", "A body of 4 KiB (in memory) is filtered before any origin is contacted: a rejection means the origin receives no request at all", null, async rig =>
                {
                    rig.Filter = (c, inner) =>
                    {
                        rig.SawBuffered = c.IsBuffered;
                        rig.SawLength = c.ContentLength;
                        return new RejectAfterFilter(inner, 0);
                    };
                    (int status, string text) = await UploadAsync(rig, "/upload/small", 4096, false).ConfigureAwait(false);
                    Check.Equal(403, status, "rejected");
                    Check.Equal("<Error>denied</Error>", text, "body");
                    Check.True(rig.SawBuffered, "IsBuffered");
                    Check.Equal(4096L, rig.SawLength, "ContentLength");
                    Check.Equal(0, rig.O1.RequestCount, "the origin received nothing");
                }),

                Rig(s, "HookBufferedBodyNoOriginContact", "A 3 MiB body the decision hook buffered is filtered in memory too: rejected, the origin receives nothing; passed, it receives the filtered bytes with a Content-Length",
                    (settings, ep) => ep.Hooks.DecisionBodyLimitBytes = 4 * MiB,
                    async rig =>
                    {
                        rig.Filter = (c, inner) => { rig.SawBuffered = c.IsBuffered; return new RejectAfterFilter(inner, 2 * MiB); };
                        (int status, _) = await UploadAsync(rig, "/upload/hook", 3 * MiB, false).ConfigureAwait(false);
                        Check.Equal(403, status, "rejected");
                        Check.True(rig.SawBuffered, "IsBuffered");
                        Check.Equal(0, rig.O1.RequestCount, "the origin received nothing");

                        rig.Filter = (c, inner) => new PassFilter(inner);
                        (status, string text) = await UploadAsync(rig, "/upload/hook-ok", 3 * MiB, false).ConfigureAwait(false);
                        Check.Equal(200, status, "passed");
                        Check.Equal("received " + 3 * MiB + " ok", text, "every byte");
                        await rig.WaitZeroAsync("after the buffered bodies").ConfigureAwait(false);
                    }),

                Rig(s, "BufferedTransformRetried", "A buffered body is filtered once and its output sent on every attempt: a 503 from the first origin is retried on the second with the filtered bytes",
                    (settings, ep) => { ep.MaxRetries = 1; ep.RetryOn5xx = true; },
                    async rig =>
                    {
                        rig.Mode = GatewayRequestBodyFilterModeEnum.Transform;
                        rig.Filter = (c, inner) => new UpperFilter(inner);
                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/echo/retry")) { Content = new StringContent("make me loud") };
                        using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "answered by the second origin");
                        Check.Equal("MAKE ME LOUD", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "filtered bytes on the retry");
                        Check.Equal(1, rig.FilterCalls, "filtered once");
                        Check.Equal(1, rig.Failing!.RequestCount, "the first origin was tried");
                    }, twoOrigins: true, failingFirst: true),

                Rig(s, "StreamedRejectedNotRetried", "A streamed body rejected mid-way is never retried or failed over, and the origin stays healthy",
                    (settings, ep) => { ep.MaxRetries = 1; },
                    async rig =>
                    {
                        rig.Filter = (c, inner) => new RejectAfterFilter(inner, 2 * MiB);
                        RawResult r = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/no-retry", 8 * MiB, false).ConfigureAwait(false);
                        Check.Equal(403, r.Status, "rejected (" + r.Note + ")");
                        await Task.Delay(300).ConfigureAwait(false);
                        Check.Equal(1, rig.O1.RequestCount + rig.O2!.RequestCount, "one origin tried, no failover");
                        OriginServer o1 = rig.Harness.Settings.Origins.Single(o => o.Identifier == rig.O1.Name);
                        OriginServer o2 = rig.Harness.Settings.Origins.Single(o => o.Identifier == rig.O2.Name);
                        Check.True(o1.Healthy && o2.Healthy, "no origin marked unhealthy");
                        Check.Equal(0, rig.O1.CompletedUploads + rig.O2.CompletedUploads, "no complete body anywhere");
                    }, twoOrigins: true),

                Rig(s, "ClientDisconnect", "The client going away mid-body ends the filter as cancelled, never as an error, and nothing reaches the origin complete", null, async rig =>
                {
                    rig.Filter = (c, inner) => new PassFilter(inner);
                    using MetricSink metrics = new MetricSink();
                    using (TcpClient client = new TcpClient { NoDelay = true })
                    {
                        await client.ConnectAsync(IPAddress.Loopback, rig.Harness.ProxyPort).ConfigureAwait(false);
                        NetworkStream stream = client.GetStream();
                        byte[] head = Encoding.ASCII.GetBytes("PUT /upload/gone HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: " + 8 * MiB + "\r\n\r\n");
                        await stream.WriteAsync(head).ConfigureAwait(false);
                        await WritePatternAsync(stream, 0, 2 * MiB).ConfigureAwait(false);
                        await WaitForAsync(() => rig.O1.UploadBytesReceived > 0, "the upload reached the origin").ConfigureAwait(false);
                        client.Client.LingerState = new LingerOption(true, 0);
                    }
                    await WaitForAsync(() => metrics.Sum("switchboard_hook_invocations_total", "hook", "request_body") >= 1, "the filter run ended").ConfigureAwait(false);
                    Check.Equal(1L, metrics.Sum("switchboard_hook_invocations_total", "outcome", "cancelled", "hook", "request_body"), "outcome cancelled");
                    Check.Equal(0L, metrics.Sum("switchboard_hook_errors_total", "hook", "request_body"), "no filter error");
                    Check.Equal(0, rig.O1.CompletedUploads, "no complete body");
                }),

                Rig(s, "Http2ClientRejected", "An HTTP/2 client's 8 MiB upload rejected at 1 MiB gets the filter's response, and the connection serves another request afterwards",
                    (settings, ep) =>
                    {
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    },
                    async rig =>
                    {
                        rig.Filter = (c, inner) => c.Path.Contains("rej") ? new RejectAfterFilter(inner, 1 * MiB) : new PassFilter(inner);
                        using SocketsHttpHandler handler = new SocketsHttpHandler { MaxConnectionsPerServer = 1 };
                        using HttpClient h2 = new HttpClient(handler) { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(60) };
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/upload/h2-rej")) { Content = new PatternContent(8 * MiB, false), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact })
                        {
                            using HttpResponseMessage resp = await h2.SendAsync(req).ConfigureAwait(false);
                            Check.Equal(2, resp.Version.Major, "HTTP/2");
                            Check.Equal(403, (int)resp.StatusCode, "the filter's status");
                            Check.Equal("<Error>denied</Error>", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "the filter's body");
                        }
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/upload/h2-ok")) { Content = new PatternContent(2 * MiB, false), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact })
                        {
                            using HttpResponseMessage resp = await h2.SendAsync(req).ConfigureAwait(false);
                            Check.Equal(2, resp.Version.Major, "HTTP/2");
                            Check.Equal(200, (int)resp.StatusCode, "the next request on the connection");
                            Check.Equal("received " + 2 * MiB + " ok", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                        }
                    }),

                Rig(s, "TransformStreamedChunked", "Transform: output twice as long as the input reaches the origin chunked, without the client's Content-Length", null, async rig =>
                {
                    rig.Mode = GatewayRequestBodyFilterModeEnum.Transform;
                    rig.Filter = (c, inner) => new DoubleFilter(inner);
                    long size = 2 * MiB;
                    using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/echo/double")) { Content = new PatternContent(size, false) };
                    using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
                    byte[] echoed = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("-", Header(resp, "X-Got-Content-Length"), "no Content-Length at the origin");
                    Check.Equal("yes", Header(resp, "X-Got-Chunked")?.ToLowerInvariant(), "chunked at the origin");
                    Check.Equal(2 * size, (long)echoed.Length, "twice as long");
                    bool doubled = true;
                    for (long i = 0; i < size && doubled; i++)
                        doubled = echoed[2 * i] == LargeBodyOrigin.PatternByte(i) && echoed[2 * i + 1] == LargeBodyOrigin.PatternByte(i);
                    Check.True(doubled, "each byte twice, in order");
                }),

                Rig(s, "H2cOrigin", "To an HTTP/2 (h2c) origin: a passed body arrives whole; a rejected one resets the stream, so the origin never sees a clean end",
                    null,
                    async rig =>
                    {
                        rig.Filter = (c, inner) => c.Path.Contains("rej") ? new RejectAfterFilter(inner, 2 * MiB) : new PassFilter(inner);
                        (int status, string text) = await UploadAsync(rig, "/h2/ok", 6 * MiB, false).ConfigureAwait(false);
                        Check.Equal(200, status, "passed");
                        Check.Equal("received " + 6 * MiB + " complete", text, "whole body at the origin");
                        (status, _) = await UploadAsync(rig, "/h2/rej", 6 * MiB, false).ConfigureAwait(false);
                        Check.Equal(403, status, "rejected");
                        await Task.Delay(500).ConfigureAwait(false);
                        Check.Equal(1, rig.H2!.Completed, "only the passed body ended cleanly at the origin");
                    }, h2Origin: true),

                Rig(s, "InvalidDecisions", "Fail closed with 500 invalid_decision before the origin is contacted: an endpoint without RequestBodyFilter, a route outside RequestBodyFilterRoutes, no delegate, a gRPC call, a WebSocket upgrade",
                    (settings, ep) =>
                    {
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        ep.Hooks.RequestBodyFilterRoutes = new Dictionary<string, List<string>> { { "PUT", new List<string> { "/upload/{*rest}", "/echo/{*rest}", "/ws/{*rest}" } }, { "POST", new List<string> { "/grpc/{*rest}" } }, { "GET", new List<string> { "/ws/{*rest}" } } };
                    },
                    async rig =>
                    {
                        using MetricSink metrics = new MetricSink();
                        rig.Filter = (c, inner) => new PassFilter(inner);
                        (int status, _) = await UploadAsync(rig, "/other/x", 1000, false, HttpMethod.Put).ConfigureAwait(false);
                        Check.Equal(500, status, "route outside RequestBodyFilterRoutes");

                        using (HttpRequestMessage grpc = new HttpRequestMessage(HttpMethod.Post, rig.Harness.Url("/grpc/svc/Method")) { Content = new ByteArrayContent(new byte[] { 0, 0, 0, 0, 0 }), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact })
                        {
                            grpc.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/grpc");
                            using HttpResponseMessage resp = await _Http.SendAsync(grpc).ConfigureAwait(false);
                            Check.True((int)resp.StatusCode == 500 || (Header(resp, "grpc-status") ?? "0") != "0", "gRPC refused (status " + (int)resp.StatusCode + ", grpc-status " + Header(resp, "grpc-status") + ")");
                        }

                        using (HttpRequestMessage ws = new HttpRequestMessage(HttpMethod.Get, rig.Harness.Url("/ws/chat")))
                        {
                            ws.Headers.TryAddWithoutValidation("Connection", "Upgrade");
                            ws.Headers.TryAddWithoutValidation("Upgrade", "websocket");
                            ws.Headers.TryAddWithoutValidation("Sec-WebSocket-Version", "13");
                            ws.Headers.TryAddWithoutValidation("Sec-WebSocket-Key", "dGhlIHNhbXBsZSBub25jZQ==");
                            using HttpResponseMessage resp = await _Http.SendAsync(ws).ConfigureAwait(false);
                            Check.Equal(500, (int)resp.StatusCode, "WebSocket upgrade refused");
                        }

                        rig.Callbacks.RequestBodyFilters.Remove(Handler);
                        (status, _) = await UploadAsync(rig, "/upload/none", 1000, false).ConfigureAwait(false);
                        Check.Equal(500, status, "no delegate registered");

                        Check.Equal(0, rig.O1.RequestCount, "the origin was never contacted");
                        Check.True(metrics.Sum("switchboard_hook_errors_total", "reason", "invalid_decision", "hook", "decision") >= 4, "counted as invalid_decision (" + metrics.Sum("switchboard_hook_errors_total", "reason", "invalid_decision", "hook", "decision") + ")");
                    }),

                Rig(s, "EndpointWithoutOptIn", "A decision asking for a filter on an endpoint without Hooks.RequestBodyFilter fails closed with 500",
                    (settings, ep) => ep.Hooks.RequestBodyFilter = false,
                    async rig =>
                    {
                        rig.Filter = (c, inner) => new PassFilter(inner);
                        (int status, _) = await UploadAsync(rig, "/upload/no-opt-in", 1000, false).ConfigureAwait(false);
                        Check.Equal(500, status, "500");
                        Check.Equal(0, rig.O1.RequestCount, "origin not contacted");
                    }),

                Rig(s, "DefaultUnchanged", "With RequestBodyFilter on but a decision that asks for none, uploads behave as before and no filter runs", null, async rig =>
                {
                    using MetricSink metrics = new MetricSink();
                    rig.Mode = GatewayRequestBodyFilterModeEnum.None;
                    rig.Filter = (c, inner) => throw new InvalidOperationException("must not run");
                    (int status, string text) = await UploadAsync(rig, "/upload/plain", 3 * MiB, false).ConfigureAwait(false);
                    Check.Equal(200, status, "status");
                    Check.Equal("received " + 3 * MiB + " ok", text, "body");
                    (status, text) = await UploadAsync(rig, "/upload/small-plain", 1000, false).ConfigureAwait(false);
                    Check.Equal(200, status, "small status");
                    Check.Equal(0, rig.FilterCalls, "no filter ran");
                    Check.Equal(0L, metrics.Sum("switchboard_hook_invocations_total", "hook", "request_body"), "no request_body invocations");
                }),

                Rig(s, "Telemetry", "Outcomes, error reasons, the rejection policy, one span per body, and the completion summary's ErrorCategory and RequestBodyBytesForwarded", null, async rig =>
                {
                    using MetricSink metrics = new MetricSink();
                    using SpanSink spans = new SpanSink();
                    ConcurrentQueue<GatewayRequestSummary> summaries = new ConcurrentQueue<GatewayRequestSummary>();
                    rig.Callbacks.RequestCompleted = summaries.Enqueue;

                    rig.Filter = (c, inner) => new PassFilter(inner);
                    (int status, _) = await UploadAsync(rig, "/upload/t-pass", 3 * MiB, false).ConfigureAwait(false);
                    Check.Equal(200, status, "pass");
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 1 * MiB);
                    RawResult r = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/t-rej", 4 * MiB, false).ConfigureAwait(false);
                    Check.Equal(403, r.Status, "reject (" + r.Note + ")");
                    rig.Filter = (c, inner) => new ExtraByteFilter(inner);
                    (status, _) = await UploadAsync(rig, "/upload/t-len", 3 * MiB, false).ConfigureAwait(false);
                    Check.Equal(500, status, "invalid length");
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 0);
                    (status, _) = await UploadAsync(rig, "/upload/t-small", 1000, false).ConfigureAwait(false);
                    Check.Equal(403, status, "small reject");

                    await WaitForAsync(() => summaries.Count >= 4, "four summaries").ConfigureAwait(false);
                    Check.Equal(1L, metrics.Sum("switchboard_hook_invocations_total", "outcome", "pass", "hook", "request_body"), "one pass");
                    Check.Equal(2L, metrics.Sum("switchboard_hook_invocations_total", "outcome", "reject", "hook", "request_body"), "two rejects");
                    Check.Equal(1L, metrics.Sum("switchboard_hook_errors_total", "reason", "invalid_length", "hook", "request_body"), "one invalid_length");
                    Check.Equal(2L, metrics.Sum("switchboard_gateway_rejections_total", "policy", "request_body_rejected"), "two rejections counted");
                    Check.Equal(4, spans.Count("hook request_body"), "one span per body");

                    GatewayRequestSummary[] all = summaries.ToArray();
                    GatewayRequestSummary passed = all.Single(x => x.Path == "/upload/t-pass");
                    Check.True(passed.ErrorCategory == null, "pass has no error category");
                    Check.Equal((long?)(3 * MiB), passed.RequestBodyBytesForwarded, "pass forwarded everything");
                    GatewayRequestSummary rejected = all.Single(x => x.Path == "/upload/t-rej");
                    Check.Equal("request_body_rejected", rejected.ErrorCategory, "reject category");
                    Check.Equal(ResponseSourceEnum.Hook, rejected.ResponseSource, "response source Hook");
                    Check.True(rejected.RequestBodyBytesForwarded >= 0 && rejected.RequestBodyBytesForwarded < 4 * MiB, "part of the body forwarded (" + rejected.RequestBodyBytesForwarded + ")");
                    GatewayRequestSummary invalid = all.Single(x => x.Path == "/upload/t-len");
                    Check.Equal("hook_error", invalid.ErrorCategory, "error category");
                    GatewayRequestSummary small = all.Single(x => x.Path == "/upload/t-small");
                    Check.Equal((long?)0, small.RequestBodyBytesForwarded, "refused before the origin was contacted");
                    Check.Equal(403, small.StatusCode, "status");
                }),

                Rig(s, "BufferedOverBudget", "With a hook buffer budget too small for the filtered output of a body in memory, the request is answered 503 with Retry-After before any origin is contacted",
                    (settings, ep) => settings.HookBuffers.MaxTotalBytes = 64 * KiB,
                    async rig =>
                    {
                        rig.Filter = (c, inner) => new PassFilter(inner);
                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/upload/budget")) { Content = new PatternContent(512 * KiB, false) };
                        using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
                        Check.Equal(503, (int)resp.StatusCode, "503");
                        Check.Equal("1", Header(resp, "Retry-After"), "Retry-After");
                        Check.Equal(0, rig.O1.RequestCount, "no origin contacted");
                        await rig.WaitZeroAsync("after the refusal").ConfigureAwait(false);
                    }),

                Rig(s, "EarlyOriginResponse", "An origin that answers 413 before reading the body, then a rejection: the client gets the filter's response or the origin's complete one, never a success, and the origin never reads a complete body", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 1 * MiB);
                    List<int> seen = new List<int>();
                    for (int i = 0; i < 5; i++)
                    {
                        (int status, _) = await UploadAsync(rig, "/early/413-" + i, 8 * MiB, false).ConfigureAwait(false);
                        seen.Add(status);
                    }
                    Check.True(seen.All(x => x == 403 || x == 413), "403 or 413 (" + String.Join(",", seen) + ")");
                    Check.Equal(0, rig.Early!.CompletedBodies, "no complete body at the origin");
                }, earlyOrigin: true),

                Rig(s, "ResponseAlreadyRelaying", "A filter that fails after the origin's response started relaying closes the client connection; the client never sees a clean end", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 2 * MiB);
                    Exception? error = null;
                    string text = "";
                    try
                    {
                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/early/stream")) { Content = new PatternContent(8 * MiB, true) };
                        using HttpResponseMessage resp = await _Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "the origin's status went out first");
                        text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        error = e;
                    }
                    Check.True(error != null, "the client saw a broken response (read " + text.Length + " chars)");
                    Check.Equal(0, rig.Early!.CompletedBodies, "no complete body at the origin");
                }, earlyOrigin: true),

                Rig(s, "History", "History records a rejected upload with the filter's status and the error message, and no captured body for a streamed upload",
                    (settings, ep) => { settings.RequestHistory.Enable = true; ep.CaptureRequestBody = true; },
                    async rig =>
                    {
                        rig.Filter = (c, inner) => new RejectAfterFilter(inner, 1 * MiB);
                        RawResult r = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/h-streamed", 4 * MiB, false).ConfigureAwait(false);
                        Check.Equal(403, r.Status, "streamed rejected (" + r.Note + ")");
                        rig.Filter = (c, inner) => new RejectAfterFilter(inner, 0);
                        (int status, _) = await UploadAsync(rig, "/upload/h-small", 1000, false).ConfigureAwait(false);
                        Check.Equal(403, status, "small rejected");
                        Check.True(await HistoryService(rig.Harness).FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        List<RequestHistory> rows = (await rig.Daemon.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { EndpointIdentifier = "rbf" }).ConfigureAwait(false)).Objects;
                        RequestHistory streamed = rows.Single(x => x.RequestPath == "/upload/h-streamed");
                        Check.Equal(403, streamed.StatusCode, "status");
                        Check.Equal("Request body rejected by filter", streamed.ErrorMessage, "error message");
                        Check.True(streamed.RequestBody == null, "no captured body for a streamed upload");
                        RequestHistory small = rows.Single(x => x.RequestPath == "/upload/h-small");
                        Check.Equal(403, small.StatusCode, "small status");
                        Check.Equal("Request body rejected by filter", small.ErrorMessage, "small error message");
                    }),

                Rig(s, "FilterReservationOverBudget", "With a small hook buffer budget, TryReserveBuffer returns null past it and the refusal is counted with kind request_filter",
                    (settings, ep) => settings.HookBuffers.MaxTotalBytes = 64 * KiB,
                    async rig =>
                    {
                        using MetricSink metrics = new MetricSink();
                        bool? granted = null;
                        rig.Filter = (c, inner) =>
                        {
                            IDisposable? lease = c.TryReserveBuffer(1 * MiB);
                            granted = lease != null;
                            lease?.Dispose();
                            return new PassFilter(inner);
                        };
                        (int status, _) = await UploadAsync(rig, "/upload/reserve", 3 * MiB, false).ConfigureAwait(false);
                        Check.Equal(200, status, "the filter chose to pass anyway");
                        Check.True(granted == false, "1 MiB of 64 KiB refused");
                        Check.True(metrics.Sum("switchboard_hook_buffer_rejections_total", "kind", "request_filter") >= 1, "counted as request_filter");
                        await rig.WaitZeroAsync("after the run").ConfigureAwait(false);
                    }),

                Rig(s, "Http11ResponseWhileUploading", "Q2: over HTTP/1.1, a client that keeps sending after the rejection still reads the full response before the connection closes (20 runs)", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 256 * KiB);
                    int got = 0;
                    List<string> notes = new List<string>();
                    for (int i = 0; i < 20; i++)
                    {
                        RawResult r = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/q2-" + i, 32 * MiB, false).ConfigureAwait(false);
                        if (r.Status == 403 && r.Body == "<Error>denied</Error>") got++;
                        else notes.Add(r.Status + " " + r.Note);
                    }
                    Check.Equal(20, got, "every client read the response (" + String.Join("; ", notes) + ")");
                }),

                Rig(s, "Http11WriteAllThenRead", "Q2: an HTTP/1.1 client that writes its whole body before reading (HttpClient) gets the response: the gateway reads and discards the rest of a refused body (bounded) before answering (10 runs)", null, async rig =>
                {
                    rig.Filter = (c, inner) => new RejectAfterFilter(inner, 1 * MiB);
                    for (int i = 0; i < 10; i++)
                    {
                        (int status, string text) = await UploadAsync(rig, "/upload/q2w-" + i, 16 * MiB, i % 2 == 1).ConfigureAwait(false);
                        Check.Equal(403, status, "run " + i);
                        Check.Equal("<Error>denied</Error>", text, "body, run " + i);
                    }
                    await Task.Delay(300).ConfigureAwait(false);
                    Check.Equal(0, rig.O1.CompletedUploads, "the origin never got a complete body");
                }),

                Rig(s, "DelegateRejectionHttp11", "7.3.1: over HTTP/1.1, a rejection thrown from the filter delegate, on a body in memory and on a streamed body (Content-Length and chunked), gives the client the rejection's status, headers, and body; telemetry and history record a rejection, not a filter error",
                    (settings, ep) => { settings.RequestHistory.Enable = true; ep.CaptureRequestBody = true; },
                    async rig =>
                    {
                        using MetricSink metrics = new MetricSink();
                        using SpanSink spans = new SpanSink();
                        ConcurrentQueue<GatewayRequestSummary> summaries = new ConcurrentQueue<GatewayRequestSummary>();
                        rig.Callbacks.RequestCompleted = summaries.Enqueue;
                        rig.Filter = (c, inner) => throw DelegateRejection();

                        RawResult small = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/d-small", 4096, false).ConfigureAwait(false);
                        CheckDelegateRejection(small, "in memory");
                        Check.Equal(0, rig.O1.RequestCount, "a body in memory: the origin received nothing");

                        RawResult streamed = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/d-streamed", 4 * MiB, false).ConfigureAwait(false);
                        CheckDelegateRejection(streamed, "streamed");
                        RawResult chunked = await RawUploadAsync(rig.Harness.ProxyPort, "/upload/d-chunked", 4 * MiB, true).ConfigureAwait(false);
                        CheckDelegateRejection(chunked, "streamed, chunked");
                        await Task.Delay(300).ConfigureAwait(false);
                        Check.Equal(0, rig.O1.CompletedUploads, "the origin never got a complete body");
                        Check.Equal(0L, rig.O1.UploadBytesReceived, "the origin got no body bytes");

                        await WaitForAsync(() => summaries.Count >= 3, "three summaries").ConfigureAwait(false);
                        CheckDelegateTelemetry(metrics, spans, summaries.ToArray(), 3);

                        Check.True(await HistoryService(rig.Harness).FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        List<RequestHistory> rows = (await rig.Daemon.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { EndpointIdentifier = "rbf" }).ConfigureAwait(false)).Objects;
                        foreach (string path in new[] { "/upload/d-small", "/upload/d-streamed", "/upload/d-chunked" })
                        {
                            RequestHistory row = rows.Single(x => x.RequestPath == path);
                            Check.Equal(429, row.StatusCode, "history status, " + path);
                            Check.Equal("Request body rejected by filter", row.ErrorMessage, "history error message, " + path);
                        }
                        await rig.WaitZeroAsync("after the rejections").ConfigureAwait(false);
                    }),

                Rig(s, "DelegateRejectionHttp2", "7.3.1: over HTTP/2, a rejection thrown from the filter delegate, on a body in memory and on a streamed body, gives the client the rejection's response; the connection serves another request afterwards; telemetry and history record rejections",
                    (settings, ep) =>
                    {
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        settings.RequestHistory.Enable = true;
                    },
                    async rig =>
                    {
                        using MetricSink metrics = new MetricSink();
                        using SpanSink spans = new SpanSink();
                        ConcurrentQueue<GatewayRequestSummary> summaries = new ConcurrentQueue<GatewayRequestSummary>();
                        rig.Callbacks.RequestCompleted = summaries.Enqueue;
                        rig.Filter = (c, inner) => c.Path.Contains("ok") ? new PassFilter(inner) : throw DelegateRejection();
                        using SocketsHttpHandler handler = new SocketsHttpHandler { MaxConnectionsPerServer = 1 };
                        using HttpClient h2 = new HttpClient(handler) { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(60) };
                        foreach ((string path, long size) in new[] { ("/upload/h2d-small", 4096L), ("/upload/h2d-streamed", 8 * MiB) })
                        {
                            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url(path)) { Content = new PatternContent(size, false), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                            using HttpResponseMessage resp = await h2.SendAsync(req).ConfigureAwait(false);
                            Check.Equal(2, resp.Version.Major, "HTTP/2, " + path);
                            Check.Equal(429, (int)resp.StatusCode, "the rejection's status, " + path);
                            Check.Equal("{\"error\":\"slow down\"}", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "the rejection's body, " + path);
                            Check.Equal("application/json", resp.Content.Headers.ContentType?.MediaType, "the rejection's content type, " + path);
                            Check.Equal("7", Header(resp, "Retry-After"), "the rejection's header, " + path);
                            Check.Equal("delegate", Header(resp, "x-reject-reason"), "the rejection's own header, " + path);
                            Check.True(Header(resp, "x-sb-request-id") != null, "decorated with x-sb-request-id, " + path);
                        }
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url("/upload/h2d-ok")) { Content = new PatternContent(2 * MiB, false), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact })
                        {
                            using HttpResponseMessage resp = await h2.SendAsync(req).ConfigureAwait(false);
                            Check.Equal(200, (int)resp.StatusCode, "the next request on the connection");
                            Check.Equal("received " + 2 * MiB + " ok", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                        }
                        await Task.Delay(300).ConfigureAwait(false);
                        Check.Equal(1, rig.O1.CompletedUploads, "only the passed body reached the origin whole");

                        await WaitForAsync(() => summaries.Count >= 3, "three summaries").ConfigureAwait(false);
                        CheckDelegateTelemetry(metrics, spans, summaries.Where(x => !x.Path!.Contains("ok")).ToArray(), 2);

                        Check.True(await HistoryService(rig.Harness).FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        List<RequestHistory> rows = (await rig.Daemon.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { EndpointIdentifier = "rbf" }).ConfigureAwait(false)).Objects;
                        foreach (string path in new[] { "/upload/h2d-small", "/upload/h2d-streamed" })
                        {
                            RequestHistory row = rows.Single(x => x.RequestPath == path);
                            Check.Equal(429, row.StatusCode, "history status, " + path);
                            Check.Equal("Request body rejected by filter", row.ErrorMessage, "history error message, " + path);
                        }
                    }),

                Rig(s, "DelegateRejectionOverBudget", "7.3.1: the sample BlobDigestFilter.Create, with a hook buffer budget too small for its buffer, answers its own 503 from the delegate on a body in memory and on a streamed body, the same as a 503 thrown from the first read",
                    (settings, ep) => settings.HookBuffers.MaxTotalBytes = 64 * KiB,   // below the sample's 80 KiB buffer
                    async rig =>
                    {
                        using MetricSink metrics = new MetricSink();
                        foreach (long size in new[] { 4096L, 4 * MiB })
                        {
                            rig.Filter = SampleGateway.BlobDigestFilter.Create;
                            (int status, string text) = await DigestUploadAsync(rig, "/upload/digest-" + size, size).ConfigureAwait(false);
                            Check.Equal(503, status, "the sample's 503 from the delegate, " + size + " bytes");
                            Check.Equal("{\"error\":\"busy, retry\"}", text, "the sample's body, " + size + " bytes");

                            rig.Filter = (c, inner) => new RejectOnFirstReadFilter(inner);
                            (int readStatus, string readText) = await DigestUploadAsync(rig, "/upload/digest-read-" + size, size).ConfigureAwait(false);
                            Check.Equal(readStatus, status, "same status as from the first read, " + size + " bytes");
                            Check.Equal(readText, text, "same body as from the first read, " + size + " bytes");
                        }
                        Check.Equal(4L, metrics.Sum("switchboard_hook_invocations_total", "outcome", "reject", "hook", "request_body"), "four rejects");
                        Check.Equal(0L, metrics.Sum("switchboard_hook_errors_total", "hook", "request_body"), "no filter error");
                        Check.Equal(0, rig.O1.CompletedUploads, "no complete body at the origin");
                        await rig.WaitZeroAsync("after the refusals").ConfigureAwait(false);
                    })
            });
        }

        // 7.3.1: the rejection the delegate tests throw from the delegate itself.
        private static GatewayRequestBodyRejectedException DelegateRejection()
        {
            return new GatewayRequestBodyRejectedException(429, "application/json", "{\"error\":\"slow down\"}", PolicyTestKit.Nvc("Retry-After", "7", "x-reject-reason", "delegate"));
        }

        private static void CheckDelegateRejection(RawResult r, string what)
        {
            Check.Equal(429, r.Status, "the rejection's status, " + what + " (" + r.Note + ")");
            Check.Equal("{\"error\":\"slow down\"}", r.Body, "the rejection's body, " + what);
            Check.Equal("application/json", r.Header("Content-Type"), "the rejection's content type, " + what);
            Check.Equal("7", r.Header("Retry-After"), "the rejection's header, " + what);
            Check.Equal("delegate", r.Header("x-reject-reason"), "the rejection's own header, " + what);
            Check.True(r.Header("x-sb-request-id") != null, "decorated with x-sb-request-id, " + what);
        }

        private static void CheckDelegateTelemetry(MetricSink metrics, SpanSink spans, GatewayRequestSummary[] rejected, int count)
        {
            Check.Equal((long)count, metrics.Sum("switchboard_hook_invocations_total", "outcome", "reject", "hook", "request_body"), "rejects");
            Check.Equal(0L, metrics.Sum("switchboard_hook_invocations_total", "outcome", "error", "hook", "request_body"), "no filter errors");
            Check.Equal(0L, metrics.Sum("switchboard_hook_errors_total", "hook", "request_body"), "no error reasons");
            Check.Equal((long)count, metrics.Sum("switchboard_gateway_rejections_total", "policy", "request_body_rejected"), "rejections counted with policy request_body_rejected");
            Check.Equal(0L, metrics.Sum("switchboard_gateway_rejections_total", "policy", "hook_error"), "no hook_error rejections");
            Check.True(spans.Count("hook request_body") >= count, "one span per body");
            Check.Equal(count, rejected.Length, "one summary per rejected body");
            foreach (GatewayRequestSummary x in rejected)
            {
                Check.Equal(429, x.StatusCode, "summary status, " + x.Path);
                Check.Equal("request_body_rejected", x.ErrorCategory, "summary category, " + x.Path);
                Check.Equal(ResponseSourceEnum.Hook, x.ResponseSource, "response source Hook, " + x.Path);
                Check.Equal((long?)0, x.RequestBodyBytesForwarded, "nothing forwarded, " + x.Path);
            }
        }

        private static async Task<(int, string)> DigestUploadAsync(FilterRig rig, string path, long size)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, rig.Harness.Url(path)) { Content = new PatternContent(size, false) };
            req.Headers.TryAddWithoutValidation(SampleGateway.BlobDigestFilter.DigestHeader, new string('0', 64));
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        #endregion

        #region Rig

        private sealed class FilterRig : IDisposable
        {
            public ProxyHarness Harness = null!;
            public LargeBodyOrigin O1 = null!;
            public LargeBodyOrigin? O2;
            public LargeBodyOrigin? Failing;
            public H2cUploadOrigin? H2;
            public EarlyOrigin? Early;
            public GatewayRequestBodyFilterModeEnum Mode = GatewayRequestBodyFilterModeEnum.Inspect;
            public Func<GatewayRequestBodyContext, Stream, Stream> Filter = (c, s) => s;
            public bool SawBuffered;
            public long SawLength = -2;
            private int _FilterCalls;

            public int FilterCalls => Volatile.Read(ref _FilterCalls);

            public SwitchboardDaemon Daemon => Harness.Daemon!;

            public SwitchboardCallbacks Callbacks => Daemon.Callbacks;

            public HookBufferBudget Budget => Daemon.HookBufferBudget!;

            public void Register()
            {
                Callbacks.DecisionHandlers[Handler] = (c, t) =>
                {
                    GatewayDecision d = GatewayDecision.Continue();
                    d.RequestBodyFilterMode = Mode;
                    d.State = "state-for-" + c.Path;
                    return Task.FromResult(d);
                };
                Callbacks.RequestBodyFilters[Handler] = (c, inner) =>
                {
                    Interlocked.Increment(ref _FilterCalls);
                    return Filter(c, inner);
                };
            }

            public async Task WaitZeroAsync(string what)
            {
                await WaitForAsync(() => Budget.ReservedBytes == 0, "hook buffers back to zero " + what + " (now " + Budget.ReservedBytes + ")").ConfigureAwait(false);
            }

            public void Dispose()
            {
                Harness?.Dispose();
                O1?.Dispose();
                O2?.Dispose();
                Failing?.Dispose();
                H2?.Dispose();
                Early?.Dispose();
            }
        }

        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<SwitchboardSettings, ApiEndpoint>? configure,
            Func<FilterRig, Task> body,
            bool twoOrigins = false,
            bool h2Origin = false,
            bool failingFirst = false,
            bool earlyOrigin = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                FilterRig rig = new FilterRig();
                try
                {
                    rig.O1 = new LargeBodyOrigin("rbf-o1");
                    if (twoOrigins)
                    {
                        rig.O2 = new LargeBodyOrigin("rbf-o2");
                        rig.Failing = new LargeBodyOrigin("rbf-fail", 503, 10);
                    }
                    if (h2Origin) rig.H2 = new H2cUploadOrigin();
                    if (earlyOrigin) rig.Early = new EarlyOrigin();
                    rig.Harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("rbf", rig.O1.Name, "/ws/{*rest}");
                        foreach (string method in new[] { "PUT", "POST" })
                            V6IntKit.Routes(ep, method, "/upload/{*rest}", "/echo/{*rest}", "/other/{*rest}", "/grpc/{*rest}", "/h2/{*rest}");
                        ep.Hooks.DecisionHandler = Handler;
                        ep.Hooks.RequestBodyFilter = true;
                        ep.MaxRequestBodySize = 0;
                        ep.TimeoutMs = 300000;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        settings.Origins.Add(OriginFor(rig.O1.Name, rig.O1.Port));
                        if (twoOrigins)
                        {
                            settings.Origins.Add(OriginFor(rig.O2!.Name, rig.O2.Port));
                            settings.Origins.Add(OriginFor(rig.Failing!.Name, rig.Failing.Port));
                            ep.OriginServerEntries = new List<OriginBinding>
                            {
                                new OriginBinding(failingFirst ? rig.Failing.Name : rig.O1.Name) { Priority = 0 },
                                new OriginBinding(rig.O2.Name) { Priority = 1 }
                            };
                        }
                        if (h2Origin)
                        {
                            OriginServer h2 = OriginFor("rbf-h2", rig.H2!.Port);
                            h2.Connection.Protocol = OriginProtocolEnum.Http2;
                            settings.Origins.Add(h2);
                            ApiEndpoint h2ep = V6IntKit.Endpoint("rbf-h2", "rbf-h2");
                            V6IntKit.Routes(h2ep, "PUT", "/h2/{*rest}");
                            V6IntKit.Routes(h2ep, "POST", "/h2/{*rest}");
                            h2ep.Hooks.DecisionHandler = Handler;
                            h2ep.Hooks.RequestBodyFilter = true;
                            h2ep.MaxRequestBodySize = 0;
                            ep.Unauthenticated.ParameterizedUrls["PUT"].Remove("/h2/{*rest}");
                            ep.Unauthenticated.ParameterizedUrls["POST"].Remove("/h2/{*rest}");
                            settings.Endpoints.Add(h2ep);
                        }
                        if (earlyOrigin)
                        {
                            settings.Origins.Add(OriginFor("rbf-early", rig.Early!.Port));
                            ApiEndpoint early = V6IntKit.Endpoint("rbf-early", "rbf-early");
                            V6IntKit.Routes(early, "PUT", "/early/{*rest}");
                            early.Hooks.DecisionHandler = Handler;
                            early.Hooks.RequestBodyFilter = true;
                            early.MaxRequestBodySize = 0;
                            settings.Endpoints.Insert(0, early);
                        }
                        configure?.Invoke(settings, ep);
                    });
                    await rig.Harness.StartAsync(ct).ConfigureAwait(false);
                    rig.Register();
                    try
                    {
                        await body(rig).ConfigureAwait(false);
                    }
                    catch (HttpRequestException e)
                    {
                        throw new InvalidOperationException(AllMessages(e), e);
                    }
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

        #endregion

        #region Helpers

        private static RequestBodyFilterRun NewRun(GatewayRequestBodyFilterModeEnum mode, Func<GatewayRequestBodyContext, Stream, Stream> filter, HookBufferBudget? budget = null)
        {
            RequestBodyFilterPlan plan = new RequestBodyFilterPlan { Mode = mode, Filter = filter, HandlerKey = Handler };
            return new RequestBodyFilterRun(plan, budget ?? new HookBufferBudget(0), "unit", default, r => new GatewayRequestBodyContext(r.Reserve) { Mode = mode });
        }

        private static async Task<(byte[] Sent, Exception? Error, RequestBodyFilterRun Run, ClientBodyContent Content)> SerializeAsync(
            byte[] body,
            GatewayRequestBodyFilterModeEnum mode,
            Func<GatewayRequestBodyContext, Stream, Stream> filter,
            long knownLength = -1)
        {
            ClientBodyContent content = new ClientBodyContent(ChunkReader(body, 7000), 0, mode == GatewayRequestBodyFilterModeEnum.Transform ? -1 : knownLength);
            RequestBodyFilterRun run = NewRun(mode, filter);
            content.Filter = run;
            MemoryStream sink = new MemoryStream();
            Exception? error = await CopyAsync(content, sink).ConfigureAwait(false);
            return (sink.ToArray(), error, run, content);
        }

        private static async Task<Exception?> CopyAsync(HttpContent content, Stream sink)
        {
            try
            {
                await content.CopyToAsync(sink).ConfigureAwait(false);
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        private static Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> ChunkReader(byte[] body, int chunk)
        {
            int offset = 0;
            return t =>
            {
                if (offset >= body.Length) return Task.FromResult<(byte[]?, bool)>((null, true));
                int len = Math.Min(chunk, body.Length - offset);
                byte[] data = body.AsSpan(offset, len).ToArray();
                offset += len;
                return Task.FromResult<(byte[]?, bool)>((data, false));
            };
        }

        private static IEnumerable<Exception> Chain(Exception e)
        {
            for (Exception? x = e; x != null; x = x.InnerException) yield return x;
        }

        private static string AllMessages(Exception e)
        {
            return String.Join(" | ", Chain(e).Select(x => x.Message));
        }

        private static byte[] Pattern(int size)
        {
            byte[] data = new byte[size];
            LargeBodyOrigin.FillPattern(data, size, 0);
            return data;
        }

        private static async Task<(int, string)> UploadAsync(FilterRig rig, string path, long size, bool chunked, HttpMethod? method = null)
        {
            using HttpRequestMessage req = new HttpRequestMessage(method ?? HttpMethod.Put, rig.Harness.Url(path)) { Content = new PatternContent(size, chunked) };
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return String.Join(",", content);
            return null;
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

        private static async Task WritePatternAsync(Stream stream, long offset, long count)
        {
            byte[] buffer = new byte[65536];
            long written = 0;
            while (written < count)
            {
                int len = (int)Math.Min(buffer.Length, count - written);
                LargeBodyOrigin.FillPattern(buffer, len, offset + written);
                await stream.WriteAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                written += len;
            }
            await stream.FlushAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Upload over a raw HTTP/1.1 socket, writing the whole body (Content-Length or chunked) while reading the response
        /// at the same time, so a response sent mid-upload is seen as the client sees it.
        /// </summary>
        private static async Task<RawResult> RawUploadAsync(int port, string path, long size, bool chunked)
        {
            RawResult result = new RawResult();
            using TcpClient client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            string head = "PUT " + path + " HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/octet-stream\r\n"
                + (chunked ? "Transfer-Encoding: chunked\r\n" : "Content-Length: " + size + "\r\n") + "\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);

            Task writer = Task.Run(async () =>
            {
                try
                {
                    byte[] buffer = new byte[65536];
                    long written = 0;
                    while (written < size)
                    {
                        int len = (int)Math.Min(buffer.Length, size - written);
                        LargeBodyOrigin.FillPattern(buffer, len, written);
                        if (chunked) await stream.WriteAsync(Encoding.ASCII.GetBytes(len.ToString("x", CultureInfo.InvariantCulture) + "\r\n")).ConfigureAwait(false);
                        await stream.WriteAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                        if (chunked) await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n")).ConfigureAwait(false);
                        written += len;
                    }
                    if (chunked) await stream.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n")).ConfigureAwait(false);
                    result.WroteAll = true;
                }
                catch (Exception e)
                {
                    result.WriteError = e.GetType().Name;
                }
            });

            using CancellationTokenSource cts = new CancellationTokenSource(30000);
            MemoryStream all = new MemoryStream();
            byte[] read = new byte[65536];
            int headEnd = -1;
            long contentLength = -1;
            try
            {
                while (true)
                {
                    int n = await stream.ReadAsync(read, cts.Token).ConfigureAwait(false);
                    if (n <= 0) break;
                    all.Write(read, 0, n);
                    if (headEnd < 0)
                    {
                        string text = Encoding.ASCII.GetString(all.GetBuffer(), 0, (int)all.Length);
                        int idx = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (idx < 0) continue;
                        headEnd = idx + 4;
                        string[] lines = text.Substring(0, idx).Split("\r\n");
                        result.Status = Int32.Parse(lines[0].Split(' ')[1], CultureInfo.InvariantCulture);
                        foreach (string line in lines.Skip(1))
                        {
                            int colon = line.IndexOf(':');
                            if (colon > 0) result.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                        }
                        if (result.Headers.TryGetValue("Content-Length", out string? cl)) contentLength = Int64.Parse(cl, CultureInfo.InvariantCulture);
                    }
                    if (contentLength >= 0 && all.Length - headEnd >= contentLength) break;
                }
            }
            catch (Exception e)
            {
                result.ReadError = e.GetType().Name;
            }

            if (headEnd >= 0)
            {
                long bodyLength = all.Length - headEnd;
                if (contentLength >= 0) bodyLength = Math.Min(bodyLength, contentLength);
                result.Body = Encoding.UTF8.GetString(all.GetBuffer(), headEnd, (int)bodyLength);
            }
            client.Close();
            await Task.WhenAny(writer, Task.Delay(5000)).ConfigureAwait(false);
            result.Note = "wrote all " + result.WroteAll + ", write error " + (result.WriteError ?? "none") + ", read error " + (result.ReadError ?? "none");
            return result;
        }

        private sealed class RawResult
        {
            public int Status;
            public string Body = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool WroteAll;
            public string? WriteError;
            public string? ReadError;
            public string Note = "";

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? v) ? v : null;
            }
        }

        #endregion

        #region Filters

        private sealed class PassFilter : GatewayRequestBodyFilterStream
        {
            public PassFilter(Stream inner) : base(inner)
            {
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return Inner.ReadAsync(buffer, cancellationToken);
            }
        }

        private sealed class RejectAfterFilter : GatewayRequestBodyFilterStream
        {
            private readonly long _After;
            private long _Seen;

            public RejectAfterFilter(Stream inner, long after) : base(inner)
            {
                _After = after;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_Seen >= _After)
                    throw new GatewayRequestBodyRejectedException(403, "application/xml", "<Error>denied</Error>", PolicyTestKit.Nvc("x-reject-reason", "sig"));
                int n = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                _Seen += n;
                return n;
            }
        }

        private sealed class HoldTailFilter : GatewayRequestBodyFilterStream
        {
            private readonly int _Tail;
            private readonly bool _RejectAtEnd;
            private byte[] _Held = Array.Empty<byte>();
            private bool _Ended;
            private int _ReleaseOffset;

            public HoldTailFilter(Stream inner, int tail, bool rejectAtEnd) : base(inner)
            {
                _Tail = tail;
                _RejectAtEnd = rejectAtEnd;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                while (true)
                {
                    if (_Ended)
                    {
                        int left = _Held.Length - _ReleaseOffset;
                        if (left <= 0) return 0;
                        int take = Math.Min(left, buffer.Length);
                        _Held.AsMemory(_ReleaseOffset, take).CopyTo(buffer);
                        _ReleaseOffset += take;
                        return take;
                    }

                    if (_Held.Length > _Tail)
                    {
                        int releasable = Math.Min(_Held.Length - _Tail, buffer.Length);
                        _Held.AsMemory(0, releasable).CopyTo(buffer);
                        _Held = _Held.AsSpan(releasable).ToArray();
                        return releasable;
                    }

                    byte[] read = new byte[65536];
                    int n = await Inner.ReadAsync(read, cancellationToken).ConfigureAwait(false);
                    if (n == 0)
                    {
                        if (_RejectAtEnd) throw new GatewayRequestBodyRejectedException(400, "text/plain", "checksum mismatch");
                        _Ended = true;
                        continue;
                    }
                    byte[] merged = new byte[_Held.Length + n];
                    _Held.CopyTo(merged, 0);
                    Array.Copy(read, 0, merged, _Held.Length, n);
                    _Held = merged;
                }
            }
        }

        private sealed class ExtraByteFilter : GatewayRequestBodyFilterStream
        {
            private bool _Done;

            public ExtraByteFilter(Stream inner) : base(inner)
            {
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int n = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (n == 0 && !_Done && buffer.Length > 0)
                {
                    _Done = true;
                    buffer.Span[0] = 0x42;
                    return 1;
                }
                return n;
            }
        }

        private sealed class TruncateFilter : GatewayRequestBodyFilterStream
        {
            private long _Left;

            public TruncateFilter(Stream inner, long keep) : base(inner)
            {
                _Left = keep;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_Left <= 0) return 0;
                int n = await Inner.ReadAsync(buffer.Slice(0, (int)Math.Min(buffer.Length, _Left)), cancellationToken).ConfigureAwait(false);
                _Left -= n;
                return n;
            }
        }

        private sealed class ThrowFilter : GatewayRequestBodyFilterStream
        {
            public ThrowFilter(Stream inner) : base(inner)
            {
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                throw new InvalidOperationException("secret");
            }
        }

        // 7.3.1: the sample BlobDigestFilter's 503, thrown from the first read instead of from the delegate.
        private sealed class RejectOnFirstReadFilter : GatewayRequestBodyFilterStream
        {
            public RejectOnFirstReadFilter(Stream inner) : base(inner)
            {
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                throw new GatewayRequestBodyRejectedException(503, "application/json", "{\"error\":\"busy, retry\"}");
            }
        }

        private sealed class WrapErrorsFilter : GatewayRequestBodyFilterStream
        {
            public WrapErrorsFilter(Stream inner) : base(inner)
            {
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                try
                {
                    return await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    throw new InvalidOperationException("wrapped", e);
                }
            }
        }

        private sealed class HalveFilter : GatewayRequestBodyFilterStream
        {
            public HalveFilter(Stream inner) : base(inner)
            {
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                byte[] temp = new byte[Math.Max(2, buffer.Length)];
                int n = await Inner.ReadAsync(temp, cancellationToken).ConfigureAwait(false);
                int outCount = 0;
                for (int i = 0; i < n; i += 2) buffer.Span[outCount++] = temp[i];
                if (n > 0 && outCount == 0) return await ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                return outCount;
            }
        }

        private sealed class DoubleFilter : GatewayRequestBodyFilterStream
        {
            public DoubleFilter(Stream inner) : base(inner)
            {
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                byte[] temp = new byte[Math.Max(1, buffer.Length / 2)];
                int n = await Inner.ReadAsync(temp, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < n; i++)
                {
                    buffer.Span[2 * i] = temp[i];
                    buffer.Span[2 * i + 1] = temp[i];
                }
                return 2 * n;
            }
        }

        private sealed class UpperFilter : GatewayRequestBodyFilterStream
        {
            public UpperFilter(Stream inner) : base(inner)
            {
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int n = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                Span<byte> span = buffer.Span;
                for (int i = 0; i < n; i++)
                {
                    if (span[i] >= (byte)'a' && span[i] <= (byte)'z') span[i] = (byte)(span[i] - 32);
                }
                return n;
            }
        }

        private sealed class CaptureFilter : GatewayRequestBodyFilterStream
        {
            private readonly MemoryStream _Seen = new MemoryStream();
            private readonly Action<byte[]> _Done;

            public CaptureFilter(Stream inner, Action<byte[]> done) : base(inner)
            {
                _Done = done;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int n = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (n == 0) _Done(_Seen.ToArray());
                else _Seen.Write(buffer.Span.Slice(0, n));
                return n;
            }
        }

        #endregion

        #region Test-Infrastructure

        /// <summary>
        /// Request content that writes the <see cref="LargeBodyOrigin"/> pattern without holding it in memory.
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
        /// An HTTP/2 cleartext origin (Watson, streamed request bodies) that reads each upload to its end and answers
        /// <c>received {n} complete</c>; <see cref="Completed"/> counts bodies that ended cleanly with their declared length.
        /// </summary>
        private sealed class H2cUploadOrigin : IDisposable
        {
            private readonly WatsonWebserver.Webserver _Server;
            private int _Completed;

            public H2cUploadOrigin()
            {
                Port = TestPorts.Next();
                WatsonWebserver.Core.WebserverSettings settings = new WatsonWebserver.Core.WebserverSettings { Hostname = "127.0.0.1", Port = Port };
                settings.Protocols.EnableHttp2 = true;
                settings.Protocols.EnableHttp2Cleartext = true;
                settings.Protocols.StreamRequestBodies = true;
                _Server = new WatsonWebserver.Webserver(settings, HandleAsync);
                _Server.Start();
            }

            public int Port { get; }

            public int Completed => Volatile.Read(ref _Completed);

            public void Dispose()
            {
                try
                {
                    _Server.Stop();
                }
                catch (Exception)
                {
                }
                _Server.Dispose();
            }

            private async Task HandleAsync(WatsonWebserver.Core.HttpContextBase ctx)
            {
                if (ctx.Request.Url.RawWithoutQuery == "/")
                {
                    await ctx.Response.Send("ok").ConfigureAwait(false);
                    return;
                }
                long declared = Int64.TryParse(ctx.Request.Headers.Get("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out long cl) ? cl : -1;
                long received = 0;
                bool clean = true;
                try
                {
                    byte[] buffer = new byte[65536];
                    while (true)
                    {
                        int n = await ctx.Request.Data.ReadAsync(buffer, ctx.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        received += n;
                    }
                }
                catch (Exception)
                {
                    clean = false;
                }
                if (clean && (declared < 0 || received == declared)) Interlocked.Increment(ref _Completed);
                try
                {
                    await ctx.Response.Send("received " + received + (clean ? " complete" : " incomplete")).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>
        /// A raw HTTP/1.1 origin that answers before reading the body: <c>/early/413*</c> with a complete 413, anything else
        /// with a 200 whose chunked body starts at once and ends only after the request body ended. It then reads the body
        /// to its end; <see cref="CompletedBodies"/> counts bodies that ended cleanly.
        /// </summary>
        private sealed class EarlyOrigin : IDisposable
        {
            private readonly TcpListener _Listener;
            private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
            private int _Completed;

            public EarlyOrigin()
            {
                _Listener = new TcpListener(IPAddress.Loopback, 0);
                _Listener.Start();
                Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptLoopAsync);
            }

            public int Port { get; }

            public int CompletedBodies => Volatile.Read(ref _Completed);

            public void Dispose()
            {
                _Stop.Cancel();
                _Listener.Stop();
            }

            private async Task AcceptLoopAsync()
            {
                while (!_Stop.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await _Listener.AcceptTcpClientAsync(_Stop.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    _ = Task.Run(() => ServeAsync(client));
                }
            }

            private async Task ServeAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        NetworkStream stream = client.GetStream();
                        while (true)
                        {
                            (string? head, byte[] rest) = await ReadHeadAsync(stream).ConfigureAwait(false);
                            if (head == null) return;
                            string[] lines = head.Split("\r\n");
                            string path = lines[0].Split(' ')[1];
                            bool chunked = lines.Any(l => l.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) && l.Contains("chunked", StringComparison.OrdinalIgnoreCase));
                            string? clLine = lines.FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                            long length = clLine != null ? Int64.Parse(clLine.Substring(15).Trim(), CultureInfo.InvariantCulture) : 0;
                            if (path == "/")
                            {
                                await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok").ConfigureAwait(false);
                                continue;
                            }
                            if (path.StartsWith("/early/413", StringComparison.Ordinal))
                            {
                                await WriteAsync(stream, "HTTP/1.1 413 Payload Too Large\r\nContent-Length: 9\r\nConnection: close\r\n\r\ntoo large").ConfigureAwait(false);
                                if (await ReadBodyAsync(stream, rest, chunked, length).ConfigureAwait(false)) Interlocked.Increment(ref _Completed);
                                return;
                            }
                            await WriteAsync(stream, "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n5\r\nhello\r\n").ConfigureAwait(false);
                            bool complete = await ReadBodyAsync(stream, rest, chunked, length).ConfigureAwait(false);
                            if (complete) Interlocked.Increment(ref _Completed);
                            await WriteAsync(stream, "4\r\ndone\r\n0\r\n\r\n").ConfigureAwait(false);
                            return;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            private static async Task WriteAsync(NetworkStream stream, string text)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(text);
                await stream.WriteAsync(bytes).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }

            private static async Task<(string?, byte[])> ReadHeadAsync(NetworkStream stream)
            {
                MemoryStream buffer = new MemoryStream();
                byte[] one = new byte[4096];
                while (true)
                {
                    int n = await stream.ReadAsync(one).ConfigureAwait(false);
                    if (n <= 0) return (null, Array.Empty<byte>());
                    buffer.Write(one, 0, n);
                    byte[] all = buffer.ToArray();
                    int idx = IndexOf(all, Encoding.ASCII.GetBytes("\r\n\r\n"));
                    if (idx >= 0) return (Encoding.ASCII.GetString(all, 0, idx), all.AsSpan(idx + 4).ToArray());
                }
            }

            // Reads the rest of the body; true when it ended cleanly (the declared length, or the terminal chunk).
            private static async Task<bool> ReadBodyAsync(NetworkStream stream, byte[] already, bool chunked, long length)
            {
                MemoryStream tail = new MemoryStream();
                tail.Write(already);
                long total = already.Length;
                byte[] buffer = new byte[65536];
                byte[] end = Encoding.ASCII.GetBytes("\r\n0\r\n\r\n");
                while (true)
                {
                    if (!chunked && total >= length) return true;
                    if (chunked && tail.Length >= end.Length)
                    {
                        byte[] last = tail.ToArray();
                        if (last.AsSpan(last.Length - end.Length).SequenceEqual(end)) return true;
                        if (last.Length > 64) { tail.SetLength(0); tail.Write(last, last.Length - 64, 64); }
                    }
                    int n;
                    try
                    {
                        n = await stream.ReadAsync(buffer).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                    if (n <= 0) return false;
                    total += n;
                    tail.Write(buffer, 0, n);
                }
            }

            private static int IndexOf(byte[] data, byte[] pattern)
            {
                for (int i = 0; i + pattern.Length <= data.Length; i++)
                {
                    if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
                }
                return -1;
            }
        }

        private static RequestHistoryCaptureService HistoryService(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(h.Daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        // Sums long measurements of the Switchboard meter by instrument name and labels while alive.
        private sealed class MetricSink : IDisposable
        {
            private readonly MeterListener _Listener = new MeterListener();
            private readonly ConcurrentQueue<(string Name, long Value, Dictionary<string, string> Labels)> _Seen = new ConcurrentQueue<(string, long, Dictionary<string, string>)>();

            public MetricSink()
            {
                _Listener.InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.Meter.Name) listener.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, object?> tag in tags) labels[tag.Key] = tag.Value?.ToString() ?? "";
                    _Seen.Enqueue((instrument.Name, value, labels));
                });
                _Listener.Start();
            }

            public long Sum(string name, params string[] pairs)
            {
                return _Seen.Where(e => e.Name == name && Matches(e.Labels, pairs)).Sum(e => e.Value);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }

            private static bool Matches(Dictionary<string, string> labels, string[] pairs)
            {
                for (int i = 0; i + 1 < pairs.Length; i += 2)
                {
                    if (!labels.TryGetValue(pairs[i], out string? v) || v != pairs[i + 1]) return false;
                }
                return true;
            }
        }

        // Counts finished Switchboard spans by name while alive.
        private sealed class SpanSink : IDisposable
        {
            private readonly ActivityListener _Listener;
            private readonly ConcurrentQueue<string> _Names = new ConcurrentQueue<string>();

            public SpanSink()
            {
                _Listener = new ActivityListener
                {
                    ShouldListenTo = source => source.Name == SwitchboardTelemetry.ActivitySource.Name,
                    Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
                    ActivityStopped = activity => _Names.Enqueue(activity.DisplayName)
                };
                ActivitySource.AddActivityListener(_Listener);
            }

            public int Count(string name)
            {
                return _Names.Count(n => n == name);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        #endregion
    }
}
