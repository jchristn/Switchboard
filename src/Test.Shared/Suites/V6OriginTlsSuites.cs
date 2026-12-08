#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// v6 origin TLS (Connection.Tls): certificate validation, a private CA, the server name, client certificates
    /// (mutual TLS) to the origin, HTTP/2 over TLS and HTTP/3 to the origin. Origins are Watson servers with
    /// certificates from a CA made for the run.
    /// </summary>
    public static class V6OriginTlsSuites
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

        private const string UnitSuiteId = "V6Unit_OriginTls";
        private const string IntSuiteId = "V6Int_OriginTls";

        private static readonly Lazy<TestPki> _Pki = new Lazy<TestPki>(() => new TestPki(), LazyThreadSafetyMode.ExecutionAndPublication);

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Defaults validate certificates with the system roots and leave the handler's TLS options alone", () =>
                {
                    OriginTlsSettings tls = new OriginTlsSettings();
                    Check.True(tls.ValidateCertificate, "validate by default");
                    Check.True(tls.IsDefault, "default");
                    Check.Equal("", OriginTls.Key(tls), "empty key");
                    using SocketsHttpHandler h = OriginHttpClientCache.CreateHandler(new OriginConnectionSettings(), 0, "example.com");
                    Check.True(h.SslOptions.RemoteCertificateValidationCallback == null, "no callback");
                    Check.True(h.SslOptions.ClientCertificates == null || h.SslOptions.ClientCertificates.Count == 0, "no client certificate");
                }),
                PolicyTestKit.Case(s, "Normalize", "Blank file names and server names are null; values are trimmed", () =>
                {
                    OriginTlsSettings tls = new OriginTlsSettings { TrustedCaCertificateFile = "  ", ServerName = " origin.test ", ClientCertificateFile = "", ClientKeyFile = null };
                    Check.True(tls.TrustedCaCertificateFile == null, "blank CA file is null");
                    Check.Equal("origin.test", tls.ServerName, "trimmed");
                    Check.True(tls.ClientCertificateFile == null, "empty is null");
                    OriginConnectionSettings c = new OriginConnectionSettings { Tls = null! };
                    Check.True(c.Tls != null, "Tls never null");
                }),
                PolicyTestKit.Case(s, "JsonRoundTrip", "Connection.Tls round-trips through an origin's policy JSON", () =>
                {
                    OriginServer o = new OriginServer { Identifier = "o", Ssl = true };
                    o.Connection.Tls = new OriginTlsSettings { ValidateCertificate = false, ServerName = "origin.test", TrustedCaCertificateFile = "/ca.pem", ClientCertificateFile = "/c.pem", ClientKeyFile = "/c.key" };
                    string json = OriginPolicySet.ToJson(o);
                    OriginServer back = new OriginServer { Identifier = "o" };
                    OriginPolicySet.ApplyJson(json, back);
                    Check.False(back.Connection.Tls.ValidateCertificate, "validate");
                    Check.Equal("origin.test", back.Connection.Tls.ServerName, "server name");
                    Check.Equal("/ca.pem", back.Connection.Tls.TrustedCaCertificateFile, "CA file");
                    Check.Equal("/c.pem", back.Connection.Tls.ClientCertificateFile, "client certificate");
                    Check.Equal("/c.key", back.Connection.Tls.ClientKeyFile, "client key");
                }),
                PolicyTestKit.Case(s, "HandlerOptions", "The handler gets the server name, a validation callback, and the client certificate", () =>
                {
                    TestPki pki = _Pki.Value;
                    OriginConnectionSettings c = new OriginConnectionSettings();
                    c.Tls = new OriginTlsSettings { TrustedCaCertificateFile = pki.CaFile, ServerName = "origin.test", ClientCertificateFile = pki.ClientCertFile, ClientKeyFile = pki.ClientKeyFile };
                    using SocketsHttpHandler h = OriginHttpClientCache.CreateHandler(c, 0, "127.0.0.1");
                    Check.Equal("origin.test", h.SslOptions.TargetHost, "target host");
                    Check.True(h.SslOptions.RemoteCertificateValidationCallback != null, "callback");
                    Check.Equal(1, h.SslOptions.ClientCertificates!.Count, "client certificate");
                    Check.True(new X509Certificate2(h.SslOptions.ClientCertificates[0]).HasPrivateKey, "with its key");
                }),
                PolicyTestKit.Case(s, "PfxClientCertificate", "A PKCS#12 client certificate needs no key file", () =>
                {
                    TestPki pki = _Pki.Value;
                    OriginConnectionSettings c = new OriginConnectionSettings();
                    c.Tls = new OriginTlsSettings { ClientCertificateFile = pki.ClientPfxFile };
                    using SocketsHttpHandler h = OriginHttpClientCache.CreateHandler(c, 0, "127.0.0.1");
                    Check.Equal(1, h.SslOptions.ClientCertificates!.Count, "client certificate");
                }),
                PolicyTestKit.Case(s, "Callback", "The CA callback accepts the private CA's certificates and rejects others and name mismatches", () =>
                {
                    TestPki pki = _Pki.Value;
                    RemoteCertificateValidationCallback cb = OriginTls.ValidationCallback(new OriginTlsSettings { TrustedCaCertificateFile = pki.CaFile })!;
                    Check.True(cb(new object(), pki.ServerCert, null, SslPolicyErrors.RemoteCertificateChainErrors), "issued by the trusted CA");
                    Check.False(cb(new object(), pki.OtherServerCert, null, SslPolicyErrors.RemoteCertificateChainErrors), "another CA");
                    Check.False(cb(new object(), pki.ServerCert, null, SslPolicyErrors.RemoteCertificateNameMismatch), "name mismatch never rescued");
                    Check.False(cb(new object(), null, null, SslPolicyErrors.RemoteCertificateNotAvailable), "no certificate");
                    RemoteCertificateValidationCallback any = OriginTls.ValidationCallback(new OriginTlsSettings { ValidateCertificate = false })!;
                    Check.True(any(new object(), pki.OtherServerCert, null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch), "validation off accepts anything");
                }),
                PolicyTestKit.Case(s, "Validation", "Unreadable files, a key without a certificate, and bad server names are rejected for https origins", () =>
                {
                    OriginServer o = new OriginServer { Identifier = "o", Ssl = true };
                    o.Connection.Tls.TrustedCaCertificateFile = Path.Combine(Path.GetTempPath(), "sb-missing-" + Guid.NewGuid().ToString("N") + ".pem");
                    Check.True(PolicyValidator.ValidateOrigin(o, true).Exists(e => e.Contains("TrustedCaCertificateFile")), "missing CA file");
                    Check.False(PolicyValidator.ValidateOrigin(o, false).Exists(e => e.Contains("TrustedCaCertificateFile")), "not checked for http origins");

                    o.Connection.Tls = new OriginTlsSettings { ClientKeyFile = "/x.key" };
                    Check.True(PolicyValidator.ValidateOrigin(o, true).Exists(e => e.Contains("ClientKeyFile requires ClientCertificateFile")), "key without certificate");

                    o.Connection.Tls = new OriginTlsSettings { ServerName = "https://x" };
                    Check.True(PolicyValidator.ValidateOrigin(o, true).Exists(e => e.Contains("ServerName")), "URL as server name");

                    string empty = Path.Combine(Path.GetTempPath(), "sb-empty-" + Guid.NewGuid().ToString("N") + ".pem");
                    File.WriteAllText(empty, "not a certificate");
                    try
                    {
                        o.Connection.Tls = new OriginTlsSettings { TrustedCaCertificateFile = empty };
                        Check.True(PolicyValidator.ValidateOrigin(o, true).Exists(e => e.Contains("no PEM certificates")), "file without certificates");
                    }
                    finally
                    {
                        File.Delete(empty);
                    }

                    o.Connection.Tls = new OriginTlsSettings { TrustedCaCertificateFile = _Pki.Value.CaFile, ServerName = "origin.test" };
                    Check.Equal(0, PolicyValidator.ValidateOrigin(o, true).Count, "valid settings");
                }),
                PolicyTestKit.Case(s, "PoolKey", "Different TLS settings never share a connection pool", () =>
                {
                    using OriginHttpClientCache cache = new OriginHttpClientCache();
                    OriginServer a = new OriginServer { Identifier = "o", Hostname = "localhost", Ssl = true };
                    HttpClient first = cache.Get(a, 0);
                    a.Connection.Tls = new OriginTlsSettings { ValidateCertificate = false };
                    HttpClient second = cache.Get(a, 0);
                    Check.True(!ReferenceEquals(first, second), "new pool for new TLS settings");
                    Check.True(ReferenceEquals(second, cache.Get(a, 0)), "same settings, same pool");
                }),
                PolicyTestKit.Case(s, "BadFileNotCached", "A certificate file that cannot be read fails the request, and a fixed file is picked up without a restart", () =>
                {
                    using OriginHttpClientCache cache = new OriginHttpClientCache();
                    string path = Path.Combine(Path.GetTempPath(), "sb-ca-" + Guid.NewGuid().ToString("N") + ".pem");
                    try
                    {
                        OriginServer o = new OriginServer { Identifier = "o", Hostname = "localhost", Ssl = true };
                        o.Connection.Tls = new OriginTlsSettings { TrustedCaCertificateFile = path };
                        Check.Throws<OriginTlsException>(() => cache.Get(o, 0), "missing file");
                        File.Copy(_Pki.Value.CaFile, path);
                        Check.True(cache.Get(o, 0) != null, "loaded once the file exists");
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Origin TLS (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            string? quicSkip = System.Net.Quic.QuicConnection.IsSupported && System.Net.Quic.QuicListener.IsSupported
                ? null
                : "QUIC is not available on this machine (HTTP/3 needs libmsquic on Linux, or Windows 11)";

            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "DefaultRejectsPrivateCa", "By default an origin certificate from a private CA is refused: 502, and the health check never passes", null, null, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(502, r.Status, "status");
                    Check.Equal(0, origin.Requests, "origin never reached");
                    Check.False(origin.WasHealthy, "health check never passed");
                }, waitForHealthy: false),
                Rig(s, "TrustedCa", "TrustedCaCertificateFile: the private CA's certificate is accepted, by the proxy and the health check", null,
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "HTTP/1.1", "HTTP/1.1 over TLS");
                    Check.True(h.Settings.Origins.Single(x => x.Identifier == "tlsorigin").Healthy, "healthy");
                }),
                Rig(s, "ValidationOff", "ValidateCertificate false accepts a certificate no CA vouches for", null,
                    t => t.ValidateCertificate = false, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                }, certificate: () => _Pki.Value.OtherServerCert),
                Rig(s, "OtherCaRejected", "A trusted CA does not vouch for a certificate from a different CA", null,
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(502, r.Status, "status");
                    Check.Equal(0, origin.Requests, "origin never reached");
                }, certificate: () => _Pki.Value.OtherServerCert, waitForHealthy: false),
                Rig(s, "NameMismatch", "An origin reached by address whose certificate names another host is refused without ServerName", null,
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(502, r.Status, "status");
                }, certificate: () => _Pki.Value.NamedServerCert, waitForHealthy: false),
                Rig(s, "ServerName", "ServerName: the certificate is checked against it, so the same origin is accepted", null,
                    t => { t.TrustedCaCertificateFile = _Pki.Value.CaFile; t.ServerName = "origin.test"; }, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                }, certificate: () => _Pki.Value.NamedServerCert),
                Rig(s, "Http2OverTls", "Protocol Http2 (no fallback) to an https origin negotiates HTTP/2 with ALPN", c => { c.Protocol = OriginProtocolEnum.Http2; c.ProtocolFallback = false; },
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "HTTP/2", "origin saw HTTP/2");
                }, http2: true),
                Rig(s, "Http2OverTlsStreams", "A chunked response is relayed unchanged over HTTP/2 with TLS", c => { c.Protocol = OriginProtocolEnum.Http2; c.ProtocolFallback = false; },
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    string body = await http.GetStringAsync(h.Url("/chunks")).ConfigureAwait(false);
                    Check.Equal("alpha|beta|gamma", body, "chunks concatenated, nothing added");
                }, http2: true),
                Rig(s, "AnalyticsSetupTimed", "Analytics times the TLS handshake of a new https origin connection once, and the pool wait includes the connection queue", null,
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    for (int i = 0; i < 3; i++)
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }
                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    AnalyticsHistogram tls = Setup(set, LatencyKindEnum.OriginTls, "Http11");
                    AnalyticsHistogram connect = Setup(set, LatencyKindEnum.OriginConnect, null);
                    AnalyticsHistogram poolWait = Setup(set, LatencyKindEnum.OriginPoolWait, "Http11");
                    long opened = set.Counters.Where(kvp => kvp.Key.Name == AnalyticsCounterNames.OriginConnectionsNew && kvp.Key.Origin == "tlsorigin").Sum(kvp => kvp.Value);
                    Check.True(tls.Count >= 1, "a TLS handshake was timed");
                    Check.Equal(connect.Count, tls.Count, "one handshake per new connection");
                    Check.Equal(opened, tls.Count, "one handshake per connection a request opened");
                    Check.True(tls.Max > 0 && tls.Max < 10000000, "plausible handshake time: " + tls.Max + " us");
                    Check.Equal(3L, poolWait.Count, "pool wait per request");
                    // The request that opened the connection waited in the handler's queue while it was made.
                    Check.True(poolWait.Max >= tls.Max, "pool wait " + poolWait.Max + " us covers the handshake " + tls.Max + " us");

                    h.Settings.Analytics.Enable = false;
                    h.Daemon.AnalyticsRecorder.ApplySettings(h.Settings.Analytics);
                    long before = Setup(h.Daemon.AnalyticsFlush.SnapshotUnflushed(), LatencyKindEnum.OriginPoolWait, "Http11").Count;
                    V6Response off = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, off.Status, "status with analytics off");
                    Check.Equal(before, Setup(h.Daemon.AnalyticsFlush.SnapshotUnflushed(), LatencyKindEnum.OriginPoolWait, "Http11").Count, "nothing recorded with analytics off");
                }),
                Rig(s, "AnalyticsSetupHttp2", "Analytics times the TLS handshake of an HTTP/2 origin connection under the negotiated protocol", c => { c.Protocol = OriginProtocolEnum.Http2; c.ProtocolFallback = false; },
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "HTTP/2", "origin saw HTTP/2");
                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    Check.Equal(1L, Setup(set, LatencyKindEnum.OriginTls, "Http2").Count, "one HTTP/2 handshake");
                    Check.Equal(0L, Setup(set, LatencyKindEnum.OriginTls, "Http11").Count, "no HTTP/1.1 handshake");
                }, http2: true),
                Rig(s, "MutualTlsRequired", "An origin that requires a client certificate refuses the gateway without one", null,
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(502, r.Status, "status");
                    Check.Equal(0, origin.Requests, "origin never reached");
                }, mutualTls: true, waitForHealthy: false),
                Rig(s, "MutualTlsPem", "ClientCertificateFile and ClientKeyFile (PEM): the origin that requires a client certificate answers", null,
                    t => { t.TrustedCaCertificateFile = _Pki.Value.CaFile; t.ClientCertificateFile = _Pki.Value.ClientCertFile; t.ClientKeyFile = _Pki.Value.ClientKeyFile; }, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "client=CN=Switchboard Gateway", "origin received the gateway's certificate");
                    Check.True(h.Settings.Origins.Single(x => x.Identifier == "tlsorigin").Healthy, "health check presents the certificate too");
                }, mutualTls: true),
                Rig(s, "MutualTlsPfx", "A PKCS#12 client certificate works the same", null,
                    t => { t.TrustedCaCertificateFile = _Pki.Value.CaFile; t.ClientCertificateFile = _Pki.Value.ClientPfxFile; }, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "client=CN=Switchboard Gateway", "origin received the gateway's certificate");
                }, mutualTls: true),
                Rig(s, "Http3", "Protocol Http3 (no fallback) reaches an HTTP/3 origin over QUIC", c => { c.Protocol = OriginProtocolEnum.Http3; c.ProtocolFallback = false; },
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "HTTP/3", "origin saw HTTP/3");
                }, http2: true, http3: true, skipReason: quicSkip),
                Rig(s, "Http3Streams", "A chunked response is relayed unchanged over HTTP/3", c => { c.Protocol = OriginProtocolEnum.Http3; c.ProtocolFallback = false; },
                    t => t.TrustedCaCertificateFile = _Pki.Value.CaFile, async (h, origin) =>
                {
                    using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    string body = await http.GetStringAsync(h.Url("/chunks")).ConfigureAwait(false);
                    Check.Equal("alpha|beta|gamma", body, "chunks concatenated, nothing added");
                }, http2: true, http3: true, skipReason: quicSkip),
                Listener(s, "Http3Listener", "A client reaches the gateway over HTTP/3 (EnableHttp3): GET and a POST body are proxied", quicSkip, async (h, ct) =>
                {
                    using HttpClient http = Http3Client();
                    using (HttpResponseMessage resp = await http.GetAsync("https://127.0.0.1:" + h.ProxyPort + "/api/users", ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(HttpVersion.Version30, resp.Version, "HTTP/3");
                        Check.Contains(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "/api/users", "proxied body");
                    }
                    using (StringContent content = new StringContent("{\"name\":\"h3-user\"}", Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage resp = await http.PostAsync("https://127.0.0.1:" + h.ProxyPort + "/api/users", content, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpVersion.Version30, resp.Version, "HTTP/3");
                        Check.True((int)resp.StatusCode < 500, "POST proxied");
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Origin TLS (integration)", cases: cases);
        }

        private static AnalyticsHistogram Setup(AnalyticsRollupSet set, LatencyKindEnum kind, string? protocol)
        {
            AnalyticsHistogram merged = new AnalyticsHistogram();
            foreach (KeyValuePair<AnalyticsSetupKey, AnalyticsSetupRollup> kvp in set.Setup)
            {
                if (kvp.Key.Kind != kind || kvp.Key.Origin != "tlsorigin" || kvp.Key.Protocol != protocol) continue;
                merged.Merge(kvp.Value.Histogram);
            }
            return merged;
        }

        private static TestCaseDescriptor Listener(string suiteId, string caseId, string name, string? skipReason, Func<ProxyHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                skipReason: skipReason,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        settings.Listeners.Http[0].Ssl.Enable = true;
                        settings.Listeners.Http[0].Ssl.SslCertificate = _Pki.Value.ServerCert;
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp3 = true;
                    });
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        private static HttpClient Http3Client()
        {
            SocketsHttpHandler handler = new SocketsHttpHandler();
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true;
            return new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(20),
                DefaultRequestVersion = HttpVersion.Version30,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
        }

        private sealed class OriginState
        {
            public int Requests;
            public bool WasHealthy;
        }

        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<OriginConnectionSettings>? connection,
            Action<OriginTlsSettings>? tls,
            Func<ProxyHarness, OriginState, Task> body,
            Func<X509Certificate2>? certificate = null,
            bool waitForHealthy = true,
            bool http2 = false,
            bool http3 = false,
            bool mutualTls = false,
            string? skipReason = null)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                skipReason: skipReason,
                executeAsync: async ct =>
                {
                    int port = TestPorts.Next();
                    WebserverSettings ws = new WebserverSettings { Hostname = "127.0.0.1", Port = port };
                    ws.Ssl.Enable = true;
                    ws.Ssl.SslCertificate = (certificate ?? (() => _Pki.Value.ServerCert))();
                    ws.Protocols.EnableHttp2 = http2;
                    ws.Protocols.EnableHttp3 = http3;

                    OriginState state = new OriginState();
                    // Watson requires client certificates to chain to a root the OS trusts (it ignores
                    // AcceptInvalidAcertificates for them), so a mutual TLS origin is a small SslStream server instead.
                    using MutualTlsOrigin? mtlsOrigin = mutualTls ? new MutualTlsOrigin(port, ws.Ssl.SslCertificate, state) : null;
                    using Webserver server = new Webserver(ws, async ctx =>
                    {
                        Interlocked.Increment(ref state.Requests);
                        if (ctx.Request.Url.RawWithoutQuery == "/chunks")
                        {
                            ctx.Response.ContentType = "text/plain";
                            ctx.Response.ChunkedTransfer = true;
                            await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("alpha|"), false).ConfigureAwait(false);
                            await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("beta|"), false).ConfigureAwait(false);
                            await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("gamma"), true).ConfigureAwait(false);
                            return;
                        }
                        ctx.Response.ContentType = "text/plain";
                        await ctx.Response.Send(ctx.Request.ProtocolVersion ?? "unknown").ConfigureAwait(false);
                    });
                    if (!mutualTls) server.Start();

                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("tls", "tlsorigin", "/{*rest}");
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = new OriginServer
                        {
                            Identifier = "tlsorigin",
                            Name = "tlsorigin",
                            Hostname = "127.0.0.1",
                            Port = port,
                            Ssl = true,
                            HealthCheckUrl = "/health",
                            // Cases that expect a failing origin probe it rarely: the test then marks it healthy so the
                            // request is really sent to it, and a probe must not mark it down again meanwhile.
                            HealthCheckIntervalMs = waitForHealthy ? 1000 : 10000,
                            HealthyThreshold = 1,
                            UnhealthyThreshold = 1,
                            MaxParallelRequests = 100,
                            RateLimitRequestsThreshold = 1000
                        };
                        connection?.Invoke(o.Connection);
                        tls?.Invoke(o.Connection.Tls);
                        settings.Origins.Add(o);
                    }, waitForHealthy: false);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        OriginServer live = harness.Settings.Origins.Single(x => x.Identifier == "tlsorigin");
                        if (waitForHealthy)
                        {
                            Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin became healthy");
                        }
                        else
                        {
                            await Task.Delay(1500, ct).ConfigureAwait(false);
                        }
                        // Health probes are not requests under test.
                        state.WasHealthy = live.Healthy;
                        Interlocked.Exchange(ref state.Requests, 0);
                        if (!waitForHealthy) live.Healthy = true;
                        await body(harness, state).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                        if (!mutualTls)
                        {
                            try { server.Stop(); } catch (Exception) { }
                        }
                    }
                });
        }

        /// <summary>
        /// An HTTP/1.1 origin over TLS that requires a client certificate (any certificate is accepted) and answers
        /// every request with the protocol and the certificate's subject. Keep-alive; GET without bodies only.
        /// </summary>
        private sealed class MutualTlsOrigin : IDisposable
        {
            private readonly System.Net.Sockets.TcpListener _Listener;
            private readonly X509Certificate2 _Certificate;
            private readonly OriginState _State;
            private readonly CancellationTokenSource _Cts = new CancellationTokenSource();

            public MutualTlsOrigin(int port, X509Certificate2 certificate, OriginState state)
            {
                _Certificate = certificate;
                _State = state;
                _Listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
                _Listener.Start();
                _ = Task.Run(AcceptLoopAsync);
            }

            public void Dispose()
            {
                _Cts.Cancel();
                try { _Listener.Stop(); } catch (Exception) { }
            }

            private async Task AcceptLoopAsync()
            {
                while (!_Cts.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient tcp;
                    try
                    {
                        tcp = await _Listener.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    _ = Task.Run(() => ServeAsync(tcp));
                }
            }

            private async Task ServeAsync(System.Net.Sockets.TcpClient tcp)
            {
                using (tcp)
                using (SslStream ssl = new SslStream(tcp.GetStream(), false))
                {
                    try
                    {
                        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = _Certificate,
                            ClientCertificateRequired = true,
                            RemoteCertificateValidationCallback = (sender, cert, chain, errors) => cert != null,
                            ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 }
                        }, _Cts.Token).ConfigureAwait(false);

                        string subject = ssl.RemoteCertificate?.Subject ?? "none";
                        byte[] buffer = new byte[8192];
                        StringBuilder pending = new StringBuilder();
                        while (!_Cts.IsCancellationRequested)
                        {
                            int read = await ssl.ReadAsync(buffer, _Cts.Token).ConfigureAwait(false);
                            if (read <= 0) return;
                            pending.Append(Encoding.ASCII.GetString(buffer, 0, read));
                            int end;
                            while ((end = pending.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0)
                            {
                                pending.Remove(0, end + 4);
                                Interlocked.Increment(ref _State.Requests);
                                byte[] body = Encoding.UTF8.GetBytes("HTTP/1.1 client=" + subject);
                                string head = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length + "\r\n\r\n";
                                await ssl.WriteAsync(Encoding.ASCII.GetBytes(head), _Cts.Token).ConfigureAwait(false);
                                await ssl.WriteAsync(body, _Cts.Token).ConfigureAwait(false);
                                await ssl.FlushAsync(_Cts.Token).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // The client went away or the handshake failed (no client certificate).
                    }
                }
            }
        }

        #endregion

        #region PKI

        /// <summary>
        /// Certificates for the run: a private CA, server certificates it issued (one for 127.0.0.1 and localhost,
        /// one for origin.test only), a server certificate from another CA, and a client certificate, with PEM and
        /// PKCS#12 files.
        /// </summary>
        private sealed class TestPki
        {
            public X509Certificate2 ServerCert { get; }
            public X509Certificate2 NamedServerCert { get; }
            public X509Certificate2 OtherServerCert { get; }
            public string CaFile { get; }
            public string ClientCertFile { get; }
            public string ClientKeyFile { get; }
            public string ClientPfxFile { get; }

            public TestPki()
            {
                string dir = Path.Combine(Path.GetTempPath(), "sb-origin-tls-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                AppDomain.CurrentDomain.ProcessExit += (sender, e) => { try { Directory.Delete(dir, true); } catch (Exception) { } };

                using X509Certificate2 ca = CreateCa("CN=Switchboard Test Origin CA");
                using X509Certificate2 otherCa = CreateCa("CN=Switchboard Test Other CA");
                ServerCert = Issue(ca, "CN=127.0.0.1", true, san => { san.AddIpAddress(IPAddress.Loopback); san.AddDnsName("localhost"); });
                NamedServerCert = Issue(ca, "CN=origin.test", true, san => san.AddDnsName("origin.test"));
                OtherServerCert = Issue(otherCa, "CN=127.0.0.1", true, san => { san.AddIpAddress(IPAddress.Loopback); san.AddDnsName("localhost"); });
                using X509Certificate2 client = Issue(ca, "CN=Switchboard Gateway", false, null);

                CaFile = Path.Combine(dir, "ca.pem");
                File.WriteAllText(CaFile, ca.ExportCertificatePem());
                ClientCertFile = Path.Combine(dir, "client.pem");
                File.WriteAllText(ClientCertFile, client.ExportCertificatePem());
                ClientKeyFile = Path.Combine(dir, "client.key");
                using (RSA key = client.GetRSAPrivateKey()!) File.WriteAllText(ClientKeyFile, key.ExportPkcs8PrivateKeyPem());
                ClientPfxFile = Path.Combine(dir, "client.pfx");
                File.WriteAllBytes(ClientPfxFile, client.Export(X509ContentType.Pkcs12));
            }

            private static X509Certificate2 CreateCa(string subject)
            {
                using RSA rsa = RSA.Create(2048);
                CertificateRequest req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
                req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
                using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
                return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
            }

            private static X509Certificate2 Issue(X509Certificate2 ca, string subject, bool server, Action<SubjectAlternativeNameBuilder>? names)
            {
                using RSA rsa = RSA.Create(2048);
                CertificateRequest req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                OidCollection eku = new OidCollection { new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2") };
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
                req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
                if (names != null)
                {
                    SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                    names(san);
                    req.CertificateExtensions.Add(san.Build());
                }
                byte[] serial = new byte[16];
                RandomNumberGenerator.Fill(serial);
                serial[0] &= 0x7F;
                using X509Certificate2 issued = req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(29), serial);
                using X509Certificate2 withKey = issued.CopyWithPrivateKey(rsa);
                return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
            }
        }

        #endregion
    }
}
