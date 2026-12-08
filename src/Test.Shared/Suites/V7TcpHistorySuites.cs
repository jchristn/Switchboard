#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 H2.4: TCP connections follow Q3 (metrics and logs only, no connection history table) with the request history
    /// volume controls. The TCP endpoint <c>History</c> policy and the <c>Listeners.Tcp[].History</c> default decide
    /// whether a connection's open and close log lines are written: disabled, sampled (once per connection), and resets
    /// kept by <c>AlwaysRecordErrors</c>. Covers the model, storage and migration in <c>tcp_endpoints</c>, the listener
    /// API, the OpenAPI document, and the relay over real sockets (counted by
    /// <see cref="Switchboard.Core.Tcp.TcpProxyService.ConnectionLogsWritten"/> and its siblings).
    /// </summary>
    public static class V7TcpHistorySuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_TcpHistory";
        private const string IntSuiteId = "V7Int_TcpHistory";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "DecideWithErrorFlag", "Decide with an error flag: disabled wins, errors kept, the status-code form agrees", () =>
                {
                    HistoryPolicy off = new HistoryPolicy { Enabled = false };
                    Check.Equal(HistoryDecisionEnum.Disabled, HistoryPolicyResolver.Decide(off, true, 0.0), "disabled drops errors too");
                    HistoryPolicy none = new HistoryPolicy { SampleRate = 0.0 };
                    Check.Equal(HistoryDecisionEnum.SampledOut, HistoryPolicyResolver.Decide(none, false, 0.0), "rate 0 drops a normal record");
                    Check.Equal(HistoryDecisionEnum.Record, HistoryPolicyResolver.Decide(none, true, 0.99), "rate 0 keeps an error");
                    HistoryPolicy noErrors = new HistoryPolicy { SampleRate = 0.0, AlwaysRecordErrors = false };
                    Check.Equal(HistoryDecisionEnum.SampledOut, HistoryPolicyResolver.Decide(noErrors, true, 0.0), "errors sampled when not always kept");
                    HistoryPolicy half = new HistoryPolicy { SampleRate = 0.5, AlwaysRecordErrors = false };
                    Check.Equal(HistoryDecisionEnum.Record, HistoryPolicyResolver.Decide(half, false, 0.49), "in sample");
                    Check.Equal(HistoryDecisionEnum.SampledOut, HistoryPolicyResolver.Decide(half, false, 0.5), "out of sample");
                    foreach (int status in new[] { 200, 302, 399, 400, 404, 503, 599, 600 })
                    {
                        bool error = status >= 400 && status <= 599;
                        Check.Equal(HistoryPolicyResolver.Decide(none, error, 0.3), HistoryPolicyResolver.Decide(none, status, 0.3), "status " + status);
                    }
                }),

                PolicyTestKit.Case(s, "SampleRateWithinTolerance", "A 0.1 sample rate keeps about one connection in ten over 10,000 rolls", () =>
                {
                    HistoryPolicy p = new HistoryPolicy { SampleRate = 0.1, AlwaysRecordErrors = false };
                    Random random = new Random(42);
                    int kept = 0;
                    for (int i = 0; i < 10000; i++)
                        if (HistoryPolicyResolver.Decide(p, false, random.NextDouble()) == HistoryDecisionEnum.Record) kept++;
                    Check.True(kept >= 850 && kept <= 1150, "kept " + kept + " of 10000");
                }),

                PolicyTestKit.Case(s, "ModelCloneAndSignature", "TcpEndpoint.History defaults to null, is copied by Clone and FromEndpoint, and is in the signature", () =>
                {
                    TcpEndpoint e = new TcpEndpoint { Identifier = "ep", Listener = "tcp1", OriginServers = new List<string> { "a" } };
                    Check.True(e.History == null, "inherits by default");
                    string inherit = e.Signature();
                    e.History = new HistoryPolicy { Enabled = true, SampleRate = 0.25, AlwaysRecordErrors = false };
                    string custom = e.Signature();
                    Check.True(inherit != custom, "setting a policy changes the signature");

                    TcpEndpoint copy = e.Clone();
                    Check.True(copy.History != null && !ReferenceEquals(copy.History, e.History), "clone copies the policy");
                    Check.Equal(custom, copy.Signature(), "clone keeps the values");
                    copy.History!.SampleRate = 0.5;
                    Check.True(e.History.SampleRate == 0.25, "the copy is independent");
                    Check.True(custom != copy.Signature(), "SampleRate is in the signature");
                    copy.History.SampleRate = 0.25;
                    copy.History.Enabled = false;
                    Check.True(custom != copy.Signature(), "Enabled is in the signature");
                    copy.History.Enabled = true;
                    copy.History.AlwaysRecordErrors = true;
                    Check.True(custom != copy.Signature(), "AlwaysRecordErrors is in the signature");

                    TcpEndpointConfig config = TcpEndpointConfig.FromEndpoint(e);
                    Check.True(config.History != null && !ReferenceEquals(config.History, e.History), "FromEndpoint copies the policy");
                    Check.Equal(custom, config.Signature(), "FromEndpoint keeps the values");
                }),

                PolicyTestKit.Case(s, "SettingsFileJson", "The settings file reads History on a TCP endpoint and on a TCP listener", () =>
                {
                    string json = "{ \"Listeners\": { \"Tcp\": [ { \"Id\": \"resp\", \"Port\": 6379, \"History\": { \"Enabled\": true, \"SampleRate\": 0.01 } } ] },"
                        + " \"TcpEndpoints\": [ { \"Identifier\": \"ep\", \"Listener\": \"resp\", \"OriginServers\": [ \"r1\" ],"
                        + " \"History\": { \"Enabled\": false, \"SampleRate\": 0.5, \"AlwaysRecordErrors\": false } } ] }";
                    SwitchboardSettings settings = JsonSerializer.Deserialize<SwitchboardSettings>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
                    HistoryPolicy? listener = settings.Listeners.Tcp.Single().History;
                    Check.True(listener != null && listener.Enabled && listener.SampleRate == 0.01 && listener.AlwaysRecordErrors, "listener default (AlwaysRecordErrors defaults to true)");
                    HistoryPolicy? endpoint = settings.TcpEndpoints.Single().History;
                    Check.True(endpoint != null && !endpoint.Enabled && endpoint.SampleRate == 0.5 && !endpoint.AlwaysRecordErrors, "endpoint policy");
                }),

                PolicyTestKit.Case(s, "ListenerInfoReportsTcpDefault", "The listener API reports a TCP listener's History default, and null when it sets none", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Listeners.Http.Clear();
                    settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = "with", IpAddress = "127.0.0.1", Port = 6379, History = new HistoryPolicy { SampleRate = 0.2 } });
                    settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = "without", IpAddress = "127.0.0.1", Port = 6380 });
                    List<ListenerInfo> infos = ManagementService.DescribeListeners(settings, null, null);
                    ListenerInfo with = infos.Single(i => i.Id == "with");
                    Check.True(with.History != null && with.History.SampleRate == 0.2, "default reported");
                    Check.True(infos.Single(i => i.Id == "without").History == null, "none reported as null");
                }),

                PolicyTestKit.Case(s, "OpenApiDescribesHistory", "The OpenAPI TcpEndpointConfig schema has a nullable History of type HistoryPolicy", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        JsonElement history = schemas.GetProperty("TcpEndpointConfig").GetProperty("properties").GetProperty("History");
                        Check.True(history.GetProperty("nullable").GetBoolean(), "nullable");
                        Check.Contains(history.GetProperty("allOf").ToString(), "#/components/schemas/HistoryPolicy", "refers to HistoryPolicy");
                        Check.True(schemas.TryGetProperty("HistoryPolicy", out _), "HistoryPolicy schema");
                    }
                }),

                PolicyTestKit.AsyncCase(s, "StorageRoundTrip", "tcp_endpoints stores the History policy, null (inherit) included, through create and update", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        TcpEndpointConfig c = new TcpEndpointConfig { Identifier = "ep", Listener = "tcp1", OriginServers = new List<string> { "o" } };
                        await db.Client.TcpEndpoints.CreateAsync(c).ConfigureAwait(false);
                        TcpEndpointConfig? back = await db.Client.TcpEndpoints.GetByIdentifierAsync("ep").ConfigureAwait(false);
                        Check.True(back != null && back.History == null, "null stays null");

                        back!.History = new HistoryPolicy { Enabled = false, SampleRate = 0.125, AlwaysRecordErrors = false };
                        await db.Client.TcpEndpoints.UpdateAsync(back).ConfigureAwait(false);
                        TcpEndpointConfig? custom = await db.Client.TcpEndpoints.GetByIdentifierAsync("ep").ConfigureAwait(false);
                        Check.True(custom!.History != null, "policy stored");
                        Check.False(custom.History!.Enabled, "Enabled");
                        Check.True(custom.History.SampleRate == 0.125, "SampleRate " + custom.History.SampleRate);
                        Check.False(custom.History.AlwaysRecordErrors, "AlwaysRecordErrors");
                        Check.Equal(back.Signature(), custom.Signature(), "every field");

                        custom.History = null;
                        await db.Client.TcpEndpoints.UpdateAsync(custom).ConfigureAwait(false);
                        TcpEndpointConfig? cleared = await db.Client.TcpEndpoints.GetByIdentifierAsync("ep").ConfigureAwait(false);
                        Check.True(cleared!.History == null, "back to inherit");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "MigrationAddsColumns", "A tcp_endpoints table without the history columns gains them once, and its rows read back as inherit", async () =>
                {
                    TestDatabaseLease lease = await TestDatabaseLease.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        IDatabaseDriver first = lease.CreateDriver();
                        await first.OpenAsync().ConfigureAwait(false);
                        await first.InitializeSchemaAsync().ConfigureAwait(false);
                        Switchboard.Core.Client.SwitchboardClient c1 = new Switchboard.Core.Client.SwitchboardClient(first);
                        await c1.TcpEndpoints.CreateAsync(new TcpEndpointConfig { Identifier = "old", Listener = "tcp1", OriginServers = new List<string> { "o" } }).ConfigureAwait(false);
                        await lease.ExecuteRawAsync("ALTER TABLE tcp_endpoints DROP COLUMN history_enabled").ConfigureAwait(false);
                        await lease.ExecuteRawAsync("ALTER TABLE tcp_endpoints DROP COLUMN history_sample_rate").ConfigureAwait(false);
                        await lease.ExecuteRawAsync("ALTER TABLE tcp_endpoints DROP COLUMN history_always_record_errors").ConfigureAwait(false);
                        first.Dispose();
                        TestDatabaseLease.ClearPools();
                        Check.Equal(0L, await lease.CountColumnsAsync("tcp_endpoints", "history_enabled", "history_sample_rate", "history_always_record_errors").ConfigureAwait(false), "columns removed");

                        IDatabaseDriver second = lease.CreateDriver();
                        await second.OpenAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        Switchboard.Core.Client.SwitchboardClient c2 = new Switchboard.Core.Client.SwitchboardClient(second);
                        TcpEndpointConfig? old = await c2.TcpEndpoints.GetByIdentifierAsync("old").ConfigureAwait(false);
                        Check.True(old != null && old.History == null, "existing row reads back as inherit");
                        second.Dispose();
                        Check.Equal(3L, await lease.CountColumnsAsync("tcp_endpoints", "history_enabled", "history_sample_rate", "history_always_record_errors").ConfigureAwait(false), "columns added once");
                    }
                    finally
                    {
                        TestDatabaseLease.ClearPools();
                        lease.Dispose();
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 TCP connection log volume (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("DefaultLogsEveryConnection", "With no policy anywhere, every relayed connection is logged", async (h, ct) =>
                {
                    for (int i = 0; i < 5; i++) await OneConnectionAsync(h, false, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 5).ConfigureAwait(false);
                    Check.Equal(5L, h.Daemon.TcpProxy.ConnectionLogsWritten, "written");
                    Check.Equal(0L, h.Daemon.TcpProxy.ConnectionLogsSampledOut + h.Daemon.TcpProxy.ConnectionLogsDisabled, "none skipped");
                }),

                Int("EndpointDisabledLogsNothing", "An endpoint with History.Enabled false logs no connection, resets included", async (h, ct) =>
                {
                    for (int i = 0; i < 3; i++) await OneConnectionAsync(h, false, ct).ConfigureAwait(false);
                    await OneConnectionAsync(h, true, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 4).ConfigureAwait(false);
                    Check.Equal(4L, h.Daemon.TcpProxy.ConnectionLogsDisabled, "disabled");
                    Check.Equal(0L, h.Daemon.TcpProxy.ConnectionLogsWritten, "written");
                }, s => s.TcpEndpoints[0].History = new HistoryPolicy { Enabled = false }),

                Int("SampleRateZeroKeepsResets", "At sample rate 0 a normal close is not logged and a reset keeps its close line", async (h, ct) =>
                {
                    for (int i = 0; i < 3; i++) await OneConnectionAsync(h, false, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 3).ConfigureAwait(false);
                    Check.Equal(3L, h.Daemon.TcpProxy.ConnectionLogsSampledOut, "sampled out");
                    Check.Equal(0L, h.Daemon.TcpProxy.ConnectionLogsWritten, "nothing written yet");

                    await OneConnectionAsync(h, true, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 4).ConfigureAwait(false);
                    Check.Equal(1L, h.Daemon.TcpProxy.ConnectionLogsWritten, "reset kept");
                }, s => s.TcpEndpoints[0].History = new HistoryPolicy { SampleRate = 0.0 }),

                Int("ResetSampledWithoutAlwaysRecordErrors", "With AlwaysRecordErrors false a reset is sampled like any connection", async (h, ct) =>
                {
                    await OneConnectionAsync(h, true, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 1).ConfigureAwait(false);
                    Check.Equal(1L, h.Daemon.TcpProxy.ConnectionLogsSampledOut, "sampled out");
                }, s => s.TcpEndpoints[0].History = new HistoryPolicy { SampleRate = 0.0, AlwaysRecordErrors = false }),

                Int("SampleRateHalf", "A 0.5 sample rate logs a share of 100 connections within a wide tolerance", async (h, ct) =>
                {
                    for (int i = 0; i < 100; i++) await OneConnectionAsync(h, false, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 100).ConfigureAwait(false);
                    long written = h.Daemon.TcpProxy.ConnectionLogsWritten;
                    Check.True(written >= 25 && written <= 75, "written " + written + " of 100");
                    Check.Equal(100L - written, h.Daemon.TcpProxy.ConnectionLogsSampledOut, "the rest sampled out");
                }, s => s.TcpEndpoints[0].History = new HistoryPolicy { SampleRate = 0.5, AlwaysRecordErrors = false }),

                Int("ListenerDefaultInherited", "An endpoint with no policy inherits Listeners.Tcp[].History", async (h, ct) =>
                {
                    for (int i = 0; i < 3; i++) await OneConnectionAsync(h, false, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 3).ConfigureAwait(false);
                    Check.Equal(3L, h.Daemon.TcpProxy.ConnectionLogsDisabled, "listener default applied");
                }, s => s.Listeners.Tcp[0].History = new HistoryPolicy { Enabled = false }),

                Int("EndpointOverridesListener", "An endpoint's own policy wins over the listener default", async (h, ct) =>
                {
                    for (int i = 0; i < 3; i++) await OneConnectionAsync(h, false, ct).ConfigureAwait(false);
                    await WaitForLogged(h, 3).ConfigureAwait(false);
                    Check.Equal(3L, h.Daemon.TcpProxy.ConnectionLogsWritten, "endpoint policy applied");
                }, s =>
                {
                    s.Listeners.Tcp[0].History = new HistoryPolicy { Enabled = false };
                    s.TcpEndpoints[0].History = new HistoryPolicy { Enabled = true };
                })
            };
            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v7 TCP connection log volume (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Int(string caseId, string displayName, Func<TcpProxyHarness, CancellationToken, Task> body, Action<SwitchboardSettings>? configure = null)
        {
            return new TestCaseDescriptor(
                suiteId: IntSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    using (TcpProxyHarness h = new TcpProxyHarness(1, false, configure))
                    {
                        h.Start();
                        await body(h, ct).ConfigureAwait(false);
                    }
                });
        }

        // One relayed connection: a byte echoed both ways, then a normal close (FIN) or a reset (RST).
        private static async Task OneConnectionAsync(TcpProxyHarness h, bool reset, CancellationToken token)
        {
            Socket c = await h.ConnectAsync(token).ConfigureAwait(false);
            try
            {
                byte[] data = Encoding.ASCII.GetBytes("x");
                await c.SendAsync(new ArraySegment<byte>(data), SocketFlags.None, token).ConfigureAwait(false);
                byte[] back = new byte[1];
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(10));
                    int got = await TcpTestOrigin.ReadAtMostAsync(c, back, 1, cts.Token).ConfigureAwait(false);
                    if (got != 1) throw new InvalidOperationException("no echo");
                }

                if (reset)
                {
                    c.LingerState = new LingerOption(true, 0);
                }
                else
                {
                    c.Shutdown(SocketShutdown.Send);
                    byte[] rest = new byte[16];
                    while (await c.ReceiveAsync(new ArraySegment<byte>(rest), SocketFlags.None, token).ConfigureAwait(false) > 0) { }
                }
            }
            finally
            {
                c.Dispose();
            }
        }

        private static async Task WaitForLogged(TcpProxyHarness h, long total)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (h.Daemon.TcpProxy.ConnectionLogsWritten + h.Daemon.TcpProxy.ConnectionLogsSampledOut + h.Daemon.TcpProxy.ConnectionLogsDisabled < total)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for " + total + " closed connections");
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
