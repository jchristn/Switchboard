#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.2.0 SB-6: <c>ApiEndpoint.PreservePathDotSegments</c>. The 7.1.0 behavior is pinned first: the inbound server
    /// (HTTP/1.1 and HTTP/2) hands the path on as received, and the outbound <see cref="Uri"/> resolves <c>.</c> and
    /// <c>..</c> segments (percent-encoded ones too), so the origin receives <c>/b/k</c> for <c>/b/a/../k</c>; a decision's
    /// <c>RewritePath</c> with a dot segment answers 500. With the flag the origin receives the path literally, over
    /// HTTP/1.1 and HTTP/2 from the client and to the origin, with and without a decision or static rewrite, and on the
    /// WebSocket upgrade path; control characters are still refused.
    /// </summary>
    public static class V72DotSegmentsSuites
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

        private const string UnitId = "V72Unit_DotSegments";
        private const string IntId = "V72Int_DotSegments";
        private const string Handler = "dots";
        private static readonly string[] _Versions = new[] { "1.1", "2.0" };

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.2 dot segments in paths (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitId, "DefaultOff", "PreservePathDotSegments defaults to false on the endpoint, its stored form, and the decision context", () =>
                {
                    Check.False(new ApiEndpoint().PreservePathDotSegments, "ApiEndpoint");
                    Check.False(new ApiEndpointConfig().PreservePathDotSegments, "ApiEndpointConfig");
                    Check.False(new GatewayDecisionContext().PreservePathDotSegments, "GatewayDecisionContext");
                }),

                PolicyTestKit.Case(UnitId, "ValidateRules", "Validate(true) allows dot segments in RewritePath and keeps every other rule", () =>
                {
                    foreach (string path in new[] { "/b/a/../k", "/b/./k", "/b/a/%2E%2E/k", "/.." })
                    {
                        GatewayDecision d = new GatewayDecision { RewritePath = path };
                        Check.True(d.Validate().Count == 1, "7.1.0 rule refuses " + path);
                        Check.True(d.Validate(false).Count == 1, "Validate(false) refuses " + path);
                        Check.Equal(0, d.Validate(true).Count, "Validate(true) allows " + path);
                    }
                    foreach (string path in new[] { "b/../k", "/b/../k?x=1", "/b/../k#f", "/b/\u0001/k", "/b/%00/k", "/b/%0A/k", "" })
                    {
                        GatewayDecision d = new GatewayDecision { RewritePath = path };
                        Check.True(d.Validate(true).Count == 1, "Validate(true) still refuses " + path.Replace("\u0001", "\\u0001"));
                    }
                }),

                PolicyTestKit.Case(UnitId, "PersistenceMapping", "Settings import and reload carry the flag between ApiEndpoint and ApiEndpointConfig", () =>
                {
                    ApiEndpoint ep = V6IntKit.Endpoint("e", "o", "/x");
                    ep.PreservePathDotSegments = true;
                    ApiEndpointConfig config = SettingsImportService.MapEndpointToConfig(ep);
                    Check.True(config.PreservePathDotSegments, "to stored form");
                    ApiEndpointConfig plain = SettingsImportService.MapEndpointToConfig(V6IntKit.Endpoint("p", "o", "/x"));
                    Check.False(plain.PreservePathDotSegments, "default stays off");
                }),

                PolicyTestKit.AsyncCase(UnitId, "Persisted", "PreservePathDotSegments round-trips through the database and settings import", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-on") { PreservePathDotSegments = true }).ConfigureAwait(false);
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-off")).ConfigureAwait(false);
                        ApiEndpointConfig? on = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-on").ConfigureAwait(false);
                        Check.True(on!.PreservePathDotSegments, "stored true");
                        Check.False((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-off").ConfigureAwait(false))!.PreservePathDotSegments, "stored false");
                        on.PreservePathDotSegments = false;
                        await db.Client.ApiEndpoints.UpdateAsync(on).ConfigureAwait(false);
                        Check.False((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-on").ConfigureAwait(false))!.PreservePathDotSegments, "updated");

                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Origins.Add(new OriginServer { Identifier = "backend", Hostname = "localhost", Port = 9000 });
                        settings.Endpoints.Add(new ApiEndpoint { Identifier = "imported", PreservePathDotSegments = true, OriginServers = new List<string> { "backend" } });
                        await new SettingsImportService(settings, db.Client, QuietLogging()).ImportAsync().ConfigureAwait(false);
                        Check.True((await db.Client.ApiEndpoints.GetByIdentifierAsync("imported").ConfigureAwait(false))!.PreservePathDotSegments, "imported");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(UnitId, "MigrationAddsColumn", "A 7.1 database (no preserve_path_dot_segments column) gains it at startup and its rows read back false", async () =>
                {
                    TestDatabaseLease lease = await TestDatabaseLease.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        IDatabaseDriver first = lease.CreateDriver();
                        await first.OpenAsync().ConfigureAwait(false);
                        await first.InitializeSchemaAsync().ConfigureAwait(false);
                        Switchboard.Core.Client.SwitchboardClient c1 = new Switchboard.Core.Client.SwitchboardClient(first);
                        await c1.ApiEndpoints.CreateAsync(new ApiEndpointConfig("old")).ConfigureAwait(false);
                        await lease.ExecuteRawAsync("ALTER TABLE api_endpoints DROP COLUMN preserve_path_dot_segments").ConfigureAwait(false);
                        first.Dispose();
                        TestDatabaseLease.ClearPools();

                        IDatabaseDriver second = lease.CreateDriver();
                        await second.OpenAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        Switchboard.Core.Client.SwitchboardClient c2 = new Switchboard.Core.Client.SwitchboardClient(second);
                        ApiEndpointConfig? old = await c2.ApiEndpoints.GetByIdentifierAsync("old").ConfigureAwait(false);
                        Check.True(old != null && !old.PreservePathDotSegments, "existing row reads back false");
                        second.Dispose();
                        Check.Equal(1L, await lease.CountColumnsAsync("api_endpoints", "preserve_path_dot_segments").ConfigureAwait(false), "column added once");
                    }
                    finally
                    {
                        TestDatabaseLease.ClearPools();
                        lease.Dispose();
                    }
                }),

                PolicyTestKit.Case(UnitId, "PrefixPolicyWarning", "PreservePathDotSegmentsWithPrefixPolicy warns for a prefix route with both authentication groups", () =>
                {
                    Check.Equal(1, Warnings(true, ("/public/{*rest}", false), ("/admin/{*rest}", true)), "prefix routes in both groups");
                    Check.Equal(1, Warnings(true, ("/public/{*rest}", false), ("/admin/settings", true)), "a prefix route and an authenticated route");
                    Check.Equal(0, Warnings(false, ("/public/{*rest}", false), ("/admin/{*rest}", true)), "flag off");
                    Check.Equal(0, Warnings(true, ("/b/{*rest}", false), ("/c/{*rest}", false)), "one group");
                    Check.Equal(0, Warnings(true, ("/public/x", false), ("/admin/y", true)), "no prefix route");
                })
            });
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static int Warnings(bool preserve, params (string Pattern, bool Authenticated)[] routes)
        {
            ApiEndpointConfig endpoint = new ApiEndpointConfig { Identifier = "e", PreservePathDotSegments = preserve };
            List<EndpointRoute> rows = routes.Select(r => new EndpointRoute("e", "GET", r.Pattern, r.Authenticated)).ToList();
            List<ConfigurationIssue> issues = ConfigurationValidator.Validate(
                new List<ApiEndpointConfig> { endpoint },
                new List<OriginServerConfig>(),
                rows,
                new List<EndpointOriginMapping>(),
                new List<TcpEndpointConfig>(),
                null,
                null);
            List<ConfigurationIssue> found = issues.Where(i => i.Code == "PreservePathDotSegmentsWithPrefixPolicy").ToList();
            foreach (ConfigurationIssue issue in found)
            {
                Check.True(issue.IsWarning, "warning, not error");
                Check.Equal("e", issue.Endpoint, "endpoint");
            }
            return found.Count;
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.2 dot segments in paths (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "DefaultPinned",
                    "Default (7.1.0): the gateway receives dot segments, the origin gets them resolved, and a RewritePath with one answers 500, over HTTP/1.1 and HTTP/2",
                    DefaultPinnedAsync),
                new TestCaseDescriptor(IntId, "PreservedWithoutRewrite",
                    "With the flag the origin receives /b/a/../k, /b/./k, and %2E%2E literally, over HTTP/1.1 and HTTP/2",
                    PreservedWithoutRewriteAsync),
                new TestCaseDescriptor(IntId, "PreservedWithRewrite",
                    "With the flag a RewritePath with dot segments is sent literally, over HTTP/1.1 and HTTP/2",
                    PreservedWithRewriteAsync),
                new TestCaseDescriptor(IntId, "StaticRewrite",
                    "Static RewriteUrls follow the same rule: resolved by default, literal with the flag",
                    StaticRewriteAsync),
                new TestCaseDescriptor(IntId, "ControlCharactersRefused",
                    "With the flag a RewritePath with a control character, query, or fragment still answers 500",
                    ControlCharactersRefusedAsync),
                new TestCaseDescriptor(IntId, "Http2Origin",
                    "To an HTTP/2 origin the :path carries the dot segments only with the flag",
                    Http2OriginAsync),
                new TestCaseDescriptor(IntId, "WebSocketUpgrade",
                    "A WebSocket upgrade reaches the origin with dot segments resolved by default and literal with the flag",
                    WebSocketUpgradeAsync)
            });
        }

        private static async Task DefaultPinnedAsync(CancellationToken token)
        {
            await RunAsync(false, null, async (h, origin, seen) =>
            {
                foreach (string version in _Versions)
                {
                    // 7.1.0: Watson hands the path on unchanged (the hook sees it as sent); new Uri(url) resolves it,
                    // percent-encoded dots included.
                    Check.Equal("ok GET /b/k", await GetAsync(h, version, "/b/a/../k", null, 200).ConfigureAwait(false), version + " /b/a/../k");
                    Check.Equal("/b/a/../k", seen.Last(), version + " hook saw the path as received");
                    Check.Equal("ok GET /b/k", await GetAsync(h, version, "/b/./k", null, 200).ConfigureAwait(false), version + " /b/./k");
                    Check.Equal("ok GET /b/k", await GetAsync(h, version, "/b/a/%2E%2E/k", null, 200).ConfigureAwait(false), version + " %2E%2E");
                    Check.Equal("ok GET /b/k", await GetAsync(h, version, "/b/a/%2e%2e/k", null, 200).ConfigureAwait(false), version + " %2e%2e");
                    Check.Equal("ok GET /b/x/y", await GetAsync(h, version, "/b/x/y", null, 200).ConfigureAwait(false), version + " plain path");
                    await GetAsync(h, version, "/b/k", "/b/x/../k", 500).ConfigureAwait(false);
                    await GetAsync(h, version, "/b/k", "/b/./k", 500).ConfigureAwait(false);
                    await GetAsync(h, version, "/b/k", "/b/x/%2E%2E/k", 500).ConfigureAwait(false);
                    Check.Equal("ok GET /b/z", await GetAsync(h, version, "/b/k", "/b/z", 200).ConfigureAwait(false), version + " plain rewrite");
                }
                Check.True(seen.Flags.All(f => !f), "context PreservePathDotSegments false");
            }, token).ConfigureAwait(false);
        }

        private static async Task PreservedWithoutRewriteAsync(CancellationToken token)
        {
            await RunAsync(true, null, async (h, origin, seen) =>
            {
                foreach (string version in _Versions)
                {
                    foreach (string path in new[] { "/b/a/../k", "/b/./k", "/b/a/%2E%2E/k", "/b/a/%2e%2e/k", "/b/a/../../k", "/b/x/y" })
                        Check.Equal("ok GET " + path, await GetAsync(h, version, path, null, 200).ConfigureAwait(false), version + " " + path);
                    Check.Equal("ok GET /b/a/../k?q=1", await GetAsync(h, version, "/b/a/../k?q=1", null, 200).ConfigureAwait(false), version + " with a query");
                }
                Check.True(seen.Flags.All(f => f), "context PreservePathDotSegments true");
            }, token).ConfigureAwait(false);
        }

        private static async Task PreservedWithRewriteAsync(CancellationToken token)
        {
            await RunAsync(true, null, async (h, origin, seen) =>
            {
                foreach (string version in _Versions)
                {
                    foreach (string rewrite in new[] { "/b/x/../k", "/b/./k", "/b/x/%2E%2E/k", "/b/z" })
                        Check.Equal("ok GET " + rewrite, await GetAsync(h, version, "/b/k", rewrite, 200).ConfigureAwait(false), version + " rewrite " + rewrite);
                    Check.Equal("ok GET /b/y/../k", await GetAsync(h, version, "/b/a/../k", "/b/y/../k", 200).ConfigureAwait(false), version + " dot segments in and out");
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task StaticRewriteAsync(CancellationToken token)
        {
            foreach (bool preserve in new[] { false, true })
            {
                await RunAsync(preserve, ep =>
                {
                    V6IntKit.Routes(ep, "GET", "/s/{*rest}");
                    ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/s/{*rest}", "/b/{rest}" } };
                }, async (h, origin, seen) =>
                {
                    string expected = preserve ? "ok GET /b/a/../k" : "ok GET /b/k";
                    foreach (string version in _Versions)
                        Check.Equal(expected, await GetAsync(h, version, "/s/a/../k", null, 200).ConfigureAwait(false), version + " static rewrite, preserve " + preserve);
                }, token).ConfigureAwait(false);
            }
        }

        private static async Task ControlCharactersRefusedAsync(CancellationToken token)
        {
            await RunAsync(true, null, async (h, origin, seen) =>
            {
                int before = origin.RequestCount;
                foreach (string version in _Versions)
                {
                    foreach (string rewrite in new[] { "/b/%00/k", "/b/%0A/../k", "/b/../k?x=1", "/b/../k#f", "b/../k" })
                        await GetAsync(h, version, "/b/k", rewrite, 500).ConfigureAwait(false);
                }
                Check.Equal(before, origin.RequestCount, "no refused request reached the origin");
            }, token).ConfigureAwait(false);
        }

        private static async Task Http2OriginAsync(CancellationToken token)
        {
            foreach (bool preserve in new[] { false, true })
            {
                using SchemeEchoHttp2Origin origin = new SchemeEchoHttp2Origin(V7TestPki.Instance.NamedCert);
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    ApiEndpoint ep = V6IntKit.Endpoint("dots", "h2origin", "/b/{*rest}");
                    ep.PreservePathDotSegments = preserve;
                    settings.Endpoints.Clear();
                    settings.Endpoints.Add(ep);
                    OriginServer o = new OriginServer
                    {
                        Identifier = "h2origin",
                        Name = "h2origin",
                        Hostname = "127.0.0.1",
                        Port = origin.Port,
                        Ssl = true,
                        HealthCheckUrl = "/health",
                        HealthCheckIntervalMs = 60000,
                        HealthyThreshold = 1,
                        UnhealthyThreshold = 1
                    };
                    o.Connection.Protocol = OriginProtocolEnum.Http2;
                    o.Connection.ProtocolFallback = false;
                    o.Connection.Tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile;
                    o.Connection.Tls.ServerName = "origin.test";
                    settings.Origins.Add(o);
                }, waitForHealthy: false);
                try
                {
                    await harness.StartAsync(token).ConfigureAwait(false);
                    OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "h2origin");
                    Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin healthy");
                    foreach (string path in new[] { "/b/a/../k", "/b/./k", "/b/a/%2E%2E/k" })
                    {
                        Check.Equal("scheme=https", await GetAsync(harness, "1.1", path, null, 200).ConfigureAwait(false), "answered " + path);
                        string expected = preserve ? path : "/b/k";
                        Check.Equal(expected, origin.Paths.Last(), ":path for " + path + ", preserve " + preserve);
                    }
                }
                finally
                {
                    harness.Dispose();
                }
            }
        }

        private static async Task WebSocketUpgradeAsync(CancellationToken token)
        {
            foreach (bool preserve in new[] { false, true })
            {
                using V6WebSocketOriginHost wsOrigin = new V6WebSocketOriginHost("ws-dots");
                wsOrigin.Start();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    ApiEndpoint ep = V6WebSocketIntegrationSuites.BuildEndpoint("ws-dots", new[] { wsOrigin });
                    ep.PreservePathDotSegments = preserve;
                    settings.Endpoints.Clear();
                    settings.Endpoints.Add(ep);
                    settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(wsOrigin));
                }, waitForHealthy: false);
                try
                {
                    await harness.StartAsync(token).ConfigureAwait(false);
                    OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "ws-dots");
                    Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin healthy");
                    string status = await UpgradeAsync(harness, "/ws/a/../echo", token).ConfigureAwait(false);
                    Check.Contains(status, " 101 ", "upgrade answered");
                    Check.Equal(preserve ? "/ws/a/../echo" : "/ws/echo", wsOrigin.LastUpgradePath, "upgrade target, preserve " + preserve);
                }
                finally
                {
                    harness.Dispose();
                }
            }
        }

        private static async Task RunAsync(bool preserve, Action<ApiEndpoint>? mutate, Func<ProxyHarness, RawHttpOrigin, Seen, Task> body, CancellationToken token)
        {
            using RawHttpOrigin origin = new RawHttpOrigin("raw");
            ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
            {
                settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                ApiEndpoint ep = V6IntKit.Endpoint("dots", "raw", "/b/{*rest}");
                ep.Hooks.DecisionHandler = Handler;
                ep.PreservePathDotSegments = preserve;
                mutate?.Invoke(ep);
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                settings.Origins.Add(new OriginServer
                {
                    Identifier = "raw",
                    Name = "raw",
                    Hostname = "127.0.0.1",
                    Port = origin.Port,
                    HealthCheckIntervalMs = 1000,
                    HealthyThreshold = 1
                });
            }, waitForHealthy: false);
            try
            {
                await harness.StartAsync(token).ConfigureAwait(false);
                OriginServer live = harness.Settings.Origins.Single(o => o.Identifier == "raw");
                Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin healthy");
                Seen seen = new Seen();
                harness.Daemon!.Callbacks.DecideRequest = (c, t) =>
                {
                    seen.Add(c.Path, c.PreservePathDotSegments);
                    string? to = c.Headers["x-rewrite"];
                    return Task.FromResult(to == null ? GatewayDecision.Continue() : new GatewayDecision { RewritePath = to });
                };
                await body(harness, origin, seen).ConfigureAwait(false);
            }
            finally
            {
                harness.Dispose();
            }
        }

        private static async Task<string> GetAsync(ProxyHarness harness, string version, string path, string? rewrite, int expectedStatus)
        {
            // The client must not canonicalize either, or the dot segments never reach the gateway.
            Uri uri = new Uri(harness.Url(path), new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            using HttpClient http = new HttpClient(new SocketsHttpHandler
            {
                SslOptions = { RemoteCertificateValidationCallback = (a, b, c, d) => true }
            });
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Version = version == "2.0" ? HttpVersion.Version20 : HttpVersion.Version11;
            req.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            if (rewrite != null) req.Headers.TryAddWithoutValidation("x-rewrite", rewrite);
            using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            Check.Equal(expectedStatus, (int)resp.StatusCode, "HTTP/" + version + " " + path + (rewrite != null ? " rewrite " + rewrite : "") + " status (" + body + ")");
            return body;
        }

        private static async Task<string> UpgradeAsync(ProxyHarness harness, string path, CancellationToken token)
        {
            Uri gateway = new Uri(harness.Url("/"));
            using TcpClient client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", gateway.Port, token).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            string request = "GET " + path + " HTTP/1.1\r\nHost: 127.0.0.1:" + gateway.Port + "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                + "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n";
            byte[] bytes = Encoding.ASCII.GetBytes(request);
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(10000);
            StringBuilder head = new StringBuilder();
            byte[] buffer = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                head.Append((char)buffer[0]);
            }
            string text = head.ToString();
            int end = text.IndexOf("\r\n", StringComparison.Ordinal);
            return end >= 0 ? text.Substring(0, end) + " " : text;
        }

        #endregion

        #region Private-Classes

        private sealed class Seen
        {
            private readonly object _Lock = new object();
            private readonly List<string> _Paths = new List<string>();
            private readonly List<bool> _Flags = new List<bool>();

            public void Add(string path, bool flag)
            {
                lock (_Lock)
                {
                    _Paths.Add(path);
                    _Flags.Add(flag);
                }
            }

            public string Last()
            {
                lock (_Lock) return _Paths.Count > 0 ? _Paths[_Paths.Count - 1] : "";
            }

            public List<bool> Flags
            {
                get
                {
                    lock (_Lock) return new List<bool>(_Flags);
                }
            }
        }

        #endregion
    }
}
