#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    using AuthenticationResultEnum = Switchboard.Core.AuthenticationResultEnum;
    using AuthorizationResultEnum = Switchboard.Core.AuthorizationResultEnum;

    /// <summary>
    /// 7.1.0 E1: the embedded host lifecycle. <see cref="SwitchboardHostOptions"/>, construction without starting
    /// (<see cref="SwitchboardHostOptions.AutoStart"/> false) and <see cref="SwitchboardDaemon.StartAsync"/>, no default
    /// administrator when seeding is off and the refusal that goes with it, no settings file read or written behind the
    /// host's back, and nothing at all on standard output when console logging is off.
    /// </summary>
    public static class V71EmbeddingSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (network-free).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitId = "V71Unit_Embedding";
        private const string IntId = "V71Int_Embedding";
        private const string Base = "/_sb/v1.0";
        private const string HostToken = "embedded-host-token-7d1c";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.1 embedded host lifecycle (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitId, "OptionsDefaultsMatchStandalone", "Host option defaults reproduce the 7.0.1 constructor", () =>
                {
                    SwitchboardHostOptions options = new SwitchboardHostOptions();
                    Check.True(options.AutoStart, "AutoStart defaults to true");
                    Check.True(options.SeedDefaultAdmin, "SeedDefaultAdmin defaults to true");
                    Check.True(options.PersistGeneratedSecrets, "PersistGeneratedSecrets defaults to true");
                    Check.Equal(Constants.SettingsFile, options.SettingsFilePath, "SettingsFilePath defaults to Constants.SettingsFile");
                }),

                PolicyTestKit.Case(UnitId, "SettingsFilePathBlankIsNull", "An empty or white-space SettingsFilePath is stored as null", () =>
                {
                    SwitchboardHostOptions options = new SwitchboardHostOptions();
                    options.SettingsFilePath = "";
                    Check.True(options.SettingsFilePath == null, "empty is null");
                    options.SettingsFilePath = "   ";
                    Check.True(options.SettingsFilePath == null, "white space is null");
                    options.SettingsFilePath = "/tmp/x.json";
                    Check.Equal("/tmp/x.json", options.SettingsFilePath, "a path is kept");
                    options.SettingsFilePath = null;
                    Check.True(options.SettingsFilePath == null, "null is null");
                }),

                PolicyTestKit.Case(UnitId, "SettingsFileDisabledIs409", "SettingsFileDisabled is a 409 with its own message", () =>
                {
                    ApiErrorResponse error = new ApiErrorResponse { Error = ApiErrorEnum.SettingsFileDisabled };
                    Check.Equal(409, error.StatusCode, "status");
                    Check.Contains(error.Message, "no settings file", "message");
                }),

                PolicyTestKit.Case(UnitId, "ManagementExceptionCarriesCode", "ManagementConfigurationException carries its code and is an InvalidOperationException", () =>
                {
                    ManagementConfigurationException e = new ManagementConfigurationException(ManagementConfigurationException.CodeAdminTokenRequired, "m");
                    Check.Equal("AdminTokenRequired", e.Code, "code");
                    Check.True(e is InvalidOperationException, "derives from InvalidOperationException like ListenerConfigurationException");
                    Check.Throws<ArgumentNullException>(() => new ManagementConfigurationException(null!, "m"), "null code");
                }),

                PolicyTestKit.Case(UnitId, "NullOptionsThrow", "The options constructor rejects null options", () =>
                {
                    Check.Throws<ArgumentNullException>(() => new SwitchboardDaemon(new SwitchboardSettings(), null!), "null options");
                })
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.1 embedded host lifecycle (integration)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "RefusesConnectionsUntilStartAsync",
                    "With AutoStart false nothing listens and no background service runs until StartAsync; then readiness is 200",
                    executeAsync: RefusesConnectionsUntilStartAsync),
                new TestCaseDescriptor(IntId, "CallbacksAssignedBeforeStartSeeFirstRequest",
                    "Callbacks assigned before StartAsync handle the first request sent right after it, and the TCP proxy holds the same instance",
                    executeAsync: CallbacksAssignedBeforeStartSeeFirstRequestAsync),
                new TestCaseDescriptor(IntId, "NoSettingsFileReadOrWrittenWhenPathNull",
                    "With SettingsFilePath null the settings file is never read or written and PUT /settings is 409 SettingsFileDisabled",
                    executeAsync: NoSettingsFileWhenPathNullAsync),
                new TestCaseDescriptor(IntId, "GeneratedKeyNotPersistedWhenOff",
                    "With PersistGeneratedSecrets false a generated key stays in memory and the settings file is unchanged",
                    executeAsync: GeneratedKeyNotPersistedAsync),
                new TestCaseDescriptor(IntId, "GeneratedKeyPersistedByDefault",
                    "With the default options a generated key is written to the settings file, as in 7.0.1",
                    executeAsync: GeneratedKeyPersistedByDefaultAsync),
                new TestCaseDescriptor(IntId, "NoDefaultAdminWhenSeedingOff",
                    "With SeedDefaultAdmin false no user, credential, or token is created; a host token works",
                    executeAsync: NoDefaultAdminWhenSeedingOffAsync),
                new TestCaseDescriptor(IntId, "RefusesDefaultAdminTokenWhenSeedingOff",
                    "With seeding off and management on, a default, empty, or missing AdminToken stops construction before anything is created",
                    executeAsync: RefusesDefaultAdminTokenAsync),
                new TestCaseDescriptor(IntId, "StartAsyncTwiceThrows",
                    "StartAsync a second time, or on a daemon the constructor started, throws InvalidOperationException",
                    executeAsync: StartAsyncTwiceThrowsAsync),
                new TestCaseDescriptor(IntId, "StartAsyncAfterDisposeThrows",
                    "Dispose and StopAsync work on a daemon never started; StartAsync afterwards throws",
                    executeAsync: StartAsyncAfterDisposeThrowsAsync),
                new TestCaseDescriptor(IntId, "NothingOnStdoutWhenConsoleLoggingOff",
                    "With console logging off, construction, start, traffic, the management API, and shutdown write nothing to standard output",
                    executeAsync: NothingOnStdoutAsync)
            });
        }

        private static async Task RefusesConnectionsUntilStartAsync(CancellationToken ct)
        {
            bool inspected = false;
            ProxyHarness? h = null;
            h = new ProxyHarness(
                new[] { "o1" },
                enableManagement: true,
                hostOptions: new SwitchboardHostOptions { AutoStart = false },
                beforeStart: async d =>
                {
                    Check.False(d.IsStarted, "not started after construction");
                    Check.Equal(InstanceStateEnum.Starting, d.Readiness.State, "readiness is Starting");
                    Check.Equal(0, d.Listeners.Count, "no HTTP listener");
                    Check.True(d.TcpProxy == null, "no TCP proxy");
                    Check.True(d.ManagementService == null, "no management service");
                    Check.True(d.OriginExpansion != null, "the DNS expansion service exists so a resolver can be assigned");
                    Check.True(await RefusedAsync(h!.ProxyPort, ct).ConfigureAwait(false), "gateway port refuses connections");
                    Check.True(await RefusedAsync(h.ManagementPort, ct).ConfigureAwait(false), "management port refuses connections");

                    // Health checks run every second once started; none may run before StartAsync.
                    await Task.Delay(2500, ct).ConfigureAwait(false);
                    Check.Equal(0, h.Origins[0].HealthCheckCount, "no health check before StartAsync");

                    // Storage is ready: the host can read and seed through the client before starting.
                    Check.Equal(1, await d.Client.Users.CountAsync(ct).ConfigureAwait(false), "default administrator seeded at construction");
                    inspected = true;
                });
            using (h)
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                Check.True(inspected, "unstarted daemon inspected");
                Check.True(h.Daemon!.IsStarted, "started");
                Check.Equal(InstanceStateEnum.Ready, h.Daemon.Readiness.State, "readiness is Ready");

                V6Response ready = await V6IntKit.GetAsync(h, Constants.ReadinessPath).ConfigureAwait(false);
                Check.Equal(200, ready.Status, "gateway readiness after StartAsync");
                V6Response mgmtReady = await V6IntKit.SendUrlAsync(h.ManagementUrl(Constants.ReadinessPath), HttpMethod.Get, null, null).ConfigureAwait(false);
                Check.Equal(200, mgmtReady.Status, "management readiness after StartAsync");
                V6Response proxied = await V6IntKit.GetAsync(h, "/unauthenticated").ConfigureAwait(false);
                Check.Equal(200, proxied.Status, "proxied request after StartAsync");
            }
        }

        private static async Task CallbacksAssignedBeforeStartSeeFirstRequestAsync(CancellationToken ct)
        {
            int calls = 0;
            SwitchboardCallbacks hostCallbacks = new SwitchboardCallbacks();
            hostCallbacks.AuthenticateAndAuthorize = _ =>
            {
                Interlocked.Increment(ref calls);
                AuthContext allow = new AuthContext();
                allow.Authentication.Result = AuthenticationResultEnum.Success;
                allow.Authorization.Result = AuthorizationResultEnum.Success;
                return Task.FromResult(allow);
            };

            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                waitForHealthy: false,
                hostOptions: new SwitchboardHostOptions { AutoStart = false },
                beforeStart: d =>
                {
                    d.Callbacks = hostCallbacks;
                    return Task.CompletedTask;
                }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);

                // Sent at once, before the origin is known to be healthy: the callback runs before origin selection, so
                // it decides even if the origin answer is still a 502.
                V6Response first = await V6IntKit.GetAsync(h, "/authenticated").ConfigureAwait(false);
                Check.Equal(1, Volatile.Read(ref calls), "the first request reached the callback assigned before StartAsync");
                Check.True(first.Status != 401, "the host callback, not the harness default, decided (status " + first.Status + ")");

                SwitchboardDaemon d = h.Daemon!;
                Check.True(ReferenceEquals(hostCallbacks, d.Callbacks), "daemon holds the host instance");
                Check.True(ReferenceEquals(hostCallbacks, d.TcpProxy.Callbacks), "the TCP proxy reads the same instance");

                SwitchboardCallbacks replacement = new SwitchboardCallbacks();
                d.Callbacks = replacement;
                Check.True(ReferenceEquals(replacement, d.TcpProxy.Callbacks), "a later assignment reaches the TCP proxy");
                d.Callbacks = null!;
                Check.True(d.TcpProxy.Callbacks != null && ReferenceEquals(d.Callbacks, d.TcpProxy.Callbacks), "null installs one empty instance everywhere");
            }
        }

        private static async Task NoSettingsFileWhenPathNullAsync(CancellationToken ct)
        {
            string cwdSettings = Path.GetFullPath(Constants.SettingsFile);
            bool cwdSettingsExisted = File.Exists(cwdSettings);
            DateTime cwdSettingsTime = cwdSettingsExisted ? File.GetLastWriteTimeUtc(cwdSettings) : DateTime.MinValue;

            using (SettingsFileFixture file = new SettingsFileFixture())
            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                enableManagement: true,
                configure: s =>
                {
                    s.Management.AdminToken = HostToken;
                    s.Management.SecretEncryptionKey = null;
                    file.Write(s);
                },
                hostOptions: new SwitchboardHostOptions { AutoStart = false, SettingsFilePath = null }))
            {
                // The fixture points Constants.SettingsFile at its file while the daemon is built: with SettingsFilePath
                // null the daemon must not use it.
                await file.StartAsync(h, ct).ConfigureAwait(false);
                string before = File.ReadAllText(file.Path);
                DateTime beforeTime = File.GetLastWriteTimeUtc(file.Path);

                Check.False(String.IsNullOrEmpty(h.Settings.Management.SecretEncryptionKey), "a key was generated in memory");
                Check.True(file.Read()["Management"]?["SecretEncryptionKey"] == null, "the generated key was not written to the file");

                V6Response get = await Mgmt(h, HttpMethod.Get, "/settings", null).ConfigureAwait(false);
                Check.Equal(200, get.Status, "GET /settings still answers");

                V6Response put = await Mgmt(h, HttpMethod.Put, "/settings", get.Body).ConfigureAwait(false);
                Check.Equal(409, put.Status, "PUT /settings is refused");
                Check.Equal("SettingsFileDisabled", JsonNode.Parse(put.Body)!["Error"]!.GetValue<string>(), "error code");

                Check.Equal(before, File.ReadAllText(file.Path), "settings file content unchanged");
                Check.Equal(beforeTime, File.GetLastWriteTimeUtc(file.Path), "settings file not rewritten");
            }

            Check.Equal(cwdSettingsExisted, File.Exists(cwdSettings), "no settings file created in the working directory");
            if (cwdSettingsExisted)
                Check.Equal(cwdSettingsTime, File.GetLastWriteTimeUtc(cwdSettings), "the working directory's settings file was not modified");
        }

        private static async Task GeneratedKeyNotPersistedAsync(CancellationToken ct)
        {
            using (SettingsFileFixture file = new SettingsFileFixture())
            {
                string before = "";
                using (ProxyHarness h = new ProxyHarness(
                    new[] { "o1" },
                    enableManagement: true,
                    configure: s =>
                    {
                        s.Management.SecretEncryptionKey = null;
                        file.Write(s);
                        before = File.ReadAllText(file.Path);
                    },
                    hostOptions: new SwitchboardHostOptions { SettingsFilePath = file.Path, PersistGeneratedSecrets = false }))
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    Check.True(before.Length > 0, "settings file written before construction");
                    Check.False(String.IsNullOrEmpty(h.Settings.Management.SecretEncryptionKey), "a key was generated in memory");
                    Check.Equal(before, File.ReadAllText(file.Path), "settings file unchanged");
                }
            }
        }

        private static async Task GeneratedKeyPersistedByDefaultAsync(CancellationToken ct)
        {
            using (SettingsFileFixture file = new SettingsFileFixture())
            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                enableManagement: true,
                configure: s =>
                {
                    s.Management.SecretEncryptionKey = null;
                    file.Write(s);
                }))
            {
                await file.StartAsync(h, ct).ConfigureAwait(false);
                string? stored = file.Read()["Management"]?["SecretEncryptionKey"]?.GetValue<string>();
                Check.False(String.IsNullOrEmpty(stored), "the generated key was written to the settings file");
                Check.Equal(h.Settings.Management.SecretEncryptionKey, stored, "the file holds the key in use");
            }
        }

        private static async Task NoDefaultAdminWhenSeedingOffAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                enableManagement: true,
                configure: s => s.Management.AdminToken = HostToken,
                hostOptions: new SwitchboardHostOptions { SeedDefaultAdmin = false }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                Check.Equal(0, await d.Client.Users.CountAsync(ct).ConfigureAwait(false), "no user");
                Check.Equal(0, await d.Client.Credentials.CountAsync(ct).ConfigureAwait(false), "no credential");

                V6Response withDefault = await V6IntKit.SendUrlAsync(h.ManagementUrl(Base + "/settings"), HttpMethod.Get, null, null,
                    "Authorization", "Bearer " + Constants.DefaultAdminToken).ConfigureAwait(false);
                Check.Equal(401, withDefault.Status, "the default bearer token is not accepted");
                V6Response withHost = await Mgmt(h, HttpMethod.Get, "/settings", null).ConfigureAwait(false);
                Check.Equal(200, withHost.Status, "the host's admin token is accepted");
            }
        }

        private static async Task RefusesDefaultAdminTokenAsync(CancellationToken ct)
        {
            foreach (string? token in new[] { Constants.DefaultAdminToken, "", null })
            {
                string label = token == null ? "null" : token.Length == 0 ? "empty" : "default";
                using (ProxyHarness h = new ProxyHarness(
                    new[] { "o1" },
                    enableManagement: true,
                    waitForHealthy: false,
                    configure: s => s.Management.AdminToken = token,
                    hostOptions: new SwitchboardHostOptions { SeedDefaultAdmin = false }))
                {
                    ManagementConfigurationException? caught = null;
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                    }
                    catch (ManagementConfigurationException e)
                    {
                        caught = e;
                    }

                    Check.True(caught != null, label + " AdminToken: construction refused");
                    Check.Equal(ManagementConfigurationException.CodeAdminTokenRequired, caught!.Code, label + " AdminToken: code");
                    Check.Contains(caught.Message, "Management.AdminToken", label + " AdminToken: message names the setting");
                    Check.True(h.Daemon == null, label + " AdminToken: no daemon");
                    Check.True(await RefusedAsync(h.ProxyPort, ct).ConfigureAwait(false), label + " AdminToken: gateway port not bound");
                    Check.True(await RefusedAsync(h.ManagementPort, ct).ConfigureAwait(false), label + " AdminToken: management port not bound");
                    Check.Equal(0L, await h.Database.CountTablesAsync("user_master").ConfigureAwait(false), label + " AdminToken: schema never created");
                }
            }

            // Management off: nothing to protect, so the default token is not an error.
            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                enableManagement: false,
                hostOptions: new SwitchboardHostOptions { SeedDefaultAdmin = false }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                Check.True(h.Daemon!.IsStarted, "management off: starts with the default token setting");
            }
        }

        private static async Task StartAsyncTwiceThrowsAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, hostOptions: new SwitchboardHostOptions { AutoStart = false }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                await Check.ThrowsAsync<InvalidOperationException>(() => h.Daemon!.StartAsync(ct), "second StartAsync").ConfigureAwait(false);
                V6Response stillServing = await V6IntKit.GetAsync(h, "/unauthenticated").ConfigureAwait(false);
                Check.Equal(200, stillServing.Status, "the failed second call left the daemon running");
            }

            using (ProxyHarness h = new ProxyHarness(new[] { "o1" }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                await Check.ThrowsAsync<InvalidOperationException>(() => h.Daemon!.StartAsync(ct), "StartAsync after AutoStart").ConfigureAwait(false);
            }
        }

        private static async Task StartAsyncAfterDisposeThrowsAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                waitForHealthy: false,
                hostOptions: new SwitchboardHostOptions { AutoStart = false },
                beforeStart: d =>
                {
                    // Disposing a daemon that never started releases the database and the logger and returns.
                    d.Dispose();
                    d.Dispose();
                    return Task.CompletedTask;
                }))
            {
                // The harness then calls StartAsync on the disposed daemon.
                await Check.ThrowsAsync<ObjectDisposedException>(() => h.StartAsync(ct), "StartAsync after Dispose").ConfigureAwait(false);
                Check.True(await RefusedAsync(h.ProxyPort, ct).ConfigureAwait(false), "nothing bound");
            }

            using (ProxyHarness h = new ProxyHarness(
                new[] { "o1" },
                waitForHealthy: false,
                hostOptions: new SwitchboardHostOptions { AutoStart = false },
                beforeStart: async d =>
                {
                    await d.StopAsync(ct).ConfigureAwait(false);
                    Check.Equal(InstanceStateEnum.ShuttingDown, d.Readiness.State, "StopAsync before start reports shutting down");
                }))
            {
                await Check.ThrowsAsync<InvalidOperationException>(() => h.StartAsync(ct), "StartAsync after StopAsync").ConfigureAwait(false);
                h.Daemon!.Dispose();
            }
        }

        private static async Task NothingOnStdoutAsync(CancellationToken ct)
        {
            TextWriter original = Console.Out;
            StringWriter captured = new StringWriter();
            Console.SetOut(captured);
            try
            {
                // The 7.0.1 path: management on, first start seeds the default administrator and generates a key.
                using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, enableManagement: true))
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    V6Response proxied = await V6IntKit.GetAsync(h, "/unauthenticated").ConfigureAwait(false);
                    Check.Equal(200, proxied.Status, "proxied request");
                    V6Response settings = await Mgmt(h, HttpMethod.Get, "/settings", null).ConfigureAwait(false);
                    Check.Equal(200, settings.Status, "management request");
                    await h.Daemon!.StopAsync(ct).ConfigureAwait(false);
                }

                // The embedded path: constructed, then started, no seeding, no settings file.
                using (ProxyHarness h = new ProxyHarness(
                    new[] { "o1" },
                    enableManagement: true,
                    configure: s => s.Management.AdminToken = HostToken,
                    hostOptions: new SwitchboardHostOptions { AutoStart = false, SeedDefaultAdmin = false, SettingsFilePath = null }))
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    V6Response proxied = await V6IntKit.GetAsync(h, "/unauthenticated").ConfigureAwait(false);
                    Check.Equal(200, proxied.Status, "proxied request (embedded)");
                    V6Response put = await Mgmt(h, HttpMethod.Put, "/settings", "{}").ConfigureAwait(false);
                    Check.Equal(409, put.Status, "refused settings save (embedded)");
                }
            }
            finally
            {
                Console.SetOut(original);
            }

            string output = captured.ToString();
            Check.True(output.Length == 0, "nothing written to standard output; got: " + (output.Length > 400 ? output.Substring(0, 400) : output));
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, HttpMethod method, string path, string? body)
        {
            return V6IntKit.SendUrlAsync(h.ManagementUrl(Base + path), method, null, body, "Authorization", "Bearer " + h.Settings.Management.AdminToken);
        }

        // True when nothing accepts a connection on the port (refused, or no answer within five seconds).
        private static async Task<bool> RefusedAsync(int port, CancellationToken ct)
        {
            using (TcpClient client = new TcpClient())
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await client.ConnectAsync("127.0.0.1", port, timeout.Token).ConfigureAwait(false);
                    return false;
                }
                catch (SocketException)
                {
                    return true;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return true;
                }
            }
        }

        #endregion
    }
}
