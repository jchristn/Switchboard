#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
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
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 F11 integration: every TCP close reason produced over real sockets and stored as a TCP session, sampling and
    /// errors kept, the Enable switch, SNI over a real socket, the live table, and the management routes.
    /// </summary>
    public static partial class V7TcpSessionSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V7Int_TcpSessions";
        private const string AdminToken = "sbadmin";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("ClientFin", "A client that closes first, cleanly, is ClientFin with every field recorded", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1, 2, 3 }, ct);
                        c.Shutdown(SocketShutdown.Send);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ClientFin, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Clean, r.Outcome, "outcome");
                    Check.True(r.Id > 0 && r.ConnectionGUID != Guid.Empty, "ids");
                    Check.Equal(TcpProxyHarness.ListenerId, r.ListenerId, "listener");
                    Check.Equal(TcpProxyHarness.EndpointId, r.TcpEndpointIdentifier, "endpoint");
                    Check.Equal(TcpProxyHarness.OriginId(0), r.OriginIdentifier, "origin");
                    Check.Equal("127.0.0.1", r.ClientAddress, "client address");
                    Check.True(r.ClientPort > 0, "client port");
                    Check.Equal("127.0.0.1", r.OriginAddress, "origin address");
                    Check.Equal(h.Origins[0].Port, r.OriginPort ?? 0, "origin port");
                    Check.True(r.OriginConnectedUtc.HasValue && r.OriginConnectedUtc.Value >= r.ConnectedUtc && r.ClosedUtc >= r.OriginConnectedUtc.Value, "times in order");
                    Check.True(r.ConnectLatencyMs.HasValue && r.ConnectLatencyMs.Value > 0, "connect latency");
                    Check.True(r.TcpConnectMs.HasValue && r.DnsMs == null && r.ProxyHeaderMs == null, "dial phases");
                    Check.Equal(1, r.ConnectAttempts, "one attempt");
                    Check.True(r.DurationMs > 0, "duration");
                    Check.Equal(3L, r.BytesFromClient, "bytes from client");
                    Check.Equal(3L, r.BytesToClient, "bytes to client");
                    Check.False(r.ProxyProtocol, "no PROXY header");
                    Check.True(r.SniHostname == null, "not TLS");
                    Check.True(!String.IsNullOrEmpty(r.InstanceId) && r.InstanceId!.EndsWith(":" + h.ManagementPort, StringComparison.Ordinal), "instance " + r.InstanceId);
                }),

                Int("OriginFin", "An origin that closes first, cleanly, is OriginFin", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, new byte[] { 1 }, ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "origin closed");
                        c.Shutdown(SocketShutdown.Send);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.OriginFin, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Clean, r.Outcome, "outcome");
                }, configureOrigin: o => o.Handler = ReadOneThenFinAsync),

                Int("ClientRst", "A client reset is ClientRst", async (h, ct) =>
                {
                    Socket c = await h.ConnectAsync(ct);
                    await RoundTripAsync(c, new byte[] { 1 }, ct);
                    c.LingerState = new LingerOption(true, 0);
                    c.Dispose();
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ClientRst, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.ResetOrTimeout, r.Outcome, "outcome");
                }),

                Int("OriginRst", "An origin reset is OriginRst", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, new byte[] { 1 }, ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.OriginRst, r.CloseReason, "reason");
                }, configureOrigin: o => o.Handler = ReadOneThenResetAsync),

                Int("IdleTimeout", "A connection idle for IdleTimeoutMs is IdleTimeout", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed by the proxy");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.IdleTimeout, r.CloseReason, "reason");
                }, configure: s => s.TcpEndpoints[0].IdleTimeoutMs = 400),

                Int("LifetimeExceeded", "A connection open for MaxConnectionLifetimeMs is LifetimeExceeded", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed by the proxy");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.LifetimeExceeded, r.CloseReason, "reason");
                }, configure: s => s.TcpEndpoints[0].MaxConnectionLifetimeMs = 500),

                Int("ConnectRefused", "An origin that refuses is ConnectRefused, with no origin recorded", async (h, ct) =>
                {
                    await ConnectExpectCloseAsync(h, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ConnectRefused, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.DialFailure, r.Outcome, "outcome");
                    Check.True(r.OriginIdentifier == null && r.OriginAddress == null && r.OriginPort == null && r.OriginConnectedUtc == null && r.ConnectLatencyMs == null, "no origin reached");
                    Check.Equal(1, r.ConnectAttempts, "one attempt");
                }, configure: s =>
                {
                    s.Origins[0].Port = TestPorts.Next();
                    KeepSelectable(s.Origins[0]);
                }),

                Int("ConnectTimeout", "An origin that does not answer within ConnectTimeoutMs is ConnectTimeout", async (h, ct) =>
                {
                    await ConnectExpectCloseAsync(h, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ConnectTimeout, r.CloseReason, "reason (192.0.2.1 must not answer)");
                }, configure: s =>
                {
                    s.Origins[0].Hostname = "192.0.2.1";
                    KeepSelectable(s.Origins[0]);
                    s.TcpEndpoints[0].ConnectTimeoutMs = 300;
                }),

                Int("DnsError", "An origin host name that does not resolve is DnsError", async (h, ct) =>
                {
                    await ConnectExpectCloseAsync(h, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.DnsError, r.CloseReason, "reason");
                }, configure: s =>
                {
                    s.Origins[0].Hostname = "sb-tcp-sessions-test.invalid";
                    KeepSelectable(s.Origins[0]);
                }),

                Int("NoHealthyOrigin", "No origin to try is NoHealthyOrigin", async (h, ct) =>
                {
                    await ConnectExpectCloseAsync(h, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.NoHealthyOrigin, r.CloseReason, "reason");
                    Check.Equal(0, r.ConnectAttempts, "nothing dialed");
                }, configure: s => s.TcpEndpoints[0].OriginServers = new List<string> { "not-an-origin" }),

                Int("RejectedFilter", "A client the IP filter refuses is RejectedFilter", async (h, ct) =>
                {
                    await ConnectExpectCloseAsync(h, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.RejectedFilter, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Rejected, r.Outcome, "outcome");
                    Check.Equal(TcpProxyHarness.EndpointId, r.TcpEndpointIdentifier, "endpoint");
                }, configure: s => s.TcpEndpoints[0].IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "10.0.0.0/8" } }),

                Int("NoEndpoint", "A listener with no TCP endpoint is NoEndpoint, with a null endpoint", async (h, ct) =>
                {
                    await ConnectExpectCloseAsync(h, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.NoEndpoint, r.CloseReason, "reason");
                    Check.True(r.TcpEndpointIdentifier == null, "no endpoint");
                }, configure: s => s.TcpEndpoints.Clear()),

                Int("RejectedLimit", "A connection over the listener's MaxConnections is RejectedLimit", async (h, ct) =>
                {
                    using (Socket first = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(first, new byte[] { 1 }, ct);
                        await ConnectExpectCloseAsync(h, ct);
                        List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 1);
                        Check.Equal(TcpCloseReasonEnum.RejectedLimit, rows[0].CloseReason, "reason");
                        Check.Equal(TcpOutcomeEnum.Rejected, rows[0].Outcome, "outcome");
                    }
                }, configure: s => s.Listeners.Tcp[0].MaxConnections = 1),

                Int("Drained", "A connection closed by an origin drain is Drained", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Resp drain = await Api(h, "POST", "/origins/" + TcpProxyHarness.OriginId(0) + "/drain", null);
                        Check.Equal(200, drain.Status, "drain: " + drain.Body);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed after the drain timeout");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.Drained, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Drained, r.Outcome, "outcome");
                }),

                Int("ShutDown", "A connection closed because its listener stopped is ShutDown", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        h.Daemon.Drainables.FindListenerHost(TcpProxyHarness.ListenerId)!.StopAccepting();
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed after the drain");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ShutDown, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Drained, r.Outcome, "outcome");
                }),

                Int("FailoverRecordsAttempts", "A connection that fails over records the origin that served it and both attempts", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        c.Shutdown(SocketShutdown.Send);
                        await IsClosedAsync(c, TimeSpan.FromSeconds(10));
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpProxyHarness.OriginId(1), r.OriginIdentifier, "served by the second origin");
                    Check.Equal(2, r.ConnectAttempts, "two attempts");
                }, origins: 2, configure: s =>
                {
                    s.Origins[0].Port = TestPorts.Next();
                    KeepSelectable(s.Origins[0]);
                }),

                Int("ProxyHeaderTimed", "A PROXY v2 header is recorded and timed", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        c.Shutdown(SocketShutdown.Send);
                        await IsClosedAsync(c, TimeSpan.FromSeconds(10));
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.True(r.ProxyProtocol && r.ProxyHeaderMs.HasValue, "header sent and timed");
                    Check.Equal(1L, r.BytesFromClient, "header not counted");
                }, configure: s => s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2, configureOrigin: o => o.Handler = o.CaptureProxyHeaderThenEchoAsync),

                Int("SniCaptured", "The TLS server name of a real ClientHello is recorded; the relayed bytes reach the origin unchanged", async (h, ct) =>
                {
                    await TlsAttemptAsync(h, "Shop.Example.Test", ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("shop.example.test", r.SniHostname, "server name");
                    Check.True(r.BytesFromClient > 5, "ClientHello relayed");
                }),

                Int("SniOffRecordsNone", "With CaptureSni off no server name is recorded", async (h, ct) =>
                {
                    await TlsAttemptAsync(h, "shop.example.test", ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.True(r.SniHostname == null, "no server name");
                }, configure: s => s.Listeners.Tcp[0].CaptureSni = false),

                Int("SampledOutCleanKeepsErrors", "At sample rate 0 a clean close gets no row and a reset still does", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        c.Shutdown(SocketShutdown.Send);
                        await IsClosedAsync(c, TimeSpan.FromSeconds(10));
                    }
                    Socket r = await h.ConnectAsync(ct);
                    await RoundTripAsync(r, new byte[] { 1 }, ct);
                    r.LingerState = new LingerOption(true, 0);
                    r.Dispose();
                    await WaitFor(() => h.Daemon.TcpProxy.Sessions!.SampledOut == 1 && h.Daemon.TcpProxy.Sessions.Written == 1, "one sampled out, one written");
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 1);
                    Check.Equal(TcpCloseReasonEnum.ClientRst, rows.Single().CloseReason, "the reset is kept");
                }, configure: s => s.TcpEndpoints[0].History = new HistoryPolicy { SampleRate = 0.0 }),

                Int("DisabledRecordsNothing", "TcpSessionHistory.Enable false writes no rows; the live table still works", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Resp active = await Api(h, "GET", "/tcp-sessions/active", null);
                        Check.Equal(200, active.Status, "active: " + active.Body);
                        Check.Equal(1, JsonDocument.Parse(active.Body).RootElement.GetProperty("Objects").GetArrayLength(), "live row");
                        c.Shutdown(SocketShutdown.Send);
                        await IsClosedAsync(c, TimeSpan.FromSeconds(10));
                    }
                    await WaitFor(() => h.Daemon.TcpProxy.Sessions!.Disabled == 1, "counted as disabled");
                    Check.Equal(0L, await h.Daemon.Client.TcpSessions.CountAsync(), "no rows");
                }, configure: s => s.TcpSessionHistory.Enable = false),

                Int("RoutesListGetStatsTimeseriesCleanup", "The routes list, filter, get by GUID and Id, count, bucket, and clean up sessions", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1, 2 }, ct);
                        c.Shutdown(SocketShutdown.Send);
                        await IsClosedAsync(c, TimeSpan.FromSeconds(10));
                    }
                    Socket rst = await h.ConnectAsync(ct);
                    await RoundTripAsync(rst, new byte[] { 1 }, ct);
                    rst.LingerState = new LingerOption(true, 0);
                    rst.Dispose();
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 2);

                    Resp list = await Api(h, "GET", "/tcp-sessions?listener=TCP1&closeReason=ClientFin", null);
                    Check.Equal(200, list.Status, "list: " + list.Body);
                    JsonElement objects = JsonDocument.Parse(list.Body).RootElement.GetProperty("Objects");
                    Check.Equal(1, objects.GetArrayLength(), "one clean session");
                    JsonElement first = objects[0];
                    foreach (string field in new[] { "Id", "ConnectionGUID", "InstanceId", "ListenerId", "TcpEndpointIdentifier", "OriginIdentifier", "ClientAddress", "ClientPort", "OriginAddress", "OriginPort", "ConnectedUtc", "OriginConnectedUtc", "ClosedUtc", "ConnectLatencyMs", "DurationMs", "BytesFromClient", "BytesToClient", "CloseReason", "Outcome", "ProxyProtocol", "SniHostname" })
                        Check.True(first.TryGetProperty(field, out _), "field " + field);
                    Check.Equal("ClientFin", first.GetProperty("CloseReason").GetString(), "reason as a string");
                    Check.Equal(JsonValueKind.Null, first.GetProperty("SniHostname").ValueKind, "nulls present");

                    Resp body = await Api(h, "POST", "/tcp-sessions/enumerate", "{\"Outcome\":\"ResetOrTimeout\",\"MinBytes\":1}");
                    Check.Equal(200, body.Status, "enumerate: " + body.Body);
                    Check.Equal(1, JsonDocument.Parse(body.Body).RootElement.GetProperty("Objects").GetArrayLength(), "one reset");
                    Resp bad = await Api(h, "GET", "/tcp-sessions?closeReason=completed", null);
                    Check.Equal(400, bad.Status, "unknown reason");
                    Check.Contains(bad.Body, "closeReason", "names the parameter");
                    Resp badBody = await Api(h, "POST", "/tcp-sessions/enumerate", "{\"MinDurationMs\":-1}");
                    Check.Equal(400, badBody.Status, "negative minimum");

                    TcpSessionRecord clean = rows.Single(r => r.CloseReason == TcpCloseReasonEnum.ClientFin);
                    Resp byGuid = await Api(h, "GET", "/tcp-sessions/" + clean.ConnectionGUID, null);
                    Check.Equal(200, byGuid.Status, "by GUID");
                    Resp byId = await Api(h, "GET", "/tcp-sessions/" + clean.Id, null);
                    Check.Equal(200, byId.Status, "by Id");
                    Check.Contains(byId.Body, clean.ConnectionGUID.ToString(), "same record");
                    Check.Equal(404, (await Api(h, "GET", "/tcp-sessions/" + Guid.NewGuid(), null)).Status, "unknown GUID");
                    Check.Equal(400, (await Api(h, "GET", "/tcp-sessions/not-an-id", null)).Status, "bad id");

                    Resp stats = await Api(h, "GET", "/tcp-sessions/stats", null);
                    Check.Equal(200, stats.Status, "stats");
                    JsonElement st = JsonDocument.Parse(stats.Body).RootElement;
                    Check.Equal(2L, st.GetProperty("totalSessions").GetInt64(), "total");
                    Check.Equal(1L, st.GetProperty("failedSessions").GetInt64(), "failed");
                    Check.Equal(50.0, st.GetProperty("successRate").GetDouble(), "rate");
                    Check.Equal(0, st.GetProperty("activeSessions").GetInt32(), "none open");

                    string start = Uri.EscapeDataString(DateTime.UtcNow.AddMinutes(-5).ToString("o"));
                    string end = Uri.EscapeDataString(DateTime.UtcNow.AddMinutes(1).ToString("o"));
                    Resp series = await Api(h, "GET", "/tcp-sessions/timeseries?start=" + start + "&end=" + end + "&intervalMinutes=1", null);
                    Check.Equal(200, series.Status, "timeseries: " + series.Body);
                    JsonElement ts = JsonDocument.Parse(series.Body).RootElement;
                    Check.Equal(1, ts.GetProperty("intervalMinutes").GetInt32(), "interval");
                    JsonElement[] buckets = ts.GetProperty("buckets").EnumerateArray().ToArray();
                    Check.True(buckets.Length >= 6 && buckets.Length <= 7, "zero-filled buckets: " + buckets.Length);
                    foreach (string field in new[] { "bucketStartUtc", "total", "success", "failure", "avgDurationMs", "peakActiveConnections", "avgActiveConnections", "bytesIn", "bytesOut", "avgConnectLatencyMs", "clean", "dialFailure", "resetOrTimeout", "rejected", "drained" })
                        Check.True(buckets[0].TryGetProperty(field, out _), "bucket field " + field);
                    Check.Equal(2L, buckets.Sum(b => b.GetProperty("total").GetInt64()), "both sessions bucketed");
                    Check.Equal(1L, buckets.Sum(b => b.GetProperty("clean").GetInt64()), "one clean");
                    Check.Equal(1L, buckets.Sum(b => b.GetProperty("resetOrTimeout").GetInt64()), "one reset");
                    Check.Equal(3L, buckets.Sum(b => b.GetProperty("bytesIn").GetInt64()), "bytes in");
                    Check.True(buckets.Max(b => b.GetProperty("peakActiveConnections").GetInt64()) >= 1, "peak");

                    Resp cleanup = await Api(h, "POST", "/tcp-sessions/cleanup?days=0", null);
                    Check.Equal(200, cleanup.Status, "cleanup");
                    Check.Equal(0, JsonDocument.Parse(cleanup.Body).RootElement.GetProperty("deletedRecords").GetInt32(), "days 0 deletes nothing");
                    Resp noAuth = await Send("GET", h.ManagementUrl("/tcp-sessions"), null, null);
                    Check.Equal(401, noAuth.Status, "authentication required");
                }),

                Int("ActiveSessions", "The live table lists open connections with filters, search, and paging", async (h, ct) =>
                {
                    List<Socket> sockets = new List<Socket>();
                    try
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            Socket c = await h.ConnectAsync(ct);
                            sockets.Add(c);
                            await RoundTripAsync(c, new byte[] { 1 }, ct);
                        }
                        Resp all = await Api(h, "GET", "/tcp-sessions/active?listener=tcp1", null);
                        Check.Equal(200, all.Status, "active: " + all.Body);
                        JsonElement root = JsonDocument.Parse(all.Body).RootElement;
                        Check.Equal(3, root.GetProperty("Objects").GetArrayLength(), "three open");
                        JsonElement row = root.GetProperty("Objects")[0];
                        foreach (string field in new[] { "ConnectionGUID", "InstanceId", "ListenerId", "TcpEndpointIdentifier", "OriginIdentifier", "ClientAddress", "ClientPort", "OriginAddress", "OriginPort", "ConnectedUtc", "OriginConnectedUtc", "AgeMs", "BytesFromClient", "BytesToClient", "ProxyProtocol", "SniHostname", "Draining" })
                            Check.True(row.TryGetProperty(field, out _), "field " + field);
                        Check.False(row.GetProperty("Draining").GetBoolean(), "not draining");
                        Check.Equal(1L, row.GetProperty("BytesFromClient").GetInt64(), "bytes so far");

                        Resp page = await Api(h, "GET", "/tcp-sessions/active?maxResults=2", null);
                        JsonElement p1 = JsonDocument.Parse(page.Body).RootElement;
                        Check.Equal(2, p1.GetProperty("Objects").GetArrayLength(), "page of two");
                        string token = p1.GetProperty("ContinuationToken").GetString()!;
                        Resp next = await Api(h, "POST", "/tcp-sessions/active/enumerate", "{\"MaxResults\":2,\"ContinuationToken\":\"" + token + "\"}");
                        Check.Equal(1, JsonDocument.Parse(next.Body).RootElement.GetProperty("Objects").GetArrayLength(), "the rest");
                        Check.Equal(0, JsonDocument.Parse((await Api(h, "GET", "/tcp-sessions/active?clientIp=192.0.2.1", null)).Body).RootElement.GetProperty("Objects").GetArrayLength(), "client filter");
                        Check.Equal(3, JsonDocument.Parse((await Api(h, "GET", "/tcp-sessions/active?search=127.0", null)).Body).RootElement.GetProperty("Objects").GetArrayLength(), "search");
                        Resp stats = await Api(h, "GET", "/tcp-sessions/stats", null);
                        Check.Equal(3, JsonDocument.Parse(stats.Body).RootElement.GetProperty("activeSessions").GetInt32(), "stats counts open connections");
                    }
                    finally
                    {
                        foreach (Socket c in sockets) c.Dispose();
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v7 TCP session history (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods-Integration

        private static TestCaseDescriptor Int(
            string caseId,
            string displayName,
            Func<TcpProxyHarness, CancellationToken, Task> body,
            int origins = 1,
            Action<SwitchboardSettings>? configure = null,
            Action<TcpTestOrigin>? configureOrigin = null)
        {
            return new TestCaseDescriptor(
                suiteId: IntSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    using (TcpProxyHarness h = new TcpProxyHarness(origins, true, configure, configureOrigin))
                    {
                        h.Start();
                        await body(h, ct).ConfigureAwait(false);
                    }
                });
        }

        private static async Task<TcpSessionRecord> SingleAsync(TcpProxyHarness h)
        {
            List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 1).ConfigureAwait(false);
            if (rows.Count != 1) throw new InvalidOperationException("expected one session, found " + rows.Count);
            return rows[0];
        }

        private static async Task<List<TcpSessionRecord>> WaitForSessionsAsync(TcpProxyHarness h, int count)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                await h.Daemon.TcpProxy.Sessions!.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                EnumerationResult<TcpSessionRecord> page = await h.Daemon.Client.TcpSessions.EnumerateAsync(new TcpSessionEnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
                if (page.Objects.Count >= count) return page.Objects;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for " + count + " sessions, found " + page.Objects.Count);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        // Connect and wait for the proxy to close the connection (a rejection or a dial failure).
        // The origin of a dial failure case cannot pass its health check either. Health checks start with the daemon, so the
        // first one could mark the origin unhealthy before the client connects, and the session would be NoHealthyOrigin.
        private static void KeepSelectable(OriginServer origin)
        {
            origin.UnhealthyThreshold = Int32.MaxValue;
        }

        private static async Task ConnectExpectCloseAsync(TcpProxyHarness h, CancellationToken token)
        {
            using (Socket c = await h.ConnectAsync(token).ConfigureAwait(false))
            {
                if (!await IsClosedAsync(c, TimeSpan.FromSeconds(15)).ConfigureAwait(false))
                    throw new InvalidOperationException("the proxy did not close the connection");
            }
        }

        // A TLS client handshake through the proxy to the echo origin: the ClientHello is relayed (and echoed back, which
        // fails the handshake); then the client closes.
        private static async Task TlsAttemptAsync(TcpProxyHarness h, string serverName, CancellationToken token)
        {
            using (Socket c = await h.ConnectAsync(token).ConfigureAwait(false))
            using (NetworkStream stream = new NetworkStream(c, false))
            using (SslStream ssl = new SslStream(stream, true, (sender, cert, chain, errors) => true))
            {
                try
                {
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(5));
                        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = serverName }, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is AuthenticationException || e is System.IO.IOException || e is OperationCanceledException)
                {
                    // Expected: the echo origin is not a TLS server.
                }
                try { c.Shutdown(SocketShutdown.Send); } catch (SocketException) { }
                await IsClosedAsync(c, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }

        private static async Task ReadOneThenFinAsync(Socket socket, CancellationToken token)
        {
            byte[] one = new byte[1];
            await TcpTestOrigin.ReadAtMostAsync(socket, one, 1, token).ConfigureAwait(false);
            socket.Shutdown(SocketShutdown.Send);
            byte[] rest = new byte[64];
            try
            {
                while (await socket.ReceiveAsync(new ArraySegment<byte>(rest), SocketFlags.None, token).ConfigureAwait(false) > 0) { }
            }
            catch (SocketException)
            {
            }
        }

        private static async Task ReadOneThenResetAsync(Socket socket, CancellationToken token)
        {
            byte[] one = new byte[1];
            await TcpTestOrigin.ReadAtMostAsync(socket, one, 1, token).ConfigureAwait(false);
            socket.LingerState = new LingerOption(true, 0);
            socket.Close();
        }

        private static async Task SendAllAsync(Socket s, byte[] data, CancellationToken token)
        {
            int sent = 0;
            while (sent < data.Length) sent += await s.SendAsync(new ArraySegment<byte>(data, sent, data.Length - sent), SocketFlags.None, token).ConfigureAwait(false);
        }

        private static async Task RoundTripAsync(Socket s, byte[] data, CancellationToken token)
        {
            await SendAllAsync(s, data, token).ConfigureAwait(false);
            byte[] back = new byte[data.Length];
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                int got = await TcpTestOrigin.ReadAtMostAsync(s, back, back.Length, cts.Token).ConfigureAwait(false);
                if (got != data.Length) throw new InvalidOperationException("connection closed after " + got + " of " + data.Length + " bytes");
            }
        }

        // True when the peer closed (end of stream or reset) within the timeout.
        private static async Task<bool> IsClosedAsync(Socket s, TimeSpan timeout)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                byte[] buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        int n = await s.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false);
                        if (n == 0) return true;
                    }
                }
                catch (SocketException)
                {
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }

        private static Task<Resp> Api(TcpProxyHarness h, string method, string path, string? body)
        {
            return Send(method, h.ManagementUrl(path), body, AdminToken);
        }

        private static async Task<Resp> Send(string method, string url, string? body, string? token)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), url))
            {
                if (token != null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new Resp { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        #endregion
    }
}
