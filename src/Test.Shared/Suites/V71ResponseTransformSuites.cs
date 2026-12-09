namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.1.0 plan item E5: the response transform hook (<see cref="SwitchboardCallbacks.TransformResponse"/>,
    /// <see cref="SwitchboardCallbacks.TransformEvent"/>, <see cref="GatewayDecision.ResponseMode"/>).
    /// </summary>
    public static class V71ResponseTransformSuites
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

        private const string UnitSuiteId = "V71Unit_ResponseTransform";
        private const string IntSuiteId = "V71Int_ResponseTransform";
        private const string Handler = "facade";
        private const long MiB = 1024 * 1024;
        private const long GiB = 1024 * MiB;
        private const string Internal = "p-0abc123def456";

        private static readonly HttpClient _Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ParserLineEndings", "The event parser ends lines at CR LF, LF, and CR and returns each event with the blank line that ends it", () =>
                {
                    string stream = "data: a\r\n\r\ndata: b\n\ndata: c\r\rid: 4\r\ndata: d\n\r\n";
                    List<string> blocks = Blocks(Encoding.ASCII.GetBytes(stream), new[] { stream.Length }, 1024);
                    Check.Equal(4, blocks.Count, "four events");
                    Check.Equal("data: a\r\n\r\n", blocks[0], "CR LF");
                    Check.Equal("data: b\n\n", blocks[1], "LF");
                    Check.Equal("data: c\r\r", blocks[2], "CR");
                    Check.Equal("id: 4\r\ndata: d\n\r\n", blocks[3], "mixed endings in one event");
                }),

                PolicyTestKit.Case(s, "ParserEverySplit", "Every split of a stream, and byte-by-byte delivery, yields the same events; a CR at the end of a read waits for a following LF", () =>
                {
                    byte[] stream = SampleStream();
                    List<string> whole = Blocks(stream, new[] { stream.Length }, 4096);
                    Check.Equal(8, whole.Count, "BOM, six events, and a blank line (the unfinished event is dropped)");
                    for (int split = 1; split < stream.Length; split++)
                    {
                        List<string> parts = Blocks(stream, new[] { split, stream.Length - split }, 4096);
                        Check.True(whole.SequenceEqual(parts), "split at " + split);
                    }
                    int[] ones = Enumerable.Repeat(1, stream.Length).ToArray();
                    Check.True(whole.SequenceEqual(Blocks(stream, ones, 4096)), "byte by byte");
                    List<string> cr = Blocks(Encoding.ASCII.GetBytes("data: a\r\n\r\n"), new[] { 8, 3 }, 4096);
                    Check.Equal(1, cr.Count, "CR then LF in the next read is one line ending");
                    Check.Equal("data: a\r\n\r\n", cr[0], "whole event");
                }),

                PolicyTestKit.Case(s, "ParserBomAndEnd", "A leading byte order mark is its own block, an unfinished event at the end is dropped, and a CR at the very end ends its line", () =>
                {
                    byte[] bom = new byte[] { 0xEF, 0xBB, 0xBF };
                    byte[] text = Encoding.ASCII.GetBytes("data: x\n\ndata: unfinished\n");
                    List<string> blocks = Blocks(bom.Concat(text).ToArray(), new[] { 1, 1, 1, text.Length }, 1024);
                    Check.Equal(2, blocks.Count, "BOM and one event");
                    Check.Equal("﻿", blocks[0], "BOM");
                    Check.Equal("data: x\n\n", blocks[1], "the unfinished event is dropped");
                    List<string> crEnd = Blocks(Encoding.ASCII.GetBytes("data: y\r\r"), new[] { 9 }, 1024);
                    Check.Equal(1, crEnd.Count, "CR at the end of the stream ends the event");
                }),

                PolicyTestKit.Case(s, "ParserLimit", "An event of exactly the limit passes; one byte more sets TooLarge, whether it arrives whole or unfinished", () =>
                {
                    string ok = "data: " + new string('a', 1024 - 8) + "\n\n";
                    Check.Equal(1024, ok.Length, "test event is the limit");
                    Check.Equal(1, Blocks(Encoding.ASCII.GetBytes(ok), new[] { ok.Length }, 1024).Count, "at the limit");

                    ServerSentEventParser whole = new ServerSentEventParser(1023);
                    whole.Append(Encoding.ASCII.GetBytes(ok));
                    Check.False(whole.TryRead(out byte[]? _, out bool _), "no block");
                    Check.True(whole.TooLarge, "a complete event over the limit");

                    ServerSentEventParser partial = new ServerSentEventParser(1024);
                    partial.Append(Encoding.ASCII.GetBytes("data: " + new string('b', 1100)));
                    Check.False(partial.TryRead(out byte[]? _, out bool _), "no block");
                    Check.True(partial.TooLarge, "an unfinished event over the limit");
                }),

                PolicyTestKit.Case(s, "EventModel", "A parsed event exposes its fields; unchanged events and lines keep their bytes; changed lines use the event's line ending", () =>
                {
                    string raw = "id:1\r\nevent: x\r\ndata: a\r\ndata: b\r\n: note\r\nretry: 10\r\n\r\n";
                    GatewayServerSentEvent ev = GatewayServerSentEvent.Parse(Encoding.UTF8.GetBytes(raw));
                    Check.Equal("1", ev.Id, "id without a space");
                    Check.Equal("x", ev.EventType, "event");
                    Check.Equal("a\nb", ev.Data, "data lines joined");
                    Check.Equal("note", ev.Comments.Single(), "comment");
                    Check.Equal("10", ev.Retry, "retry");
                    Check.Equal("\r\n", ev.LineEnding, "line ending");
                    Check.Equal(raw, Encoding.UTF8.GetString(ev.ToBytes()), "unchanged event keeps its bytes");

                    ev.Id = "1";
                    ev.Data = "a\nb";
                    Check.Equal(raw, Encoding.UTF8.GetString(ev.ToBytes()), "setting current values changes nothing");

                    ev.Data = "c";
                    Check.Equal("id:1\r\nevent: x\r\ndata: c\r\n: note\r\nretry: 10\r\n\r\n", Encoding.UTF8.GetString(ev.ToBytes()), "data replaced in place");
                    ev.Data = "p\r\nq";
                    Check.Equal(2, ev.Fields.Count(f => f.Name == "data"), "two data lines");
                    ev.Id = null;
                    ev.EventType = "y";
                    ev.AddComment("added");
                    Check.Equal("event: y\r\ndata: p\r\ndata: q\r\n: note\r\nretry: 10\r\n: added\r\n\r\n", Encoding.UTF8.GetString(ev.ToBytes()), "edited event");
                    ev.Data = null;
                    Check.True(ev.Data == null, "data removed");
                    Check.Equal(0, ev.Validate().Count, "valid");

                    GatewayServerSentEvent bad = GatewayServerSentEvent.Create("ok", "t", "7");
                    Check.Equal("event: t\nid: 7\ndata: ok\n\n", Encoding.UTF8.GetString(bad.ToBytes()), "new event");
                    bad.Fields.Add(new GatewayServerSentEventField("id", "a\nb"));
                    Check.True(bad.Validate().Count > 0, "line break in a value refused");
                    GatewayServerSentEvent badName = new GatewayServerSentEvent();
                    badName.Fields.Add(new GatewayServerSentEventField("da:ta", "x"));
                    Check.True(badName.Validate().Count > 0, "colon in a name refused");
                    GatewayServerSentEvent badEnding = GatewayServerSentEvent.Create("x");
                    badEnding.LineEnding = "\n\n";
                    Check.True(badEnding.Validate().Count > 0, "line ending refused");
                    Check.Equal(0, new GatewayServerSentEvent().ToBytes().Length, "an empty event is no bytes");
                }),

                PolicyTestKit.Case(s, "ResponseContextValidate", "The response context refuses a status or body change in HeadersOnly mode, framing headers, Content-Type in Headers, and line breaks", () =>
                {
                    Check.Equal(0, HeadersOnly().Validate().Count, "unchanged is valid");
                    GatewayResponseContext status = HeadersOnly();
                    status.StatusCode = 201;
                    Check.True(status.Validate().Count > 0, "status change in HeadersOnly");
                    GatewayResponseContext body = HeadersOnly();
                    body.Body = new byte[1];
                    Check.True(body.Validate().Count > 0, "body in HeadersOnly");
                    Check.Throws<InvalidOperationException>(() => HeadersOnly().ReplaceBody(new byte[1]), "ReplaceBody in HeadersOnly");

                    GatewayResponseContext buffered = new GatewayResponseContext { Mode = GatewayResponseModeEnum.Buffered, Body = new byte[0] };
                    buffered.StatusCode = 201;
                    buffered.ReplaceBodyText("{}", "application/json");
                    Check.Equal(0, buffered.Validate().Count, "status and body change in Buffered");
                    Check.Equal("application/json", buffered.ContentType, "content type from ReplaceBodyText");
                    buffered.StatusCode = 600;
                    Check.True(buffered.Validate().Count > 0, "status out of range");

                    GatewayResponseContext te = HeadersOnly();
                    te.Headers.Set("Transfer-Encoding", "chunked");
                    Check.True(te.Validate().Count > 0, "framing header");
                    GatewayResponseContext ct = HeadersOnly();
                    ct.Headers.Set("Content-Type", "text/plain");
                    Check.True(ct.Validate().Count > 0, "Content-Type in Headers");
                    GatewayResponseContext crlf = HeadersOnly();
                    crlf.Headers.Set("X-Evil", "a\r\nb: c");
                    Check.True(crlf.Validate().Count > 0, "line break in a value");
                    GatewayResponseContext ctype = HeadersOnly();
                    ctype.ContentType = "text/plain\r\nX: 1";
                    Check.True(ctype.Validate().Count > 0, "line break in the content type");
                }),

                PolicyTestKit.Case(s, "DefaultsAndSerialization", "Transforms are unassigned by default; contexts serialize without State; telemetry names are fixed", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.True(callbacks.TransformResponse == null, "TransformResponse null");
                    Check.True(callbacks.TransformEvent == null, "TransformEvent null");
                    GatewayResponseContext r = new GatewayResponseContext { State = new object(), RequestId = "r1" };
                    string json = System.Text.Json.JsonSerializer.Serialize(r);
                    Check.False(json.Contains("\"State\"", StringComparison.Ordinal), "State not serialized");
                    Check.Contains(json, "\"r1\"", "request ID serialized");
                    GatewayEventStreamContext e = new GatewayEventStreamContext { State = new object() };
                    Check.False(System.Text.Json.JsonSerializer.Serialize(e).Contains("\"State\"", StringComparison.Ordinal), "event State not serialized");
                    e.Drop();
                    Check.True(e.Dropped, "dropped");
                    e.Forward();
                    Check.False(e.Dropped, "forwarded");
                    Check.Equal("response", HookTelemetry.HookName.Response, "hook label");
                    Check.Equal("event", HookTelemetry.HookName.Event, "hook label");
                    Check.Equal("transform", HookTelemetry.Outcome.Transform, "response outcome label");
                    Check.Equal("forward", HookTelemetry.Outcome.Forward, "event outcome label, shared with WebSocket");
                    Check.Equal("drop", HookTelemetry.Outcome.Drop, "event outcome label, shared with WebSocket");
                    Check.Equal("response_unbufferable", TelemetryLabels.Policy.ResponseUnbufferable, "policy label");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 response transform hook (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "AcceptanceRenames",
                    "Acceptance: the host renames identifiers in a JSON list, an XML document, and a stream of server-sent events, and the client sees only the renamed values",
                    (ep, o) =>
                    {
                        o[0].Map("/v1/projects", ScriptedResponse.Text(200, "application/json", "{\"items\":[{\"name\":\"images\",\"size\":3},{\"name\":\"videos\",\"size\":5}]}").With("ETag", "\"origin\""));
                        o[0].Map("/v1/projects.xml", ScriptedResponse.Text(200, "application/xml", "<?xml version=\"1.0\"?><projects><project name=\"images\"/><project name=\"videos\"/></projects>"));
                        o[0].Map("/v1/events", ScriptedResponse.EventStream(Pieces(Encoding.UTF8.GetBytes("event: created\ndata: {\"project\":\"images\"}\n\nevent: deleted\ndata: {\"project\":\"images\"}\ndata: {\"also\":\"images\"}\n\n"), 7), 5));
                    },
                    async (h, o) =>
                    {
                        object state = new object();
                        int responseCalls = 0;
                        int eventCalls = 0;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.State = state;
                            d.ResponseMode = c.Path.EndsWith("/events", StringComparison.Ordinal) ? GatewayResponseModeEnum.EventStream : GatewayResponseModeEnum.Buffered;
                            return Task.FromResult(d);
                        };
                        h.Daemon.Callbacks.TransformResponse = (c, t) =>
                        {
                            Interlocked.Increment(ref responseCalls);
                            Check.True(ReferenceEquals(state, c.State), "decision state reaches the response transform");
                            Check.Equal(Handler, c.HandlerKey, "handler key");
                            Check.Equal("o1", c.OriginId, "origin");
                            if (c.Mode == GatewayResponseModeEnum.Buffered)
                            {
                                c.ReplaceBodyText(c.GetBodyText()!.Replace("images", Internal, StringComparison.Ordinal));
                                c.Headers.Remove("ETag");
                            }
                            else
                            {
                                Check.Equal(GatewayResponseModeEnum.EventStream, c.RequestedMode, "the head of the event stream");
                            }
                            return Task.CompletedTask;
                        };
                        h.Daemon.Callbacks.TransformEvent = (c, t) =>
                        {
                            Interlocked.Increment(ref eventCalls);
                            Check.True(ReferenceEquals(state, c.State), "decision state reaches the event transform");
                            c.Event.Data = c.Event.Data?.Replace("images", Internal, StringComparison.Ordinal);
                            return Task.CompletedTask;
                        };

                        Reply json = await GetAsync(h, "/v1/projects").ConfigureAwait(false);
                        Check.Equal(200, json.Status, "JSON status");
                        Check.Equal("{\"items\":[{\"name\":\"" + Internal + "\",\"size\":3},{\"name\":\"videos\",\"size\":5}]}", json.Text, "JSON list renamed");
                        Check.Equal(json.Body.Length.ToString(CultureInfo.InvariantCulture), json.Header("Content-Length"), "Content-Length of the renamed body");
                        Check.True(json.Header("ETag") == null, "the host removed the stale ETag");

                        Reply xml = await GetAsync(h, "/v1/projects.xml").ConfigureAwait(false);
                        Check.Equal("<?xml version=\"1.0\"?><projects><project name=\"" + Internal + "\"/><project name=\"videos\"/></projects>", xml.Text, "XML document renamed");
                        Check.Equal(xml.Body.Length.ToString(CultureInfo.InvariantCulture), xml.Header("Content-Length"), "XML Content-Length");

                        Reply sse = await GetAsync(h, "/v1/events").ConfigureAwait(false);
                        Check.Equal("event: created\ndata: {\"project\":\"" + Internal + "\"}\n\nevent: deleted\ndata: {\"project\":\"" + Internal + "\"}\ndata: {\"also\":\"" + Internal + "\"}\n\n", sse.Text, "events renamed");
                        Check.Equal("text/event-stream", sse.Header("Content-Type"), "still an event stream");

                        foreach (Reply r in new[] { json, xml, sse }) Check.False(r.Text.Contains("images", StringComparison.Ordinal), "no original identifier reaches the client");
                        Check.Equal(3, responseCalls, "one response transform per response: two buffered, and the head of the event stream");
                        Check.Equal(2, eventCalls, "one event transform per event");
                        Check.Equal("identity", o[0].LastHeader("/v1/projects", "Accept-Encoding"), "the origin is asked for an uncompressed body");
                    }),

                Rig(s, "BufferedStatusHeadersBody", "A buffered transform changes the status, content type, headers, and body; Content-Length follows the new body, longer or shorter",
                    (ep, o) =>
                    {
                        o[0].Map("/grow", ScriptedResponse.Text(200, "text/plain", "short"));
                        o[0].Map("/shrink", ScriptedResponse.Text(200, "text/plain", new string('x', 5000)));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.Buffered);
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            Check.Equal(GatewayResponseModeEnum.Buffered, c.Mode, "buffered");
                            if (c.Path == "/grow")
                            {
                                c.StatusCode = 201;
                                c.ReplaceBodyText("{\"value\":\"" + new string('y', 3000) + "\"}", "application/json");
                                c.Headers.Set("X-Transformed", "yes");
                            }
                            else
                            {
                                c.Body = Encoding.ASCII.GetBytes("tiny");
                            }
                            return Task.CompletedTask;
                        };

                        Reply grow = await GetAsync(h, "/grow").ConfigureAwait(false);
                        Check.Equal(201, grow.Status, "status changed");
                        Check.Equal("application/json", grow.Header("Content-Type"), "content type changed");
                        Check.Equal("yes", grow.Header("X-Transformed"), "header added");
                        Check.Equal(3000 + 12, grow.Body.Length, "longer body");
                        Check.Equal(grow.Body.Length.ToString(CultureInfo.InvariantCulture), grow.Header("Content-Length"), "Content-Length of the longer body");

                        Reply shrink = await GetAsync(h, "/shrink").ConfigureAwait(false);
                        Check.Equal("tiny", shrink.Text, "shorter body");
                        Check.Equal("4", shrink.Header("Content-Length"), "Content-Length of the shorter body");
                    }),

                Rig(s, "CompressionAfterTransform", "The origin is asked for identity; the endpoint's compression applies to the transformed body; an origin that compresses anyway is decoded for the transform",
                    (ep, o) =>
                    {
                        ep.Compression.Enabled = true;
                        o[0].Map("/doc", ScriptedResponse.Text(200, "application/json", "{\"text\":\"" + string.Concat(Enumerable.Repeat("images ", 400)) + "\"}"));
                        ScriptedResponse gz = new ScriptedResponse().With("Content-Type", "text/plain").With("Content-Encoding", "gzip");
                        gz.Pieces.Add(Gzip("origin compressed images"));
                        o[0].Map("/gz", gz);
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.Buffered);
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            Check.True(c.Headers.Get("Content-Encoding") == null, "the transform sees no Content-Encoding");
                            c.ReplaceBodyText(c.GetBodyText()!.Replace("images", Internal, StringComparison.Ordinal));
                            return Task.CompletedTask;
                        };

                        Reply doc = await GetAsync(h, "/doc", "Accept-Encoding", "gzip").ConfigureAwait(false);
                        Check.Equal("identity", o[0].LastHeader("/doc", "Accept-Encoding"), "origin asked for identity while the client accepts gzip");
                        Check.Equal("gzip", doc.Header("Content-Encoding"), "compressed by the gateway after the transform");
                        string decoded = Encoding.UTF8.GetString(Gunzip(doc.Body));
                        Check.Equal("{\"text\":\"" + string.Concat(Enumerable.Repeat(Internal + " ", 400)) + "\"}", decoded, "the compressed body is the transformed one");
                        Check.Equal(doc.Body.Length.ToString(CultureInfo.InvariantCulture), doc.Header("Content-Length"), "Content-Length of the compressed body");

                        Reply gz = await GetAsync(h, "/gz").ConfigureAwait(false);
                        Check.True(gz.Header("Content-Encoding") == null, "the client that accepts no encoding gets plain bytes");
                        Check.Equal("origin compressed " + Internal, gz.Text, "an origin's gzip body is decoded for the transform");
                    }),

                Rig(s, "EventsAcrossChunkBoundaries", "Events split at awkward chunk boundaries are parsed whole; id, event, retry, comments, multi-line data, CR, LF, and CR LF endings, and a byte order mark are preserved; dropped and changed events are handled",
                    (ep, o) =>
                    {
                        o[0].Map("/stream", ScriptedResponse.EventStream(Pieces(SampleStream(), 1, 2, 3, 5, 7, 11), 3));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.EventStream);
                        ConcurrentQueue<string> seen = new ConcurrentQueue<string>();
                        h.Daemon!.Callbacks.TransformEvent = (c, t) =>
                        {
                            seen.Enqueue(c.Sequence + ":" + (c.Event.Comments.FirstOrDefault() ?? "") + ":" + (c.Event.Retry ?? "") + ":" + (c.Event.Data ?? ""));
                            if (c.Event.Data == "drop-me")
                            {
                                c.Drop();
                                return Task.CompletedTask;
                            }
                            foreach (GatewayServerSentEventField f in c.Event.Fields)
                            {
                                if (f.Name == "data" && f.Value.Contains("images", StringComparison.Ordinal)) f.Value = f.Value.Replace("images", Internal, StringComparison.Ordinal);
                            }
                            return Task.CompletedTask;
                        };

                        Reply r = await GetAsync(h, "/stream").ConfigureAwait(false);
                        byte[] expected = Concat(
                            new byte[] { 0xEF, 0xBB, 0xBF },
                            Encoding.UTF8.GetBytes(":welcome\r\n\r\n"),
                            Encoding.UTF8.GetBytes("id: 1\r\nevent: item\r\ndata: {\"name\":\"" + Internal + "\"}\r\n\r\n"),
                            Encoding.UTF8.GetBytes("retry: 5000\n\n\n"),
                            Encoding.UTF8.GetBytes("id:2\rdata: line one " + Internal + "\rdata:line two\r\r"),
                            Encoding.UTF8.GetBytes("data: untouched é\n\n"));
                        Check.Equal(Convert.ToBase64String(expected), Convert.ToBase64String(r.Body), "exact bytes: unchanged events and lines byte for byte, changed lines rewritten, dropped and unfinished events gone");
                        List<string> calls = seen.ToList();
                        Check.Equal(6, calls.Count, "six events (blank lines and the byte order mark are not events)");
                        Check.Equal("0:welcome::", calls[0], "comment-only event");
                        Check.Equal("2::5000:", calls[2], "retry-only event");
                        Check.Equal("4:::line one images\nline two", calls[4], "multi-line data across CR endings");
                        Check.Equal("5:::untouched é", calls[5], "UTF-8 across a split");
                    }),

                Rig(s, "EventStreamFailures", "An event transform failure before any byte answers 500 (504 on timeout); after bytes were sent it closes the stream; an event over the limit answers 502; each is counted",
                    (ep, o) =>
                    {
                        o[0].Map("/first", ScriptedResponse.EventStream(new[] { Encoding.ASCII.GetBytes("data: boom\n\n") }, 0));
                        o[0].Map("/slow", ScriptedResponse.EventStream(new[] { Encoding.ASCII.GetBytes("data: slow\n\n") }, 0));
                        o[0].Map("/later", ScriptedResponse.EventStream(new[] { Encoding.ASCII.GetBytes("data: one\n\n"), Encoding.ASCII.GetBytes("data: boom\n\n"), Encoding.ASCII.GetBytes("data: never\n\n") }, 400));
                        o[0].Map("/big", ScriptedResponse.EventStream(new[] { Encoding.ASCII.GetBytes("data: " + new string('z', 3000) + "\n\n") }, 0));
                    },
                    async (h, o) =>
                    {
                        h.Daemon!.Callbacks.HookTimeoutMs = 300;
                        h.Daemon.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.EventStream;
                            d.ResponseBufferLimitBytes = 1024;
                            return Task.FromResult(d);
                        };
                        h.Daemon.Callbacks.TransformEvent = async (c, t) =>
                        {
                            if (c.Event.Data == "boom") throw new InvalidOperationException("secret detail");
                            if (c.Event.Data == "slow") await Task.Delay(10000, t).ConfigureAwait(false);
                        };

                        using (HookErrorCounter errors = new HookErrorCounter(HookTelemetry.HookName.Event))
                        {
                            Reply first = await GetAsync(h, "/first").ConfigureAwait(false);
                            Check.Equal(500, first.Status, "failure before any byte is a 500");
                            Check.False(first.Text.Contains("secret", StringComparison.Ordinal), "the exception message is not sent");

                            Stopwatch sw = Stopwatch.StartNew();
                            Reply slow = await GetAsync(h, "/slow").ConfigureAwait(false);
                            Check.Equal(504, slow.Status, "timeout before any byte is a 504");
                            Check.True(sw.Elapsed < TimeSpan.FromSeconds(8), "the timeout ended the call");

                            Reply big = await GetAsync(h, "/big").ConfigureAwait(false);
                            Check.Equal(502, big.Status, "an event over the limit is a 502");

                            Partial later = await ReadUntilErrorAsync(h, "/later").ConfigureAwait(false);
                            Check.Equal("data: one\n\n", Encoding.ASCII.GetString(later.Body), "the first event arrived");
                            Check.True(later.Error != null, "the stream was closed early, not ended cleanly");

                            await WaitForAsync(() => errors.Count("exception") >= 2, "two exceptions counted").ConfigureAwait(false);
                            Check.Equal(1, errors.Count("timeout"), "timeout counted");
                            Check.Equal(1, errors.Count("event_too_large"), "event over the limit counted");
                        }
                    }),

                Rig(s, "Unbufferable", "A Buffered decision on a response without a length or over the limit passes it through with HeadersOnly, or answers 502 with Fail502",
                    (ep, o) =>
                    {
                        ScriptedResponse chunked = new ScriptedResponse { Chunked = true }.With("Content-Type", "application/json");
                        chunked.Pieces.Add(Encoding.ASCII.GetBytes("{\"name\":"));
                        chunked.Pieces.Add(Encoding.ASCII.GetBytes("\"images\"}"));
                        o[0].Map("/chunked", chunked);
                        o[0].Map("/large", ScriptedResponse.Text(200, "text/plain", new string('l', 4096)));
                    },
                    async (h, o) =>
                    {
                        UnbufferableResponseEnum on = UnbufferableResponseEnum.PassThrough;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            d.ResponseBufferLimitBytes = 1024;
                            d.OnUnbufferableResponse = on;
                            return Task.FromResult(d);
                        };
                        ConcurrentQueue<GatewayResponseModeEnum> modes = new ConcurrentQueue<GatewayResponseModeEnum>();
                        h.Daemon.Callbacks.TransformResponse = (c, t) =>
                        {
                            modes.Enqueue(c.Mode);
                            Check.Equal(GatewayResponseModeEnum.Buffered, c.RequestedMode, "requested mode");
                            Check.True(c.Body == null, "no body in HeadersOnly");
                            c.Headers.Set("X-Seen", "headers");
                            return Task.CompletedTask;
                        };

                        Reply chunked = await GetAsync(h, "/chunked").ConfigureAwait(false);
                        Check.Equal(200, chunked.Status, "passed through");
                        Check.Equal("{\"name\":\"images\"}", chunked.Text, "body untouched");
                        Check.Equal("headers", chunked.Header("X-Seen"), "HeadersOnly applied");
                        Reply large = await GetAsync(h, "/large").ConfigureAwait(false);
                        Check.Equal(4096, large.Body.Length, "large body passed through");
                        Check.Equal("headers", large.Header("X-Seen"), "HeadersOnly applied to the large body");
                        Check.True(modes.All(m => m == GatewayResponseModeEnum.HeadersOnly), "transform got HeadersOnly");

                        on = UnbufferableResponseEnum.Fail502;
                        Reply failChunked = await GetAsync(h, "/chunked").ConfigureAwait(false);
                        Check.Equal(502, failChunked.Status, "Fail502 for no length");
                        Check.Contains(failChunked.Text, "BadGateway", "ApiErrorEnum.BadGateway");
                        Reply failLarge = await GetAsync(h, "/large").ConfigureAwait(false);
                        Check.Equal(502, failLarge.Status, "Fail502 for a body over the limit");
                        Check.Equal(2, modes.Count, "no transform ran for a 502");
                        Check.Equal(2, o[0].Count("/large"), "the origin was asked both times");
                    }),

                Rig(s, "HeadAnd304", "HEAD and 304 responses get HeadersOnly semantics under a Buffered decision; headers can still change",
                    (ep, o) =>
                    {
                        o[0].Map("/item", head => ScriptedOrigin.HeaderValue(head, "If-None-Match") == "\"v1\""
                            ? new ScriptedResponse { Status = 304 }.With("ETag", "\"v1\"").With("X-Internal-Name", "images")
                            : ScriptedResponse.Text(200, "text/plain", "item images").With("ETag", "\"v1\"").With("X-Internal-Name", "images"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.Buffered);
                        ConcurrentQueue<string> calls = new ConcurrentQueue<string>();
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            calls.Enqueue(c.Method + " " + c.OriginStatusCode + " " + c.Mode + " " + (c.Body == null ? "nobody" : "body"));
                            c.Headers.Set("X-Internal-Name", Internal);
                            return Task.CompletedTask;
                        };

                        using HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, h.Url("/item"));
                        using HttpResponseMessage headResp = await _Http.SendAsync(head).ConfigureAwait(false);
                        Check.Equal(200, (int)headResp.StatusCode, "HEAD status");
                        Check.Equal(Internal, Header(headResp, "X-Internal-Name"), "HEAD header renamed");

                        Reply notModified = await GetAsync(h, "/item", "If-None-Match", "\"v1\"").ConfigureAwait(false);
                        Check.Equal(304, notModified.Status, "304 from the origin");
                        Check.Equal(0, notModified.Body.Length, "no body");
                        Check.Equal(Internal, notModified.Header("X-Internal-Name"), "304 header renamed");

                        Reply full = await GetAsync(h, "/item").ConfigureAwait(false);
                        Check.Equal("item images", full.Text, "a GET is buffered");
                        List<string> list = calls.ToList();
                        Check.Equal("HEAD 200 HeadersOnly nobody", list[0], "HEAD is HeadersOnly");
                        Check.Equal("GET 304 HeadersOnly nobody", list[1], "304 is HeadersOnly");
                        Check.Equal("GET 200 Buffered body", list[2], "200 is Buffered");
                    }),

                Rig(s, "HeadersOnlyRules", "HeadersOnly rewrites Location; a status change in HeadersOnly fails closed with 500",
                    (ep, o) =>
                    {
                        o[0].Map("/moved", new ScriptedResponse { Status = 302 }.With("Location", "http://internal.example/v1/images/1"));
                        o[0].Map("/plain", ScriptedResponse.Text(200, "text/plain", "plain"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.HeadersOnly);
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            string? location = c.Headers.Get("Location");
                            if (location != null) c.Headers.Set("Location", location.Replace("http://internal.example/v1/images", "/v1/" + Internal, StringComparison.Ordinal));
                            if (c.Path == "/plain") c.StatusCode = 418;
                            return Task.CompletedTask;
                        };

                        Reply moved = await GetAsync(h, "/moved").ConfigureAwait(false);
                        Check.Equal(302, moved.Status, "redirect relayed");
                        Check.Equal("/v1/" + Internal + "/1", moved.Header("Location"), "Location rewritten");
                        Reply plain = await GetAsync(h, "/plain").ConfigureAwait(false);
                        Check.Equal(500, plain.Status, "status change in HeadersOnly fails closed");
                    }),

                Rig(s, "CacheBypass", "A request whose decision asks for a transform neither reads nor fills the response cache; other requests still use it",
                    (ep, o) =>
                    {
                        ep.Cache.Enabled = true;
                        int version = 0;
                        o[0].Map("/c", head =>
                        {
                            int v = Interlocked.Increment(ref version);
                            return ScriptedResponse.Text(200, "text/plain", "v" + v).With("Cache-Control", "max-age=60");
                        });
                    },
                    async (h, o) =>
                    {
                        int transforms = 0;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            if (c.Headers.Get("X-Transform") == "1") d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            return Task.FromResult(d);
                        };
                        h.Daemon.Callbacks.TransformResponse = (c, t) =>
                        {
                            Interlocked.Increment(ref transforms);
                            c.ReplaceBodyText("transformed " + c.GetBodyText());
                            return Task.CompletedTask;
                        };

                        Reply miss = await GetAsync(h, "/c").ConfigureAwait(false);
                        Check.Equal("v1", miss.Text, "first request fills the cache");
                        Reply hit = await GetAsync(h, "/c").ConfigureAwait(false);
                        Check.Equal("HIT", hit.Header("X-Cache"), "cached");
                        Check.Equal(1, o[0].Count("/c"), "served from the cache");

                        Reply bypass = await GetAsync(h, "/c", "X-Transform", "1").ConfigureAwait(false);
                        Check.Equal("BYPASS", bypass.Header("X-Cache"), "the transform request bypasses the cache");
                        Check.Equal("transformed v2", bypass.Text, "fresh from the origin, transformed");
                        Check.Equal(2, o[0].Count("/c"), "the origin was asked");

                        Reply after = await GetAsync(h, "/c").ConfigureAwait(false);
                        Check.Equal("HIT", after.Header("X-Cache"), "still cached");
                        Check.Equal("v1", after.Text, "the transformed response was not stored");
                        Check.Equal(1, transforms, "one transform");
                    }),

                Rig(s, "RespondAndMissingDelegates", "A Respond answer skips transforms; a decision that asks for a transform the host did not assign fails closed with 500 before the origin is contacted",
                    (ep, o) =>
                    {
                        o[0].Map("/x", ScriptedResponse.Text(200, "text/plain", "origin"));
                    },
                    async (h, o) =>
                    {
                        int transforms = 0;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            string mode = c.Headers.Get("X-Mode") ?? "";
                            GatewayDecision d = mode == "respond" ? GatewayDecision.Respond(200, "text/plain", "hook answer") : GatewayDecision.Continue();
                            d.ResponseMode = mode == "events" ? GatewayResponseModeEnum.EventStream : GatewayResponseModeEnum.Buffered;
                            return Task.FromResult(d);
                        };

                        Reply missing = await GetAsync(h, "/x").ConfigureAwait(false);
                        Check.Equal(500, missing.Status, "Buffered without TransformResponse");
                        Reply missingEvents = await GetAsync(h, "/x", "X-Mode", "events").ConfigureAwait(false);
                        Check.Equal(500, missingEvents.Status, "EventStream without TransformEvent");
                        Check.Equal(0, o[0].Count("/x"), "the origin was never contacted");

                        h.Daemon.Callbacks.TransformResponse = (c, t) =>
                        {
                            Interlocked.Increment(ref transforms);
                            return Task.CompletedTask;
                        };
                        Reply respond = await GetAsync(h, "/x", "X-Mode", "respond").ConfigureAwait(false);
                        Check.Equal("hook answer", respond.Text, "Respond answer");
                        Check.Equal(0, transforms, "Respond skips the transform");
                    }),

                Rig(s, "TransformFailures", "A response transform that throws answers 500, one that times out 504, one that leaves a framing header 500; each before any byte, each counted",
                    (ep, o) =>
                    {
                        o[0].Map("/x", ScriptedResponse.Text(200, "text/plain", "origin"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.Buffered);
                        h.Daemon!.Callbacks.HookTimeoutMs = 300;
                        string behavior = "";
                        h.Daemon.Callbacks.TransformResponse = async (c, t) =>
                        {
                            if (behavior == "throw") throw new InvalidOperationException("secret detail");
                            if (behavior == "slow") await Task.Delay(10000).ConfigureAwait(false);
                            if (behavior == "framing") c.Headers.Set("Transfer-Encoding", "chunked");
                        };

                        using (HookErrorCounter errors = new HookErrorCounter(HookTelemetry.HookName.Response))
                        {
                            behavior = "throw";
                            Reply thrown = await GetAsync(h, "/x").ConfigureAwait(false);
                            Check.Equal(500, thrown.Status, "exception is 500");
                            Check.False(thrown.Text.Contains("secret", StringComparison.Ordinal), "no exception detail sent");
                            Check.False(thrown.Text.Contains("origin", StringComparison.Ordinal), "no origin body sent");

                            behavior = "slow";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply slow = await GetAsync(h, "/x").ConfigureAwait(false);
                            Check.Equal(504, slow.Status, "timeout is 504, even when the transform ignores its token");
                            Check.True(sw.Elapsed < TimeSpan.FromSeconds(8), "ended by the timeout");

                            behavior = "framing";
                            Reply framing = await GetAsync(h, "/x").ConfigureAwait(false);
                            Check.Equal(500, framing.Status, "invalid result is 500");

                            await WaitForAsync(() => errors.Count("exception") >= 1 && errors.Count("timeout") >= 1 && errors.Count("invalid_response") >= 1, "each failure counted").ConfigureAwait(false);
                        }
                        Check.Equal(3, o[0].Count("/x"), "the origin answered each time");
                    }),

                Rig(s, "RetriedResponseNotTransformed", "A response deferred for a retry is never transformed; the transform runs once, on the retried origin's final response",
                    (ep, o) =>
                    {
                        ep.MaxRetries = 1;
                        ep.RetryOn5xx = true;
                        o[0].Map("/r", ScriptedResponse.Text(503, "text/plain", "busy"));
                        o[1].Map("/r", ScriptedResponse.Text(200, "text/plain", "fine"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.Buffered);
                        ConcurrentQueue<string> calls = new ConcurrentQueue<string>();
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            calls.Enqueue(c.OriginId + " " + c.OriginStatusCode);
                            c.ReplaceBodyText(c.GetBodyText() + " transformed");
                            return Task.CompletedTask;
                        };
                        Reply r = await GetAsync(h, "/r").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "retried");
                        Check.Equal("fine transformed", r.Text, "transformed final response");
                        Check.Equal(1, o[0].Count("/r"), "first origin tried");
                        Check.Equal("o2 200", calls.Single(), "one transform, on the final response");
                    }, origins: 2),

                Rig(s, "DecorationsSurvive", "A transform that removes every header cannot remove x-sb-*, CORS, RateLimit-*, or the affinity cookie, which are added after it",
                    (ep, o) =>
                    {
                        ep.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example" } };
                        ep.RateLimit.Enabled = true;
                        ep.RateLimit.PermitLimit = 1000;
                        ep.RateLimit.WindowSeconds = 60;
                        ep.Affinity.Cookie.Enabled = true;
                        o[0].Map("/x", ScriptedResponse.Text(200, "text/plain", "x").With("X-Origin-Only", "1"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.HeadersOnly);
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            c.Headers.Clear();
                            return Task.CompletedTask;
                        };
                        Reply r = await GetAsync(h, "/x", "Origin", "https://app.example").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(r.Header("X-Origin-Only") == null, "the origin's header was removed");
                        Check.True(r.Header(Constants.RequestIdHeader) != null, "x-sb-request-id");
                        Check.Equal("o1", r.Header(Constants.OriginServerHeader), "x-sb-origin-id");
                        Check.Equal("https://app.example", r.Header("Access-Control-Allow-Origin"), "CORS");
                        Check.True(r.Header("RateLimit-Limit") != null, "RateLimit-*");
                        Check.True(r.Header("Set-Cookie") != null, "affinity cookie");
                    }),

                Rig(s, "LearnedAffinityBeforeTransform", "Learned affinity reads the origin's session header even when the transform hides it from the client",
                    (ep, o) =>
                    {
                        ep.Affinity.LearnFromResponseHeader = "Mcp-Session-Id";
                        foreach (ScriptedOrigin origin in o)
                        {
                            origin.Map("/init", ScriptedResponse.Text(200, "text/plain", origin.Name).With("Mcp-Session-Id", "sess-" + origin.Name));
                            origin.Map("/call", ScriptedResponse.Text(200, "text/plain", origin.Name));
                        }
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.HeadersOnly);
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            c.Headers.Remove("Mcp-Session-Id");
                            return Task.CompletedTask;
                        };
                        Reply init = await GetAsync(h, "/init").ConfigureAwait(false);
                        Check.True(init.Header("Mcp-Session-Id") == null, "the client does not see the session header");
                        string issuer = init.Text;
                        for (int i = 0; i < 6; i++)
                        {
                            Reply call = await GetAsync(h, "/call", "Mcp-Session-Id", "sess-" + issuer).ConfigureAwait(false);
                            Check.Equal(issuer, call.Text, "call " + i + " routed to the learned origin");
                        }
                    }, origins: 2),

                Rig(s, "NoneModeGiBFlatMemory", "With a decision hook but ResponseMode None, a 1 GiB download is relayed with its Content-Length and flat memory",
                    (ep, o) =>
                    {
                        o[0].Map("/big", new ScriptedResponse { WriterLength = GiB, Writer = stream => WritePatternAsync(stream, GiB) }.With("Content-Type", "application/octet-stream"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.None);
                        int transforms = 0;
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            Interlocked.Increment(ref transforms);
                            return Task.CompletedTask;
                        };

                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        long baseline = GC.GetTotalMemory(false);
                        long peak = baseline;
                        using CancellationTokenSource sampling = new CancellationTokenSource();
                        Task sampler = Task.Run(async () =>
                        {
                            while (!sampling.IsCancellationRequested)
                            {
                                long now = GC.GetTotalMemory(false);
                                if (now > Interlocked.Read(ref peak)) Interlocked.Exchange(ref peak, now);
                                try { await Task.Delay(25, sampling.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                            }
                        });

                        using HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                        using HttpResponseMessage resp = await http.GetAsync(h.Url("/big"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(GiB, resp.Content.Headers.ContentLength ?? -1, "Content-Length kept");
                        long received = 0;
                        bool matches = true;
                        using (Stream body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[65536];
                            while (true)
                            {
                                int read = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                                if (read <= 0) break;
                                for (int i = 0; i < read; i += 4093)
                                {
                                    if (buffer[i] != LargeBodyOrigin.PatternByte(received + i)) matches = false;
                                }
                                received += read;
                            }
                        }
                        sampling.Cancel();
                        await sampler.ConfigureAwait(false);
                        Check.Equal(GiB, received, "every byte arrived");
                        Check.True(matches, "bytes in order");
                        Check.Equal(0, transforms, "no transform with ResponseMode None");
                        long growth = Interlocked.Read(ref peak) - baseline;
                        Check.True(growth < 256 * MiB, "memory stayed flat during the 1 GiB download (peak growth " + (growth / MiB) + " MiB)");
                    }),

                Rig(s, "Buffered32MiB", "A 32 MiB response is buffered for a transform with a raised limit (over the large-response threshold), changed, and sent with the right Content-Length",
                    (ep, o) =>
                    {
                        o[0].Map("/big", new ScriptedResponse { WriterLength = 32 * MiB, Writer = stream => WritePatternAsync(stream, 32 * MiB) }.With("Content-Type", "application/octet-stream"));
                    },
                    async (h, o) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            d.ResponseBufferLimitBytes = 40 * MiB;
                            return Task.FromResult(d);
                        };
                        h.Daemon.Callbacks.TransformResponse = (c, t) =>
                        {
                            Check.Equal(GatewayResponseModeEnum.Buffered, c.Mode, "buffered");
                            Check.Equal(32 * MiB, (long)c.Body!.Length, "whole body");
                            Check.Equal(32 * MiB, c.OriginContentLength, "origin length");
                            byte[] next = new byte[c.Body.Length + 3];
                            Buffer.BlockCopy(c.Body, 0, next, 0, c.Body.Length);
                            for (int i = 0; i < 16; i++) next[i] = (byte)'X';
                            next[next.Length - 3] = (byte)'E';
                            next[next.Length - 2] = (byte)'N';
                            next[next.Length - 1] = (byte)'D';
                            c.Body = next;
                            return Task.CompletedTask;
                        };
                        using HttpResponseMessage resp = await _Http.GetAsync(h.Url("/big")).ConfigureAwait(false);
                        byte[] body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(32 * MiB + 3, (long)body.Length, "length");
                        Check.Equal(32 * MiB + 3, resp.Content.Headers.ContentLength ?? -1, "Content-Length");
                        Check.Equal("XXXXXXXXXXXXXXXX", Encoding.ASCII.GetString(body, 0, 16), "changed start");
                        Check.Equal("END", Encoding.ASCII.GetString(body, body.Length - 3, 3), "changed end");
                        bool matches = true;
                        for (int i = 16; i < 32 * MiB; i += 997)
                        {
                            if (body[i] != LargeBodyOrigin.PatternByte(i)) matches = false;
                        }
                        Check.True(matches, "the rest of the body is the origin's");
                    }),

                Rig(s, "Http2Buffered", "A buffered transform works for an HTTP/2 (h2c) client",
                    (ep, o) =>
                    {
                        o[0].Map("/v1/projects", ScriptedResponse.Text(200, "application/json", "{\"name\":\"images\"}"));
                    },
                    async (h, o) =>
                    {
                        Decide(h, GatewayResponseModeEnum.Buffered);
                        h.Daemon!.Callbacks.TransformResponse = (c, t) =>
                        {
                            c.ReplaceBodyText(c.GetBodyText()!.Replace("images", Internal, StringComparison.Ordinal));
                            return Task.CompletedTask;
                        };
                        using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(30) };
                        using HttpResponseMessage resp = await http.GetAsync(h.Url("/v1/projects")).ConfigureAwait(false);
                        Check.Equal(2, resp.Version.Major, "HTTP/2");
                        Check.Equal("{\"name\":\"" + Internal + "\"}", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "renamed");
                    }, h2c: true),

                GrpcCase(s, "GrpcIgnoresResponseMode", "A gRPC response is relayed untouched and no transform runs, whatever ResponseMode the decision sets")
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 response transform hook (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<ApiEndpoint, ScriptedOrigin[]> setup,
            Func<ProxyHarness, ScriptedOrigin[], Task> body,
            int origins = 1,
            bool h2c = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                ScriptedOrigin[] list = new ScriptedOrigin[origins];
                for (int i = 0; i < origins; i++) list[i] = new ScriptedOrigin("o" + (i + 1));
                ProxyHarness? harness = null;
                try
                {
                    harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        if (h2c)
                        {
                            settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                            settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        }
                        ApiEndpoint ep = V6IntKit.Endpoint("tx", list[0].Name, "/{*rest}");
                        V6IntKit.Routes(ep, "HEAD", "/{*rest}");
                        V6IntKit.Routes(ep, "POST", "/{*rest}");
                        List<OriginBinding> bindings = new List<OriginBinding>();
                        for (int i = 0; i < list.Length; i++) bindings.Add(new OriginBinding(list[i].Name) { Priority = i });
                        ep.OriginServerEntries = bindings;
                        ep.Hooks.DecisionHandler = Handler;
                        setup(ep, list);
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        foreach (ScriptedOrigin origin in list) settings.Origins.Add(OriginFor(origin.Name, origin.Port));
                    });
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    await body(harness, list).ConfigureAwait(false);
                }
                finally
                {
                    harness?.Dispose();
                    foreach (ScriptedOrigin o in list) o.Dispose();
                }
            });
        }

        private static TestCaseDescriptor GrpcCase(string suiteId, string caseId, string name)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                GrpcTestOrigin origin = new GrpcTestOrigin();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                    settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    ApiEndpoint ep = V6IntKit.Endpoint("grpc", "grpc-origin", "/");
                    V6IntKit.Routes(ep, "POST", "/{*rest}");
                    ep.Hooks.DecisionHandler = Handler;
                    settings.Endpoints.Clear();
                    settings.Endpoints.Add(ep);
                    OriginServer o = OriginFor("grpc-origin", origin.Port);
                    o.Connection.Protocol = OriginProtocolEnum.Http2;
                    settings.Origins.Add(o);
                });
                try
                {
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    int transforms = 0;
                    harness.Daemon!.Callbacks.DecideRequest = (c, t) =>
                    {
                        GatewayDecision d = GatewayDecision.Continue();
                        d.ResponseMode = GatewayResponseModeEnum.Buffered;
                        d.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
                        return Task.FromResult(d);
                    };
                    harness.Daemon.Callbacks.TransformResponse = (c, t) =>
                    {
                        Interlocked.Increment(ref transforms);
                        return Task.CompletedTask;
                    };
                    using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(30) };
                    using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, harness.Url("/test.Echo/Unary")) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                    req.Content = new ByteArrayContent(GrpcTestOrigin.Frame(Encoding.UTF8.GetBytes("hello")));
                    req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/grpc");
                    req.Headers.TryAddWithoutValidation("TE", "trailers");
                    using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
                    byte[] reply = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("0", resp.TrailingHeaders.TryGetValues("grpc-status", out IEnumerable<string>? st) ? st.First() : "(none)", "grpc-status OK");
                    Check.True(reply.Length > 5 && Encoding.UTF8.GetString(reply, 5, reply.Length - 5) == "hello", "echoed untouched");
                    Check.Equal(0, transforms, "no transform for gRPC");
                }
                finally
                {
                    harness.Dispose();
                    origin.Dispose();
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

        private static void Decide(ProxyHarness h, GatewayResponseModeEnum mode)
        {
            h.Daemon!.Callbacks.DecideRequest = (c, t) =>
            {
                GatewayDecision d = GatewayDecision.Continue();
                d.ResponseMode = mode;
                return Task.FromResult(d);
            };
        }

        private static GatewayResponseContext HeadersOnly()
        {
            return new GatewayResponseContext { Mode = GatewayResponseModeEnum.HeadersOnly, OriginStatusCode = 200, StatusCode = 200 };
        }

        /// <summary>
        /// A stream that exercises the parser: a byte order mark, a comment-only event (CR LF), an event with id, event,
        /// and data (CR LF), a retry-only event followed by a blank line (LF), an event to drop, an event with CR line
        /// endings and two data lines (one without a space after the colon), an unchanged event with a two-byte UTF-8
        /// character, and an unfinished event.
        /// </summary>
        private static byte[] SampleStream()
        {
            return Concat(
                new byte[] { 0xEF, 0xBB, 0xBF },
                Encoding.UTF8.GetBytes(":welcome\r\n\r\n"),
                Encoding.UTF8.GetBytes("id: 1\r\nevent: item\r\ndata: {\"name\":\"images\"}\r\n\r\n"),
                Encoding.UTF8.GetBytes("retry: 5000\n\n\n"),
                Encoding.UTF8.GetBytes("data: drop-me\n\n"),
                Encoding.UTF8.GetBytes("id:2\rdata:line one images\rdata:line two\r\r"),
                Encoding.UTF8.GetBytes("data: untouched é\n\n"),
                Encoding.UTF8.GetBytes("data: unfinished images"));
        }

        private static List<string> Blocks(byte[] stream, int[] sizes, long limit)
        {
            ServerSentEventParser parser = new ServerSentEventParser(limit);
            List<string> blocks = new List<string>();
            int offset = 0;
            foreach (int size in sizes)
            {
                parser.Append(new ReadOnlySpan<byte>(stream, offset, size));
                offset += size;
                while (parser.TryRead(out byte[]? block, out bool _)) blocks.Add(Encoding.UTF8.GetString(block!));
            }
            parser.Complete();
            while (parser.TryRead(out byte[]? block, out bool _)) blocks.Add(Encoding.UTF8.GetString(block!));
            Check.False(parser.TooLarge, "not too large");
            return blocks;
        }

        private static List<byte[]> Pieces(byte[] data, params int[] sizes)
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

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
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

        private static byte[] Gunzip(byte[] data)
        {
            using MemoryStream input = new MemoryStream(data);
            using GZipStream gz = new GZipStream(input, CompressionMode.Decompress);
            using MemoryStream output = new MemoryStream();
            gz.CopyTo(output);
            return output.ToArray();
        }

        private static async Task WritePatternAsync(Stream stream, long length)
        {
            byte[] buffer = new byte[65536];
            long written = 0;
            while (written < length)
            {
                int len = (int)Math.Min(buffer.Length, length - written);
                LargeBodyOrigin.FillPattern(buffer, len, written);
                await stream.WriteAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                written += len;
            }
        }

        private static async Task<Reply> GetAsync(ProxyHarness h, string path, params string[] headers)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url(path));
            for (int i = 0; i + 1 < headers.Length; i += 2) req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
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

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return String.Join(",", content);
            return null;
        }

        private static async Task WaitForAsync(Func<bool> condition, string what)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Timed out waiting: " + what);
                await Task.Delay(25).ConfigureAwait(false);
            }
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

        /// <summary>
        /// Counts <c>switchboard_hook_errors_total</c> by reason for one hook while it exists.
        /// </summary>
        private sealed class HookErrorCounter : IDisposable
        {
            private readonly System.Diagnostics.Metrics.MeterListener _Listener = new System.Diagnostics.Metrics.MeterListener();
            private readonly ConcurrentDictionary<string, int> _Counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

            public HookErrorCounter(string hook)
            {
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_hook_errors_total")
                        l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    string? h = null;
                    string? reason = null;
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (tag.Key == "hook") h = tag.Value?.ToString();
                        if (tag.Key == "reason") reason = tag.Value?.ToString();
                    }
                    if (h == hook && reason != null) _Counts.AddOrUpdate(reason, (int)value, (k, v) => v + (int)value);
                });
                _Listener.Start();
            }

            public int Count(string reason)
            {
                return _Counts.TryGetValue(reason, out int n) ? n : 0;
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        #endregion
    }
}
