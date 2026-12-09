#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.2.0 SB-8: origin <c>HealthCheckIntervalMs</c> minimum 250 with a readable exception below it, the
    /// <c>HealthCheckTimeoutExceedsInterval</c> validation warning, and health checks that never overlap.
    /// </summary>
    public static class V72HealthIntervalSuites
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

        private const string UnitId = "V72Unit_HealthInterval";
        private const string IntId = "V72Int_HealthInterval";
        private const string ExpectedMessage249 = "HealthCheckIntervalMs must be at least 250 (was 249).";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.2 origin health check interval (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitId, "MinimumIs250", "MinHealthCheckIntervalMs is 250 and 250 is accepted on OriginServer and OriginServerConfig", () =>
                {
                    Check.Equal(250, OriginServer.MinHealthCheckIntervalMs, "constant");
                    Check.Equal(250, new OriginServer { HealthCheckIntervalMs = 250 }.HealthCheckIntervalMs, "OriginServer");
                    Check.Equal(250, new OriginServerConfig { HealthCheckIntervalMs = 250 }.HealthCheckIntervalMs, "OriginServerConfig");
                    Check.Equal(999, new OriginServer { HealthCheckIntervalMs = 999 }.HealthCheckIntervalMs, "999 now accepted");
                }),

                PolicyTestKit.Case(UnitId, "DefaultUnchanged", "The default interval is still 10000", () =>
                {
                    Check.Equal(10000, new OriginServer().HealthCheckIntervalMs, "OriginServer");
                    Check.Equal(10000, new OriginServerConfig().HealthCheckIntervalMs, "OriginServerConfig");
                }),

                PolicyTestKit.Case(UnitId, "BelowMinimumThrowsWithMessage", "249 throws ArgumentOutOfRangeException naming the minimum and the value", () =>
                {
                    ExpectMessage(() => new OriginServer().HealthCheckIntervalMs = 249, "OriginServer");
                    ExpectMessage(() => new OriginServerConfig().HealthCheckIntervalMs = 249, "OriginServerConfig");
                    Check.Throws<ArgumentOutOfRangeException>(() => new OriginServer().HealthCheckIntervalMs = 0, "zero");
                    Check.Throws<ArgumentOutOfRangeException>(() => new OriginServer().HealthCheckIntervalMs = -1, "negative");
                }),

                PolicyTestKit.Case(UnitId, "JsonSubSecondDeserializes", "A settings file and an API body with 500 deserialize", () =>
                {
                    SwitchboardSettings settings = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(
                        "{ \"Origins\": [ { \"Identifier\": \"a\", \"Hostname\": \"127.0.0.1\", \"Port\": 8001, \"HealthCheckIntervalMs\": 500 } ] }");
                    Check.Equal(500, settings.Origins.Single().HealthCheckIntervalMs, "settings file");
                    OriginServerConfig? body = JsonSerializer.Deserialize<OriginServerConfig>(
                        "{ \"Identifier\": \"a\", \"Hostname\": \"127.0.0.1\", \"Port\": 8001, \"HealthCheckIntervalMs\": 500 }");
                    Check.Equal(500, body!.HealthCheckIntervalMs, "API body");
                    Check.Throws<ArgumentOutOfRangeException>(() => JsonSerializer.Deserialize<OriginServerConfig>("{ \"HealthCheckIntervalMs\": 100 }"), "100 still refused");
                }),

                PolicyTestKit.Case(UnitId, "TimeoutExceedsIntervalWarning", "HealthCheckTimeoutExceedsInterval warns only when TimeoutMs is greater than the interval", () =>
                {
                    OriginServerConfig fast = Origin("fast", 8001, 500, 1000);
                    OriginServerConfig equal = Origin("equal", 8002, 1000, 1000);
                    OriginServerConfig defaults = new OriginServerConfig { Identifier = "defaults", Hostname = "127.0.0.1", Port = 8003 };
                    List<ConfigurationIssue> issues = ConfigurationValidator.Validate(
                        new List<ApiEndpointConfig>(),
                        new List<OriginServerConfig> { fast, equal, defaults },
                        new List<EndpointRoute>(),
                        new List<EndpointOriginMapping>(),
                        new List<TcpEndpointConfig>(),
                        null,
                        null);
                    List<ConfigurationIssue> found = issues.Where(i => i.Code == "HealthCheckTimeoutExceedsInterval").ToList();
                    Check.Equal(1, found.Count, "one warning");
                    Check.True(found[0].IsWarning, "warning, not error");
                    Check.Equal("fast", found[0].Origin, "origin");
                    Check.Contains(found[0].Message, "1000", "message names the timeout");
                    Check.Contains(found[0].Message, "500", "message names the interval");
                })
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.2 origin health check interval (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "FastFailoverAndRecovery",
                    "An origin checked every 250 ms goes unhealthy and back within about threshold x 250 ms",
                    executeAsync: FastFailoverAndRecoveryAsync),
                new TestCaseDescriptor(IntId, "NoOverlapUnderSlowEndpoint",
                    "A health endpoint slower than the interval is never probed by two checks at once",
                    executeAsync: NoOverlapUnderSlowEndpointAsync)
            });
        }

        private static async Task FastFailoverAndRecoveryAsync(CancellationToken token)
        {
            using (V6SlowHealthServer slow = new V6SlowHealthServer())
            {
                slow.Start();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: s => FastOrigin(s, slow.Port, 1000));
                try
                {
                    await harness.StartAsync(token).ConfigureAwait(false);
                    await WaitHealthy(harness, true, 20000).ConfigureAwait(false);

                    // At 1000 ms (the old minimum) two seconds hold about two checks; at 250 ms about eight.
                    int before = slow.RequestCount;
                    await Task.Delay(2000, token).ConfigureAwait(false);
                    int checks = slow.RequestCount - before;
                    Check.True(checks >= 5, "at least 5 checks in 2 s at a 250 ms interval (saw " + checks + ")");

                    // Threshold 2 x 250 ms is about 500 ms; allow six times that.
                    slow.StatusCode = 500;
                    Stopwatch down = Stopwatch.StartNew();
                    await WaitHealthy(harness, false, 10000).ConfigureAwait(false);
                    Check.True(down.ElapsedMilliseconds < 3000, "unhealthy within 3 s (took " + down.ElapsedMilliseconds + " ms)");

                    slow.StatusCode = 200;
                    Stopwatch up = Stopwatch.StartNew();
                    await WaitHealthy(harness, true, 10000).ConfigureAwait(false);
                    Check.True(up.ElapsedMilliseconds < 3000, "healthy again within 3 s (took " + up.ElapsedMilliseconds + " ms)");
                }
                finally
                {
                    harness.Dispose();
                }
            }
        }

        private static async Task NoOverlapUnderSlowEndpointAsync(CancellationToken token)
        {
            using (V6SlowHealthServer slow = new V6SlowHealthServer())
            {
                // Each check takes 700 ms against a 250 ms interval and a 3000 ms timeout: overlapping checks would
                // put two or three requests in flight at once.
                slow.DelayMs = 700;
                slow.Start();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: s => FastOrigin(s, slow.Port, 3000), waitForHealthy: false);
                try
                {
                    await harness.StartAsync(token).ConfigureAwait(false);
                    await Task.Delay(4000, token).ConfigureAwait(false);
                    Check.True(slow.RequestCount >= 3, "checks keep running back to back (saw " + slow.RequestCount + ")");
                    Check.Equal(1, slow.MaxInFlight, "most checks in flight at once");
                    Check.True(harness.Settings.Origins[0].Healthy, "slow but passing checks keep the origin healthy");
                }
                finally
                {
                    harness.Dispose();
                }
            }
        }

        private static void FastOrigin(SwitchboardSettings settings, int healthPort, int timeoutMs)
        {
            OriginServer origin = settings.Origins[0];
            origin.HealthCheckIntervalMs = 250;
            origin.UnhealthyThreshold = 2;
            origin.HealthyThreshold = 2;
            origin.HealthCheckRules.Port = healthPort;
            origin.HealthCheckRules.TimeoutMs = timeoutMs;
        }

        private static OriginServerConfig Origin(string id, int port, int intervalMs, int timeoutMs)
        {
            OriginServerConfig origin = new OriginServerConfig { Identifier = id, Hostname = "127.0.0.1", Port = port, HealthCheckIntervalMs = intervalMs };
            origin.HealthCheckRules = new HealthCheckRules { TimeoutMs = timeoutMs };
            return origin;
        }

        private static void ExpectMessage(Action action, string label)
        {
            try
            {
                action();
            }
            catch (ArgumentOutOfRangeException e)
            {
                Check.Contains(e.Message, ExpectedMessage249, label + " message");
                Check.Equal("HealthCheckIntervalMs", e.ParamName, label + " parameter");
                return;
            }
            throw new InvalidOperationException(label + ": expected ArgumentOutOfRangeException");
        }

        private static async Task WaitHealthy(ProxyHarness h, bool healthy, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (h.Settings.Origins[0].Healthy != healthy)
            {
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("origin did not become " + (healthy ? "healthy" : "unhealthy") + "; LastError=" + h.Settings.Origins[0].LastError);
                await Task.Delay(25).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
