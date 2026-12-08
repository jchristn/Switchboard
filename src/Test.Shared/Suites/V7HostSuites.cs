#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// v7 H1: endpoint <c>PreserveHost</c>. The client's Host (or :authority) reaches the origin, a request header rule
    /// that sets Host wins, X-Forwarded-Host is unchanged, and https origins keep their own server name for SNI and the
    /// certificate check. WebSocket tunnels honor it; the gRPC cases are in <see cref="V6GrpcSuites"/>.
    /// </summary>
    public static class V7HostSuites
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

        private const string UnitSuiteId = "V7Unit_PreserveHost";
        private const string IntSuiteId = "V7Int_PreserveHost";
        private const string ClientHost = "client.example:8443";
        private const string OwnNameHost = "origin.test:8443";

        private static readonly bool QuicSupported = System.Net.Quic.QuicConnection.IsSupported && System.Net.Quic.QuicListener.IsSupported;
        private static readonly string? QuicSkip = QuicSupported
            ? null
            : "QUIC is not available on this machine (HTTP/3 needs libmsquic on Linux, or Windows 11)";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "PreserveHost is off by default on the endpoint and its config", () =>
                {
                    Check.False(new ApiEndpoint().PreserveHost, "endpoint");
                    Check.False(new ApiEndpointConfig().PreserveHost, "config");
                }),
                PolicyTestKit.AsyncCase(s, "Persisted", "PreserveHost round-trips through the database", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-on") { PreserveHost = true }).ConfigureAwait(false);
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-off")).ConfigureAwait(false);
                        ApiEndpointConfig? on = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-on").ConfigureAwait(false);
                        ApiEndpointConfig? off = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-off").ConfigureAwait(false);
                        Check.True(on!.PreserveHost, "stored true");
                        Check.False(off!.PreserveHost, "stored false");
                        on.PreserveHost = false;
                        await db.Client.ApiEndpoints.UpdateAsync(on).ConfigureAwait(false);
                        Check.False((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-on").ConfigureAwait(false))!.PreserveHost, "updated");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),
                PolicyTestKit.AsyncCase(s, "Imported", "Settings-file endpoints keep PreserveHost when imported", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Origins.Add(new OriginServer { Identifier = "backend", Hostname = "localhost", Port = 9000 });
                        settings.Endpoints.Add(new ApiEndpoint { Identifier = "ph", PreserveHost = true, OriginServers = new List<string> { "backend" } });
                        await new SettingsImportService(settings, db.Client, QuietLogging()).ImportAsync().ConfigureAwait(false);
                        Check.True((await db.Client.ApiEndpoints.GetByIdentifierAsync("ph").ConfigureAwait(false))!.PreserveHost, "imported");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),
                PolicyTestKit.Case(s, "OwnTlsHandler", "The own-TLS handler connects through a callback and leaves the handler's TLS options empty", () =>
                {
                    OriginConnectionSettings c = new OriginConnectionSettings();
                    c.Tls = new OriginTlsSettings { ServerName = "origin.test", TrustedCaCertificateFile = V7TestPki.Instance.CaFile };
                    using SocketsHttpHandler h = OriginHttpClientCache.CreateOwnTlsHandler(c, 0, "127.0.0.1");
                    Check.True(h.ConnectCallback != null, "connect callback");
                    Check.True(String.IsNullOrEmpty(h.SslOptions.TargetHost), "no handler target host");
                    Check.False(h.AllowAutoRedirect, "same handler settings as the default pool");
                }),
                PolicyTestKit.Case(s, "OwnTlsPoolSeparate", "The own-TLS client is a pool of its own, reused per origin", () =>
                {
                    using OriginHttpClientCache cache = new OriginHttpClientCache();
                    OriginServer o = new OriginServer { Identifier = "o", Hostname = "localhost", Ssl = true };
                    HttpClient normal = cache.Get(o, 0);
                    HttpClient own = cache.GetOwnTls(o, 0);
                    Check.True(!ReferenceEquals(normal, own), "separate pool");
                    Check.True(ReferenceEquals(own, cache.GetOwnTls(o, 0)), "reused");
                }),
                PolicyTestKit.Case(s, "HostNamesServer", "A Host names the origin's TLS server when its host name (port, brackets, and case ignored) is ServerName, else Hostname", () =>
                {
                    OriginServer named = new OriginServer { Identifier = "o", Hostname = "127.0.0.1", Port = 8443, Ssl = true };
                    named.Connection.Tls.ServerName = "origin.test";
                    Check.True(OriginTls.HostNamesServer(named, "origin.test"), "bare name");
                    Check.True(OriginTls.HostNamesServer(named, "ORIGIN.test:8443"), "port and case ignored");
                    Check.True(OriginTls.HostNamesServer(named, "origin.test:9999"), "any port");
                    Check.False(OriginTls.HostNamesServer(named, ClientHost), "another name");
                    Check.False(OriginTls.HostNamesServer(named, "127.0.0.1:8443"), "the hostname is not the server name when ServerName is set");
                    Check.False(OriginTls.HostNamesServer(named, "origin.test.evil"), "no prefix match");
                    Check.False(OriginTls.HostNamesServer(named, ""), "empty");
                    Check.False(OriginTls.HostNamesServer(named, null), "null");
                    Check.Equal("origin.test", OriginTls.ServerName(named), "server name");

                    OriginServer plain = new OriginServer { Identifier = "p", Hostname = "api.internal", Port = 443, Ssl = true };
                    Check.True(OriginTls.HostNamesServer(plain, "api.internal:443"), "hostname without ServerName");
                    Check.Equal("api.internal", OriginTls.ServerName(plain), "hostname as server name");

                    OriginServer v6 = new OriginServer { Identifier = "v6", Hostname = "::1", Port = 8443, Ssl = true };
                    Check.True(OriginTls.HostNamesServer(v6, "[::1]:8443"), "bracketed IPv6 with port");
                    Check.True(OriginTls.HostNamesServer(v6, "[::1]"), "bracketed IPv6");
                    Check.True(OriginTls.HostNamesServer(v6, "::1"), "bare IPv6");
                    Check.False(OriginTls.HostNamesServer(v6, "[::2]:8443"), "another address");
                }),
                PolicyTestKit.Case(s, "FitOwnTlsHttp3", "On the own-TLS pool an HTTP/3 request is sent as HTTP/2 and keeps its policy (fallback or exact)", () =>
                {
                    OriginConnectionSettings exact = new OriginConnectionSettings { Protocol = OriginProtocolEnum.Http3, ProtocolFallback = false };
                    OriginConnectionSettings fallback = new OriginConnectionSettings { Protocol = OriginProtocolEnum.Http3, ProtocolFallback = true };
                    foreach (OriginConnectionSettings c in new OriginConnectionSettings[] { exact, fallback })
                    {
                        using HttpRequestMessage req = Http3Request(c, ClientHost);
                        HttpVersionPolicy policy = req.VersionPolicy;
                        Check.True(OriginProtocolSelector.FitOwnTls(req), "lowered");
                        Check.Equal(HttpVersion.Version20, req.Version, "HTTP/2");
                        Check.Equal(policy, req.VersionPolicy, "policy kept");
                        Check.Equal(ClientHost, req.Headers.Host, "Host, sent as :authority, unchanged");
                        Check.Equal("https", req.RequestUri!.Scheme, "https URI kept");
                    }
                }),
                PolicyTestKit.Case(s, "FitOwnTlsOthers", "HTTP/2 and HTTP/1.1 requests are not lowered; RequestVersionOrHigher becomes RequestVersionOrLower", () =>
                {
                    using HttpRequestMessage h2 = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://127.0.0.1/") { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                    Check.False(OriginProtocolSelector.FitOwnTls(h2), "HTTP/2 not lowered");
                    Check.Equal(HttpVersion.Version20, h2.Version, "HTTP/2 kept");
                    Check.Equal(HttpVersionPolicy.RequestVersionExact, h2.VersionPolicy, "exact kept");
                    using HttpRequestMessage h1 = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://127.0.0.1/") { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher };
                    Check.False(OriginProtocolSelector.FitOwnTls(h1), "HTTP/1.1 not lowered");
                    Check.Equal(HttpVersion.Version11, h1.Version, "HTTP/1.1 kept");
                    Check.Equal(HttpVersionPolicy.RequestVersionOrLower, h1.VersionPolicy, "never higher, so never HTTP/3");
                }),
                PolicyTestKit.Case(s, "Http3RequestConstruction", "An Http3 origin request with the origin's own name as Host stays HTTP/3 on the default pool; another name goes to the own-TLS pool as HTTP/2", () =>
                {
                    OriginServer o = new OriginServer { Identifier = "o", Hostname = "127.0.0.1", Port = 8443, Ssl = true };
                    o.Connection.Protocol = OriginProtocolEnum.Http3;
                    o.Connection.ProtocolFallback = false;
                    o.Connection.Tls.ServerName = "origin.test";

                    // Same decision as GatewayService.ProxyRequest: the own-TLS pool only when the Host names another server.
                    using HttpRequestMessage same = Http3Request(o.Connection, "origin.test:8443");
                    Check.True(OriginTls.HostNamesServer(o, same.Headers.Host), "default pool");
                    Check.Equal(HttpVersion.Version30, same.Version, "HTTP/3 to the origin");
                    Check.Equal(HttpVersionPolicy.RequestVersionExact, same.VersionPolicy, "no fallback");
                    Check.Equal("origin.test:8443", same.Headers.Host, "Host, sent as :authority and taken for SNI");

                    using HttpRequestMessage other = Http3Request(o.Connection, ClientHost);
                    Check.False(OriginTls.HostNamesServer(o, other.Headers.Host), "own-TLS pool");
                    Check.True(OriginProtocolSelector.FitOwnTls(other), "lowered");
                    Check.Equal(HttpVersion.Version20, other.Version, "HTTP/2 to the origin");
                    Check.Equal(ClientHost, other.Headers.Host, "client Host as :authority");
                }),
                PolicyTestKit.Case(s, "Http3DowngradeMetric", "switchboard_origin_http3_downgrades_total counts by origin", () =>
                {
                    long total = 0;
                    string? origin = null;
                    using (System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener())
                    {
                        listener.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_origin_http3_downgrades_total") l.EnableMeasurementEvents(instrument);
                        };
                        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                        {
                            foreach (KeyValuePair<string, object?> tag in tags)
                            {
                                if (tag.Key == "origin" && (tag.Value?.ToString() ?? "") == "h3-metric-origin")
                                {
                                    Interlocked.Add(ref total, measurement);
                                    origin = tag.Value?.ToString();
                                }
                            }
                        });
                        listener.Start();
                        SwitchboardTelemetry.RecordOriginHttp3Downgrade("h3-metric-origin");
                        SwitchboardTelemetry.RecordOriginHttp3Downgrade("h3-metric-origin");
                    }
                    Check.Equal(2L, Interlocked.Read(ref total), "counted");
                    Check.Equal("h3-metric-origin", origin, "origin tag");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 PreserveHost (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "DefaultOriginHost", "Without PreserveHost the origin sees its own host and port", 1, V6IntKit.Single(null), async h =>
                {
                    V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    string? host = h.Origins[0].LastRequestHeader("Host");
                    Check.True(host != null && host.StartsWith("127.0.0.1:", StringComparison.Ordinal) && host != "127.0.0.1:" + h.ProxyPort, "origin's own host: " + host);
                }),
                V6IntKit.Case(s, "Http11", "PreserveHost: the client's Host reaches the origin over HTTP/1.1, and X-Forwarded-Host is unchanged", 1, V6IntKit.Single(ep => ep.PreserveHost = true), async h =>
                {
                    V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal(ClientHost, h.Origins[0].LastRequestHeader("Host"), "client host");
                    Check.Equal(ClientHost, h.Origins[0].LastRequestHeader("X-Forwarded-Host"), "x-forwarded-host");
                }),
                V6IntKit.Case(s, "HeaderRuleWins", "A request header rule that sets Host wins over PreserveHost", 1, V6IntKit.Single(ep =>
                {
                    ep.PreserveHost = true;
                    ep.HeaderRules.Add(new HeaderRule { Phase = HeaderRulePhaseEnum.Request, Action = HeaderRuleActionEnum.Set, Name = "Host", Value = "rule.example" });
                }), async h =>
                {
                    await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                    Check.Equal("rule.example", h.Origins[0].LastRequestHeader("Host"), "rule host");
                    Check.Equal(ClientHost, h.Origins[0].LastRequestHeader("X-Forwarded-Host"), "x-forwarded-host still the client's");
                }),
                V6IntKit.Case(s, "HeaderRuleWithoutPreserveHost", "A request header rule that sets Host applies without PreserveHost too", 1, V6IntKit.Single(ep =>
                {
                    ep.HeaderRules.Add(new HeaderRule { Phase = HeaderRulePhaseEnum.Request, Action = HeaderRuleActionEnum.Set, Name = "Host", Value = "{host}.internal" });
                }), async h =>
                {
                    await V6IntKit.GetHostAsync(h, "api.example.com", "/api/users").ConfigureAwait(false);
                    Check.Equal("api.example.com.internal", h.Origins[0].LastRequestHeader("Host"), "templated rule host");
                }),
                ClientHttp2Case(s),
                TlsCase(s, "TlsServerName", "An https origin with Tls.ServerName: SNI and the certificate check use origin.test while the client's Host is sent",
                    () => V7TestPki.Instance.NamedCert, "127.0.0.1", tls => { tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile; tls.ServerName = "origin.test"; },
                    async (h, origin) =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + r);
                        Check.Equal("sni=origin.test;host=" + ClientHost, r.Body, "sni and host");
                    }),
                TlsCase(s, "TlsHostname", "An https origin without ServerName: SNI and the certificate check use its hostname while the client's Host is sent",
                    () => V7TestPki.Instance.LoopbackCert, "localhost", tls => tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile,
                    async (h, origin) =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + r);
                        Check.Equal("sni=localhost;host=" + ClientHost, r.Body, "sni and host");
                    }),
                TlsCase(s, "TlsStillValidated", "With PreserveHost the origin's certificate is still validated: a CA nobody trusts is refused",
                    () => V7TestPki.Instance.NamedCert, "127.0.0.1", tls => tls.ServerName = "origin.test",
                    async (h, origin) =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                        Check.Equal(502, r.Status, "refused");
                    }, waitForHealthy: false),
                TlsCase(s, "TlsNameStillChecked", "With PreserveHost a certificate that does not name the origin is refused",
                    () => V7TestPki.Instance.NamedCert, "127.0.0.1", tls => tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile,
                    async (h, origin) =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                        Check.Equal(502, r.Status, "refused");
                    }, waitForHealthy: false),
                TlsHttp2Case(s),
                TlsSchemeCase(s, "TlsHttp2SchemePreserveHost", true),
                TlsSchemeCase(s, "TlsHttp2SchemeDefault", false),
                TlsCase(s, "TlsHttp2FallbackToHttp11", "PreserveHost to an Http2 origin with ProtocolFallback that offers only http/1.1 in ALPN: the request falls back to HTTP/1.1",
                    () => V7TestPki.Instance.NamedCert, "127.0.0.1", tls => { tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile; tls.ServerName = "origin.test"; },
                    async (h, origin) =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, ClientHost, "/api/users").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + r);
                        Check.Equal("sni=origin.test;host=" + ClientHost, r.Body, "sni and host");
                        Switchboard.Core.Analytics.AnalyticsRollupSet set = h.Daemon!.AnalyticsRecorder.Drain();
                        Switchboard.Core.Analytics.AnalyticsCounterKey fallbacks = new Switchboard.Core.Analytics.AnalyticsCounterKey(
                            Switchboard.Core.Analytics.AnalyticsCounterNames.ProtocolFallbacks, null, null, null, "tlsorigin");
                        Check.True(set.Counters.TryGetValue(fallbacks, out long counted) && counted >= 1, "counted as a protocol fallback (analytics)");
                    },
                    connection: c => { c.Protocol = OriginProtocolEnum.Http2; c.ProtocolFallback = true; }),
                ProtocolCase(s, "Http3PreserveHostOtherName", "PreserveHost to an Http3 origin (no fallback) with a client Host that names another server: sent as HTTP/2 over the origin's own TLS name, counted as a downgrade",
                    OriginProtocolEnum.Http3, false, ep => ep.PreserveHost = true, ClientHost, "HTTP/2", ClientHost, true, null),
                ProtocolCase(s, "Http3HostRuleOtherName", "A Host rule naming another server on an Http3 origin with fallback: sent as HTTP/2 over the origin's own TLS name, counted as a downgrade",
                    OriginProtocolEnum.Http3, true, ep => ep.HeaderRules.Add(new HeaderRule { Phase = HeaderRulePhaseEnum.Request, Action = HeaderRuleActionEnum.Set, Name = "Host", Value = "rule.example" }),
                    ClientHost, "HTTP/2", "rule.example", true, null),
                ProtocolCase(s, "Http2PreserveHostOwnName", "PreserveHost to an Http2 origin with a client Host that names the origin's ServerName: the default pool, HTTP/2, certificate checked against origin.test",
                    OriginProtocolEnum.Http2, false, ep => ep.PreserveHost = true, OwnNameHost, "HTTP/2", OwnNameHost, false, null),
                ProtocolCase(s, "Http3PreserveHostOwnName", "PreserveHost to an Http3 origin with a client Host that names the origin's ServerName: HTTP/3 over QUIC, the Host as :authority, SNI and the certificate check on origin.test",
                    OriginProtocolEnum.Http3, false, ep => ep.PreserveHost = true, OwnNameHost, "HTTP/3", OwnNameHost, false, QuicSkip),
                ProtocolCase(s, "Http3HostRuleOwnName", "A Host rule naming the origin's ServerName on an Http3 origin: HTTP/3 over QUIC with the rule's Host as :authority",
                    OriginProtocolEnum.Http3, false, ep => ep.HeaderRules.Add(new HeaderRule { Phase = HeaderRulePhaseEnum.Request, Action = HeaderRuleActionEnum.Set, Name = "Host", Value = "origin.test" }),
                    ClientHost, "HTTP/3", "origin.test", false, QuicSkip),
                ProtocolCase(s, "Http3OwnNameStillValidated", "HTTP/3 with the origin's own name as Host still validates the certificate: a CA nobody trusts is refused",
                    OriginProtocolEnum.Http3, false, ep => ep.PreserveHost = true, OwnNameHost, null, null, false, QuicSkip, trustCa: false),
                WebSocketCase(s, "WebSocketPreserveHost", true),
                WebSocketCase(s, "WebSocketDefaultHost", false),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 PreserveHost (integration)", cases: cases);
        }

        private static TestCaseDescriptor ClientHttp2Case(string suiteId)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: "ClientHttp2",
                displayName: "PreserveHost: a client's HTTP/2 :authority reaches an HTTP/1.1 origin as Host",
                executeAsync: async ct =>
                {
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        settings.Listeners.Http[0].Ssl.Enable = true;
                        settings.Listeners.Http[0].Ssl.SslCertificate = V7TestPki.Instance.LoopbackCert;
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        foreach (ApiEndpoint ep in settings.Endpoints) ep.PreserveHost = true;
                    });
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        SocketsHttpHandler handler = new SocketsHttpHandler();
                        handler.SslOptions.RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true;
                        using HttpClient http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
                        foreach (string authority in new string[] { "h2.example:9443", "h2.example" })
                        {
                            using HttpRequestMessage req = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://127.0.0.1:" + harness.ProxyPort + "/api/users")
                            {
                                Version = HttpVersion.Version20,
                                VersionPolicy = HttpVersionPolicy.RequestVersionExact
                            };
                            req.Headers.Host = authority;
                            using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                            Check.Equal(200, (int)resp.StatusCode, "status");
                            Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2 to the gateway");
                            Check.Equal(authority, harness.Origins[0].LastRequestHeader("Host"), "authority as Host, as sent");
                        }
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        private static TestCaseDescriptor TlsCase(
            string suiteId,
            string caseId,
            string name,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2> certificate,
            string originHostname,
            Action<OriginTlsSettings> tls,
            Func<ProxyHarness, SniEchoOrigin, Task> body,
            bool waitForHealthy = true,
            Action<OriginConnectionSettings>? connection = null)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    using SniEchoOrigin origin = new SniEchoOrigin(certificate());
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("tls", "tlsorigin", "/api/users");
                        ep.PreserveHost = true;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = TlsOrigin(originHostname, origin.Port, waitForHealthy);
                        tls(o.Connection.Tls);
                        connection?.Invoke(o.Connection);
                        settings.Origins.Add(o);
                    }, waitForHealthy: false);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "tlsorigin");
                        if (waitForHealthy) Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin became healthy");
                        else
                        {
                            // Let the first probe fail before marking the origin up, so it is not marked down again.
                            await Task.Delay(1500, ct).ConfigureAwait(false);
                            live.Healthy = true;
                        }
                        await body(harness, origin).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        private static TestCaseDescriptor TlsHttp2Case(string suiteId)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: "TlsHttp2",
                displayName: "PreserveHost to an HTTP/2 origin over TLS: HTTP/2 is negotiated, the certificate is checked against origin.test, and the client's Host arrives as :authority",
                executeAsync: async ct =>
                {
                    int port = TestPorts.Next();
                    WebserverSettings ws = new WebserverSettings { Hostname = "127.0.0.1", Port = port };
                    ws.Ssl.Enable = true;
                    ws.Ssl.SslCertificate = V7TestPki.Instance.NamedCert;
                    ws.Protocols.EnableHttp2 = true;
                    using Webserver server = new Webserver(ws, async ctx =>
                    {
                        ctx.Response.ContentType = "text/plain";
                        await ctx.Response.Send((ctx.Request.ProtocolVersion ?? "unknown") + ";authority=" + ctx.Request.Url?.Host + ":" + ctx.Request.Url?.Port).ConfigureAwait(false);
                    });
                    server.Start();
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("tls", "tlsorigin", "/api/users");
                        ep.PreserveHost = true;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = TlsOrigin("127.0.0.1", port, true);
                        o.Connection.Protocol = OriginProtocolEnum.Http2;
                        o.Connection.ProtocolFallback = false;
                        o.Connection.Tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile;
                        o.Connection.Tls.ServerName = "origin.test";
                        settings.Origins.Add(o);
                    }, waitForHealthy: false);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "tlsorigin");
                        Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin became healthy");
                        V6Response r = await V6IntKit.GetHostAsync(harness, ClientHost, "/api/users").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + r);
                        Check.Contains(r.Body, "HTTP/2", "HTTP/2 to the origin");
                        Check.Contains(r.Body, "authority=" + ClientHost, "client host as :authority in " + r.Body);
                    }
                    finally
                    {
                        harness.Dispose();
                        try { server.Stop(); } catch (Exception) { }
                    }
                });
        }

        private static TestCaseDescriptor ProtocolCase(
            string suiteId,
            string caseId,
            string name,
            OriginProtocolEnum protocol,
            bool fallback,
            Action<ApiEndpoint> endpoint,
            string clientHost,
            string? expectedProtocol,
            string? expectedAuthority,
            bool expectDowngrade,
            string? skipReason,
            bool trustCa = true)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                skipReason: skipReason,
                executeAsync: async ct =>
                {
                    // The origin's certificate names origin.test only and the origin is reached by address, so a request
                    // only succeeds when SNI and the certificate check use Tls.ServerName.
                    int port = TestPorts.Next();
                    WebserverSettings ws = new WebserverSettings { Hostname = "127.0.0.1", Port = port };
                    ws.Ssl.Enable = true;
                    ws.Ssl.SslCertificate = V7TestPki.Instance.NamedCert;
                    ws.Protocols.EnableHttp2 = true;
                    ws.Protocols.EnableHttp3 = QuicSupported;
                    using Webserver server = new Webserver(ws, async ctx =>
                    {
                        ctx.Response.ContentType = "text/plain";
                        await ctx.Response.Send((ctx.Request.ProtocolVersion ?? "unknown") + ";authority=" + ctx.Request.Url?.Host + ":" + ctx.Request.Url?.Port).ConfigureAwait(false);
                    });
                    server.Start();
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("tls", "tlsorigin", "/api/users");
                        endpoint(ep);
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = TlsOrigin("127.0.0.1", port, false);
                        o.Connection.Protocol = protocol;
                        o.Connection.ProtocolFallback = fallback;
                        if (trustCa) o.Connection.Tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile;
                        o.Connection.Tls.ServerName = "origin.test";
                        settings.Origins.Add(o);
                    }, waitForHealthy: false);
                    long downgrades = 0;
                    using System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_origin_http3_downgrades_total") l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                    {
                        foreach (KeyValuePair<string, object?> tag in tags)
                            if (tag.Key == "origin" && (tag.Value?.ToString() ?? "") == "tlsorigin") Interlocked.Add(ref downgrades, measurement);
                    });
                    listener.Start();
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        // Health checks of an Http3 origin without fallback cannot pass without QUIC; the origin is marked
                        // up by hand after the first probe, and probes are rare, so it is not marked down again.
                        await Task.Delay(1500, ct).ConfigureAwait(false);
                        OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "tlsorigin");
                        live.Healthy = true;
                        V6Response r = await V6IntKit.GetHostAsync(harness, clientHost, "/api/users").ConfigureAwait(false);
                        if (expectedProtocol == null)
                        {
                            Check.Equal(502, r.Status, "refused " + r);
                            return;
                        }
                        Check.Equal(200, r.Status, "status " + r);
                        Check.True(r.Body.StartsWith(expectedProtocol, StringComparison.Ordinal), expectedProtocol + " to the origin: " + r.Body);
                        string authority = expectedAuthority!.Contains(':') ? expectedAuthority : expectedAuthority + ":";
                        Check.Contains(r.Body, "authority=" + authority, "Host as :authority in " + r.Body);
                        if (expectDowngrade) Check.True(Interlocked.Read(ref downgrades) > 0, "downgrade counted");
                        else Check.Equal(0L, Interlocked.Read(ref downgrades), "no downgrade counted");
                    }
                    finally
                    {
                        harness.Dispose();
                        try { server.Stop(); } catch (Exception) { }
                    }
                });
        }

        private static TestCaseDescriptor TlsSchemeCase(string suiteId, string caseId, bool preserveHost)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: (preserveHost ? "PreserveHost" : "Without PreserveHost") + " to an HTTP/2 origin over TLS: requests carry :scheme https",
                executeAsync: async ct =>
                {
                    using SchemeEchoHttp2Origin origin = new SchemeEchoHttp2Origin(V7TestPki.Instance.NamedCert);
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("tls", "tlsorigin", "/api/users");
                        ep.PreserveHost = preserveHost;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = TlsOrigin("127.0.0.1", origin.Port, true);
                        o.Connection.Protocol = OriginProtocolEnum.Http2;
                        o.Connection.ProtocolFallback = false;
                        o.Connection.Tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile;
                        o.Connection.Tls.ServerName = "origin.test";
                        settings.Origins.Add(o);
                    }, waitForHealthy: false);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "tlsorigin");
                        Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin became healthy");
                        for (int i = 0; i < 3; i++)
                        {
                            V6Response r = await V6IntKit.GetHostAsync(harness, ClientHost, "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "status " + r);
                            Check.Equal("scheme=https", r.Body, "scheme seen by the origin");
                        }
                        Check.True(origin.Schemes.All(x => x == "https"), "every request, health checks included, carried https: " + String.Join(",", origin.Schemes));
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        private static TestCaseDescriptor WebSocketCase(string suiteId, string caseId, bool preserveHost)
        {
            string name = preserveHost
                ? "PreserveHost: a WebSocket upgrade reaches the origin with the client's Host"
                : "Without PreserveHost a WebSocket upgrade reaches the origin with its own host and port";
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                using V6WebSocketOriginHost wsOrigin = new V6WebSocketOriginHost("ws-a");
                wsOrigin.Start();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    ApiEndpoint ep = V6WebSocketIntegrationSuites.BuildEndpoint("ws-ph", new[] { wsOrigin });
                    ep.PreserveHost = preserveHost;
                    settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(wsOrigin));
                    settings.Endpoints.Add(ep);
                });
                try
                {
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    using (V6WebSocketIntegrationSuites.RawResponse r = await V6WebSocketIntegrationSuites.RawUpgradeAsync(harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(101, r.Status, "upgraded");
                    }
                    NameValueCollection? headers = wsOrigin.LastUpgradeHeaders;
                    Check.True(headers != null, "origin saw the upgrade");
                    string expected = preserveHost ? "127.0.0.1:" + harness.ProxyPort : "127.0.0.1:" + wsOrigin.Port;
                    Check.Equal(expected, headers!.Get("Host"), "host");
                }
                finally
                {
                    harness.Dispose();
                }
            });
        }

        private static OriginServer TlsOrigin(string hostname, int port, bool probeOften)
        {
            return new OriginServer
            {
                Identifier = "tlsorigin",
                Name = "tlsorigin",
                Hostname = hostname,
                Port = port,
                Ssl = true,
                HealthCheckUrl = "/health",
                HealthCheckIntervalMs = probeOften ? 1000 : 60000,
                HealthyThreshold = 1,
                UnhealthyThreshold = 1,
                MaxParallelRequests = 100,
                RateLimitRequestsThreshold = 1000
            };
        }

        private static HttpRequestMessage Http3Request(OriginConnectionSettings connection, string host)
        {
            (Version version, HttpVersionPolicy policy) = OriginProtocolSelector.Select(connection, true, null);
            HttpRequestMessage req = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://127.0.0.1:8443/api/users")
            {
                Version = version,
                VersionPolicy = policy
            };
            req.Headers.TryAddWithoutValidation("Host", host);
            return req;
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        #endregion
    }
}
