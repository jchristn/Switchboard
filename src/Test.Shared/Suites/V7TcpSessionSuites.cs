#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net.Security;
    using System.Security.Authentication;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 F11 and F12: TCP session history. Unit cases cover the TLS ClientHello parser (real captures from SslStream and
    /// OpenSSL, malformed and non-TLS input, split delivery, the time limit), the close reason mapping and label values,
    /// the time series aggregator, the query parser, the settings, the OpenAPI document, and storage on the active
    /// database provider. Integration cases (<c>V7TcpSessionSuites.Integration.cs</c>) produce every close reason over
    /// real sockets.
    /// </summary>
    public static partial class V7TcpSessionSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_TcpSessions";

        // A ClientHello captured from LibreSSL 3.3.6 (openssl s_client -servername openssl.example.test).
        private const string OpenSslClientHelloHex =
            "1603010137010001330303ad5b3dd023669be41d53173bd5eb6be705e531f0da682ab14229498e7f0179362045fede6e5e2a7eeaa5f0d9febcb0"
            + "b18d84f1be5598fa6f4acddb29079f431e210062130313021301cca9cca8ccaac030c02cc028c024c014c00a009f006b0039ff8500c400880081"
            + "009d003d003500c00084c02fc02bc027c023c013c009009e0067003300be0045009c003c002f00ba0041c011c00700050004c012c0080016000a"
            + "00ff01000088002b0009080304030303020301003300260024001d0020878b18a2f4b67c5aacdd0c5883ce41cff596e8889000350a5979ea87f5"
            + "fd400d0000001900170000146f70656e73736c2e6578616d706c652e74657374000b00020100000a000a0008001d00170018001900230000000d"
            + "0018001608060601060308050501050308040401040302010203";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ParserOpenSslCapture", "A real OpenSSL ClientHello yields its server name", () =>
                {
                    byte[] hello = Convert.FromHexString(OpenSslClientHelloHex);
                    Check.Equal(TlsClientHelloParseResultEnum.Found, TlsClientHelloParser.TryReadServerName(hello, out string? name), "result");
                    Check.Equal("openssl.example.test", name, "server name");

                    // Bytes after the first record (the next record or application data) are ignored.
                    byte[] more = hello.Concat(new byte[] { 0x17, 0x03, 0x03, 0x00, 0x01, 0xFF }).ToArray();
                    Check.Equal(TlsClientHelloParseResultEnum.Found, TlsClientHelloParser.TryReadServerName(more, out name), "trailing bytes");
                }),

                PolicyTestKit.AsyncCase(s, "ParserSslStreamCapture", "A real .NET SslStream ClientHello yields its server name, in lower case", async () =>
                {
                    byte[] hello = await CaptureClientHelloAsync("Api.Example.Test").ConfigureAwait(false);
                    Check.True(hello.Length > 5 && hello[0] == 0x16, "a TLS handshake record was captured");
                    Check.Equal(TlsClientHelloParseResultEnum.Found, TlsClientHelloParser.TryReadServerName(hello, out string? name), "result");
                    Check.Equal("api.example.test", name, "server name");
                }),

                PolicyTestKit.AsyncCase(s, "ParserNoServerName", "A ClientHello for an IP address carries no server name", async () =>
                {
                    byte[] hello = await CaptureClientHelloAsync("127.0.0.1").ConfigureAwait(false);
                    Check.Equal(TlsClientHelloParseResultEnum.NoServerName, TlsClientHelloParser.TryReadServerName(hello, out string? name), "result");
                    Check.True(name == null, "no name");
                }),

                PolicyTestKit.Case(s, "ParserNotTls", "Plain text protocols and other record types are not TLS", () =>
                {
                    foreach (string text in new[] { "GET / HTTP/1.1\r\nHost: a\r\n\r\n", "*1\r\n$4\r\nPING\r\n", "SSH-2.0-OpenSSH_9.6\r\n" })
                        Check.Equal(TlsClientHelloParseResultEnum.NotTls, TlsClientHelloParser.TryReadServerName(Encoding.ASCII.GetBytes(text), out _), text.Trim());
                    Check.Equal(TlsClientHelloParseResultEnum.NotTls, TlsClientHelloParser.TryReadServerName(new byte[] { 0x17, 0x03, 0x03, 0x00, 0x10 }, out _), "application data record");
                    Check.Equal(TlsClientHelloParseResultEnum.NotTls, TlsClientHelloParser.TryReadServerName(new byte[] { 0x16, 0x02 }, out _), "wrong major version");
                    Check.Equal(TlsClientHelloParseResultEnum.NotTls, TlsClientHelloParser.TryReadServerName(new byte[] { 0x16, 0x03, 0x09 }, out _), "unknown minor version");
                    Check.Equal(TlsClientHelloParseResultEnum.NeedMoreData, TlsClientHelloParser.TryReadServerName(Array.Empty<byte>(), out _), "nothing yet");
                }),

                PolicyTestKit.Case(s, "ParserNeedsMoreData", "Every prefix of a ClientHello asks for more data, and never throws", () =>
                {
                    byte[] hello = Convert.FromHexString(OpenSslClientHelloHex);
                    for (int i = 0; i < hello.Length; i++)
                    {
                        TlsClientHelloParseResultEnum result = TlsClientHelloParser.TryReadServerName(hello.AsSpan(0, i), out string? name);
                        Check.Equal(TlsClientHelloParseResultEnum.NeedMoreData, result, "prefix " + i);
                        Check.True(name == null, "no name at prefix " + i);
                    }
                }),

                PolicyTestKit.Case(s, "ParserMalformed", "Malformed records, lengths, extensions, and host names are rejected; random damage never throws", () =>
                {
                    byte[] hello = Convert.FromHexString(OpenSslClientHelloHex);

                    byte[] tooLong = (byte[])hello.Clone();
                    tooLong[3] = 0x40;
                    tooLong[4] = 0x01;
                    Check.Equal(TlsClientHelloParseResultEnum.Malformed, TlsClientHelloParser.TryReadServerName(tooLong, out _), "record over 16384 bytes");

                    byte[] serverHello = (byte[])hello.Clone();
                    serverHello[5] = 0x02;
                    Check.Equal(TlsClientHelloParseResultEnum.Malformed, TlsClientHelloParser.TryReadServerName(serverHello, out _), "not a ClientHello");

                    int sni = IndexOf(hello, Encoding.ASCII.GetBytes("openssl.example.test"));
                    byte[] badChar = (byte[])hello.Clone();
                    badChar[sni + 3] = (byte)'/';
                    Check.Equal(TlsClientHelloParseResultEnum.Malformed, TlsClientHelloParser.TryReadServerName(badChar, out string? name), "invalid character");
                    Check.True(name == null, "no name for an invalid host name");

                    byte[] emptyLabel = (byte[])hello.Clone();
                    emptyLabel[sni] = (byte)'.';
                    Check.Equal(TlsClientHelloParseResultEnum.Malformed, TlsClientHelloParser.TryReadServerName(emptyLabel, out _), "empty label");

                    byte[] nameOverrun = (byte[])hello.Clone();
                    nameOverrun[sni - 1] = 0xFF;
                    Check.Equal(TlsClientHelloParseResultEnum.Malformed, TlsClientHelloParser.TryReadServerName(nameOverrun, out _), "name length past the extension");

                    byte[] badSession = (byte[])hello.Clone();
                    badSession[5 + 4 + 34] = 33;
                    Check.Equal(TlsClientHelloParseResultEnum.Malformed, TlsClientHelloParser.TryReadServerName(badSession, out _), "session id over 32 bytes");

                    Random random = new Random(7);
                    for (int i = 0; i < 5000; i++)
                    {
                        byte[] damaged = (byte[])hello.Clone();
                        int edits = 1 + random.Next(4);
                        for (int e = 0; e < edits; e++) damaged[5 + random.Next(damaged.Length - 5)] = (byte)random.Next(256);
                        TlsClientHelloParseResultEnum result = TlsClientHelloParser.TryReadServerName(damaged, out string? damagedName);
                        if (result == TlsClientHelloParseResultEnum.Found)
                            Check.True(damagedName != null && damagedName.All(c => Char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.'), "a found name is a host name");
                        int cut = random.Next(damaged.Length);
                        TlsClientHelloParser.TryReadServerName(damaged.AsSpan(0, cut), out _);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "CaptureSplitAndUnchanged", "The capture reads a ClientHello delivered a byte at a time and never changes the bytes", async () =>
                {
                    byte[] hello = await CaptureClientHelloAsync("split.example.test").ConfigureAwait(false);
                    byte[] copy = (byte[])hello.Clone();
                    TlsSniCapture capture = new TlsSniCapture(Stopwatch.GetTimestamp());
                    long now = Stopwatch.GetTimestamp();
                    for (int i = 0; i < hello.Length && !capture.Done; i++) capture.Inspect(hello.AsSpan(i, 1), now);
                    Check.True(capture.Done, "done");
                    Check.Equal("split.example.test", capture.HostName, "server name");
                    Check.True(hello.SequenceEqual(copy), "the relayed bytes are unchanged");

                    TlsSniCapture whole = new TlsSniCapture(Stopwatch.GetTimestamp());
                    whole.Inspect(hello);
                    Check.Equal("split.example.test", whole.HostName, "in one read");
                    Check.True(hello.SequenceEqual(copy), "unchanged after one read");
                }),

                PolicyTestKit.Case(s, "CaptureNonTlsStops", "A plain text first read ends the capture with no name", () =>
                {
                    TlsSniCapture capture = new TlsSniCapture(Stopwatch.GetTimestamp());
                    capture.Inspect(Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n"));
                    Check.True(capture.Done, "done");
                    Check.Equal(TlsClientHelloParseResultEnum.NotTls, capture.Result, "not TLS");
                    Check.True(capture.HostName == null, "no name");
                }),

                PolicyTestKit.Case(s, "CaptureTimeout", "Bytes that first arrive more than TimeoutMs after accept are not inspected", () =>
                {
                    byte[] hello = Convert.FromHexString(OpenSslClientHelloHex);
                    long accepted = Stopwatch.GetTimestamp();
                    long late = accepted + (long)(Stopwatch.Frequency * (TlsSniCapture.TimeoutMs + 50) / 1000.0);
                    TlsSniCapture capture = new TlsSniCapture(accepted);
                    capture.Inspect(hello, late);
                    Check.True(capture.Done, "done");
                    Check.True(capture.HostName == null, "no name after the time limit");

                    long early = accepted + (long)(Stopwatch.Frequency * (TlsSniCapture.TimeoutMs - 50) / 1000.0);
                    TlsSniCapture inTime = new TlsSniCapture(accepted);
                    inTime.Inspect(hello.AsSpan(0, 10), early);
                    Check.False(inTime.Done, "waiting for the rest");
                    inTime.Inspect(hello.AsSpan(10), late);
                    Check.True(inTime.Done && inTime.HostName == null, "the rest arrived too late");
                    Check.Equal(16389, TlsSniCapture.MaxBytes, "MaxBytes");
                    Check.Equal(250, TlsSniCapture.TimeoutMs, "TimeoutMs");
                }),

                PolicyTestKit.Case(s, "CloseReasonMapping", "Every close reason has an outcome group, a unique label, and parses by name or label", () =>
                {
                    Dictionary<TcpCloseReasonEnum, TcpOutcomeEnum> expected = new Dictionary<TcpCloseReasonEnum, TcpOutcomeEnum>
                    {
                        [TcpCloseReasonEnum.ClientFin] = TcpOutcomeEnum.Clean,
                        [TcpCloseReasonEnum.OriginFin] = TcpOutcomeEnum.Clean,
                        [TcpCloseReasonEnum.ClientRst] = TcpOutcomeEnum.ResetOrTimeout,
                        [TcpCloseReasonEnum.OriginRst] = TcpOutcomeEnum.ResetOrTimeout,
                        [TcpCloseReasonEnum.IdleTimeout] = TcpOutcomeEnum.ResetOrTimeout,
                        [TcpCloseReasonEnum.LifetimeExceeded] = TcpOutcomeEnum.ResetOrTimeout,
                        [TcpCloseReasonEnum.ConnectRefused] = TcpOutcomeEnum.DialFailure,
                        [TcpCloseReasonEnum.ConnectTimeout] = TcpOutcomeEnum.DialFailure,
                        [TcpCloseReasonEnum.DnsError] = TcpOutcomeEnum.DialFailure,
                        [TcpCloseReasonEnum.NoHealthyOrigin] = TcpOutcomeEnum.DialFailure,
                        [TcpCloseReasonEnum.RejectedLimit] = TcpOutcomeEnum.Rejected,
                        [TcpCloseReasonEnum.RejectedFilter] = TcpOutcomeEnum.Rejected,
                        [TcpCloseReasonEnum.NoEndpoint] = TcpOutcomeEnum.Rejected,
                        [TcpCloseReasonEnum.Drained] = TcpOutcomeEnum.Drained,
                        [TcpCloseReasonEnum.ShutDown] = TcpOutcomeEnum.Drained,
                        [TcpCloseReasonEnum.ProxyProtocolRejected] = TcpOutcomeEnum.Rejected,
                        [TcpCloseReasonEnum.HandlerClosed] = TcpOutcomeEnum.Clean,
                        [TcpCloseReasonEnum.HandlerError] = TcpOutcomeEnum.ResetOrTimeout
                    };
                    Check.Equal(expected.Count, Enum.GetValues<TcpCloseReasonEnum>().Length, "every reason mapped");
                    HashSet<string> labels = new HashSet<string>();
                    foreach (TcpCloseReasonEnum reason in Enum.GetValues<TcpCloseReasonEnum>())
                    {
                        Check.Equal(expected[reason], TcpCloseReasons.ToOutcome(reason), reason.ToString());
                        Check.Equal(expected[reason] != TcpOutcomeEnum.Clean, TcpCloseReasons.IsError(reason), "error " + reason);
                        string label = TcpCloseReasons.LabelOf(reason);
                        Check.True(labels.Add(label), "unique label " + label);
                        Check.True(TcpCloseReasons.TryParse(reason.ToString().ToLowerInvariant(), out TcpCloseReasonEnum byName) && byName == reason, "by name " + reason);
                        Check.True(TcpCloseReasons.TryParse(label, out TcpCloseReasonEnum byLabel) && byLabel == reason, "by label " + label);
                    }
                    Check.False(TcpCloseReasons.TryParse("3", out _), "numeric rejected");
                    Check.False(TcpCloseReasons.TryParse("completed", out _), "old label rejected");
                    Check.False(TcpCloseReasons.TryParseOutcome("1", out _), "numeric outcome rejected");
                    Check.True(TcpCloseReasons.IsFailure(TcpOutcomeEnum.DialFailure) && TcpCloseReasons.IsFailure(TcpOutcomeEnum.ResetOrTimeout) && TcpCloseReasons.IsFailure(TcpOutcomeEnum.Rejected), "failures");
                    Check.False(TcpCloseReasons.IsFailure(TcpOutcomeEnum.Clean) || TcpCloseReasons.IsFailure(TcpOutcomeEnum.Drained), "not failures");
                    Check.Equal("\"LifetimeExceeded\"", JsonSerializer.Serialize(TcpCloseReasonEnum.LifetimeExceeded), "serialized as a string");
                    Check.Equal("\"ResetOrTimeout\"", JsonSerializer.Serialize(TcpOutcomeEnum.ResetOrTimeout), "outcome serialized as a string");
                }),

                PolicyTestKit.Case(s, "TelemetryReasonLabels", "The duration reason labels are the F11.2 close reason labels; completed and reset are gone", () =>
                {
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.ClientFin), TcpTelemetry.CloseReason.ClientFin, "client_fin");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.OriginFin), TcpTelemetry.CloseReason.OriginFin, "origin_fin");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.ClientRst), TcpTelemetry.CloseReason.ClientRst, "client_rst");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.OriginRst), TcpTelemetry.CloseReason.OriginRst, "origin_rst");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.IdleTimeout), TcpTelemetry.CloseReason.IdleTimeout, "idle_timeout");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.LifetimeExceeded), TcpTelemetry.CloseReason.Lifetime, "lifetime");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.Drained), TcpTelemetry.CloseReason.Drained, "drained");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.ShutDown), TcpTelemetry.CloseReason.ShutDown, "shut_down");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.ConnectRefused), TcpTelemetry.ConnectOutcome.ConnectRefused, "connect_refused");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.ConnectTimeout), TcpTelemetry.ConnectOutcome.ConnectTimeout, "connect_timeout");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.DnsError), TcpTelemetry.ConnectOutcome.DnsError, "dns_error");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.NoHealthyOrigin), TcpTelemetry.ConnectOutcome.NoHealthyOrigin, "no_healthy_origin");
                    Check.True(typeof(TcpTelemetry.CloseReason).GetField("Completed") == null && typeof(TcpTelemetry.CloseReason).GetField("Reset") == null, "old values removed");
                    Check.True(SwitchboardTelemetry.DurationHistogramNames.Contains("switchboard_tcp_connect_duration_seconds"), "connect duration buckets");
                    Check.True(SwitchboardTelemetry.ConnectionBytesHistogramNames.Contains("switchboard_tcp_connection_bytes"), "connection bytes buckets");
                    double[] bytes = SwitchboardTelemetry.ConnectionBytesBucketBoundaries;
                    Check.True(bytes.Length > 1 && bytes.Zip(bytes.Skip(1), (a, b) => b == a * 2).All(x => x), "powers of two");
                }),

                PolicyTestKit.Case(s, "AggregatorBuckets", "The time series counts by close time, outcome, bytes, latency, and concurrency", () =>
                {
                    DateTime start = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
                    TcpSessionTimeSeriesAggregator agg = new TcpSessionTimeSeriesAggregator(start, start.AddHours(2), 60);
                    // Two sessions open together for the first 30 minutes; one spans into the second hour.
                    agg.Add(Session(start, start.AddMinutes(30), TcpCloseReasonEnum.ClientFin, 100, 1000, 2.0));
                    agg.Add(Session(start, start.AddMinutes(90), TcpCloseReasonEnum.OriginRst, 10, 20, 4.0));
                    agg.Add(Session(start.AddMinutes(95), start.AddMinutes(95), TcpCloseReasonEnum.RejectedFilter, 0, 0, null));
                    agg.Add(Session(start.AddMinutes(100), start.AddMinutes(110), TcpCloseReasonEnum.Drained, 1, 1, 1.0));
                    agg.Add(Session(start.AddHours(-1), start.AddMinutes(-1), TcpCloseReasonEnum.ClientFin, 5, 5, 1.0));
                    List<TcpSessionTimeSeriesBucket> buckets = agg.Build();
                    Check.Equal(2, buckets.Count, "two buckets");

                    TcpSessionTimeSeriesBucket first = buckets[0];
                    Check.Equal(1L, first.Total, "first total");
                    Check.Equal(1L, first.Clean, "first clean");
                    Check.Equal(100L, first.BytesIn, "bytes in");
                    Check.Equal(1000L, first.BytesOut, "bytes out");
                    Check.Equal(2L, first.PeakActiveConnections, "peak of two");
                    Check.True(Math.Abs(first.AvgActiveConnections - 1.5) < 0.01, "average 1.5, got " + first.AvgActiveConnections);
                    Check.Equal(2.0, first.AvgConnectLatencyMs, "latency");

                    TcpSessionTimeSeriesBucket second = buckets[1];
                    Check.Equal(3L, second.Total, "second total");
                    Check.Equal(1L, second.ResetOrTimeout, "reset");
                    Check.Equal(1L, second.Rejected, "rejected");
                    Check.Equal(1L, second.Drained, "drained");
                    Check.Equal(2L, second.Failure, "reset and rejected fail");
                    Check.Equal(1L, second.Success, "drained does not fail");
                    Check.Equal(second.Total, second.Clean + second.DialFailure + second.ResetOrTimeout + second.Rejected + second.Drained, "outcomes add up");
                    Check.Equal(2.5, second.AvgConnectLatencyMs, "mean of those that connected");
                    Check.True(Math.Abs(second.AvgActiveConnections - (30.0 + 10.0) / 60.0) < 0.01, "average " + second.AvgActiveConnections);
                }),

                PolicyTestKit.Case(s, "QueryParser", "The query string parser reads the TCP session filters and names a bad one", () =>
                {
                    NameValueCollection good = new NameValueCollection
                    {
                        ["listener"] = "resp", ["tcpEndpoint"] = "ep", ["origin"] = "o1", ["clientIp"] = "192.0.2.10",
                        ["closeReason"] = "ClientFin,origin_rst", ["outcome"] = "clean", ["minDurationMs"] = "1.5", ["minBytes"] = "1024"
                    };
                    Check.True(EnumerationQueryParser.TryParse(good, out TcpSessionEnumerationQuery q, out string? error), error ?? "parsed");
                    Check.Equal("resp", q.ListenerId, "listener");
                    Check.Equal("ep", q.TcpEndpointIdentifier, "tcpEndpoint");
                    Check.Equal("o1", q.OriginIdentifier, "origin");
                    Check.Equal("192.0.2.10", q.ClientIp, "clientIp");
                    Check.Equal("ClientFin,origin_rst", q.CloseReason, "closeReason");
                    Check.True(q.MinDurationMs == 1.5 && q.MinBytes == 1024, "minimums");

                    foreach (KeyValuePair<string, string> bad in new[]
                    {
                        new KeyValuePair<string, string>("closeReason", "ClientFin,completed"),
                        new KeyValuePair<string, string>("outcome", "Success"),
                        new KeyValuePair<string, string>("minDurationMs", "-1"),
                        new KeyValuePair<string, string>("minBytes", "-5"),
                        new KeyValuePair<string, string>("minBytes", "lots")
                    })
                    {
                        NameValueCollection nv = new NameValueCollection { [bad.Key] = bad.Value };
                        Check.False(EnumerationQueryParser.TryParse(nv, out TcpSessionEnumerationQuery _, out string? message), bad.Key + "=" + bad.Value);
                        Check.Contains(message ?? "", "'" + bad.Key + "'", "names " + bad.Key);
                    }

                    NameValueCollection active = new NameValueCollection { ["listener"] = "resp", ["clientIp"] = "::1" };
                    Check.True(EnumerationQueryParser.TryParse(active, out TcpActiveSessionEnumerationQuery a, out _), "active parsed");
                    Check.True(a.ListenerId == "resp" && a.ClientIp == "::1", "active filters");
                }),

                PolicyTestKit.Case(s, "SettingsDefaults", "TcpSessionHistory defaults, clamping, and CaptureSni default and JSON", () =>
                {
                    SwitchboardSettings defaults = new SwitchboardSettings();
                    Check.True(defaults.TcpSessionHistory.Enable, "enabled by default");
                    Check.Equal(7, defaults.TcpSessionHistory.RetentionDays, "7 days");
                    TcpSessionHistorySettings clamp = new TcpSessionHistorySettings { RetentionDays = -3 };
                    Check.Equal(0, clamp.RetentionDays, "clamped to 0");
                    clamp.RetentionDays = 99999;
                    Check.Equal(3650, clamp.RetentionDays, "clamped to 3650");
                    Check.True(new TcpListenerSettings().CaptureSni, "CaptureSni on by default");

                    string json = "{ \"TcpSessionHistory\": { \"Enable\": false, \"RetentionDays\": 14 }, \"Listeners\": { \"Tcp\": [ { \"Id\": \"mysql\", \"Port\": 3306, \"CaptureSni\": false } ] } }";
                    SwitchboardSettings read = JsonSerializer.Deserialize<SwitchboardSettings>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
                    Check.False(read.TcpSessionHistory.Enable, "Enable read");
                    Check.Equal(14, read.TcpSessionHistory.RetentionDays, "RetentionDays read");
                    Check.False(read.Listeners.Tcp.Single().CaptureSni, "CaptureSni read");
                }),

                PolicyTestKit.Case(s, "OpenApiDescribesSessions", "The OpenAPI document has the TCP session schemas and routes", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        foreach (string name in new[] { "TcpSessionRecord", "TcpActiveSession", "TcpSessionEnumerationQuery", "TcpActiveSessionEnumerationQuery", "TcpSessionRecordEnumerationResult", "TcpActiveSessionEnumerationResult", "TcpSessionStats", "TcpSessionTimeSeries" })
                            Check.True(schemas.TryGetProperty(name, out _), "schema " + name);
                        JsonElement record = schemas.GetProperty("TcpSessionRecord").GetProperty("properties");
                        Check.True(record.TryGetProperty("ConnectionGUID", out _) && record.TryGetProperty("SniHostname", out _), "record fields");
                        JsonElement paths = doc.RootElement.GetProperty("paths");
                        foreach (string path in new[] { "/tcp-sessions", "/tcp-sessions/enumerate", "/tcp-sessions/{id}", "/tcp-sessions/stats", "/tcp-sessions/timeseries", "/tcp-sessions/cleanup", "/tcp-sessions/active", "/tcp-sessions/active/enumerate" })
                            Check.True(paths.EnumerateObject().Any(p => p.Name.EndsWith(path, StringComparison.Ordinal)), "path " + path);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "StorageRoundTrip", "tcp_session_history stores every field, nulls included, and reads back by id and GUID", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        DateTime t = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
                        TcpSessionRecord full = Session(t, t.AddMilliseconds(1234.5), TcpCloseReasonEnum.ClientFin, 3000000000L, 8388608, 1.8);
                        full.InstanceId = "sb-a:9000";
                        full.DnsMs = 0.25;
                        full.TcpConnectMs = 1.25;
                        full.ProxyHeaderMs = 0.125;
                        full.ConnectAttempts = 2;
                        full.ProxyProtocol = true;
                        full.SniHostname = "db.example.test";
                        TcpSessionRecord stored = await db.Client.TcpSessions.CreateAsync(full).ConfigureAwait(false);
                        Check.True(stored.Id > 0, "id assigned");

                        TcpSessionRecord? back = await db.Client.TcpSessions.GetByIdAsync(stored.Id).ConfigureAwait(false);
                        Check.True(back != null, "by id");
                        Check.Equal(full.ConnectionGUID, back!.ConnectionGUID, "guid");
                        Check.Equal("sb-a:9000", back.InstanceId, "instance");
                        Check.Equal(full.ListenerId, back.ListenerId, "listener");
                        Check.Equal(full.TcpEndpointIdentifier, back.TcpEndpointIdentifier, "endpoint");
                        Check.Equal(full.OriginIdentifier, back.OriginIdentifier, "origin");
                        Check.Equal(full.ClientAddress, back.ClientAddress, "client");
                        Check.Equal(full.ClientPort, back.ClientPort, "client port");
                        Check.Equal(full.OriginAddress, back.OriginAddress, "origin address");
                        Check.Equal(full.OriginPort, back.OriginPort, "origin port");
                        Check.Equal(full.ConnectedUtc, back.ConnectedUtc, "connected");
                        Check.Equal(full.OriginConnectedUtc, back.OriginConnectedUtc, "origin connected");
                        Check.Equal(full.ClosedUtc, back.ClosedUtc, "closed");
                        Check.Equal(DateTimeKind.Utc, back.ClosedUtc.Kind, "UTC kind");
                        Check.Equal(1.8, back.ConnectLatencyMs, "latency");
                        Check.Equal(0.25, back.DnsMs, "dns");
                        Check.Equal(1.25, back.TcpConnectMs, "tcp connect");
                        Check.Equal(0.125, back.ProxyHeaderMs, "proxy header");
                        Check.Equal(2, back.ConnectAttempts, "attempts");
                        Check.Equal(1234.5, back.DurationMs, "duration");
                        Check.Equal(3000000000L, back.BytesFromClient, "bytes in past 2^31");
                        Check.Equal(8388608L, back.BytesToClient, "bytes out");
                        Check.Equal(TcpCloseReasonEnum.ClientFin, back.CloseReason, "reason");
                        Check.Equal(TcpOutcomeEnum.Clean, back.Outcome, "outcome");
                        Check.True(back.ProxyProtocol, "proxy protocol");
                        Check.Equal("db.example.test", back.SniHostname, "sni");

                        TcpSessionRecord sparse = new TcpSessionRecord
                        {
                            ConnectionGUID = Guid.NewGuid(), ListenerId = "resp", ConnectedUtc = t, ClosedUtc = t,
                            CloseReason = TcpCloseReasonEnum.NoEndpoint, Outcome = TcpOutcomeEnum.Rejected
                        };
                        await db.Client.TcpSessions.CreateManyAsync(new List<TcpSessionRecord> { sparse }).ConfigureAwait(false);
                        TcpSessionRecord? sparseBack = await db.Client.TcpSessions.GetByConnectionGuidAsync(sparse.ConnectionGUID).ConfigureAwait(false);
                        Check.True(sparseBack != null, "by guid");
                        Check.True(sparseBack!.TcpEndpointIdentifier == null && sparseBack.OriginIdentifier == null && sparseBack.OriginAddress == null
                            && sparseBack.OriginPort == null && sparseBack.OriginConnectedUtc == null && sparseBack.ConnectLatencyMs == null
                            && sparseBack.DnsMs == null && sparseBack.SniHostname == null && sparseBack.InstanceId == null, "nulls stay null");
                        Check.True(await db.Client.TcpSessions.GetByIdAsync(999999).ConfigureAwait(false) == null, "missing id");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "StorageFiltersAndCleanup", "Enumeration filters, paging, counts per outcome, and retention cleanup run in the database", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        DateTime t = DateTime.UtcNow.AddMinutes(-30);
                        List<TcpSessionRecord> rows = new List<TcpSessionRecord>();
                        TcpCloseReasonEnum[] reasons = Enum.GetValues<TcpCloseReasonEnum>();
                        for (int i = 0; i < 30; i++)
                        {
                            TcpSessionRecord r = Session(t.AddSeconds(i), t.AddSeconds(i).AddMilliseconds(i * 100), reasons[i % reasons.Length], i * 10, i, 1.0);
                            r.ListenerId = i % 2 == 0 ? "Resp" : "pg";
                            r.ClientAddress = "192.0.2." + (i % 3);
                            r.SniHostname = i == 7 ? "needle.example.test" : null;
                            rows.Add(r);
                        }
                        TcpSessionRecord old = Session(DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(-10), TcpCloseReasonEnum.ClientFin, 1, 1, 1.0);
                        old.ListenerId = "other";
                        old.ClientAddress = "198.51.100.1";
                        rows.Add(old);
                        Check.Equal(31, await db.Client.TcpSessions.CreateManyAsync(rows).ConfigureAwait(false), "batch stored");
                        Check.Equal(31L, await db.Client.TcpSessions.CountAsync().ConfigureAwait(false), "count");

                        Dictionary<TcpOutcomeEnum, long> byOutcome = await db.Client.TcpSessions.CountByOutcomeAsync().ConfigureAwait(false);
                        Check.Equal(5, byOutcome.Count, "every outcome present");
                        Check.Equal(31L, byOutcome.Values.Sum(), "counts add up");

                        Check.Equal(15L, (await Enumerate(db, q => q.ListenerId = "resp").ConfigureAwait(false)).TotalRecords, "listener case-insensitive");
                        Check.Equal(10L, (await Enumerate(db, q => q.ClientIp = "192.0.2.1").ConfigureAwait(false)).TotalRecords, "client ip");
                        long finOrRst = rows.Count(r => r.CloseReason == TcpCloseReasonEnum.ClientFin || r.CloseReason == TcpCloseReasonEnum.OriginRst);
                        Check.Equal(finOrRst, (await Enumerate(db, q => q.CloseReason = "ClientFin, origin_rst").ConfigureAwait(false)).TotalRecords, "close reason list");
                        long dial = rows.Count(r => r.Outcome == TcpOutcomeEnum.DialFailure || r.Outcome == TcpOutcomeEnum.Rejected);
                        Check.Equal(dial, (await Enumerate(db, q => q.Outcome = "DialFailure,rejected").ConfigureAwait(false)).TotalRecords, "outcome list");
                        Check.Equal((long)rows.Count(r => r.DurationMs >= 2000), (await Enumerate(db, q => q.MinDurationMs = 2000).ConfigureAwait(false)).TotalRecords, "min duration");
                        Check.Equal((long)rows.Count(r => r.BytesFromClient + r.BytesToClient >= 200), (await Enumerate(db, q => q.MinBytes = 200).ConfigureAwait(false)).TotalRecords, "min bytes");
                        EnumerationResult<TcpSessionRecord> found = await Enumerate(db, q => q.Search = "needle").ConfigureAwait(false);
                        Check.True(found.TotalRecords == 1 && found.Objects[0].SniHostname == "needle.example.test", "search matches the server name");

                        EnumerationResult<TcpSessionRecord> newest = await Enumerate(db, q => q.MaxResults = 5).ConfigureAwait(false);
                        Check.Equal(5, newest.Objects.Count, "page size");
                        Check.True(newest.Objects.Zip(newest.Objects.Skip(1), (a, b) => a.ClosedUtc >= b.ClosedUtc).All(x => x), "newest first by close time");
                        EnumerationResult<TcpSessionRecord> next = await Enumerate(db, q => { q.MaxResults = 5; q.ContinuationToken = newest.ContinuationToken; }).ConfigureAwait(false);
                        Check.False(next.Objects.Any(o => newest.Objects.Any(n => n.Id == o.Id)), "the next page does not repeat");

                        await Check.ThrowsAsync<EnumerationQueryException>(() => Enumerate(db, q => q.MinBytes = -1), "negative minBytes is a 400").ConfigureAwait(false);
                        await Check.ThrowsAsync<EnumerationQueryException>(() => Enumerate(db, q => q.CloseReason = "Completed"), "unknown close reason is a 400").ConfigureAwait(false);

                        Check.Equal(1, await db.Client.TcpSessions.DeleteOlderThanAsync(DateTime.UtcNow.AddDays(-7)).ConfigureAwait(false), "retention deletes the old row");
                        Check.True(await db.Client.TcpSessions.GetByConnectionGuidAsync(old.ConnectionGUID).ConfigureAwait(false) == null, "old row gone");
                        Check.Equal(30L, await db.Client.TcpSessions.CountAsync().ConfigureAwait(false), "the rest kept");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 TCP session history (unit)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TcpSessionRecord Session(DateTime connected, DateTime closed, TcpCloseReasonEnum reason, long bytesIn, long bytesOut, double? latencyMs)
        {
            bool reached = latencyMs.HasValue;
            return new TcpSessionRecord
            {
                ConnectionGUID = Guid.NewGuid(),
                ListenerId = "resp",
                TcpEndpointIdentifier = "resp-ep",
                OriginIdentifier = reached ? "redis-1" : null,
                ClientAddress = "192.0.2.10",
                ClientPort = 51234,
                OriginAddress = reached ? "10.0.0.5" : null,
                OriginPort = reached ? 6379 : null,
                ConnectedUtc = connected,
                OriginConnectedUtc = reached ? connected.AddTicks(TimeSpan.FromMilliseconds(latencyMs!.Value).Ticks) : null,
                ClosedUtc = closed,
                ConnectLatencyMs = latencyMs,
                ConnectAttempts = reached ? 1 : 0,
                DurationMs = (closed - connected).TotalMilliseconds,
                BytesFromClient = bytesIn,
                BytesToClient = bytesOut,
                CloseReason = reason,
                Outcome = TcpCloseReasons.ToOutcome(reason)
            };
        }

        private static async Task<EnumerationResult<TcpSessionRecord>> Enumerate(TempDatabase db, Action<TcpSessionEnumerationQuery> configure)
        {
            TcpSessionEnumerationQuery query = new TcpSessionEnumerationQuery();
            configure(query);
            return await db.Client.TcpSessions.EnumerateAsync(query).ConfigureAwait(false);
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
            }
            throw new InvalidOperationException("needle not found");
        }

        // The first TLS record a .NET SslStream client writes for a server name: the platform's own ClientHello.
        private static async Task<byte[]> CaptureClientHelloAsync(string targetHost)
        {
            HelloCaptureStream capture = new HelloCaptureStream();
            using (SslStream ssl = new SslStream(capture, false, (sender, cert, chain, errors) => true))
            {
                try
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    {
                        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = targetHost }, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException || e is AuthenticationException || e is OperationCanceledException)
                {
                    // Expected: nothing answers the ClientHello.
                }
            }

            byte[] written = capture.Written.ToArray();
            if (written.Length < 5) throw new InvalidOperationException("no ClientHello was written");
            int length = 5 + ((written[3] << 8) | written[4]);
            return written.AsSpan(0, Math.Min(length, written.Length)).ToArray();
        }

        #endregion
    }
}
