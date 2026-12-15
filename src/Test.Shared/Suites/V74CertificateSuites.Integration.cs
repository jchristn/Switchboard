#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: per-name certificates end to end: real TLS listeners and <see cref="SslStream"/> clients sending different
    /// server names, chains validated against the internal root downloaded from the management API, on-demand issuance
    /// through the internal CA and through ACME (Pebble in Docker), the ask URL, refused names falling back to the default
    /// certificate, two instances sharing one database, HTTP/2 over a selected certificate, and the management routes.
    /// </summary>
    public static partial class V74CertificateSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V74Int_Certificates";

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                IntCase(s, "SniSelection", "Each server name gets its own certificate (exact, wildcard, default), and every chain validates against the downloaded root", async () =>
                {
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "shop.localtest.me", "*.apps.localtest.me" };
                    });
                    CertRig.Response rootResponse = await rig.MgmtAsync("GET", "/tls/root-ca");
                    Check.Equal(200, rootResponse.Status, "root download");
                    Check.Contains(rootResponse.Body, "-----BEGIN CERTIFICATE-----", "PEM");
                    Check.False(rootResponse.Body.Contains("PRIVATE KEY", StringComparison.Ordinal), "no key");
                    using X509Certificate2 root = X509Certificate2.CreateFromPem(rootResponse.Body);

                    TlsProbe shop = await TlsProbe.ConnectAsync(rig.HttpsPort, "shop.localtest.me", root);
                    Check.Equal("CN=shop.localtest.me", shop.Certificate.Subject, "exact");
                    Check.True(shop.ChainValid, "exact chain: " + shop.ChainStatus);
                    TlsProbe app = await TlsProbe.ConnectAsync(rig.HttpsPort, "billing.apps.localtest.me", root);
                    Check.Equal("CN=*.apps.localtest.me", app.Certificate.Subject, "wildcard");
                    Check.True(app.ChainValid, "wildcard chain: " + app.ChainStatus);
                    TlsProbe other = await TlsProbe.ConnectAsync(rig.HttpsPort, "unknown.example.com", root);
                    Check.Equal("CN=localhost", other.Certificate.Subject, "default for an unknown name");
                    Check.True(other.ChainValid, "the default certificate comes from the internal CA too: " + other.ChainStatus);
                    TlsProbe noSni = await TlsProbe.ConnectAsync(rig.HttpsPort, null, root);
                    Check.Equal("CN=localhost", noSni.Certificate.Subject, "no SNI: the default certificate (localhost, 127.0.0.1)");

                    using HttpClient https = rig.HttpsClient(root);
                    using HttpResponseMessage resp = await https.GetAsync("https://shop.localtest.me:" + rig.HttpsPort + "/hello");
                    Check.Equal(200, (int)resp.StatusCode, "proxied over the selected certificate with name validation");

                    CertRig.Response settings = await rig.MgmtAsync("GET", "/settings");
                    Check.Equal(200, settings.Status, "GET /settings works with the selector installed");
                    JsonNode? selector = JsonNode.Parse(settings.Body)!["Listeners"]!["Http"]![0]!["Ssl"]!["CertificateSelector"];
                    Check.True(selector == null, "the selector is not written (null)");
                    Check.Contains(settings.Body, "\"Certificates\"", "the Certificates section is in the settings");
                }),

                IntCase(s, "OnDemandInternal", "A new *.localtest.me name is issued on demand by the internal CA during the handshake; a name no rule allows gets the default certificate", async () =>
                {
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.OnDemand.Enable = true;
                        c.IssuerRules.Add(new CertificateIssuerRule("*.localtest.me", CertificateIssuerEnum.Internal));
                    });
                    using X509Certificate2 root = X509Certificate2.CreateFromPem((await rig.MgmtAsync("GET", "/tls/root-ca")).Body);
                    TlsProbe fresh = await TlsProbe.ConnectAsync(rig.HttpsPort, "fresh.localtest.me", root);
                    Check.Equal("CN=fresh.localtest.me", fresh.Certificate.Subject, "issued during the handshake");
                    Check.True(fresh.ChainValid, "chain: " + fresh.ChainStatus);
                    TlsProbe again = await TlsProbe.ConnectAsync(rig.HttpsPort, "fresh.localtest.me", root);
                    Check.Equal(fresh.Certificate.Thumbprint, again.Certificate.Thumbprint, "the same certificate next time");
                    TlsProbe refused = await TlsProbe.ConnectAsync(rig.HttpsPort, "shop.example.com", root);
                    Check.Equal("CN=localhost", refused.Certificate.Subject, "a refused name gets the default certificate");

                    CertRig.Response list = await rig.MgmtAsync("GET", "/tls/certificates?source=OnDemand");
                    Check.Equal(200, list.Status, "list");
                    JsonNode listJson = JsonNode.Parse(list.Body)!;
                    Check.Equal(1L, listJson["TotalRecords"]!.GetValue<long>(), "one on-demand certificate");
                    JsonNode first = listJson["Objects"]![0]!;
                    Check.Equal("fresh.localtest.me", first["Name"]!.GetValue<string>(), "name");
                    Check.Equal("Internal", first["Issuer"]!.GetValue<string>(), "issuer");
                    Check.Equal("OnDemand", first["Source"]!.GetValue<string>(), "source");
                    Check.True(first["EncryptedPfx"] == null, "no key material in responses");

                    JsonNode status = JsonNode.Parse((await rig.MgmtAsync("GET", "/tls")).Body)!;
                    Check.True(status["Active"]!.GetValue<bool>(), "active");
                    Check.Equal(1L, status["OnDemand"]!["Issued"]!.GetValue<long>(), "issued counter");
                    Check.Equal(1L, status["OnDemand"]!["Refused"]!.GetValue<long>(), "refused counter");
                }),

                IntCase(s, "HostGateOnly", "With SwitchboardHostOptions.OnDemandTlsAllowed as the only gate, the daemon asks it for each new name: true issues, false refuses", async () =>
                {
                    System.Collections.Concurrent.ConcurrentQueue<string> asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.OnDemand.Enable = true;
                    }, onDemandAllowed: (name, token) =>
                    {
                        asked.Enqueue(name);
                        return Task.FromResult(name == "tenant.localtest.me");
                    });
                    using X509Certificate2 root = X509Certificate2.CreateFromPem((await rig.MgmtAsync("GET", "/tls/root-ca")).Body);
                    TlsProbe allowed = await TlsProbe.ConnectAsync(rig.HttpsPort, "tenant.localtest.me", root);
                    Check.Equal("CN=tenant.localtest.me", allowed.Certificate.Subject, "the host allowed the name, so it is issued during the handshake");
                    Check.True(allowed.ChainValid, "chain: " + allowed.ChainStatus);
                    TlsProbe refused = await TlsProbe.ConnectAsync(rig.HttpsPort, "other.localtest.me", root);
                    Check.Equal("CN=localhost", refused.Certificate.Subject, "the host refused the name, so it gets the default certificate");
                    Check.Equal("tenant.localtest.me,other.localtest.me", String.Join(",", asked), "the host is asked once for each name");
                }),

                IntCase(s, "AskUrl", "The ask URL decides: 200 issues, anything else refuses (cached); the refused name gets the default certificate", async () =>
                {
                    using ScriptedOrigin ask = new ScriptedOrigin("ask");
                    ask.Map("/check", head => head.Contains("domain=yes.localtest.me", StringComparison.Ordinal)
                        ? ScriptedResponse.Text(200, "text/plain", "ok")
                        : ScriptedResponse.Text(404, "text/plain", "no"));
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.OnDemand.Enable = true;
                        c.OnDemand.AskUrl = "http://127.0.0.1:" + ask.Port + "/check";
                    });
                    TlsProbe yes = await TlsProbe.ConnectAsync(rig.HttpsPort, "yes.localtest.me", null);
                    Check.Equal("CN=yes.localtest.me", yes.Certificate.Subject, "allowed by the ask URL");
                    TlsProbe no = await TlsProbe.ConnectAsync(rig.HttpsPort, "no.localtest.me", null);
                    Check.Equal("CN=localhost", no.Certificate.Subject, "refused by the ask URL");
                    await TlsProbe.ConnectAsync(rig.HttpsPort, "no.localtest.me", null);
                    Check.Equal(2, ask.Count("/check"), "the refusal is cached: asked once per name");
                }),

                IntCase(s, "TwoInstances", "Two instances on one database: one issues on demand, the other serves the stored certificate without issuing", async () =>
                {
                    using CertRig a = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.OnDemand.Enable = true;
                        c.IssuerRules.Add(new CertificateIssuerRule("*.localtest.me", CertificateIssuerEnum.Internal));
                    });
                    using CertRig b = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.OnDemand.Enable = true;
                        c.OnDemand.AllowedNames = new List<string> { "nothing.invalid" };
                    }, shareWith: a);
                    using X509Certificate2 root = X509Certificate2.CreateFromPem((await a.MgmtAsync("GET", "/tls/root-ca")).Body);
                    Check.Equal((await a.MgmtAsync("GET", "/tls/root-ca")).Body, (await b.MgmtAsync("GET", "/tls/root-ca")).Body, "one root");
                    TlsProbe issued = await TlsProbe.ConnectAsync(a.HttpsPort, "shared.localtest.me", root);
                    Check.Equal("CN=shared.localtest.me", issued.Certificate.Subject, "issued by A");
                    TlsProbe served = await TlsProbe.ConnectAsync(b.HttpsPort, "shared.localtest.me", root);
                    Check.Equal(issued.Certificate.Thumbprint, served.Certificate.Thumbprint, "B serves A's certificate");
                    Check.True(served.ChainValid, "chain on B: " + served.ChainStatus);
                    JsonNode bStatus = JsonNode.Parse((await b.MgmtAsync("GET", "/tls")).Body)!;
                    Check.Equal(0L, bStatus["OnDemand"]!["Issued"]!.GetValue<long>(), "B issued nothing");
                }),

                IntCase(s, "Http2", "HTTP/2 over TLS (ALPN h2) works with a selected certificate", async () =>
                {
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "h2.localtest.me" };
                    }, settings => settings.Listeners.Http[0].Protocols.EnableHttp2 = true);
                    using X509Certificate2 root = X509Certificate2.CreateFromPem((await rig.MgmtAsync("GET", "/tls/root-ca")).Body);
                    string? seen = null;
                    using HttpClient https = rig.HttpsClient(root, cert => seen = cert.Subject);
                    using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "https://h2.localtest.me:" + rig.HttpsPort + "/hello")
                    {
                        Version = HttpVersion.Version20,
                        VersionPolicy = HttpVersionPolicy.RequestVersionExact
                    };
                    using HttpResponseMessage resp = await https.SendAsync(req);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.Equal("CN=h2.localtest.me", seen, "the selected certificate");
                }),

                IntCase(s, "ManagementRoutes", "Get, renew, and delete one certificate; renew and delete need an administrator; the root download is 409 without the CA", async () =>
                {
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "shop.localtest.me", "*.apps.localtest.me" };
                    });
                    CertRig.Response one = await rig.MgmtAsync("GET", "/tls/certificates/Shop.localtest.me");
                    Check.Equal(200, one.Status, "get");
                    string thumb = JsonNode.Parse(one.Body)!["Thumbprint"]!.GetValue<string>();
                    DateTime notBefore = JsonNode.Parse(one.Body)!["NotBeforeUtc"]!.GetValue<DateTime>().ToUniversalTime();
                    DateTime notAfter = JsonNode.Parse(one.Body)!["NotAfterUtc"]!.GetValue<DateTime>().ToUniversalTime();
                    DateTime due = JsonNode.Parse(one.Body)!["RenewalDueUtc"]!.GetValue<DateTime>().ToUniversalTime();
                    Check.True(Math.Abs((due - (notAfter - TimeSpan.FromTicks((notAfter - notBefore).Ticks / 3))).TotalSeconds) < 2, "renewal due a third before expiry: " + due.ToString("o"));
                    Check.Equal(200, (await rig.MgmtAsync("GET", "/tls/certificates/" + Uri.EscapeDataString("*.apps.localtest.me"))).Status, "wildcard names in the path");
                    Check.Equal(404, (await rig.MgmtAsync("GET", "/tls/certificates/none.localtest.me")).Status, "unknown");
                    CertRig.Response enumerate = await rig.MgmtAsync("POST", "/tls/certificates/enumerate", new { MaxResults = 1, Ordering = "NameAscending", Search = "shop" });
                    Check.Equal(200, enumerate.Status, "enumerate");
                    Check.Equal(1L, JsonNode.Parse(enumerate.Body)!["TotalRecords"]!.GetValue<long>(), "search");
                    Check.True(JsonNode.Parse(enumerate.Body)!["Objects"]![0]!["RenewalDueUtc"] != null, "renewal due in enumerations");
                    Check.Equal(400, (await rig.MgmtAsync("GET", "/tls/certificates?issuer=bogus")).Status, "bad filter");

                    string readOnly = await rig.CreateReadOnlyTokenAsync();
                    Check.Equal(200, (await rig.MgmtAsync("GET", "/tls/certificates", bearer: readOnly)).Status, "read-only can list");
                    Check.Equal(403, (await rig.MgmtAsync("POST", "/tls/certificates/shop.localtest.me/renew", bearer: readOnly)).Status, "read-only cannot renew");
                    Check.Equal(403, (await rig.MgmtAsync("DELETE", "/tls/certificates/shop.localtest.me", bearer: readOnly)).Status, "read-only cannot delete");
                    Check.Equal(401, (await rig.MgmtAsync("GET", "/tls/certificates", bearer: null)).Status, "unauthenticated");

                    CertRig.Response renewed = await rig.MgmtAsync("POST", "/tls/certificates/shop.localtest.me/renew");
                    Check.Equal(200, renewed.Status, "renew");
                    string newThumb = JsonNode.Parse(renewed.Body)!["Thumbprint"]!.GetValue<string>();
                    Check.False(String.Equals(thumb, newThumb, StringComparison.Ordinal), "a new certificate");
                    TlsProbe probe = await TlsProbe.ConnectAsync(rig.HttpsPort, "shop.localtest.me", null);
                    Check.Equal(newThumb, probe.Certificate.Thumbprint, "served at once");

                    Check.Equal(204, (await rig.MgmtAsync("DELETE", "/tls/certificates/shop.localtest.me")).Status, "delete");
                    Check.Equal(404, (await rig.MgmtAsync("DELETE", "/tls/certificates/shop.localtest.me")).Status, "gone");
                    TlsProbe after = await TlsProbe.ConnectAsync(rig.HttpsPort, "shop.localtest.me", null);
                    Check.Equal("CN=localhost", after.Certificate.Subject, "no longer served");

                    using CertRig plain = await CertRig.StartAsync(c => c.HostNames.Clear(), tlsListener: false);
                    Check.Equal(409, (await plain.MgmtAsync("GET", "/tls/root-ca")).Status, "no CA: 409");
                    JsonNode inactive = JsonNode.Parse((await plain.MgmtAsync("GET", "/tls")).Body)!;
                    Check.False(inactive["Active"]!.GetValue<bool>(), "inactive");
                    Check.Equal(409, (await plain.MgmtAsync("POST", "/tls/certificates/x.localtest.me/renew")).Status, "renew without the manager: 409");
                }),

                IntCase(s, "SettingsRoundTrip", "PUT /settings validates and saves the Certificates section for the next start; a body without it leaves it alone", async () =>
                {
                    using SettingsFileFixture file = new SettingsFileFixture();
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                    }, settingsFile: file);
                    JsonNode settings = JsonNode.Parse((await rig.MgmtAsync("GET", "/settings")).Body)!;
                    settings["Certificates"]!["HostNames"] = new JsonArray("bad name");
                    CertRig.Response bad = await rig.MgmtAsync("PUT", "/settings", settings);
                    Check.Equal(400, bad.Status, "invalid name refused");
                    Check.Contains(bad.Body, "InvalidCertificateSettings", "code");
                    settings["Certificates"]!["HostNames"] = new JsonArray("ok.localtest.me");
                    CertRig.Response good = await rig.MgmtAsync("PUT", "/settings", settings);
                    Check.Equal(200, good.Status, "saved: " + good.Body);
                    Check.Equal("ok.localtest.me", rig.Settings.Certificates.HostNames.Single(), "saved for the next start");
                    JsonObject without = JsonNode.Parse((await rig.MgmtAsync("GET", "/settings")).Body)!.AsObject();
                    without.Remove("Certificates");
                    Check.Equal(200, (await rig.MgmtAsync("PUT", "/settings", without)).Status, "saved without the section");
                    Check.Equal("ok.localtest.me", rig.Settings.Certificates.HostNames.Single(), "left alone");
                }),

                DockerCase(s, "OnDemandAcme", "On-demand issuance through ACME (Pebble, HTTP-01 answered on a plain-HTTP listener while the handshake waits)", async () =>
                {
                    using PebbleFixture pebble = new PebbleFixture(TestPorts.Next());
                    using CertRig rig = await CertRig.StartAsync(c =>
                    {
                        c.OnDemand.Enable = true;
                        c.OnDemand.AllowedNames = new List<string> { "*.sbtest.example" };
                        c.OnDemand.HandshakeTimeoutMs = 25000;
                    }, settings =>
                    {
                        settings.Acme.Enable = true;
                        settings.Acme.DirectoryUrl = pebble.DirectoryUrl;
                        settings.Acme.TrustedCaCertificateFile = pebble.CaFile;
                        settings.Acme.AcceptTermsOfService = true;
                        settings.Acme.HttpChallengePort = pebble.ChallengePort;
                        settings.Acme.HttpChallengeHostname = PebbleFixture.ChallengeBindAddress;
                        settings.Acme.OrderTimeoutSeconds = 60;
                    });
                    using X509Certificate2 pebbleRoot = pebble.IssuingRoot();
                    TlsProbe probe = await TlsProbe.ConnectAsync(rig.HttpsPort, "ondemand.sbtest.example", pebbleRoot);
                    if (!DnsNames(probe.Certificate).Contains("ondemand.sbtest.example"))
                    {
                        // The handshake may have given up first; the issuance finishes in the background.
                        await Task.Delay(5000);
                        probe = await TlsProbe.ConnectAsync(rig.HttpsPort, "ondemand.sbtest.example", pebbleRoot);
                    }
                    Check.True(DnsNames(probe.Certificate).Contains("ondemand.sbtest.example") && probe.Certificate.Issuer.Contains("Pebble", StringComparison.Ordinal), "issued by Pebble (" + probe.Certificate.Issuer + "): " + pebble.Logs());
                    Check.True(probe.ChainValid, "chain to Pebble's root: " + probe.ChainStatus);
                    TlsCertificateRecord record = (await rig.Client.TlsCertificates.GetAsync("ondemand.sbtest.example"))!;
                    Check.Equal(CertificateIssuerEnum.Acme, record.Issuer, "ACME issuer");
                    TlsProbe outside = await TlsProbe.ConnectAsync(rig.HttpsPort, "other.example.org", null);
                    Check.False(DnsNames(outside.Certificate).Contains("other.example.org"), "outside the allow-list: not issued");
                })
            };
            return new TestSuiteDescriptor(s, "7.4.0 per-name certificates, on-demand TLS, internal CA (integration)", cases);
        }

        private static List<string> DnsNames(X509Certificate2 certificate)
        {
            X509SubjectAlternativeNameExtension? san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
            return san == null ? new List<string>() : san.EnumerateDnsNames().ToList();
        }

        private static TestCaseDescriptor IntCase(string suiteId, string caseId, string name, Func<Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: _ => body(), tags: null, skipReason: null);
        }

        private static TestCaseDescriptor DockerCase(string suiteId, string caseId, string name, Func<Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: _ => body(), tags: null, skipReason: PebbleFixture.SkipReason);
        }

        #endregion

        #region Integration-Classes

        /// <summary>
        /// One Switchboard instance with an HTTPS listener (and a plain-HTTP one), the management API, and one origin.
        /// </summary>
        private sealed class CertRig : IDisposable
        {
            public int HttpsPort { get; }
            public int HttpPort { get; }
            public int ManagementPort { get; }
            public SwitchboardDaemon Daemon { get; private set; } = null!;
            public SwitchboardSettings Settings { get; private set; } = null!;
            public Switchboard.Core.Client.SwitchboardClient Client => (Switchboard.Core.Client.SwitchboardClient)typeof(SwitchboardDaemon)
                .GetField("_Client", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Daemon)!;
            public TestDatabaseLease Database => _Database!;

            private readonly CacheTestOrigin _Origin;
            private readonly string _DbPath;
            private readonly bool _OwnsDatabase;
            private TestDatabaseLease? _Database;

            private CertRig(TestDatabaseLease? shared)
            {
                HttpsPort = TestPorts.Next();
                HttpPort = TestPorts.Next();
                ManagementPort = TestPorts.Next();
                _Origin = new CacheTestOrigin("o1");
                _DbPath = Path.Combine(Path.GetTempPath(), "switchboard_certs_" + Guid.NewGuid().ToString("N") + ".db");
                _Database = shared;
                _OwnsDatabase = shared == null;
            }

            public static async Task<CertRig> StartAsync(Action<CertificatesSettings> configure, Action<SwitchboardSettings>? configureSettings = null, CertRig? shareWith = null, bool tlsListener = true, SettingsFileFixture? settingsFile = null, Func<string, CancellationToken, Task<bool>>? onDemandAllowed = null)
            {
                CertRig rig = new CertRig(shareWith?._Database);
                try
                {
                    rig._Database ??= await TestDatabaseLease.CreateAsync(rig._DbPath).ConfigureAwait(false);
                    SwitchboardSettings st = new SwitchboardSettings();
                    if (tlsListener) st.Listeners.Http.Add(new HttpListenerSettings("https", "127.0.0.1", rig.HttpsPort, true));
                    st.Listeners.Http.Add(new HttpListenerSettings("http", "127.0.0.1", rig.HttpPort, false));
                    st.Management.Hostname = "127.0.0.1";
                    st.Management.Port = rig.ManagementPort;
                    st.Management.Enable = true;
                    st.Management.SecretEncryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)0x5a, 32).ToArray());
                    st.Logging.ConsoleLogging = false;
                    st.Logging.MinimumSeverity = 7;
                    rig._Database.ApplyTo(st.Database);
                    st.RequestHistory.Enable = false;
                    st.Endpoints.Clear();
                    st.Endpoints.Add(V6IntKit.Endpoint("cert-ep", "o1", "/{*rest}"));
                    st.Origins.Add(new OriginServer
                    {
                        Identifier = "o1",
                        Name = "o1",
                        Hostname = "127.0.0.1",
                        Port = rig._Origin.Port,
                        Ssl = false,
                        HealthCheckIntervalMs = 1000,
                        HealthyThreshold = 1,
                        MaxParallelRequests = 100,
                        RateLimitRequestsThreshold = 1000
                    });
                    configure(st.Certificates);
                    configureSettings?.Invoke(st);
                    rig.Settings = st;
                    settingsFile?.Write(st);
                    rig.Daemon = new SwitchboardDaemon(st, new SwitchboardHostOptions { SettingsFilePath = settingsFile?.Path, PersistGeneratedSecrets = false, OnDemandTlsAllowed = onDemandAllowed });
                }
                catch
                {
                    rig.Dispose();
                    throw;
                }
                return rig;
            }

            public HttpClient HttpsClient(X509Certificate2 root, Action<X509Certificate2>? seen = null)
            {
                SocketsHttpHandler handler = new SocketsHttpHandler
                {
                    ConnectCallback = async (ctx, ct) =>
                    {
                        Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        await socket.ConnectAsync(IPAddress.Loopback, ctx.DnsEndPoint.Port, ct).ConfigureAwait(false);
                        return new NetworkStream(socket, true);
                    }
                };
                handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                {
                    if (cert == null) return false;
                    X509Certificate2 c = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
                    seen?.Invoke(c);
                    return TlsProbe.Validate(c, chain, root, out string _) && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0;
                };
                return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            }

            public async Task<Response> MgmtAsync(string method, string path, object? body = null, string? bearer = "sbadmin")
            {
                using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
                using HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), "http://127.0.0.1:" + ManagementPort + "/_sb/v1.0" + path);
                if (!String.IsNullOrEmpty(bearer)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                if (body != null)
                {
                    string json = body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, body.GetType());
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }
                using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
                return new Response((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            }

            public async Task<string> CreateReadOnlyTokenAsync()
            {
                UserMaster user = (await Client.Users.EnumerateAsync()).Objects.First();
                Credential cred = new Credential { UserGUID = user.GUID, Name = "certs-ro", IsReadOnly = true };
                cred = await Client.Credentials.CreateAsync(cred).ConfigureAwait(false);
                return cred.BearerToken;
            }

            public void Dispose()
            {
                Daemon?.Dispose();
                _Origin.Dispose();
                if (!_OwnsDatabase) return;
                _Database?.Dispose();
                foreach (string suffix in new[] { "", "-shm", "-wal" })
                {
                    try
                    {
                        File.Delete(_DbPath + suffix);
                    }
                    catch (IOException)
                    {
                    }
                }
            }

            public sealed class Response
            {
                public int Status { get; }
                public string Body { get; }

                public Response(int status, string body)
                {
                    Status = status;
                    Body = body;
                }
            }
        }

        /// <summary>
        /// One TLS handshake with an optional server name: the certificate sent, and whether its chain verifies to a root.
        /// </summary>
        private sealed class TlsProbe
        {
            public X509Certificate2 Certificate { get; private set; } = null!;
            public bool ChainValid { get; private set; }
            public string ChainStatus { get; private set; } = "";

            public static async Task<TlsProbe> ConnectAsync(int port, string? sni, X509Certificate2? root)
            {
                TlsProbe probe = new TlsProbe();
                using TcpClient tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                using SslStream ssl = new SslStream(tcp.GetStream(), false, (_, cert, chain, _) =>
                {
                    X509Certificate2 c = X509CertificateLoader.LoadCertificate(cert!.GetRawCertData());
                    probe.Certificate = c;
                    if (root != null)
                    {
                        probe.ChainValid = Validate(c, chain, root, out string status);
                        probe.ChainStatus = status;
                    }
                    return true;
                });
                using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = sni ?? "" }, timeout.Token).ConfigureAwait(false);
                return probe;
            }

            public static bool Validate(X509Certificate2 leaf, X509Chain? sent, X509Certificate2 root, out string status)
            {
                using X509Chain chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(root);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.DisableCertificateDownloads = true;
                if (sent != null) chain.ChainPolicy.ExtraStore.AddRange(sent.ChainPolicy.ExtraStore);
                bool ok = chain.Build(leaf);
                status = String.Join("; ", chain.ChainStatus.Select(st => st.Status + " " + st.StatusInformation))
                    + " [sent: " + String.Join(" | ", sent?.ChainPolicy.ExtraStore.Select(c => c.Subject) ?? Enumerable.Empty<string>()) + "]";
                return ok;
            }
        }

        #endregion
    }
}
