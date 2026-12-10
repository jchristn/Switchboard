#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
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
    /// v7.2.0 plan item SB-2: the response mode chosen by content type (<see cref="GatewayResponseModeEnum.ByContentType"/>,
    /// <see cref="GatewayResponseModeRule"/>, <c>Hooks.ResponseModeRules</c>), the chunk transform
    /// (<see cref="GatewayResponseModeEnum.Stream"/>, <see cref="SwitchboardCallbacks.TransformChunk"/>,
    /// <see cref="SwitchboardCallbacks.ChunkTransforms"/>), events and chunks emitted by a transform, the end-of-stream
    /// call, the stream item limit, <see cref="UnbufferableResponseEnum.Stream"/>, and
    /// <see cref="GatewayDecision.BufferUnknownLength"/>.
    /// </summary>
    public static class V72ResponseModeSuites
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

        private const string UnitSuiteId = "V72Unit_ResponseMode";
        private const string IntSuiteId = "V72Int_ResponseMode";
        private const string Handler = "rm";
        private const string EndpointId = "rm";
        private const string AdminToken = "sbadmin";

        private static readonly HttpClient _Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(120) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "RuleMatching", "Rules ignore parameters and case, match type/* and */*, a missing Content-Type matches only */*, and the first match wins", () =>
                {
                    GatewayResponseModeRule json = new GatewayResponseModeRule("application/json", GatewayResponseModeEnum.Buffered);
                    Check.True(json.Matches("application/json; charset=utf-8"), "parameters ignored");
                    Check.True(json.Matches("Application/JSON"), "case ignored");
                    Check.True(json.Matches("  application/json  ;charset=x"), "white space around the media type ignored");
                    Check.False(json.Matches("application/jsonx"), "exact type only");
                    Check.False(json.Matches(null), "no Content-Type");
                    Check.False(json.Matches(""), "empty Content-Type");

                    GatewayResponseModeRule text = new GatewayResponseModeRule("text/*", GatewayResponseModeEnum.Stream);
                    Check.True(text.Matches("text/event-stream"), "type wildcard");
                    Check.True(text.Matches("TEXT/plain; charset=utf-8"), "type wildcard, case and parameters");
                    Check.False(text.Matches("textual/plain"), "type wildcard needs the whole type");
                    Check.False(text.Matches(null), "type wildcard does not match a missing type");

                    GatewayResponseModeRule any = new GatewayResponseModeRule();
                    Check.Equal("*/*", any.ContentType, "default content type");
                    Check.Equal(GatewayResponseModeEnum.Buffered, any.Mode, "default mode");
                    Check.True(any.Matches(null), "*/* matches a response without Content-Type");
                    Check.True(any.Matches("image/png"), "*/* matches anything");

                    List<GatewayResponseModeRule> rules = new List<GatewayResponseModeRule>
                    {
                        new GatewayResponseModeRule("text/event-stream", GatewayResponseModeEnum.EventStream),
                        new GatewayResponseModeRule("text/*", GatewayResponseModeEnum.Stream),
                        new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.HeadersOnly)
                    };
                    Check.Equal(GatewayResponseModeEnum.EventStream, GatewayResponseModeRule.FirstMatch(rules, "text/event-stream")!.Mode, "first match wins over a later wildcard");
                    Check.Equal(GatewayResponseModeEnum.Stream, GatewayResponseModeRule.FirstMatch(rules, "text/csv")!.Mode, "second rule");
                    Check.Equal(GatewayResponseModeEnum.HeadersOnly, GatewayResponseModeRule.FirstMatch(rules, null)!.Mode, "missing type reaches */*");
                    Check.True(GatewayResponseModeRule.FirstMatch(rules.Take(2), "application/json") == null, "no match");
                    Check.True(GatewayResponseModeRule.FirstMatch(null, "application/json") == null, "no rules");
                }),

                PolicyTestKit.Case(s, "Defaults", "Defaults() is a new list: event streams to EventStream, NDJSON to Stream, everything else to Buffered", () =>
                {
                    List<GatewayResponseModeRule> d = GatewayResponseModeRule.Defaults();
                    Check.Equal(3, d.Count, "three rules");
                    Check.Equal("text/event-stream", d[0].ContentType, "rule 1 type");
                    Check.Equal(GatewayResponseModeEnum.EventStream, d[0].Mode, "rule 1 mode");
                    Check.Equal("application/x-ndjson", d[1].ContentType, "rule 2 type");
                    Check.Equal(GatewayResponseModeEnum.Stream, d[1].Mode, "rule 2 mode");
                    Check.Equal("*/*", d[2].ContentType, "rule 3 type");
                    Check.Equal(GatewayResponseModeEnum.Buffered, d[2].Mode, "rule 3 mode");
                    d.Clear();
                    Check.Equal(3, GatewayResponseModeRule.Defaults().Count, "each call returns a new list");
                    Check.Equal(0, GatewayResponseModeRule.Validate(GatewayResponseModeRule.Defaults(), "x").Count, "defaults are valid");
                }),

                PolicyTestKit.Case(s, "MembersAndEnums", "New members default to 7.1.0 behavior; enum values are appended; StreamItemLimitBytes clamps; telemetry names are fixed", () =>
                {
                    GatewayDecision d = GatewayDecision.Continue();
                    Check.Equal(GatewayResponseModeEnum.None, d.ResponseMode, "ResponseMode None");
                    Check.True(d.ResponseModeRules == null, "no rules");
                    Check.True(d.StreamItemLimitBytes == null, "no item limit");
                    Check.Equal(GatewayChunkFramingEnum.Raw, d.ChunkFraming, "Raw framing");
                    Check.False(d.NotifyStreamEnd, "no end call");
                    Check.False(d.BufferUnknownLength, "no unknown-length buffering");
                    d.StreamItemLimitBytes = 1;
                    Check.Equal(1024L, d.StreamItemLimitBytes, "clamped to 1 KiB");
                    d.StreamItemLimitBytes = Int64.MaxValue;
                    Check.Equal(GatewayDecision.MaxResponseBufferLimitBytes, d.StreamItemLimitBytes, "clamped to the maximum");
                    d.StreamItemLimitBytes = null;
                    Check.True(d.StreamItemLimitBytes == null, "null restores the default");

                    Check.Equal(3, (int)GatewayResponseModeEnum.EventStream, "EventStream keeps its value");
                    Check.Equal(4, (int)GatewayResponseModeEnum.Stream, "Stream appended");
                    Check.Equal(5, (int)GatewayResponseModeEnum.ByContentType, "ByContentType appended");
                    Check.Equal(1, (int)UnbufferableResponseEnum.Fail502, "Fail502 keeps its value");
                    Check.Equal(2, (int)UnbufferableResponseEnum.Stream, "Stream appended");

                    EndpointHooksPolicy hooks = new EndpointHooksPolicy();
                    Check.Equal(0, hooks.ResponseModeRules.Count, "endpoint rules empty");
                    hooks.ResponseModeRules = null!;
                    Check.True(hooks.ResponseModeRules != null, "null sets an empty list");

                    SwitchboardCallbacks cb = new SwitchboardCallbacks();
                    Check.True(cb.TransformChunk == null, "no chunk transform");
                    Check.Equal(0, cb.ChunkTransforms.Count, "ChunkTransforms empty");
                    Check.True(cb.ChunkTransforms is ConcurrentDictionary<string, Func<GatewayResponseChunkContext, CancellationToken, Task>>, "concurrent");
                    Check.False(cb.ChunkTransforms.Comparer().Equals("a", "A"), "ordinal keys");

                    Check.Equal("chunk", HookTelemetry.HookName.Chunk, "hook name");
                    Check.Equal("item_too_large", HookTelemetry.Reason.ItemTooLarge, "reason");
                    Check.Equal("event_too_large", HookTelemetry.Reason.EventTooLarge, "events keep their reason");

                    string json = JsonSerializer.Serialize(new GatewayResponseModeRule("text/*", GatewayResponseModeEnum.Stream));
                    Check.Contains(json, "\"Mode\":\"Stream\"", "mode serializes as a string");
                    GatewayDecision parsed = JsonSerializer.Deserialize<GatewayDecision>("{\"ResponseMode\":\"ByContentType\",\"ChunkFraming\":\"Lines\",\"ResponseModeRules\":[{\"ContentType\":\"application/json\",\"Mode\":\"Buffered\"}]}")!;
                    Check.Equal(GatewayResponseModeEnum.ByContentType, parsed.ResponseMode, "decision mode from JSON");
                    Check.Equal(GatewayChunkFramingEnum.Lines, parsed.ChunkFraming, "framing from JSON");
                    Check.Equal("application/json", parsed.ResponseModeRules![0].ContentType, "rule from JSON");
                }),

                PolicyTestKit.Case(s, "KeyedChunkTransform", "ChunkTransforms resolves like the other registries: keyed entry, else TransformChunk, else nothing", () =>
                {
                    SwitchboardCallbacks cb = new SwitchboardCallbacks();
                    Func<GatewayResponseChunkContext, CancellationToken, Task> single = (c, t) => Task.CompletedTask;
                    Func<GatewayResponseChunkContext, CancellationToken, Task> keyed = (c, t) => Task.CompletedTask;
                    Check.True(cb.ResolveChunkTransform(Handler) == null, "nothing");
                    cb.TransformChunk = single;
                    Check.True(ReferenceEquals(single, cb.ResolveChunkTransform(Handler)), "single");
                    cb.ChunkTransforms[Handler] = keyed;
                    Check.True(ReferenceEquals(keyed, cb.ResolveChunkTransform(Handler)), "keyed wins");
                    Check.True(ReferenceEquals(single, cb.ResolveChunkTransform("other")), "other key falls back");
                    cb.ChunkTransforms[Handler] = null!;
                    Check.True(ReferenceEquals(single, cb.ResolveChunkTransform(Handler)), "null entry falls back");
                }),

                PolicyTestKit.Case(s, "Validation", "None or ByContentType in a rule, 33 rules, a malformed type, or a null rule make the decision invalid; the endpoint reports InvalidResponseModeRule", () =>
                {
                    GatewayDecision ok = GatewayDecision.Continue();
                    ok.ResponseMode = GatewayResponseModeEnum.ByContentType;
                    ok.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("text/*", GatewayResponseModeEnum.Stream), new GatewayResponseModeRule("application/vnd.api+json", GatewayResponseModeEnum.HeadersOnly) };
                    Check.Equal(0, ok.Validate().Count, "valid rules");

                    foreach (GatewayResponseModeEnum bad in new[] { GatewayResponseModeEnum.None, GatewayResponseModeEnum.ByContentType, (GatewayResponseModeEnum)99 })
                    {
                        GatewayDecision d = GatewayDecision.Continue();
                        d.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("*/*", bad) };
                        Check.Equal(1, d.Validate().Count, "mode " + bad + " is invalid");
                        Check.Contains(d.Validate()[0], "ResponseModeRules rule 1", "the message names the rule");
                    }

                    foreach (string malformed in new[] { "json", "application/", "/json", "*/json", "a/b/c", "application/json; charset=utf-8", "text/*x", "te xt/plain", "", "*" })
                    {
                        GatewayDecision d = GatewayDecision.Continue();
                        d.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule(malformed, GatewayResponseModeEnum.Buffered) };
                        Check.Equal(1, d.Validate().Count, "'" + malformed + "' is malformed");
                    }
                    GatewayDecision nullType = GatewayDecision.Continue();
                    nullType.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule { ContentType = null! } };
                    Check.Equal(1, nullType.Validate().Count, "a null type is malformed");
                    GatewayDecision nullRule = GatewayDecision.Continue();
                    nullRule.ResponseModeRules = new List<GatewayResponseModeRule> { null! };
                    Check.Equal(1, nullRule.Validate().Count, "a null rule is invalid");

                    GatewayDecision many = GatewayDecision.Continue();
                    many.ResponseModeRules = Enumerable.Range(0, 33).Select(i => new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.Buffered)).ToList();
                    Check.Equal(1, many.Validate().Count, "33 rules are too many");
                    many.ResponseModeRules.RemoveAt(0);
                    Check.Equal(0, many.Validate().Count, "32 rules are allowed");

                    GatewayDecision framing = GatewayDecision.Continue();
                    framing.ChunkFraming = (GatewayChunkFramingEnum)7;
                    Check.Equal(1, framing.Validate().Count, "an undefined framing is invalid");

                    ApiEndpointConfig ep = new ApiEndpointConfig("e1");
                    ep.Hooks.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("application/json", GatewayResponseModeEnum.None), new GatewayResponseModeRule("text", GatewayResponseModeEnum.Stream) };
                    List<string> policyErrors = PolicyValidator.ValidateHooks(ep.Hooks);
                    Check.Equal(2, policyErrors.Count, "two problems");
                    Check.True(policyErrors.All(e => e.StartsWith(PolicyValidator.ResponseModeRulesField, StringComparison.Ordinal)), "messages start with the field");

                    List<ConfigurationIssue> issues = ConfigurationValidator.Validate(
                        new List<ApiEndpointConfig> { ep },
                        new List<OriginServerConfig> { new OriginServerConfig("o1") { Hostname = "127.0.0.1", Port = 1 } },
                        new List<EndpointRoute> { new EndpointRoute("e1", "GET", "/x") },
                        new List<EndpointOriginMapping> { new EndpointOriginMapping("e1", "o1") },
                        new List<TcpEndpointConfig>(),
                        null,
                        null);
                    List<ConfigurationIssue> ruleIssues = issues.Where(i => i.Code == "InvalidResponseModeRule").ToList();
                    Check.Equal(2, ruleIssues.Count, "InvalidResponseModeRule per problem");
                    Check.True(ruleIssues.All(i => !i.IsWarning && i.Endpoint == "e1"), "errors on the endpoint");
                    Check.False(issues.Any(i => i.Code == "InvalidEndpointPolicy"), "not reported as InvalidEndpointPolicy too");

                    ep.Hooks.ResponseModeRules = Enumerable.Range(0, 33).Select(i => new GatewayResponseModeRule()).ToList();
                    Check.Equal(1, PolicyValidator.ValidateHooks(ep.Hooks).Count, "33 endpoint rules");
                }),

                PolicyTestKit.Case(s, "Persistence", "Hooks.ResponseModeRules survives the policy JSON the database stores and the clone every reload makes", () =>
                {
                    EndpointHooksPolicy hooks = new EndpointHooksPolicy { DecisionHandler = "k" };
                    hooks.ResponseModeRules.Add(new GatewayResponseModeRule("text/event-stream", GatewayResponseModeEnum.EventStream));
                    hooks.ResponseModeRules.Add(new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.HeadersOnly));
                    string json = PolicyCloner.Serialize(hooks)!;
                    Check.Contains(json, "ResponseModeRules", "stored");
                    EndpointHooksPolicy back = PolicyCloner.Clone(hooks)!;
                    Check.Equal(2, back.ResponseModeRules.Count, "two rules back");
                    Check.Equal("text/event-stream", back.ResponseModeRules[0].ContentType, "type");
                    Check.Equal(GatewayResponseModeEnum.HeadersOnly, back.ResponseModeRules[1].Mode, "mode");
                    EndpointHooksPolicy old = JsonSerializer.Deserialize<EndpointHooksPolicy>("{\"DecisionHandler\":\"k\"}", PolicyCloner.JsonOptions)!;
                    Check.Equal(0, old.ResponseModeRules.Count, "a 7.1.0 record reads as no rules");
                }),

                PolicyTestKit.Case(s, "PlanResolve", "The plan resolves the effective mode when headers arrive: no body is HeadersOnly, ByContentType takes the first matching rule, no match is HeadersOnly; identity is asked for every reading mode", () =>
                {
                    ResponseTransformPlan plan = new ResponseTransformPlan { Mode = GatewayResponseModeEnum.ByContentType, Rules = GatewayResponseModeRule.Defaults() };
                    Check.Equal(GatewayResponseModeEnum.Buffered, plan.Resolve(true, "application/json"), "json");
                    Check.Equal(GatewayResponseModeEnum.EventStream, plan.Resolve(true, "text/event-stream; charset=utf-8"), "events");
                    Check.Equal(GatewayResponseModeEnum.Stream, plan.Resolve(true, "application/x-ndjson"), "ndjson");
                    Check.True(plan.StreamsBody(true), "a Stream body is read as it arrives");
                    Check.Equal(GatewayResponseModeEnum.HeadersOnly, plan.Resolve(false, "application/x-ndjson"), "no body");
                    Check.False(plan.StreamsBody(false), "nothing to stream");
                    ResponseTransformPlan narrow = new ResponseTransformPlan { Mode = GatewayResponseModeEnum.ByContentType, Rules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("application/json", GatewayResponseModeEnum.Buffered) } };
                    Check.Equal(GatewayResponseModeEnum.HeadersOnly, narrow.Resolve(true, "text/plain"), "no match");
                    ResponseTransformPlan fixedMode = new ResponseTransformPlan { Mode = GatewayResponseModeEnum.Buffered, BufferUnknownLength = true };
                    Check.Equal(GatewayResponseModeEnum.Buffered, fixedMode.Resolve(true, "text/event-stream"), "other modes keep their value");
                    Check.True(fixedMode.BuffersUnknownLength(true, false), "unknown length buffered");
                    Check.False(fixedMode.BuffersUnknownLength(true, true), "never an event stream");

                    foreach (GatewayResponseModeEnum m in new[] { GatewayResponseModeEnum.Buffered, GatewayResponseModeEnum.EventStream, GatewayResponseModeEnum.Stream, GatewayResponseModeEnum.ByContentType })
                        Check.True(new ResponseTransformPlan { Mode = m }.WantsIdentity, m + " asks for identity");
                    Check.False(new ResponseTransformPlan { Mode = GatewayResponseModeEnum.HeadersOnly }.WantsIdentity, "HeadersOnly does not");
                }),

                PolicyTestKit.Case(s, "LinesEverySplit", "Lines framing yields the same lines for every split point of a 3-line sample (CR LF and LF), byte by byte, and with a final line without LF", () =>
                {
                    byte[] sample = Encoding.ASCII.GetBytes("{\"a\":1}\r\n{\"b\":2}\n{\"c\":3}");
                    List<string> expected = new List<string> { "{\"a\":1}\r\n", "{\"b\":2}\n", "{\"c\":3}" };
                    for (int split = 0; split <= sample.Length; split++)
                    {
                        Check.Equal(String.Join("|", expected), String.Join("|", Lines(sample, new[] { split, sample.Length - split }, 1024)), "split at " + split);
                        for (int second = split; second <= sample.Length; second++)
                            Check.Equal(String.Join("|", expected), String.Join("|", Lines(sample, new[] { split, second - split, sample.Length - second }, 1024)), "split at " + split + " and " + second);
                    }
                    Check.Equal(String.Join("|", expected), String.Join("|", Lines(sample, Enumerable.Repeat(1, sample.Length).ToArray(), 1024)), "byte by byte");

                    byte[] ending = Encoding.ASCII.GetBytes("x\ny\n");
                    Check.Equal("x\n|y\n", String.Join("|", Lines(ending, new[] { ending.Length }, 1024)), "a body ending in LF has no empty final line");
                    byte[] blank = Encoding.ASCII.GetBytes("\n\r\nz");
                    Check.Equal("\n|\r\n|z", String.Join("|", Lines(blank, new[] { 1, 1, 1, 1 }, 1024)), "empty lines are lines");
                }),

                PolicyTestKit.Case(s, "LinesLimit", "A line of exactly the limit passes; one byte more sets TooLarge, whole or unfinished, and at the end", () =>
                {
                    byte[] exact = Encoding.ASCII.GetBytes(new string('a', 15) + "\n");
                    Check.Equal(1, Lines(exact, new[] { 7, 9 }, 16).Count, "exactly the limit");
                    StreamLineFramer over = new StreamLineFramer(16);
                    over.Append(Encoding.ASCII.GetBytes(new string('a', 16) + "\n"));
                    Check.False(over.TryRead(out _), "no line");
                    Check.True(over.TooLarge, "too large");
                    StreamLineFramer pending = new StreamLineFramer(16);
                    pending.Append(Encoding.ASCII.GetBytes(new string('a', 17)));
                    Check.False(pending.TryRead(out _), "no line yet");
                    Check.True(pending.TooLarge, "an unfinished line over the limit is too large at once");
                    StreamLineFramer final = new StreamLineFramer(4);
                    final.Append(Encoding.ASCII.GetBytes("ab\ncd"));
                    Check.True(final.TryRead(out byte[]? first) && Encoding.ASCII.GetString(first!) == "ab\n", "first line");
                    Check.False(final.TryRead(out _), "waiting for the rest");
                    final.Complete();
                    Check.True(final.TryRead(out byte[]? last) && Encoding.ASCII.GetString(last!) == "cd", "final line without LF");
                    Check.False(final.TryRead(out _), "nothing left");
                    Check.False(final.TooLarge, "within the limit");
                }),

                PolicyTestKit.Case(s, "EmitOrderingApi", "Contexts keep emitted events and chunks in call order, copy emitted bytes, and an emitted event that fails validation is detectable", () =>
                {
                    GatewayEventStreamContext ev = new GatewayEventStreamContext { Event = GatewayServerSentEvent.Create("x") };
                    ev.EmitBefore(GatewayServerSentEvent.Create("b1"));
                    ev.EmitAfter(GatewayServerSentEvent.Create("a1"));
                    ev.EmitBefore(GatewayServerSentEvent.Create("b2"));
                    ev.EmitAfter(GatewayServerSentEvent.Create("a2"));
                    Check.Equal("b1,b2", String.Join(",", ev.Before!.Select(e => e.Data)), "before in call order");
                    Check.Equal("a1,a2", String.Join(",", ev.After!.Select(e => e.Data)), "after in call order");
                    Check.Throws<ArgumentNullException>(() => ev.EmitBefore(null!), "null event");
                    GatewayServerSentEvent invalid = new GatewayServerSentEvent();
                    invalid.Fields.Add(new GatewayServerSentEventField("da:ta", "x"));
                    Check.True(invalid.Validate().Count > 0, "an invalid emitted event fails validation");

                    byte[] source = Encoding.ASCII.GetBytes("abc");
                    GatewayResponseChunkContext chunk = new GatewayResponseChunkContext { Data = source };
                    chunk.EmitAfter(source);
                    chunk.EmitBefore(Encoding.ASCII.GetBytes("1"));
                    chunk.EmitBefore(Encoding.ASCII.GetBytes("2"));
                    source[0] = (byte)'z';
                    Check.Equal("1,2", String.Join(",", chunk.Before!.Select(m => Encoding.ASCII.GetString(m.Span))), "before in call order");
                    Check.Equal("abc", Encoding.ASCII.GetString(chunk.After![0].Span), "emitted bytes are copied");
                    Check.False(chunk.Replaced, "not replaced");
                    chunk.Drop();
                    Check.True(chunk.Dropped, "dropped");
                    chunk.Replace(Encoding.ASCII.GetBytes("r"));
                    Check.False(chunk.Dropped, "Replace undoes Drop");
                    Check.True(chunk.Replaced, "replaced");
                    chunk.Drop();
                    chunk.Forward();
                    Check.False(chunk.Dropped, "Forward undoes Drop");
                }),

                PolicyTestKit.AsyncCase(s, "UnknownLengthReplay", "A body without a length within the limit is complete; a longer one keeps limit+1 bytes and replays the whole body byte for byte", async () =>
                {
                    byte[] small = Pattern(1000);
                    UnknownLengthBody within = await UnknownLengthBody.ReadAsync(new StreamContent(new MemoryStream(small)), 1000, CancellationToken.None).ConfigureAwait(false);
                    Check.True(within.Complete, "exactly the limit is complete");
                    Check.True(within.Body.SequenceEqual(small), "whole body");

                    byte[] large = Pattern(70000);
                    UnknownLengthBody over = await UnknownLengthBody.ReadAsync(new StreamContent(new TrickleStream(large, 777)), 40000, CancellationToken.None).ConfigureAwait(false);
                    Check.False(over.Complete, "over the limit");
                    Check.Equal(40001, over.Body.Length, "limit plus one byte read");
                    using MemoryStream replayed = new MemoryStream();
                    await over.Replay().CopyToAsync(replayed).ConfigureAwait(false);
                    Check.True(replayed.ToArray().SequenceEqual(large), "replay is byte exact");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.2 response mode by content type and stream transforms (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "ByContentTypeJson", "ByContentType with a fast JSON reply is rewritten as Buffered, with a Content-Length; the resolution is counted",
                    o =>
                    {
                        o.Map("/mcp/fast", ScriptedResponse.Text(200, "application/json; charset=utf-8", "{\"internal\":\"x\",\"n\":1}"));
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.ByContentType);
                        using ModeCounter counter = new ModeCounter();
                        Reply r = await GetAsync(h, "/mcp/fast").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("{\"public\":\"x\",\"n\":1}", r.Text, "renamed");
                        Check.Equal(r.Body.Length.ToString(), r.Header("Content-Length"), "Content-Length of the new body");
                        Check.Equal("identity", o.LastHeader("/mcp/fast", "Accept-Encoding"), "the origin was asked for identity");
                        await WaitForAsync(() => counter.Count("ByContentType", "Buffered") >= 1, "resolution counted").ConfigureAwait(false);
                    }),

                Rig(s, "ByContentTypeSwitchesToEvents", "The same request answered with an event stream that waits, sends keep-alive comments, then the final event: each event is seen, comments pass byte for byte, the final event is rewritten, no 502; Buffered with Fail502 still answers 502",
                    o =>
                    {
                        o.Map("/mcp/slow", ScriptedResponse.EventStream(new[]
                        {
                            Encoding.UTF8.GetBytes(": keep-alive\n\n"),
                            Encoding.UTF8.GetBytes(": keep-alive\r\n\r\n"),
                            Encoding.UTF8.GetBytes("event: message\ndata: {\"internal\":\"done\"}\n\n")
                        }, 400));
                    },
                    async (h, o) =>
                    {
                        ConcurrentQueue<string> seen = new ConcurrentQueue<string>();
                        AssignRenamers(h, seen);
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.ByContentType);
                        using ModeCounter counter = new ModeCounter();
                        Reply r = await GetAsync(h, "/mcp/slow").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status 200, not 502");
                        Check.Equal(": keep-alive\n\n: keep-alive\r\n\r\nevent: message\ndata: {\"public\":\"done\"}\n\n", r.Text, "comments byte for byte, final event rewritten");
                        Check.Equal(3, seen.Count(x => x.StartsWith("event:", StringComparison.Ordinal)), "the event transform saw each event");
                        Check.True(seen.Contains("head:HeadersOnly:EventStream:ByContentType"), "the response transform saw the head");
                        await WaitForAsync(() => counter.Count("ByContentType", "EventStream") >= 1, "resolution counted").ConfigureAwait(false);

                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            d.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
                        });
                        Reply pinned = await GetAsync(h, "/mcp/slow").ConfigureAwait(false);
                        Check.Equal(502, pinned.Status, "7.1.0: Buffered with Fail502 on an event stream is 502");
                    }),

                Rig(s, "EmitAndEndOfStreamEvents", "Events emitted before and after an event arrive in call order, and with NotifyStreamEnd an EmitBefore at the end arrives last, after the origin's events",
                    o =>
                    {
                        o.Map("/events", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: one\n\n"), Encoding.UTF8.GetBytes("data: two\n\n") }, 50));
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        long endSequence = -1;
                        h.Daemon!.Callbacks.EventTransforms[Handler] = (c, t) =>
                        {
                            if (c.IsEndOfStream)
                            {
                                endSequence = c.Sequence;
                                Check.Equal(0, c.Event.Fields.Count, "no fields at the end");
                                Check.Equal(200, c.StatusCode, "status known");
                                c.EmitBefore(GatewayServerSentEvent.Create("{\"answer\":42}", "message", "gw-1"));
                                c.Drop();
                            }
                            else if (c.Event.Data == "two")
                            {
                                c.EmitBefore(GatewayServerSentEvent.Create("b"));
                                c.EmitAfter(GatewayServerSentEvent.Create("a1"));
                                c.EmitAfter(GatewayServerSentEvent.Create("a2"));
                            }
                            return Task.CompletedTask;
                        };
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.NotifyStreamEnd = true;
                        });
                        Reply r = await GetAsync(h, "/events").ConfigureAwait(false);
                        Check.Equal("data: one\n\ndata: b\n\ndata: two\n\ndata: a1\n\ndata: a2\n\nevent: message\nid: gw-1\ndata: {\"answer\":42}\n\n", r.Text, "order");
                        Check.Equal(2L, endSequence, "the end call is one past the last event");

                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.ByContentType);
                        Reply noEnd = await GetAsync(h, "/events").ConfigureAwait(false);
                        Check.False(noEnd.Text.Contains("answer", StringComparison.Ordinal), "no end call without NotifyStreamEnd");
                    }),

                Rig(s, "InvalidEmittedEvent", "An emitted event that fails validation fails the stream: 500 before any byte, a closed connection after",
                    o =>
                    {
                        o.Map("/first", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: bad\n\n") }, 0));
                        o.Map("/later", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: one\n\n"), Encoding.UTF8.GetBytes("data: bad\n\n"), Encoding.UTF8.GetBytes("data: never\n\n") }, 300));
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.EventTransforms[Handler] = (c, t) =>
                        {
                            if (c.Event.Data == "bad")
                            {
                                GatewayServerSentEvent invalid = new GatewayServerSentEvent();
                                invalid.Fields.Add(new GatewayServerSentEventField("x", "line\nbreak"));
                                c.EmitAfter(invalid);
                            }
                            return Task.CompletedTask;
                        };
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.EventStream);
                        using HookErrorCounter errors = new HookErrorCounter(HookTelemetry.HookName.Event);
                        Reply first = await GetAsync(h, "/first").ConfigureAwait(false);
                        Check.Equal(500, first.Status, "500 before any byte");
                        Partial later = await ReadUntilErrorAsync(h, "/later").ConfigureAwait(false);
                        Check.Equal("data: one\n\n", Encoding.UTF8.GetString(later.Body), "the first event arrived");
                        Check.True(later.Error != null, "closed early");
                        await WaitForAsync(() => errors.Count("invalid_response") >= 2, "counted").ConfigureAwait(false);
                    }),

                Rig(s, "NdjsonLines", "Newline-delimited JSON with Lines framing: every line rewritten across awkward chunk boundaries; a 3 MB stream with a 256 KiB item limit arrives whole (SHA-256)",
                    o =>
                    {
                        byte[] small = Encoding.UTF8.GetBytes("{\"internal\":1}\n{\"internal\":2}\r\n{\"other\":3}\n{\"internal\":4}");
                        ScriptedResponse r = new ScriptedResponse { Chunked = true, PieceDelayMs = 20 }.With("Content-Type", "application/x-ndjson");
                        r.Pieces.AddRange(Split(small, 5, 1, 13, 2));
                        o.Map("/small", r);

                        ScriptedResponse big = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/x-ndjson");
                        big.ChunkSource = async write =>
                        {
                            byte[] all = BigNdjson();
                            for (int i = 0; i < all.Length; i += 8000) await write(all.AsSpan(i, Math.Min(8000, all.Length - i)).ToArray()).ConfigureAwait(false);
                        };
                        o.Map("/big", big);
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                            d.StreamItemLimitBytes = 256 * 1024;
                        });
                        Reply small = await GetAsync(h, "/small").ConfigureAwait(false);
                        Check.Equal(200, small.Status, "status");
                        Check.Equal("{\"public\":1}\n{\"public\":2}\r\n{\"other\":3}\n{\"public\":4}", small.Text, "each line rewritten, line endings kept, final line without LF delivered");
                        Check.True(small.Header("Content-Length") == null, "sent chunked, no Content-Length");

                        Reply big = await GetAsync(h, "/big").ConfigureAwait(false);
                        Check.Equal(200, big.Status, "big status");
                        byte[] expected = RenameLines(BigNdjson());
                        Check.True(BigNdjson().Length > 3_000_000, "the stream is over 3 MB");
                        Check.Equal(Sha(expected), Sha(big.Body), "SHA-256 of the transformed stream");
                    }),

                Rig(s, "ChunkVerdicts", "A chunk transform forwards, drops, replaces, and emits around lines; outcomes forward, drop, and transform are counted under hook chunk; NotifyStreamEnd emits a trailer",
                    o =>
                    {
                        ScriptedResponse r = new ScriptedResponse { Chunked = true }.With("Content-Type", "text/plain");
                        r.Pieces.Add(Encoding.UTF8.GetBytes("keep\ndrop\nswap\nwrap\n"));
                        o.Map("/lines", r);
                        o.Map("/known", ScriptedResponse.Text(200, "text/plain", "keep\nswap\n"));
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.ChunkTransforms[Handler] = (c, t) =>
                        {
                            if (c.IsEndOfStream)
                            {
                                c.EmitBefore(Encoding.UTF8.GetBytes("end@" + c.Sequence + "\n"));
                                c.Drop();
                                return Task.CompletedTask;
                            }
                            string line = Encoding.UTF8.GetString(c.Data.Span);
                            if (line == "drop\n") c.Drop();
                            else if (line == "swap\n") c.Replace(Encoding.UTF8.GetBytes("swapped\n"));
                            else if (line == "wrap\n")
                            {
                                c.EmitBefore(Encoding.UTF8.GetBytes("<\n"));
                                c.EmitAfter(Encoding.UTF8.GetBytes(">\n"));
                            }
                            return Task.CompletedTask;
                        };
                        h.Daemon.Callbacks.TransformChunk = (c, t) => throw new InvalidOperationException("the keyed entry wins");
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Stream;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                            d.NotifyStreamEnd = true;
                        });
                        using HookOutcomeCounter outcomes = new HookOutcomeCounter(HookTelemetry.HookName.Chunk);
                        Reply r = await GetAsync(h, "/lines").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("keep\nswapped\n<\nwrap\n>\nend@4\n", r.Text, "verdicts and emitted data in order");
                        await WaitForAsync(() => outcomes.Count("forward") >= 3 && outcomes.Count("drop") >= 1 && outcomes.Count("transform") >= 1, "outcomes counted").ConfigureAwait(false);

                        Reply known = await GetAsync(h, "/known").ConfigureAwait(false);
                        Check.Equal("keep\nswapped\nend@2\n", known.Text, "a body with a Content-Length goes through the chunk transform too");
                        Check.True(known.Header("Content-Length") == null, "and is sent chunked");
                    }),

                Rig(s, "BufferUnknownLength", "A chunked JSON body within the limit is buffered and rewritten; over the limit it is replayed byte for byte through the chunk transform (Stream), unchanged (PassThrough), or answered 502 (Fail502)",
                    o =>
                    {
                        ScriptedResponse small = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/json");
                        small.Pieces.Add(Encoding.UTF8.GetBytes("{\"inter"));
                        small.Pieces.Add(Encoding.UTF8.GetBytes("nal\":"));
                        small.Pieces.Add(Encoding.UTF8.GetBytes("\"v\"}"));
                        o.Map("/small", small);

                        ScriptedResponse big = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/json");
                        big.ChunkSource = async write =>
                        {
                            byte[] all = BigJsonLines();
                            for (int i = 0; i < all.Length; i += 5000) await write(all.AsSpan(i, Math.Min(5000, all.Length - i)).ToArray()).ConfigureAwait(false);
                        };
                        o.Map("/big", big);

                        ScriptedResponse closeEnded = new ScriptedResponse { OmitContentLength = true }.With("Content-Type", "application/json");
                        closeEnded.Pieces.Add(Encoding.UTF8.GetBytes("{\"internal\":\"close\"}"));
                        o.Map("/close", closeEnded);
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        UnbufferableResponseEnum on = UnbufferableResponseEnum.Stream;
                        GatewayChunkFramingEnum framing = GatewayChunkFramingEnum.Lines;
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            d.BufferUnknownLength = true;
                            d.OnUnbufferableResponse = on;
                            d.ChunkFraming = framing;
                        });

                        Reply small = await GetAsync(h, "/small").ConfigureAwait(false);
                        Check.Equal("{\"public\":\"v\"}", small.Text, "buffered and rewritten");
                        Check.Equal(small.Body.Length.ToString(), small.Header("Content-Length"), "sent with a Content-Length");
                        Reply close = await GetAsync(h, "/close").ConfigureAwait(false);
                        Check.Equal("{\"public\":\"close\"}", close.Text, "a body ended by closing the connection is buffered too");

                        byte[] original = BigJsonLines();
                        Check.True(original.Length > 2 * GatewayDecision.DefaultResponseBufferLimitBytes, "over the limit");
                        Reply viaStream = await GetAsync(h, "/big").ConfigureAwait(false);
                        Check.Equal(200, viaStream.Status, "Stream status");
                        Check.Equal(Sha(RenameLines(original)), Sha(viaStream.Body), "every byte in order through the chunk transform (SHA-256)");

                        framing = GatewayChunkFramingEnum.Raw;
                        h.Daemon!.Callbacks.TransformChunk = (c, t) => Task.CompletedTask;
                        h.Daemon.Callbacks.ChunkTransforms.Clear();
                        Reply raw = await GetAsync(h, "/big").ConfigureAwait(false);
                        Check.Equal(Sha(original), Sha(raw.Body), "Raw framing replays the bytes already read and the rest byte for byte");

                        on = UnbufferableResponseEnum.PassThrough;
                        Reply pass = await GetAsync(h, "/big").ConfigureAwait(false);
                        Check.Equal(200, pass.Status, "PassThrough status");
                        Check.Equal(Sha(original), Sha(pass.Body), "PassThrough replays byte for byte (SHA-256)");

                        on = UnbufferableResponseEnum.Fail502;
                        Reply fail = await GetAsync(h, "/big").ConfigureAwait(false);
                        Check.Equal(502, fail.Status, "Fail502 over the limit");
                        Reply stillSmall = await GetAsync(h, "/small").ConfigureAwait(false);
                        Check.Equal(200, stillSmall.Status, "within the limit Fail502 does not apply");

                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            d.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
                        });
                        Check.Equal(502, (await GetAsync(h, "/small").ConfigureAwait(false)).Status, "without BufferUnknownLength a chunked body is unbufferable, as in 7.1.0");
                    }),

                Rig(s, "UnbufferableStream", "OnUnbufferableResponse Stream sends a body over the limit through the chunk transform and an event stream through the event transform; 502 when the delegate is missing",
                    o =>
                    {
                        o.Map("/large", ScriptedResponse.Text(200, "application/json", string.Concat(Enumerable.Range(0, 200).Select(i => "{\"internal\":" + i + "}\n"))));
                        o.Map("/events", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: {\"internal\":1}\n\n") }, 0));
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            d.ResponseBufferLimitBytes = 1024;
                            d.OnUnbufferableResponse = UnbufferableResponseEnum.Stream;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                        });
                        Reply large = await GetAsync(h, "/large").ConfigureAwait(false);
                        Check.Equal(200, large.Status, "status");
                        Check.Equal(string.Concat(Enumerable.Range(0, 200).Select(i => "{\"public\":" + i + "}\n")), large.Text, "streamed through the chunk transform");
                        Reply events = await GetAsync(h, "/events").ConfigureAwait(false);
                        Check.Equal("data: {\"public\":1}\n\n", events.Text, "an event stream goes through the event transform");

                        h.Daemon!.Callbacks.ChunkTransforms.Clear();
                        h.Daemon.Callbacks.TransformChunk = null;
                        Check.Equal(502, (await GetAsync(h, "/large").ConfigureAwait(false)).Status, "no chunk transform: 502");
                    }),

                Rig(s, "ItemOverLimit", "A line over the item limit answers 502 before the first byte and closes the connection after; an emitted item over the limit fails the same way; reason item_too_large",
                    o =>
                    {
                        ScriptedResponse first = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/x-ndjson");
                        first.Pieces.Add(Encoding.UTF8.GetBytes(new string('x', 3000) + "\n"));
                        o.Map("/first", first);
                        ScriptedResponse later = new ScriptedResponse { Chunked = true, PieceDelayMs = 400 }.With("Content-Type", "application/x-ndjson");
                        later.Pieces.Add(Encoding.UTF8.GetBytes("{\"internal\":1}\n"));
                        later.Pieces.Add(Encoding.UTF8.GetBytes(new string('y', 3000) + "\n"));
                        o.Map("/later", later);
                        ScriptedResponse emit = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/x-ndjson");
                        emit.Pieces.Add(Encoding.UTF8.GetBytes("emit\n"));
                        o.Map("/emit", emit);
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.ChunkTransforms[Handler] = (c, t) =>
                        {
                            if (Encoding.UTF8.GetString(c.Data.Span) == "emit\n") c.EmitAfter(new byte[2000]);
                            return Task.CompletedTask;
                        };
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Stream;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                            d.ResponseBufferLimitBytes = 1024 * 1024;
                            d.StreamItemLimitBytes = 1024;
                        });
                        using HookErrorCounter errors = new HookErrorCounter(HookTelemetry.HookName.Chunk);
                        Reply first = await GetAsync(h, "/first").ConfigureAwait(false);
                        Check.Equal(502, first.Status, "502 before any byte");
                        Check.Contains(first.Text, "BadGateway", "error code");
                        Partial later = await ReadUntilErrorAsync(h, "/later").ConfigureAwait(false);
                        Check.Equal("{\"internal\":1}\n", Encoding.UTF8.GetString(later.Body), "the first line arrived");
                        Check.True(later.Error != null, "then the connection closed");
                        Reply emit = await GetAsync(h, "/emit").ConfigureAwait(false);
                        Check.Equal(502, emit.Status, "an emitted item over the limit before any byte");
                        await WaitForAsync(() => errors.Count("item_too_large") >= 3, "item_too_large counted").ConfigureAwait(false);
                    }),

                Rig(s, "ChunkTimeout", "A chunk transform slower than the hook timeout answers 504 before the first byte and closes the connection after",
                    o =>
                    {
                        ScriptedResponse first = new ScriptedResponse { Chunked = true }.With("Content-Type", "text/plain");
                        first.Pieces.Add(Encoding.UTF8.GetBytes("slow\n"));
                        o.Map("/first", first);
                        ScriptedResponse later = new ScriptedResponse { Chunked = true, PieceDelayMs = 400 }.With("Content-Type", "text/plain");
                        later.Pieces.Add(Encoding.UTF8.GetBytes("fast\n"));
                        later.Pieces.Add(Encoding.UTF8.GetBytes("slow\n"));
                        o.Map("/later", later);
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.HookTimeoutMs = 300;
                        h.Daemon.Callbacks.ChunkTransforms[Handler] = async (c, t) =>
                        {
                            if (Encoding.UTF8.GetString(c.Data.Span) == "slow\n") await Task.Delay(15000, t).ConfigureAwait(false);
                        };
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Stream;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                        });
                        using HookErrorCounter errors = new HookErrorCounter(HookTelemetry.HookName.Chunk);
                        Stopwatch sw = Stopwatch.StartNew();
                        Reply first = await GetAsync(h, "/first").ConfigureAwait(false);
                        Check.Equal(504, first.Status, "504 before any byte");
                        Check.True(sw.Elapsed < TimeSpan.FromSeconds(10), "the timeout ended the call");
                        Partial later = await ReadUntilErrorAsync(h, "/later").ConfigureAwait(false);
                        Check.Equal("fast\n", Encoding.UTF8.GetString(later.Body), "the first chunk arrived");
                        Check.True(later.Error != null, "then the connection closed");
                        await WaitForAsync(() => errors.Count("timeout") >= 2, "timeouts counted").ConfigureAwait(false);
                    }),

                Rig(s, "ClientDisconnect", "A client that leaves mid-stream ends the relay: the transform is not called again, a transform waiting on its token is cancelled, and the origin sees the disconnect",
                    o =>
                    {
                        ScriptedResponse r = new ScriptedResponse { Chunked = true }.With("Content-Type", "text/plain");
                        r.ChunkSource = async write =>
                        {
                            Stopwatch sw = Stopwatch.StartNew();
                            try
                            {
                                for (int i = 0; sw.Elapsed < TimeSpan.FromSeconds(40); i++)
                                {
                                    await write(Encoding.UTF8.GetBytes("line " + i + "\n")).ConfigureAwait(false);
                                    await Task.Delay(50).ConfigureAwait(false);
                                }
                            }
                            catch (Exception)
                            {
                                DisconnectProbe.OriginSawDisconnect = true;
                                throw;
                            }
                        };
                        o.Map("/forever", r);
                    },
                    async (h, o) =>
                    {
                        DisconnectProbe.Reset();
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.HookTimeoutMs = 60000;
                        h.Daemon.Callbacks.ChunkTransforms[Handler] = async (c, t) =>
                        {
                            Interlocked.Increment(ref DisconnectProbe.Calls);
                            if (c.Sequence < 3) return;
                            try
                            {
                                // Waits until the token fires: the client left (or the 60 s hook timeout, far beyond the test).
                                await Task.Delay(Timeout.Infinite, t).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                DisconnectProbe.TokenCancelled = true;
                                throw;
                            }
                        };
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.Stream;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                        });

                        HttpResponseMessage resp = await _Http.GetAsync(h.Url("/forever"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        Stream body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        byte[] buffer = new byte[64];
                        int got = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                        Check.True(got > 0, "the first lines arrived");
                        await WaitForAsync(() => Volatile.Read(ref DisconnectProbe.Calls) >= 4, "the transform is waiting on its token").ConfigureAwait(false);
                        resp.Dispose();

                        await WaitForAsync(() => DisconnectProbe.TokenCancelled, "the transform's token is cancelled", 30).ConfigureAwait(false);
                        await WaitForAsync(() => DisconnectProbe.OriginSawDisconnect, "the origin sees the disconnect", 30).ConfigureAwait(false);
                        int calls = Volatile.Read(ref DisconnectProbe.Calls);
                        await Task.Delay(500).ConfigureAwait(false);
                        Check.Equal(calls, Volatile.Read(ref DisconnectProbe.Calls), "no transform call after the client left");
                    }),

                Rig(s, "Backpressure", "The origin offers 64 MiB as fast as it can and the client reads slowly: the origin's bytes written minus the client's bytes received stays under 8 MiB throughout, and every byte arrives",
                    o =>
                    {
                        ScriptedResponse r = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/octet-stream");
                        r.ChunkSource = async write =>
                        {
                            byte[] piece = new byte[64 * 1024];
                            for (long sent = 0; sent < BackpressureProbe.Total; sent += piece.Length)
                            {
                                await write(piece).ConfigureAwait(false);
                                Interlocked.Add(ref BackpressureProbe.Written, piece.Length);
                            }
                        };
                        o.Map("/flood", r);
                    },
                    async (h, o) =>
                    {
                        BackpressureProbe.Reset();
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.ChunkTransforms[Handler] = (c, t) => Task.CompletedTask;
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.Stream);

                        using HttpResponseMessage resp = await _Http.GetAsync(h.Url("/flood"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        using Stream body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        byte[] buffer = new byte[16 * 1024];
                        long received = 0;
                        long worst = 0;
                        Stopwatch slow = Stopwatch.StartNew();
                        while (true)
                        {
                            int read = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                            if (read <= 0) break;
                            received += read;
                            long gap = Interlocked.Read(ref BackpressureProbe.Written) - received;
                            if (gap > worst) worst = gap;
                            // Slow for the first 6 seconds (about 1.6 MiB/s), then as fast as possible.
                            if (slow.Elapsed < TimeSpan.FromSeconds(6)) await Task.Delay(10).ConfigureAwait(false);
                        }
                        Check.Equal(BackpressureProbe.Total, received, "every byte arrived");
                        Check.True(worst < 8L * 1024 * 1024, "the origin stayed within 8 MiB of the client (worst " + worst + " bytes)");
                    }),

                Rig(s, "HeadByContentType", "HEAD on a ByContentType endpoint is HeadersOnly and keeps the origin's Content-Length",
                    o =>
                    {
                        o.Map("/json", ScriptedResponse.Text(200, "application/json", "{\"internal\":\"x\"}"));
                    },
                    async (h, o) =>
                    {
                        ConcurrentQueue<string> seen = new ConcurrentQueue<string>();
                        AssignRenamers(h, seen);
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.ByContentType);
                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Head, h.Url("/json"));
                        using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(16L, resp.Content.Headers.ContentLength ?? -1, "origin Content-Length kept");
                        Check.True(seen.Contains("head:HeadersOnly:None:ByContentType"), "the transform got HeadersOnly with the requested ByContentType");
                    }),

                Rig(s, "GzipEventStream", "A gzip-encoded event stream under ByContentType cannot be parsed: PassThrough relays it untouched, Fail502 and Stream answer 502",
                    o =>
                    {
                        byte[] gz = Gzip("data: {\"internal\":1}\n\n");
                        ScriptedResponse r = new ScriptedResponse { Chunked = true }.With("Content-Type", "text/event-stream").With("Content-Encoding", "gzip");
                        r.Pieces.Add(gz);
                        o.Map("/gz", r);
                    },
                    async (h, o) =>
                    {
                        ConcurrentQueue<string> seen = new ConcurrentQueue<string>();
                        AssignRenamers(h, seen);
                        UnbufferableResponseEnum on = UnbufferableResponseEnum.PassThrough;
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.OnUnbufferableResponse = on;
                        });
                        Reply pass = await GetAsync(h, "/gz").ConfigureAwait(false);
                        Check.Equal(200, pass.Status, "passed through");
                        Check.Equal("data: {\"internal\":1}\n\n", Gunzip(pass.Body), "untouched");
                        Check.False(seen.Any(x => x.StartsWith("event:", StringComparison.Ordinal)), "no event transform");
                        on = UnbufferableResponseEnum.Fail502;
                        Check.Equal(502, (await GetAsync(h, "/gz").ConfigureAwait(false)).Status, "Fail502");
                        on = UnbufferableResponseEnum.Stream;
                        Check.Equal(502, (await GetAsync(h, "/gz").ConfigureAwait(false)).Status, "Stream cannot parse an encoded stream either");
                    }),

                Rig(s, "MissingDelegates", "ByContentType needs every delegate its rules could need, and Stream needs the chunk transform, at decision time: 500 before the origin is contacted",
                    o =>
                    {
                        o.Map("/json", ScriptedResponse.Text(200, "application/json", "{\"internal\":\"x\"}"));
                    },
                    async (h, o) =>
                    {
                        SwitchboardCallbacks cb = h.Daemon!.Callbacks;
                        cb.TransformResponse = RenameResponse(null);
                        cb.TransformEvent = RenameEvent(null);
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.ByContentType);
                        Reply defaults = await GetAsync(h, "/json").ConfigureAwait(false);
                        Check.Equal(500, defaults.Status, "the default rules need the chunk transform");
                        Decide(h, d => d.ResponseMode = GatewayResponseModeEnum.Stream);
                        Check.Equal(500, (await GetAsync(h, "/json").ConfigureAwait(false)).Status, "Stream needs the chunk transform");
                        Check.Equal(0, o.Count("/json"), "the origin was never contacted");

                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("text/event-stream", GatewayResponseModeEnum.EventStream), new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.Buffered) };
                        });
                        Reply own = await GetAsync(h, "/json").ConfigureAwait(false);
                        Check.Equal(200, own.Status, "rules that need only the assigned delegates");
                        Check.Equal("{\"public\":\"x\"}", own.Text, "rewritten");

                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.None) };
                        });
                        Check.Equal(500, (await GetAsync(h, "/json").ConfigureAwait(false)).Status, "an invalid rule fails closed");
                    }),

                Rig(s, "EndpointRules", "A decision without rules uses the endpoint's Hooks.ResponseModeRules; a decision's own rules win",
                    o =>
                    {
                        o.Map("/text", ScriptedResponse.Text(200, "text/plain", "a\nb\n"));
                    },
                    async (h, o) =>
                    {
                        AssignRenamers(h);
                        h.Daemon!.Callbacks.ChunkTransforms[Handler] = (c, t) =>
                        {
                            c.Replace(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(c.Data.Span).ToUpperInvariant()));
                            return Task.CompletedTask;
                        };
                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.ChunkFraming = GatewayChunkFramingEnum.Lines;
                        });
                        Check.Equal("A\nB\n", (await GetAsync(h, "/text").ConfigureAwait(false)).Text, "endpoint rule text/* to Stream");

                        Decide(h, d =>
                        {
                            d.ResponseMode = GatewayResponseModeEnum.ByContentType;
                            d.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.HeadersOnly) };
                        });
                        Check.Equal("a\nb\n", (await GetAsync(h, "/text").ConfigureAwait(false)).Text, "the decision's rules win");
                    },
                    setup: ep =>
                    {
                        ep.Hooks.ResponseModeRules = new List<GatewayResponseModeRule> { new GatewayResponseModeRule("text/*", GatewayResponseModeEnum.Stream), new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.HeadersOnly) };
                    }),

                Rig(s, "ManagementApi", "The management API stores Hooks.ResponseModeRules and returns them; an invalid rule is refused; POST /config/validate reports InvalidResponseModeRule",
                    o => { },
                    async (h, o) =>
                    {
                        string created = "{\"Identifier\":\"rules-ep\",\"Name\":\"rules-ep\",\"Hooks\":{\"ResponseModeRules\":[{\"ContentType\":\"text/event-stream\",\"Mode\":\"EventStream\"},{\"ContentType\":\"*/*\",\"Mode\":\"Buffered\"}]}}";
                        (int status, string body) post = await ManageAsync(h, HttpMethod.Post, "/_sb/v1.0/endpoints", created).ConfigureAwait(false);
                        Check.True(post.status == 200 || post.status == 201, "created (" + post.status + "): " + post.body);
                        (int status, string body) get = await ManageAsync(h, HttpMethod.Get, "/_sb/v1.0/endpoints/rules-ep", null).ConfigureAwait(false);
                        Check.Equal(200, get.status, "read back");
                        Check.Contains(get.body, "\"ResponseModeRules\"", "rules returned");
                        Check.Contains(get.body, "text/event-stream", "rule type returned");
                        Check.Contains(get.body, "\"EventStream\"", "rule mode returned");

                        string bad = "{\"Identifier\":\"rules-bad\",\"Name\":\"rules-bad\",\"Hooks\":{\"ResponseModeRules\":[{\"ContentType\":\"json\",\"Mode\":\"Buffered\"}]}}";
                        (int status, string body) refused = await ManageAsync(h, HttpMethod.Post, "/_sb/v1.0/endpoints", bad).ConfigureAwait(false);
                        Check.Equal(400, refused.status, "a malformed rule is refused");
                        Check.Contains(refused.body, "Hooks.ResponseModeRules", "the message names the field");

                        ConfigValidationRequest request = new ConfigValidationRequest
                        {
                            Origins = new List<OriginServerConfig> { new OriginServerConfig("o1") { Hostname = "127.0.0.1", Port = 1 } },
                            Endpoints = new List<ApiEndpointConfig> { new ApiEndpointConfig("e1") },
                            Routes = new List<EndpointRoute> { new EndpointRoute("e1", "GET", "/x") },
                            Mappings = new List<EndpointOriginMapping> { new EndpointOriginMapping("e1", "o1") }
                        };
                        request.Endpoints[0].Hooks.ResponseModeRules.Add(new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.ByContentType));
                        (int status, string body) validate = await ManageAsync(h, HttpMethod.Post, "/_sb/v1.0/config/validate", JsonSerializer.Serialize(request)).ConfigureAwait(false);
                        Check.Equal(200, validate.status, "validate status");
                        Check.Contains(validate.body, "InvalidResponseModeRule", "code reported");
                    },
                    management: true)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.2 response mode by content type and stream transforms (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        /// <summary>
        /// One <see cref="ScriptedOrigin"/> behind endpoint <c>rm</c> (GET, HEAD, POST on every path) whose decision handler
        /// key is <see cref="Handler"/>. No callbacks are assigned before the body runs.
        /// </summary>
        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<ScriptedOrigin> map,
            Func<ProxyHarness, ScriptedOrigin, Task> body,
            Action<ApiEndpoint>? setup = null,
            bool management = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                ScriptedOrigin origin = new ScriptedOrigin("o1");
                map(origin);
                ProxyHarness? harness = null;
                try
                {
                    harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: management, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint(EndpointId, origin.Name, "/{*rest}");
                        V6IntKit.Routes(ep, "HEAD", "/{*rest}");
                        V6IntKit.Routes(ep, "POST", "/{*rest}");
                        ep.Hooks.DecisionHandler = Handler;
                        setup?.Invoke(ep);
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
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

        private static void Decide(ProxyHarness h, Action<GatewayDecision> shape)
        {
            h.Daemon!.Callbacks.DecisionHandlers[Handler] = (c, t) =>
            {
                GatewayDecision d = GatewayDecision.Continue();
                shape(d);
                return Task.FromResult(d);
            };
        }

        /// <summary>
        /// The JSON-rewriting transforms every case uses: the field <c>internal</c> is renamed <c>public</c> in a buffered
        /// JSON body, in each event's JSON data, and in each JSON line of a streamed body. Calls are recorded in
        /// <paramref name="seen"/> when given.
        /// </summary>
        private static void AssignRenamers(ProxyHarness h, ConcurrentQueue<string>? seen = null)
        {
            SwitchboardCallbacks cb = h.Daemon!.Callbacks;
            cb.ResponseTransforms[Handler] = RenameResponse(seen);
            cb.EventTransforms[Handler] = RenameEvent(seen);
            cb.ChunkTransforms[Handler] = (c, t) =>
            {
                seen?.Enqueue("chunk:" + c.Sequence);
                byte[] data = c.Data.ToArray();
                byte[] renamed = RenameLine(data);
                if (!renamed.AsSpan().SequenceEqual(data)) c.Replace(renamed);
                return Task.CompletedTask;
            };
        }

        private static Func<GatewayResponseContext, CancellationToken, Task> RenameResponse(ConcurrentQueue<string>? seen)
        {
            return (c, t) =>
            {
                seen?.Enqueue("head:" + c.Mode + ":" + c.StreamMode + ":" + c.RequestedMode);
                if (c.Mode == GatewayResponseModeEnum.Buffered && c.Body != null) c.ReplaceBodyText(RenameJson(c.GetBodyText() ?? ""));
                return Task.CompletedTask;
            };
        }

        private static Func<GatewayEventStreamContext, CancellationToken, Task> RenameEvent(ConcurrentQueue<string>? seen)
        {
            return (c, t) =>
            {
                seen?.Enqueue("event:" + c.Sequence);
                if (c.Event.Data != null)
                {
                    string renamed = RenameJson(c.Event.Data);
                    if (renamed != c.Event.Data) c.Event.Data = renamed;
                }
                return Task.CompletedTask;
            };
        }

        /// <summary>
        /// Rename a top-level <c>internal</c> field to <c>public</c>, keeping the order; text that is not a JSON object is
        /// returned unchanged.
        /// </summary>
        private static string RenameJson(string text)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return text;
            }
            if (node is not JsonObject obj || !obj.ContainsKey("internal")) return text;
            JsonObject renamed = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> kvp in obj.ToList())
            {
                obj.Remove(kvp.Key);
                renamed[kvp.Key == "internal" ? "public" : kvp.Key] = kvp.Value;
            }
            return renamed.ToJsonString();
        }

        /// <summary>
        /// Rename in one line, keeping its line ending.
        /// </summary>
        private static byte[] RenameLine(byte[] line)
        {
            string text = Encoding.UTF8.GetString(line);
            string ending = text.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : text.EndsWith("\n", StringComparison.Ordinal) ? "\n" : "";
            string content = text.Substring(0, text.Length - ending.Length);
            string renamed = RenameJson(content);
            return renamed == content ? line : Encoding.UTF8.GetBytes(renamed + ending);
        }

        private static byte[] RenameLines(byte[] body)
        {
            using MemoryStream output = new MemoryStream();
            StreamLineFramer framer = new StreamLineFramer(Int32.MaxValue);
            framer.Append(body);
            framer.Complete();
            while (framer.TryRead(out byte[]? line)) output.Write(RenameLine(line!));
            return output.ToArray();
        }

        /// <summary>
        /// About 3.2 MB of NDJSON: 32 lines of about 100 KB each, under a 256 KiB item limit.
        /// </summary>
        private static byte[] BigNdjson()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 32; i++) sb.Append("{\"internal\":\"").Append(new string((char)('a' + (i % 26)), 100_000)).Append("\",\"i\":").Append(i).Append("}\n");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>
        /// About 3 MiB of JSON lines of varying length (no Content-Length when sent chunked), over the default 1 MiB limit.
        /// </summary>
        private static byte[] BigJsonLines()
        {
            StringBuilder sb = new StringBuilder();
            int i = 0;
            while (sb.Length < 3 * 1024 * 1024)
            {
                sb.Append("{\"internal\":").Append(i).Append(",\"pad\":\"").Append(new string('p', 10 + (i * 37 % 900))).Append("\"}\n");
                i++;
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static List<string> Lines(byte[] data, int[] sizes, long limit)
        {
            StreamLineFramer framer = new StreamLineFramer(limit);
            List<string> lines = new List<string>();
            int offset = 0;
            foreach (int size in sizes)
            {
                framer.Append(new ReadOnlySpan<byte>(data, offset, size));
                offset += size;
                while (framer.TryRead(out byte[]? line)) lines.Add(Encoding.ASCII.GetString(line!));
            }
            framer.Complete();
            while (framer.TryRead(out byte[]? line)) lines.Add(Encoding.ASCII.GetString(line!));
            Check.False(framer.TooLarge, "not too large");
            return lines;
        }

        private static List<byte[]> Split(byte[] data, params int[] sizes)
        {
            List<byte[]> pieces = new List<byte[]>();
            int offset = 0;
            int i = 0;
            while (offset < data.Length)
            {
                int size = Math.Min(sizes[i++ % sizes.Length], data.Length - offset);
                pieces.Add(data.AsSpan(offset, size).ToArray());
                offset += size;
            }
            return pieces;
        }

        private static byte[] Pattern(int length)
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++) data[i] = (byte)((i * 31 + 7) % 251);
            return data;
        }

        private static string Sha(byte[] data)
        {
            return Convert.ToHexString(SHA256.HashData(data));
        }

        private static byte[] Gzip(string text)
        {
            using MemoryStream output = new MemoryStream();
            using (GZipStream gz = new GZipStream(output, CompressionLevel.Fastest, true))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                gz.Write(bytes, 0, bytes.Length);
            }
            return output.ToArray();
        }

        private static string Gunzip(byte[] data)
        {
            using MemoryStream input = new MemoryStream(data);
            using GZipStream gz = new GZipStream(input, CompressionMode.Decompress);
            using MemoryStream output = new MemoryStream();
            gz.CopyTo(output);
            return Encoding.UTF8.GetString(output.ToArray());
        }

        private static async Task<Reply> GetAsync(ProxyHarness h, string path)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url(path));
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            Reply reply = new Reply { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false) };
            foreach (KeyValuePair<string, IEnumerable<string>> header in resp.Headers.Concat(resp.Content.Headers))
                reply.Headers[header.Key] = String.Join(",", header.Value);
            return reply;
        }

        private static async Task<Partial> ReadUntilErrorAsync(ProxyHarness h, string path)
        {
            using HttpResponseMessage resp = await _Http.GetAsync(h.Url(path), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            Check.Equal(200, (int)resp.StatusCode, "stream started");
            using MemoryStream received = new MemoryStream();
            try
            {
                using Stream body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                byte[] buffer = new byte[4096];
                while (true)
                {
                    int read = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read <= 0) break;
                    received.Write(buffer, 0, read);
                }
                return new Partial { Body = received.ToArray() };
            }
            catch (Exception e) when (e is IOException || e is HttpRequestException)
            {
                return new Partial { Body = received.ToArray(), Error = e };
            }
        }

        private static async Task<(int, string)> ManageAsync(ProxyHarness h, HttpMethod method, string path, string? body)
        {
            using HttpRequestMessage req = new HttpRequestMessage(method, h.ManagementUrl(path));
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        private static async Task WaitForAsync(Func<bool> condition, string what, int seconds = 15)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException("Timed out waiting: " + what);
                await Task.Delay(25).ConfigureAwait(false);
            }
        }

        private static IEqualityComparer<string> Comparer(this IDictionary<string, Func<GatewayResponseChunkContext, CancellationToken, Task>> registry)
        {
            return ((ConcurrentDictionary<string, Func<GatewayResponseChunkContext, CancellationToken, Task>>)registry).Comparer;
        }

        private sealed class Reply
        {
            public int Status { get; set; }

            public byte[] Body { get; set; } = Array.Empty<byte>();

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Text => Encoding.UTF8.GetString(Body);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        private sealed class Partial
        {
            public byte[] Body { get; set; } = Array.Empty<byte>();

            public Exception? Error { get; set; }
        }

        private static class DisconnectProbe
        {
            public static int Calls;
            public static volatile bool TokenCancelled;
            public static volatile bool OriginSawDisconnect;

            public static void Reset()
            {
                Calls = 0;
                TokenCancelled = false;
                OriginSawDisconnect = false;
            }
        }

        private static class BackpressureProbe
        {
            public const long Total = 64L * 1024 * 1024;
            public static long Written;

            public static void Reset()
            {
                Interlocked.Exchange(ref Written, 0);
            }
        }

        /// <summary>
        /// A stream that returns at most a given number of bytes per read, with no length.
        /// </summary>
        private sealed class TrickleStream : Stream
        {
            private readonly byte[] _Data;
            private readonly int _Step;
            private int _Offset;

            public TrickleStream(byte[] data, int step)
            {
                _Data = data;
                _Step = step;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = Math.Min(Math.Min(count, _Step), _Data.Length - _Offset);
                Buffer.BlockCopy(_Data, _Offset, buffer, offset, n);
                _Offset += n;
                return n;
            }
        }

        /// <summary>
        /// Counts <c>switchboard_response_mode_resolved_total</c> for endpoint <c>rm</c> by requested and resolved mode.
        /// </summary>
        private sealed class ModeCounter : IDisposable
        {
            private readonly System.Diagnostics.Metrics.MeterListener _Listener = new System.Diagnostics.Metrics.MeterListener();
            private readonly ConcurrentDictionary<string, int> _Counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

            public ModeCounter()
            {
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_response_mode_resolved_total")
                        l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    string? endpoint = null, requested = null, resolved = null;
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (tag.Key == "endpoint") endpoint = tag.Value?.ToString();
                        if (tag.Key == "requested") requested = tag.Value?.ToString();
                        if (tag.Key == "resolved") resolved = tag.Value?.ToString();
                    }
                    if (endpoint == EndpointId) _Counts.AddOrUpdate(requested + "|" + resolved, (int)value, (k, v) => v + (int)value);
                });
                _Listener.Start();
            }

            public int Count(string requested, string resolved)
            {
                return _Counts.TryGetValue(requested + "|" + resolved, out int n) ? n : 0;
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        /// <summary>
        /// Counts one hook's measurements on an instrument by the value of one tag while it exists.
        /// </summary>
        private class HookTagCounter : IDisposable
        {
            private readonly System.Diagnostics.Metrics.MeterListener _Listener = new System.Diagnostics.Metrics.MeterListener();
            private readonly ConcurrentDictionary<string, int> _Counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

            protected HookTagCounter(string hook, string instrumentName, string tagName)
            {
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == instrumentName)
                        l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    string? h = null;
                    string? tagValue = null;
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (tag.Key == "hook") h = tag.Value?.ToString();
                        if (tag.Key == tagName) tagValue = tag.Value?.ToString();
                    }
                    if (h == hook && tagValue != null) _Counts.AddOrUpdate(tagValue, (int)value, (k, v) => v + (int)value);
                });
                _Listener.Start();
            }

            public int Count(string value)
            {
                return _Counts.TryGetValue(value, out int n) ? n : 0;
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        private sealed class HookErrorCounter : HookTagCounter
        {
            public HookErrorCounter(string hook) : base(hook, "switchboard_hook_errors_total", "reason")
            {
            }
        }

        private sealed class HookOutcomeCounter : HookTagCounter
        {
            public HookOutcomeCounter(string hook) : base(hook, "switchboard_hook_invocations_total", "outcome")
            {
            }
        }

        #endregion
    }
}
