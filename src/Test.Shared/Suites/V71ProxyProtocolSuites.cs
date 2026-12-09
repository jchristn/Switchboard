#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.1 E9: inbound PROXY protocol v2 on TCP listeners. Unit cases cover the header parser (IPv4, IPv6, LOCAL,
    /// families without addresses, TLVs, every truncation, bad versions, commands, families, and lengths, the 64 KiB
    /// limit), the result and close reason mappings, the listener settings and their validation codes, the metric
    /// labels, the OpenAPI document, and storage and migration of the new session columns on the active database
    /// provider. Integration cases (<c>V71ProxyProtocolSuites.Integration.cs</c>) run real sockets, including the
    /// two-hop chain.
    /// </summary>
    public static partial class V71ProxyProtocolSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_ProxyProtocol";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ParseIpv4", "A header built by the writer parses back to its IPv4 addresses and ports, TLV skipped", () =>
                {
                    byte[] header = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("198.51.100.7"), 51234), new IPEndPoint(IPAddress.Parse("203.0.113.1"), 6379), "edge");
                    byte[] withData = header.Concat(Encoding.ASCII.GetBytes("PING\r\n")).ToArray();
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(withData, out ProxyProtocolV2Header? h), "result");
                    Check.Equal(ProxyProtocolV2CommandEnum.Proxy, h!.Command, "command");
                    Check.Equal("198.51.100.7", h.Source!.Address.ToString(), "source address");
                    Check.Equal(51234, h.Source.Port, "source port");
                    Check.Equal("203.0.113.1", h.Destination!.Address.ToString(), "destination address");
                    Check.Equal(6379, h.Destination.Port, "destination port");
                    Check.Equal(header.Length, h.TotalLength, "total length excludes the data after it");
                }),

                PolicyTestKit.Case(s, "ParseIpv6", "An IPv6 header parses to its addresses; an IPv4-mapped source comes back as IPv4", () =>
                {
                    byte[] header = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("2001:db8::7"), 443), new IPEndPoint(IPAddress.Parse("2001:db8::1"), 8443), null);
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(header, out ProxyProtocolV2Header? h), "result");
                    Check.Equal("2001:db8::7", h!.Source!.Address.ToString(), "source");
                    Check.Equal(443, h.Source.Port, "source port");
                    Check.Equal(8443, h.Destination!.Port, "destination port");
                    Check.Equal(52, h.TotalLength, "16 plus 36");

                    byte[] mixed = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("192.0.2.9"), 1000), new IPEndPoint(IPAddress.Parse("2001:db8::1"), 2000), null);
                    Check.Equal((byte)0x21, mixed[13], "sent as IPv6");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(mixed, out h), "mixed result");
                    Check.Equal("192.0.2.9", h!.Source!.Address.ToString(), "mapped source unmapped");
                }),

                PolicyTestKit.Case(s, "ParseLocal", "LOCAL headers are accepted with no addresses, with or without an address block", () =>
                {
                    byte[] bare = Header(0x20, 0x00, new byte[0]);
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(bare, out ProxyProtocolV2Header? h), "bare");
                    Check.Equal(ProxyProtocolV2CommandEnum.Local, h!.Command, "command");
                    Check.True(h.Source == null && h.Destination == null, "no addresses");
                    Check.Equal(16, h.TotalLength, "16 bytes");

                    byte[] withAddresses = Header(0x20, 0x11, new byte[12]);
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(withAddresses, out h), "with addresses");
                    Check.True(h!.Command == ProxyProtocolV2CommandEnum.Local && h.Source == null, "addresses ignored");
                }),

                PolicyTestKit.Case(s, "ParseNoAddressFamilies", "PROXY with UNSPEC or a UNIX stream family is accepted without addresses", () =>
                {
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(Header(0x21, 0x00, new byte[0]), out ProxyProtocolV2Header? h), "unspec");
                    Check.True(h!.Command == ProxyProtocolV2CommandEnum.Proxy && h.Source == null, "unspec has no source");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(Header(0x21, 0x31, new byte[216]), out h), "unix");
                    Check.True(h!.Source == null, "unix has no source");
                }),

                PolicyTestKit.Case(s, "ParseIncomplete", "Every proper prefix of a valid header is Incomplete; empty input too", () =>
                {
                    byte[] header = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("198.51.100.7"), 1), new IPEndPoint(IPAddress.Parse("203.0.113.1"), 2), "listener-with-tlv");
                    for (int n = 0; n < header.Length; n++)
                        Check.Equal(ProxyProtocolV2ParseResultEnum.Incomplete, ProxyProtocolV2.TryParse(new ReadOnlySpan<byte>(header, 0, n), out _), "prefix " + n);
                }),

                PolicyTestKit.Case(s, "ParseNotProxy", "Data that is not the v2 signature is NotProxyProtocol from its first wrong byte, v1 text included", () =>
                {
                    Check.Equal(ProxyProtocolV2ParseResultEnum.NotProxyProtocol, ProxyProtocolV2.TryParse(Encoding.ASCII.GetBytes("PROXY TCP4 1.2.3.4 5.6.7.8 1 2\r\n"), out _), "v1");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.NotProxyProtocol, ProxyProtocolV2.TryParse(Encoding.ASCII.GetBytes("G"), out _), "one byte");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.NotProxyProtocol, ProxyProtocolV2.TryParse(new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0B }, out _), "last signature byte wrong");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.NotProxyProtocol, ProxyProtocolV2.TryParse(new byte[] { 0x16, 0x03, 0x01 }, out _), "TLS");
                }),

                PolicyTestKit.Case(s, "ParseInvalid", "Bad version, command, family, transport, and short lengths are Invalid", () =>
                {
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x11, 0x11, new byte[12]), out _), "version 1");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x31, 0x11, new byte[12]), out _), "version 3");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x22, 0x11, new byte[12]), out _), "command 2");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x21, 0x12, new byte[12]), out _), "UDP over IPv4");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x21, 0x22, new byte[36]), out _), "UDP over IPv6");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x21, 0x41, new byte[12]), out _), "unknown family");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x21, 0x11, new byte[8]), out _), "IPv4 length 8");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(Header(0x21, 0x21, new byte[12]), out _), "IPv6 length 12");

                    // Invalid is known from the fixed part alone, before the rest arrives.
                    byte[] bad = Header(0x21, 0x11, new byte[8]);
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(new ReadOnlySpan<byte>(bad, 0, 16), out _), "fixed part only");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Invalid, ProxyProtocolV2.TryParse(new ReadOnlySpan<byte>(Header(0x11, 0x11, new byte[12]), 0, 13), out _), "version byte only");
                }),

                PolicyTestKit.Case(s, "ParseTooLarge", "A length past 64 KiB is TooLarge from the fixed part; exactly 64 KiB parses", () =>
                {
                    byte[] fixedPart = new byte[16];
                    Array.Copy(ProxyProtocolV2.Signature.ToArray(), fixedPart, 12);
                    fixedPart[12] = 0x21;
                    fixedPart[13] = 0x11;
                    fixedPart[14] = 0xFF;
                    fixedPart[15] = 0xFF;
                    Check.Equal(ProxyProtocolV2ParseResultEnum.TooLarge, ProxyProtocolV2.TryParse(fixedPart, out _), "65535");

                    int bodyLength = ProxyProtocolV2.MaxHeaderBytes - ProxyProtocolV2.FixedHeaderBytes;
                    byte[] max = Header(0x21, 0x11, new byte[bodyLength]);
                    Check.Equal(ProxyProtocolV2.MaxHeaderBytes, max.Length, "64 KiB");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(max, out ProxyProtocolV2Header? h), "largest allowed");
                    Check.Equal(ProxyProtocolV2.MaxHeaderBytes, h!.TotalLength, "length");

                    byte[] over = Header(0x21, 0x11, new byte[bodyLength + 1]);
                    Check.Equal(ProxyProtocolV2ParseResultEnum.TooLarge, ProxyProtocolV2.TryParse(over, out _), "one byte over");
                }),

                PolicyTestKit.Case(s, "Labels", "Every inbound result has a distinct lower-case label; the close reason maps to Rejected and ClientError", () =>
                {
                    List<string> labels = Enum.GetValues<ProxyProtocolInboundResultEnum>().Select(ProxyProtocolV2.LabelOf).ToList();
                    Check.Equal(8, labels.Count, "eight results");
                    Check.Equal(labels.Count, labels.Distinct().Count(), "distinct");
                    Check.True(labels.All(l => l == l.ToLowerInvariant() && !l.Contains(' ')), "lower case");
                    Check.Equal("too_large", ProxyProtocolV2.LabelOf(ProxyProtocolInboundResultEnum.TooLarge), "too_large");

                    Check.Equal(TcpOutcomeEnum.Rejected, TcpCloseReasons.ToOutcome(TcpCloseReasonEnum.ProxyProtocolRejected), "outcome");
                    Check.Equal(StatusClassEnum.ClientError, TcpCloseReasons.ToStatusClass(TcpCloseReasonEnum.ProxyProtocolRejected), "status class");
                    Check.Equal("proxy_protocol_rejected", TcpCloseReasons.LabelOf(TcpCloseReasonEnum.ProxyProtocolRejected), "label");
                    Check.True(TcpCloseReasons.IsError(TcpCloseReasonEnum.ProxyProtocolRejected), "an error for AlwaysRecordErrors");
                    Check.True(TcpCloseReasons.TryParse("proxy_protocol_rejected", out TcpCloseReasonEnum parsed) && parsed == TcpCloseReasonEnum.ProxyProtocolRejected, "parse label");
                    Check.Equal("\"ProxyProtocolRejected\"", JsonSerializer.Serialize(TcpCloseReasonEnum.ProxyProtocolRejected), "JSON name");
                }),

                PolicyTestKit.Case(s, "SettingsDefaults", "Listener PROXY settings: defaults, clamping, list cleanup, and JSON", () =>
                {
                    TcpListenerSettings d = new TcpListenerSettings();
                    Check.Equal(TcpAcceptProxyProtocolEnum.None, d.AcceptProxyProtocol, "None by default");
                    Check.Equal(0, d.TrustedProxies.Count, "no trusted proxies");
                    Check.Equal(3000, d.ProxyHeaderTimeoutMs, "3000 ms");
                    d.ProxyHeaderTimeoutMs = 1;
                    Check.Equal(100, d.ProxyHeaderTimeoutMs, "clamped up");
                    d.ProxyHeaderTimeoutMs = 999999;
                    Check.Equal(30000, d.ProxyHeaderTimeoutMs, "clamped down");
                    d.TrustedProxies = new List<string> { " 10.0.0.0/8 ", "", "  ", "192.0.2.1" };
                    Check.Equal("10.0.0.0/8,192.0.2.1", String.Join(",", d.TrustedProxies), "trimmed, blanks dropped");
                    d.TrustedProxies = null!;
                    Check.True(d.TrustedProxies != null && d.TrustedProxies.Count == 0, "null is empty");

                    string json = "{ \"Listeners\": { \"Tcp\": [ { \"Id\": \"resp\", \"Port\": 6380, \"AcceptProxyProtocol\": \"V2Optional\", \"TrustedProxies\": [ \"10.0.0.0/8\" ], \"ProxyHeaderTimeoutMs\": 500 } ] } }";
                    SwitchboardSettings read = JsonSerializer.Deserialize<SwitchboardSettings>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
                    TcpListenerSettings l = read.Listeners.Tcp.Single();
                    Check.Equal(TcpAcceptProxyProtocolEnum.V2Optional, l.AcceptProxyProtocol, "mode read");
                    Check.Equal("10.0.0.0/8", l.TrustedProxies.Single(), "trusted read");
                    Check.Equal(500, l.ProxyHeaderTimeoutMs, "timeout read");
                    string written = JsonSerializer.Serialize(l);
                    Check.Contains(written, "\"AcceptProxyProtocol\":\"V2Optional\"", "written as a name");
                }),

                PolicyTestKit.Case(s, "Validation", "ProxyProtocolTrustedProxiesRequired and ProxyProtocolTrustedProxyInvalid, each at its field", () =>
                {
                    Check.Equal(0, ValidateTcp(new TcpListenerSettings { Id = "a", Port = 7000 }).Count, "None needs nothing");
                    Check.Equal(0, ValidateTcp(new TcpListenerSettings { Id = "a", Port = 7000, AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2Optional, TrustedProxies = new List<string> { "10.0.0.0/8", "2001:db8::/32", "192.0.2.1" } }).Count, "valid list");

                    List<ListenerValidationIssue> missing = ValidateTcp(new TcpListenerSettings { Id = "a", Port = 7000, AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2 });
                    Check.Equal(1, missing.Count, "one issue");
                    Check.Equal(ListenerValidator.CodeProxyProtocolTrustedProxiesRequired, missing[0].Code, "required code");
                    Check.Equal("ProxyProtocolTrustedProxiesRequired", missing[0].Code, "code value");
                    Check.Equal("Listeners.Tcp[0].TrustedProxies", missing[0].Field, "field");
                    Check.Equal("a", missing[0].ListenerId, "listener");

                    List<ListenerValidationIssue> bad = ValidateTcp(new TcpListenerSettings { Id = "a", Port = 7000, AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2, TrustedProxies = new List<string> { "10.0.0.0/8", "not-an-address", "10.0.0.0/99" } });
                    Check.Equal(2, bad.Count, "two bad entries");
                    Check.True(bad.All(i => i.Code == "ProxyProtocolTrustedProxyInvalid"), "invalid code");
                    Check.Equal("Listeners.Tcp[0].TrustedProxies[1]", bad[0].Field, "first field");
                    Check.Equal("Listeners.Tcp[0].TrustedProxies[2]", bad[1].Field, "second field");

                    List<ListenerValidationIssue> unused = ValidateTcp(new TcpListenerSettings { Id = "a", Port = 7000, TrustedProxies = new List<string> { "nope" } });
                    Check.Equal("ProxyProtocolTrustedProxyInvalid", unused.Single().Code, "entries are checked even when None");

                    List<ListenerValidationIssue> many = ValidateTcp(new TcpListenerSettings { Id = "a", Port = 7000, AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2, TrustedProxies = Enumerable.Range(0, 257).Select(i => "10.0." + (i / 256) + "." + (i % 256)).ToList() });
                    Check.Equal("ProxyProtocolTrustedProxyInvalid", many.Single().Code, "too many");
                    Check.Equal("Listeners.Tcp[0].TrustedProxies", many.Single().Field, "list field");
                }),

                PolicyTestKit.Case(s, "Metric", "switchboard_proxy_protocol_inbound_total carries listener and result only", () =>
                {
                    List<Dictionary<string, string>> seen = new List<Dictionary<string, string>>();
                    object gate = new object();
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_proxy_protocol_inbound_total")
                                l.EnableMeasurementEvents(instrument);
                        };
                        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                        {
                            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (KeyValuePair<string, object?> tag in tags) map[tag.Key] = tag.Value?.ToString() ?? "";
                            lock (gate) seen.Add(map);
                        });
                        listener.Start();
                        TcpTelemetry.RecordProxyProtocolInbound("e9-unit", ProxyProtocolV2.LabelOf(ProxyProtocolInboundResultEnum.Timeout));
                        TcpTelemetry.RecordProxyProtocolInbound(null, ProxyProtocolV2.LabelOf(ProxyProtocolInboundResultEnum.Accepted));
                    }

                    List<Dictionary<string, string>> mine;
                    lock (gate) mine = seen.Where(m => m["listener"] == "e9-unit" || m["listener"] == "none").ToList();
                    Dictionary<string, string> timeout = mine.First(m => m["listener"] == "e9-unit");
                    Check.Equal(2, timeout.Count, "two labels");
                    Check.Equal("timeout", timeout["result"], "result");
                    Check.True(mine.Any(m => m["listener"] == "none" && m["result"] == "accepted"), "null listener is none");
                    Check.Equal("rejected_proxy_protocol", TcpTelemetry.Outcome.RejectedProxyProtocol, "connections outcome");
                }),

                PolicyTestKit.Case(s, "OpenApi", "The OpenAPI document describes the new session fields, close reason, and listener field", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        foreach (string schema in new[] { "TcpSessionRecord", "TcpActiveSession" })
                        {
                            JsonElement props = schemas.GetProperty(schema).GetProperty("properties");
                            Check.True(props.TryGetProperty("PeerAddress", out _) && props.TryGetProperty("ProxyProtocolReceived", out _), schema + " fields");
                        }
                        JsonElement reasons = schemas.GetProperty("TcpSessionRecord").GetProperty("properties").GetProperty("CloseReason").GetProperty("enum");
                        Check.True(reasons.EnumerateArray().Any(r => r.GetString() == "ProxyProtocolRejected"), "close reason");
                        Check.Equal(Enum.GetValues<TcpCloseReasonEnum>().Length, reasons.GetArrayLength(), "every close reason listed");
                        Check.True(schemas.GetProperty("ListenerInfo").GetProperty("properties").TryGetProperty("AcceptProxyProtocol", out _), "listener field");
                    }
                }),

                PolicyTestKit.AsyncCase(s, "StorageRoundTrip", "peer_address and proxy_protocol_received are stored and read back; defaults are null and false", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        DateTime t = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
                        TcpSessionRecord full = new TcpSessionRecord
                        {
                            ConnectionGUID = Guid.NewGuid(), ListenerId = "edge", ClientAddress = "2001:db8::7", ClientPort = 443,
                            PeerAddress = "10.0.0.5", ProxyProtocolReceived = true, ConnectedUtc = t, ClosedUtc = t.AddSeconds(1),
                            CloseReason = TcpCloseReasonEnum.ClientFin, Outcome = TcpOutcomeEnum.Clean
                        };
                        TcpSessionRecord stored = await db.Client.TcpSessions.CreateAsync(full).ConfigureAwait(false);
                        TcpSessionRecord? back = await db.Client.TcpSessions.GetByIdAsync(stored.Id).ConfigureAwait(false);
                        Check.Equal("10.0.0.5", back!.PeerAddress, "peer");
                        Check.True(back.ProxyProtocolReceived, "received");
                        Check.Equal("2001:db8::7", back.ClientAddress, "client");

                        TcpSessionRecord rejected = new TcpSessionRecord
                        {
                            ConnectionGUID = Guid.NewGuid(), ListenerId = "edge", ConnectedUtc = t, ClosedUtc = t,
                            CloseReason = TcpCloseReasonEnum.ProxyProtocolRejected, Outcome = TcpOutcomeEnum.Rejected
                        };
                        await db.Client.TcpSessions.CreateManyAsync(new List<TcpSessionRecord> { rejected }).ConfigureAwait(false);
                        TcpSessionRecord? rejectedBack = await db.Client.TcpSessions.GetByConnectionGuidAsync(rejected.ConnectionGUID).ConfigureAwait(false);
                        Check.True(rejectedBack!.PeerAddress == null && !rejectedBack.ProxyProtocolReceived, "defaults");
                        Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, rejectedBack.CloseReason, "close reason stored");

                        EnumerationResult<TcpSessionRecord> filtered = await db.Client.TcpSessions.EnumerateAsync(
                            new TcpSessionEnumerationQuery { MaxResults = 100, CloseReason = "ProxyProtocolRejected" }).ConfigureAwait(false);
                        Check.Equal(1, filtered.Objects.Count, "filter by the new close reason");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "Migration", "A tcp_session_history without the E9 columns gains them once; old rows read as null and false", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        DateTime t = new DateTime(2026, 12, 8, 11, 0, 0, DateTimeKind.Utc);
                        TcpSessionRecord old = new TcpSessionRecord
                        {
                            ConnectionGUID = Guid.NewGuid(), ListenerId = "edge", ConnectedUtc = t, ClosedUtc = t,
                            CloseReason = TcpCloseReasonEnum.ClientFin, Outcome = TcpOutcomeEnum.Clean
                        };
                        await db.Client.TcpSessions.CreateAsync(old).ConfigureAwait(false);
                        await db.ExecuteRawAsync("ALTER TABLE tcp_session_history DROP COLUMN peer_address").ConfigureAwait(false);
                        await db.ExecuteRawAsync("ALTER TABLE tcp_session_history DROP COLUMN proxy_protocol_received").ConfigureAwait(false);
                        TestDatabaseLease.ClearPools();
                        Check.Equal(0L, await db.Lease.CountColumnsAsync("tcp_session_history", "peer_address", "proxy_protocol_received").ConfigureAwait(false), "columns removed");

                        IDatabaseDriver second = db.Lease.CreateDriver();
                        try
                        {
                            await second.OpenAsync().ConfigureAwait(false);
                            await second.InitializeSchemaAsync().ConfigureAwait(false);
                            await second.InitializeSchemaAsync().ConfigureAwait(false);
                            Check.Equal(2L, await db.Lease.CountColumnsAsync("tcp_session_history", "peer_address", "proxy_protocol_received").ConfigureAwait(false), "columns added once");
                            TcpSessionRecord? back = await second.SelectTcpSessionAsync(null, old.ConnectionGUID).ConfigureAwait(false);
                            Check.True(back != null && back.PeerAddress == null && !back.ProxyProtocolReceived, "old row defaults");
                        }
                        finally
                        {
                            second.Dispose();
                            TestDatabaseLease.ClearPools();
                        }
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                })
            };

            return new TestSuiteDescriptor(
                suiteId: UnitSuiteId,
                displayName: "v7.1 E9 inbound PROXY protocol v2 (unit)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        // A v2 header with the given version and command byte, family byte, and body.
        private static byte[] Header(byte versionCommand, byte family, byte[] body)
        {
            byte[] header = new byte[16 + body.Length];
            Array.Copy(ProxyProtocolV2.Signature.ToArray(), header, 12);
            header[12] = versionCommand;
            header[13] = family;
            header[14] = (byte)(body.Length >> 8);
            header[15] = (byte)(body.Length & 0xFF);
            Array.Copy(body, 0, header, 16, body.Length);
            return header;
        }

        private static List<ListenerValidationIssue> ValidateTcp(TcpListenerSettings listener)
        {
            ListenersSettings listeners = new ListenersSettings();
            listeners.Http.Clear();
            listeners.Tcp.Add(listener);
            return ListenerValidator.Validate(listeners, null);
        }

        #endregion
    }
}
