namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.WebSockets;
    using System.Security.Authentication;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver.Core;

    /// <summary>
    /// v6 integration suites for HTTPS, HTTP/2, and mutual TLS on the proxy listener (Watson 7.3.3), using
    /// self-signed certificates generated in-test by <see cref="V6Certificates"/>.
    /// </summary>
    public static class V6TlsIntegrationSuites
    {
        #region Public-Members

        /// <summary>
        /// All TLS integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    Https(),
                    Http2(),
                    MutualTls()
                };
            }
        }

        #endregion

        #region Suites

        private static TestSuiteDescriptor Https()
        {
            const string S = "V6Int_Tls_Https";
            return new TestSuiteDescriptor(S, "V6 TLS: HTTPS listener", new List<TestCaseDescriptor>
            {
                Tls(S, "HttpsProxiedToHttpOrigin", "An HTTPS request (in-memory certificate) is proxied to a plain-HTTP origin", null, async (h, ct) =>
                {
                    using (HttpClient http = Client(null))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                    {
                        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Contains(body, "/api/users", "origin echo body");
                        Check.Equal("Server 1", Header(resp, "X-Origin-Server"), "served by the origin");
                        Check.Equal("Server 1", Header(resp, Constants.OriginServerHeader), "x-sb-origin-id");
                    }
                }),

                Tls(S, "HttpsFromPfxFile", "Ssl.PfxCertificateFile + password also serves HTTPS", s =>
                {
                    s.Listeners.Http[0].Ssl.SslCertificate = null;
                    s.Listeners.Http[0].Ssl.PfxCertificateFile = V6Certificates.WriteServerPfx();
                    s.Listeners.Http[0].Ssl.PfxCertificatePassword = V6Certificates.PfxPassword;
                }, async (h, ct) =>
                {
                    try
                    {
                        using (HttpClient http = Client(null))
                        using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "status");
                        }
                    }
                    finally
                    {
                        TryDelete(h.Settings.Listeners.Http[0].Ssl.PfxCertificateFile);
                    }
                }),

                Tls(S, "ServerPresentsGeneratedCertificate", "The TLS handshake presents the configured certificate", null, async (h, ct) =>
                {
                    X509Certificate2? seen = null;
                    HttpClientHandler handler = new HttpClientHandler
                    {
                        AllowAutoRedirect = false,
                        UseCookies = false,
                        ServerCertificateCustomValidationCallback = (req, cert, chain, errors) =>
                        {
                            if (cert != null) seen = X509CertificateLoader.LoadCertificate(cert.RawData);
                            return true;
                        }
                    };
                    using (HttpClient http = new HttpClient(handler))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                    }
                    using (X509Certificate2 expected = V6Certificates.Server())
                    {
                        Check.True(seen != null, "certificate observed");
                        Check.Equal(expected.Thumbprint, seen!.Thumbprint, "thumbprint");
                    }
                }),

                Tls(S, "ForwardedProtoIsHttps", "The origin sees X-Forwarded-Proto: https for a TLS request", null, async (h, ct) =>
                {
                    using (HttpClient http = Client(null))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/headers-test"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal("https", h.Origins[0].LastRequestHeader("X-Forwarded-Proto"), "X-Forwarded-Proto at origin");
                    }
                }),

                Tls(S, "SchemeTemplateIsHttps", "The {scheme} header template renders https on both request and response rules", s =>
                {
                    ApiEndpoint ep = s.Endpoints[0];
                    ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Scheme", "{scheme}"));
                    ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Client-Scheme", "{scheme}"));
                }, async (h, ct) =>
                {
                    using (HttpClient http = Client(null))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/headers-test"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal("https", h.Origins[0].LastRequestHeader("X-Scheme"), "request rule {scheme}");
                        Check.Equal("https", Header(resp, "X-Client-Scheme"), "response rule {scheme}");
                    }
                }),

                Tls(S, "AffinityCookieSecureAutomaticOverHttps", "Cookie affinity over HTTPS: Secure is added automatically even when Secure=false and SameSite=Lax", s =>
                {
                    s.Endpoints[0].Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-tls" };
                }, async (h, ct) =>
                {
                    string cookie = await GetSetCookieAsync(h, ct).ConfigureAwait(false);
                    Check.True(cookie.StartsWith("sb-tls=", StringComparison.Ordinal), "cookie issued: " + cookie);
                    Check.Contains(cookie, "; Secure", "Secure attribute over HTTPS");
                }),

                Tls(S, "AffinityCookieSecureExplicit", "Cookie affinity over HTTPS with Secure=true carries Secure", s =>
                {
                    s.Endpoints[0].Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-tls", Secure = true };
                }, async (h, ct) =>
                {
                    string cookie = await GetSetCookieAsync(h, ct).ConfigureAwait(false);
                    Check.Contains(cookie, "; Secure", "Secure attribute");
                }),

                Tls(S, "AffinityCookieSameSiteNoneForcesSecure", "Cookie affinity with SameSite=None forces Secure", s =>
                {
                    s.Endpoints[0].Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-tls", SameSite = "None" };
                }, async (h, ct) =>
                {
                    string cookie = await GetSetCookieAsync(h, ct).ConfigureAwait(false);
                    Check.Contains(cookie, "; Secure", "Secure attribute");
                    Check.Contains(cookie, "SameSite=None", "SameSite=None");
                }),

                Tls(S, "PlainHttpToTlsListenerFails", "A cleartext HTTP request to the TLS listener does not get a normal response", null, async (h, ct) =>
                {
                    bool failed = false;
                    try
                    {
                        using (HttpClient http = Client(null))
                        {
                            http.Timeout = TimeSpan.FromSeconds(10);
                            using (HttpResponseMessage resp = await http.GetAsync(h.Url("/api/users"), ct).ConfigureAwait(false))
                            {
                                failed = (int)resp.StatusCode != 200;
                            }
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                    {
                        failed = true;
                    }
                    Check.True(failed, "cleartext request did not succeed");
                }),

                Tls(S, "UntrustedCertificateRejectedByDefaultClient", "A default-validating client rejects the self-signed listener certificate", null, async (h, ct) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        await Check.ThrowsAsync<HttpRequestException>(() => http.GetAsync(HttpsUrl(h, "/api/users"), ct), "self-signed certificate rejected").ConfigureAwait(false);
                    }
                }),

                Tls(S, "HttpsPostBodyProxied", "A POST body over HTTPS reaches the origin intact", null, async (h, ct) =>
                {
                    using (HttpClient http = Client(null))
                    using (StringContent content = new StringContent("{\"name\":\"tls-user\"}", Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage resp = await http.PostAsync(HttpsUrl(h, "/api/users"), content, ct).ConfigureAwait(false))
                    {
                        Check.True((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300, "status " + (int)resp.StatusCode);
                        Check.Contains(h.Origins[0].LastRequestBody ?? "", "tls-user", "body at origin");
                    }
                }),

                WssCase(S, "WssEchoThroughTlsListener", "A wss:// WebSocket through the TLS listener tunnels to a plain ws origin (X-Forwarded-Proto https)")
            });
        }

        private static TestSuiteDescriptor Http2()
        {
            const string S = "V6Int_Tls_Http2";
            Action<SwitchboardSettings> h2 = s => s.Listeners.Http[0].Protocols.EnableHttp2 = true;
            return new TestSuiteDescriptor(S, "V6 TLS: HTTP/2 on the proxy listener", new List<TestCaseDescriptor>
            {
                Tls(S, "Http2OverTls", "HTTP/2 (exact) over TLS: response version 2.0 and proxied body correct", h2, async (h, ct) =>
                {
                    using (HttpClient http = Client(HttpVersion.Version20))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                    {
                        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(HttpVersion.Version20, resp.Version, "negotiated HTTP/2");
                        Check.Contains(body, "/api/users", "proxied body");
                        Check.Equal("Server 1", Header(resp, Constants.OriginServerHeader), "x-sb-origin-id");
                    }
                }),

                Tls(S, "Http2PostBody", "HTTP/2 POST body is proxied intact", h2, async (h, ct) =>
                {
                    using (HttpClient http = Client(HttpVersion.Version20))
                    using (StringContent content = new StringContent("{\"name\":\"h2-user\"}", Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage resp = await http.PostAsync(HttpsUrl(h, "/api/users"), content, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                        Check.True((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300, "status " + (int)resp.StatusCode);
                        Check.Contains(h.Origins[0].LastRequestBody ?? "", "h2-user", "body at origin");
                    }
                }),

                Tls(S, "Http2ConcurrentStreams", "20 concurrent HTTP/2 requests on one client all succeed", h2, async (h, ct) =>
                {
                    using (HttpClient http = Client(HttpVersion.Version20))
                    {
                        List<Task<HttpResponseMessage>> tasks = new List<Task<HttpResponseMessage>>();
                        for (int i = 0; i < 20; i++) tasks.Add(http.GetAsync(HttpsUrl(h, "/api/users?i=" + i), ct));
                        HttpResponseMessage[] responses = await Task.WhenAll(tasks).ConfigureAwait(false);
                        foreach (HttpResponseMessage r in responses)
                        {
                            using (r)
                            {
                                Check.Equal(200, (int)r.StatusCode, "status");
                                Check.Equal(HttpVersion.Version20, r.Version, "HTTP/2");
                            }
                        }
                    }
                }),

                Tls(S, "Http2LargePostBody", "An HTTP/2 POST body larger than the initial flow-control window reaches the origin whole", h2, async (h, ct) =>
                {
                    string body = new string('x', 200 * 1024);
                    using (HttpClient http = Client(HttpVersion.Version20))
                    using (HttpResponseMessage resp = await http.PostAsync(HttpsUrl(h, "/api/data"), new StringContent(body, Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false))
                    {
                        Check.True((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300, "status " + (int)resp.StatusCode);
                        Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                        Check.Equal(body.Length, h.Origins[0].LastRequestBody?.Length ?? -1, "origin received the whole body");
                    }
                }),

                Tls(S, "Http11StillWorksWithHttp2Enabled", "HTTP/1.1 (exact) on the same HTTP/2-enabled listener still works", h2, async (h, ct) =>
                {
                    using (HttpClient http = Client(HttpVersion.Version11))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(HttpVersion.Version11, resp.Version, "HTTP/1.1");
                    }
                }),

                Tls(S, "Http2ForwardedProtoHttps", "Over HTTP/2 the origin still sees X-Forwarded-Proto: https", h2, async (h, ct) =>
                {
                    using (HttpClient http = Client(HttpVersion.Version20))
                    using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/headers-test"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                        Check.Equal("https", h.Origins[0].LastRequestHeader("X-Forwarded-Proto"), "X-Forwarded-Proto");
                    }
                }),

                WssCase(S, "WssWithHttp2Enabled", "A wss:// WebSocket (HTTP/1.1 upgrade via ALPN http/1.1) still tunnels when HTTP/2 is enabled on the listener", true),

                Tls(S, "Http2DisabledByDefault", "Without EnableHttp2, an exact HTTP/2 request fails and a lenient one falls back to 1.1", null, async (h, ct) =>
                {
                    using (HttpClient exact = Client(HttpVersion.Version20))
                    {
                        await Check.ThrowsAsync<HttpRequestException>(() => exact.GetAsync(HttpsUrl(h, "/api/users"), ct), "exact HTTP/2 refused").ConfigureAwait(false);
                    }
                    using (HttpClient lenient = Client(HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower))
                    using (HttpResponseMessage resp = await lenient.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(HttpVersion.Version11, resp.Version, "fell back to HTTP/1.1");
                    }
                }),

                Plain(S, "Http2CleartextPriorKnowledge", "EnableHttp2Cleartext: prior-knowledge h2c over plain HTTP returns version 2.0", s =>
                {
                    s.Listeners.Http[0].Protocols.EnableHttp2 = true;
                    s.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                }, async (h, ct) =>
                {
                    using (HttpClient http = Client(HttpVersion.Version20))
                    using (HttpResponseMessage resp = await http.GetAsync(h.Url("/api/users"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal(HttpVersion.Version20, resp.Version, "h2c");
                    }
                }),

                PolicyTestKit.Case(S, "Http3SettingsRoundTrip", "HTTP/3 (needs QUIC) is not exercised: EnableHttp3 and Http3 settings round-trip through settings JSON", () =>
                {
                    SwitchboardSettings s = new SwitchboardSettings();
                    s.Listeners.Http.Add(new HttpListenerSettings("h3", "127.0.0.1", 8443));
                    s.Listeners.Http[0].Protocols.EnableHttp3 = true;
                    s.Listeners.Http[0].Protocols.EnableHttp2 = true;
                    s.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    string json = IntegrationSupport.Json.SerializeJson(s, false);
                    SwitchboardSettings back = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(json);
                    Check.True(back.Listeners.Http[0].Protocols.EnableHttp3, "EnableHttp3 round-trips");
                    Check.True(back.Listeners.Http[0].Protocols.EnableHttp2, "EnableHttp2 round-trips");
                    Check.True(back.Listeners.Http[0].Protocols.EnableHttp2Cleartext, "EnableHttp2Cleartext round-trips");
                    Check.True(back.Listeners.Http[0].Protocols.Http3 != null, "Http3 settings object present");
                    Check.Equal("h3", back.Listeners.Http[0].Id, "listener Id round-trips");
                })
            });
        }

        private static TestSuiteDescriptor MutualTls()
        {
            const string S = "V6Int_Tls_Mutual";
            Action<SwitchboardSettings> mtls = s =>
            {
                s.Listeners.Http[0].Ssl.MutuallyAuthenticate = true;
                s.Listeners.Http[0].Ssl.AcceptInvalidAcertificates = true;
            };
            return new TestSuiteDescriptor(S, "V6 TLS: mutual TLS on the proxy listener", new List<TestCaseDescriptor>
            {
                Tls(S, "NoClientCertificateFails", "MutuallyAuthenticate: a request without a client certificate fails and never reaches the origin", mtls, async (h, ct) =>
                {
                    bool failed = await FailsAsync(h, null, null, ct).ConfigureAwait(false);
                    Check.True(failed, "request without client certificate rejected");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                Tls(S, "NoClientCertificateFailsHttp2", "MutuallyAuthenticate with HTTP/2 enabled: a request without a client certificate fails", s =>
                {
                    mtls(s);
                    s.Listeners.Http[0].Protocols.EnableHttp2 = true;
                }, async (h, ct) =>
                {
                    Check.True(await FailsAsync(h, HttpVersion.Version20, null, ct).ConfigureAwait(false), "rejected over HTTP/2");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                // Watson 7.3.3 (Webserver.cs, AuthenticateAsServerAsync) sets ClientCertificateRequired but never installs a
                // RemoteCertificateValidationCallback, so AcceptInvalidAcertificates has no effect on client certificates:
                // a client certificate must chain to a root the server's OS trusts. A self-signed client certificate is rejected.
                Tls(S, "SelfSignedClientCertRejectedEvenWithAcceptInvalid", "Watson 7.3.3 ignores AcceptInvalidAcertificates for client certs: an untrusted self-signed client certificate is rejected", mtls, async (h, ct) =>
                {
                    using (X509Certificate2 clientCert = V6Certificates.Client())
                    {
                        Check.True(await FailsAsync(h, null, clientCert, ct).ConfigureAwait(false), "untrusted client certificate rejected");
                    }
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                Tls(S, "SelfSignedClientCertRejectedWithoutAcceptInvalid", "MutuallyAuthenticate without AcceptInvalidAcertificates rejects an untrusted self-signed client certificate", s =>
                {
                    s.Listeners.Http[0].Ssl.MutuallyAuthenticate = true;
                    s.Listeners.Http[0].Ssl.AcceptInvalidAcertificates = false;
                }, async (h, ct) =>
                {
                    using (X509Certificate2 clientCert = V6Certificates.Client())
                    {
                        Check.True(await FailsAsync(h, null, clientCert, ct).ConfigureAwait(false), "untrusted client certificate rejected");
                    }
                }),

                Tls(S, "ClientCertificateOptionalWhenNotRequired", "MutuallyAuthenticate=false: presenting a client certificate is harmless (HTTP/1.1 and HTTP/2)", s =>
                {
                    s.Listeners.Http[0].Protocols.EnableHttp2 = true;
                }, async (h, ct) =>
                {
                    using (X509Certificate2 clientCert = V6Certificates.Client())
                    {
                        using (HttpClient http = Client(null, clientCert: clientCert))
                        using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "HTTP/1.1 status");
                        }
                        using (HttpClient http = Client(HttpVersion.Version20, clientCert: clientCert))
                        using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "HTTP/2 status");
                            Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                        }
                    }
                }),

                PolicyTestKit.Case(S, "SslSettingsDefaults", "Watson SslSettings defaults: Enable=false, MutuallyAuthenticate=false, AcceptInvalidAcertificates=true", () =>
                {
                    SwitchboardSettings s = new SwitchboardSettings();
                    s.Listeners.Http.Add(new HttpListenerSettings());
                    Check.False(s.Listeners.Http[0].Ssl.Enable, "Enable default");
                    Check.False(s.Listeners.Http[0].Ssl.MutuallyAuthenticate, "MutuallyAuthenticate default");
                    Check.True(s.Listeners.Http[0].Ssl.AcceptInvalidAcertificates, "AcceptInvalidAcertificates default");
                    Check.False(s.Listeners.Http[0].Protocols.EnableHttp2, "EnableHttp2 default");
                    Check.True(s.Listeners.Http[0].Protocols.EnableHttp1, "EnableHttp1 default");
                })
            });
        }

        private static async Task<bool> FailsAsync(ProxyHarness h, Version? version, X509Certificate2? clientCert, CancellationToken ct)
        {
            try
            {
                using (HttpClient http = Client(version, clientCert: clientCert))
                using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
                {
                    return (int)resp.StatusCode != 200;
                }
            }
            catch (HttpRequestException)
            {
                return true;
            }
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Tls(string suiteId, string caseId, string displayName, Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, CancellationToken, Task> body)
        {
            return Plain(suiteId, caseId, displayName, s =>
            {
                s.Listeners.Http[0].Ssl.Enable = true;
                s.Listeners.Http[0].Ssl.SslCertificate = V6Certificates.Server();
                configure?.Invoke(s);
            }, body);
        }

        private static TestCaseDescriptor Plain(string suiteId, string caseId, string displayName, Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: configure);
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

        private static TestCaseDescriptor WssCase(string suiteId, string caseId, string displayName, bool enableHttp2 = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                V6WebSocketOriginHost ws = new V6WebSocketOriginHost("ws-a");
                ws.Start();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: s =>
                {
                    s.Listeners.Http[0].Ssl.Enable = true;
                    s.Listeners.Http[0].Ssl.SslCertificate = V6Certificates.Server();
                    s.Listeners.Http[0].Protocols.EnableHttp2 = enableHttp2;
                    s.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(ws));
                    s.Endpoints.Add(V6WebSocketIntegrationSuites.BuildEndpoint("wss-ep", new List<V6WebSocketOriginHost> { ws }));
                });
                try
                {
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    using (ClientWebSocket client = new ClientWebSocket())
                    {
                        client.Options.CollectHttpResponseDetails = true;
                        client.Options.RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true;
                        using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                            await client.ConnectAsync(new Uri("wss://127.0.0.1:" + harness.ProxyPort + "/ws/echo"), cts.Token).ConfigureAwait(false);
                        Check.Equal("ws-a", V6WebSocketIntegrationSuites.Header(client, Constants.OriginServerHeader), "x-sb-origin-id");
                        await V6WebSocketIntegrationSuites.SendTextAsync(client, "secure-hello", ct).ConfigureAwait(false);
                        V6WebSocketIntegrationSuites.WsMessage m = await V6WebSocketIntegrationSuites.ReceiveAsync(client, ct).ConfigureAwait(false);
                        Check.Equal("secure-hello", m.Text, "echo over wss");
                        Check.Equal("https", ws.LastUpgradeHeaders!.Get("X-Forwarded-Proto"), "X-Forwarded-Proto at ws origin");
                        using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                            await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
                        Check.Equal(WebSocketCloseStatus.NormalClosure, client.CloseStatus, "clean close over wss");
                    }
                }
                finally
                {
                    harness.Dispose();
                    ws.Dispose();
                }
            });
        }

        private static string HttpsUrl(ProxyHarness h, string pathAndQuery)
        {
            return "https://127.0.0.1:" + h.ProxyPort + pathAndQuery;
        }

        private static HttpClient Client(Version? version, HttpVersionPolicy policy = HttpVersionPolicy.RequestVersionExact, X509Certificate2? clientCert = null)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                SslOptions = new SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true
                }
            };
            if (clientCert != null)
            {
                handler.SslOptions.ClientCertificates = new X509CertificateCollection { clientCert };
                handler.SslOptions.LocalCertificateSelectionCallback = (sender, host, certs, remote, issuers) => clientCert;
            }
            HttpClient http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            if (version != null)
            {
                http.DefaultRequestVersion = version;
                http.DefaultVersionPolicy = policy;
            }
            return http;
        }

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? cvalues)) return String.Join(",", cvalues);
            return null;
        }

        private static async Task<string> GetSetCookieAsync(ProxyHarness h, CancellationToken ct)
        {
            using (HttpClient http = Client(null))
            using (HttpResponseMessage resp = await http.GetAsync(HttpsUrl(h, "/api/users"), ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)resp.StatusCode, "status");
                if (!resp.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values)) throw new Exception("No Set-Cookie header.");
                return values.First();
            }
        }

        private static void TryDelete(string? path)
        {
            try
            {
                if (!String.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
            }
        }

        #endregion
    }
}
