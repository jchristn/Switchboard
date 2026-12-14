#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    public static partial class V74AuthenticationSuites
    {
        #region Private-Members

        private const string BasicIntId = "V74Int_BasicAuth";
        private const string ForwardIntId = "V74Int_ForwardAuth";
        private const string VerifyPath = "/verify";
        private const string AdminToken = "sbadmin";
        private const string ApiKey = "v74-static-api-key-0123456789";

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

        #region Basic-Integration

        private static TestSuiteDescriptor BasicIntegrationSuite()
        {
            string s = BasicIntId;
            return new TestSuiteDescriptor(s, "7.4.0 HTTP Basic authentication through the proxy", new List<TestCaseDescriptor>
            {
                BasicCase("GoodCredentials", "A valid user is accepted, the Authorization header is stripped, and the identity reaches the origin", null, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", BasicHeader("alice", "wonderland"), "X-Other", "kept").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status: " + r.Body);
                    Check.True(h.Origins[0].LastRequestHeader("Authorization") == null, "Authorization stripped");
                    Check.Equal("kept", h.Origins[0].LastRequestHeader("X-Other"), "other headers forwarded");
                    AuthContext ctx = AuthContext.FromBase64String(h.Origins[0].LastRequestHeader(Constants.AuthContextHeader)!);
                    Check.Equal("alice", ctx.Identity, "identity");
                    Check.Equal("Basic", ctx.Method, "method");
                }),

                BasicCase("StripOff", "With StripFromRequest false the Authorization header reaches the origin", b => b.StripFromRequest = false, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", BasicHeader("alice", "wonderland")).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal(BasicHeader("alice", "wonderland"), h.Origins[0].LastRequestHeader("Authorization"), "forwarded");
                }),

                BasicCase("WrongPassword", "A wrong password is 401 with the Basic challenge, and the origin is not reached", null, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", BasicHeader("alice", "WONDERLAND")).ConfigureAwait(false);
                    Check.Equal(401, r.Status, "status");
                    Check.Contains(r.Body, "AuthenticationFailed", "error body");
                    Check.Equal("Basic realm=\"Staging\", charset=\"UTF-8\"", r.Header("WWW-Authenticate"), "challenge");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                BasicCase("Missing", "No credentials is 401 with the challenge; an unauthenticated route still works without them", null, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure").ConfigureAwait(false);
                    Check.Equal(401, r.Status, "status");
                    Check.Contains(r.Header("WWW-Authenticate") ?? "", "Basic realm=\"Staging\"", "challenge");
                    Reply open = await SendAsync(h, "GET", "/unauthenticated").ConfigureAwait(false);
                    Check.Equal(200, open.Status, "unauthenticated route");
                }),

                BasicCase("InactiveUser", "An inactive user is rejected even with the right password", null, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", BasicHeader("bob", "builder99")).ConfigureAwait(false);
                    Check.Equal(401, r.Status, "status");
                }),

                BasicCase("VerificationCache", "Repeated requests with the same credentials hash the password once", null, async h =>
                {
                    BasicAuthenticator auth = Gateway(h).BasicAuthenticator;
                    long before = auth.HashComputations;
                    for (int i = 0; i < 5; i++)
                    {
                        Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", BasicHeader("alice", "wonderland")).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + i);
                    }
                    Check.Equal(before + 1, auth.HashComputations, "one hash for five requests");
                }),

                BasicCase("WithJwtChallenge", "With JWT also enabled, a failure carries both challenges and either method authenticates", b => { }, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure").ConfigureAwait(false);
                    Check.Equal(401, r.Status, "status");
                    string challenge = r.Header("WWW-Authenticate") ?? "";
                    Check.Contains(challenge, "Bearer", "jwt challenge");
                    Check.Contains(challenge, "Basic realm=\"Staging\"", "basic challenge");
                    Reply ok = await SendAsync(h, "GET", "/api/secure", "Authorization", BasicHeader("alice", "wonderland")).ConfigureAwait(false);
                    Check.Equal(200, ok.Status, "basic still works");
                }, s2 =>
                {
                    JwtAuthSettings jwt = s2.Endpoints[0].Authentication.Jwt;
                    jwt.Enabled = true;
                    jwt.SigningKey = "v74-hs256-signing-secret-0123456789abcdef";
                }),

                BasicCase("ApiKeyFirst", "With an API key also enabled, a valid key authenticates without Basic credentials and keeps Authorization", b => { }, async h =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "x-api-key", ApiKey, "Authorization", "Bearer not-checked").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("Bearer not-checked", h.Origins[0].LastRequestHeader("Authorization"), "Authorization kept: Basic did not authenticate");
                }, s2 =>
                {
                    ApiKeyAuthSettings a = s2.Endpoints[0].Authentication.ApiKey;
                    a.Enabled = true;
                    a.UseCredentialStore = false;
                    a.Keys.Add(new StaticApiKey("svc", ApiKey));
                }),

                BasicCase("HashRoute", "POST /auth/basic/hash returns a hash that authenticates, masks the password, and refuses short ones", null, async h =>
                {
                    Reply hashed = await SendAsync(h, "POST", "/_sb/v1.0/auth/basic/hash", body: "{\"Password\":\"from-the-route\"}", headers: new[] { "Authorization", "Bearer " + AdminToken }).ConfigureAwait(false);
                    Check.Equal(200, hashed.Status, "status: " + hashed.Body);
                    Check.Equal("no-store", hashed.Header("Cache-Control"), "no-store");
                    BasicPasswordHashResponse? resp = JsonSerializer.Deserialize<BasicPasswordHashResponse>(hashed.Body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    Check.True(resp != null && PasswordHasher.IsWellFormed(resp.PasswordHash), "well formed");
                    Check.Equal(PasswordHasher.DefaultIterations, resp!.Iterations, "iterations");
                    Check.False(hashed.Body.Contains("from-the-route"), "password not echoed");
                    Check.True(PasswordHasher.Verify("from-the-route", resp.PasswordHash), "verifies");

                    Reply shortOne = await SendAsync(h, "POST", "/_sb/v1.0/auth/basic/hash", body: "{\"Password\":\"short\"}", headers: new[] { "Authorization", "Bearer " + AdminToken }).ConfigureAwait(false);
                    Check.Equal(400, shortOne.Status, "short password");
                    Reply anonymous = await SendAsync(h, "POST", "/_sb/v1.0/auth/basic/hash", body: "{\"Password\":\"long-enough-1\"}").ConfigureAwait(false);
                    Check.Equal(401, anonymous.Status, "unauthenticated");

                }, management: true)
            });
        }

        #endregion

        #region Forward-Integration

        private static TestSuiteDescriptor ForwardIntegrationSuite()
        {
            string s = ForwardIntId;
            return new TestSuiteDescriptor(s, "7.4.0 forward authentication through the proxy", new List<TestCaseDescriptor>
            {
                ForwardCase("Allow", "A 2xx answer authenticates; configured headers are copied, the identity is set, and the subrequest carries X-Forwarded-*", null, async (h, auth) =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure?page=2", "Authorization", "Bearer good", "X-Other", "secret-ish", "Remote-User", "mallory").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status: " + r.Body);
                    Check.Equal(1, auth.Count(VerifyPath), "one subrequest");
                    Check.Equal("alice", h.Origins[0].LastRequestHeader("Remote-User"), "copied, the client's forged value replaced");
                    Check.Equal("admins", h.Origins[0].LastRequestHeader("Remote-Groups"), "copied");
                    Check.True(h.Origins[0].LastRequestHeader("X-Not-Copied") == null, "not allow-listed");
                    Check.Equal("Bearer good", h.Origins[0].LastRequestHeader("Authorization"), "the client's Authorization still reaches the origin");
                    AuthContext ctx = AuthContext.FromBase64String(h.Origins[0].LastRequestHeader(Constants.AuthContextHeader)!);
                    Check.Equal("alice@example.com", ctx.Identity, "identity from IdentityHeader");
                    Check.Equal("ForwardAuth", ctx.Method, "method");

                    Check.Equal("GET", auth.LastHeader(VerifyPath, "X-Forwarded-Method"), "method");
                    Check.Equal("http", auth.LastHeader(VerifyPath, "X-Forwarded-Proto"), "proto");
                    Check.Equal("/api/secure?page=2", auth.LastHeader(VerifyPath, "X-Forwarded-Uri"), "uri");
                    Check.Contains(auth.LastHeader(VerifyPath, "X-Forwarded-Host") ?? "", ":" + h.ProxyPort, "host with the proxy port");
                    Check.True(!String.IsNullOrEmpty(auth.LastHeader(VerifyPath, "X-Forwarded-For")), "for");
                    Check.Equal("Bearer good", auth.LastHeader(VerifyPath, "Authorization"), "allow-listed header sent");
                    Check.True(auth.LastHeader(VerifyPath, "X-Other") == null, "other client headers not sent");
                    Check.True(!String.IsNullOrEmpty(auth.LastHeader(VerifyPath, Constants.RequestIdHeader)), "request id sent");
                }),

                ForwardCase("ForgeryStripped", "Client copies of copied headers never reach the origin, even when the service does not send them or the route is unauthenticated", null, async (h, auth) =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good-nogroups", "Remote-Groups", "admins", "Remote-Email", "root@example.com").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.True(h.Origins[0].LastRequestHeader("Remote-Groups") == null, "forged group removed");
                    Check.True(h.Origins[0].LastRequestHeader("Remote-Email") == null, "forged identity header removed");
                    Reply open = await SendAsync(h, "GET", "/unauthenticated", "Remote-User", "mallory").ConfigureAwait(false);
                    Check.Equal(200, open.Status, "unauthenticated route");
                    Check.True(h.Origins[0].LastRequestHeader("Remote-User") == null, "removed on unauthenticated routes too");
                    Check.Equal(1, auth.Count(VerifyPath), "unauthenticated routes send no subrequest");
                }),

                ForwardCase("Deny401", "A 401 is relayed with its body and WWW-Authenticate, and the origin is not reached", null, async (h, auth) =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer bad").ConfigureAwait(false);
                    Check.Equal(401, r.Status, "status");
                    Check.Equal("denied by auth", r.Body, "body relayed");
                    Check.Equal("Bearer realm=\"auth\"", r.Header("WWW-Authenticate"), "challenge relayed");
                    Check.Contains(r.Header("Content-Type") ?? "", "text/plain", "content type relayed");
                    Check.True(r.Header("X-Auth-Internal") == null, "other headers not relayed");
                    Check.True(!String.IsNullOrEmpty(r.Header(Constants.RequestIdHeader)), "request id");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                ForwardCase("Redirect302", "A 302 to a login page is relayed with Location and every Set-Cookie", null, async (h, auth) =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer redirect").ConfigureAwait(false);
                    Check.Equal(302, r.Status, "status");
                    Check.Equal("https://login.example.com/?rd=x", r.Header("Location"), "location");
                    Check.Contains(r.Header("Set-Cookie") ?? "", "state=abc", "first cookie");
                    Check.Contains(r.Header("Set-Cookie") ?? "", "nonce=def", "second cookie");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                ForwardCase("Timeout", "A service that does not answer in time fails closed with 504", f => f.TimeoutMs = 400, async (h, auth) =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer slow").ConfigureAwait(false);
                    Check.Equal(504, r.Status, "status");
                    Check.Contains(r.Body, "GatewayTimeout", "error body");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                ForwardCase("Unreachable", "A service that cannot be reached fails closed with 503", f => f.Url = "http://127.0.0.1:" + TestPorts.Next() + VerifyPath, async (h, auth) =>
                {
                    Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good").ConfigureAwait(false);
                    Check.Equal(503, r.Status, "status");
                    Check.Contains(r.Body, "ServiceUnavailable", "error body");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not reached");
                }),

                ForwardCase("CacheHit", "With a cache, the same credential sends one subrequest; another credential or none sends its own; denials are not cached", f =>
                {
                    f.CacheTtlSeconds = 60;
                    f.CacheKeyHeader = "Authorization";
                }, async (h, auth) =>
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Reply r = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + i);
                        Check.Equal("alice", h.Origins[0].LastRequestHeader("Remote-User"), "cached copy headers applied " + i);
                    }
                    Check.Equal(1, auth.Count(VerifyPath), "one subrequest for three requests");

                    Reply other = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good-nogroups").ConfigureAwait(false);
                    Check.Equal(200, other.Status, "other credential");
                    Check.Equal(2, auth.Count(VerifyPath), "another credential is checked");

                    for (int i = 0; i < 2; i++)
                    {
                        Reply denied = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer bad").ConfigureAwait(false);
                        Check.Equal(401, denied.Status, "denied " + i);
                    }
                    Check.Equal(4, auth.Count(VerifyPath), "denials are never cached");

                    Reply none = await SendAsync(h, "GET", "/api/secure").ConfigureAwait(false);
                    Check.Equal(401, none.Status, "no credential");
                    Check.Equal(5, auth.Count(VerifyPath), "no key, no cache");
                    Check.True(Gateway(h).ForwardAuthenticator.CacheCount >= 2, "entries kept");
                }),

                ForwardCase("IdentityRateLimit", "The forward-auth identity keys an AuthIdentity rate limit", null, async (h, auth) =>
                {
                    Reply first = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good").ConfigureAwait(false);
                    Check.Equal(200, first.Status, "first");
                    Reply second = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good").ConfigureAwait(false);
                    Check.Equal(429, second.Status, "same identity limited");
                    Reply otherUser = await SendAsync(h, "GET", "/api/secure", "Authorization", "Bearer good-nogroups").ConfigureAwait(false);
                    Check.Equal(200, otherUser.Status, "another identity has its own bucket");
                }, s2 =>
                {
                    RateLimitPolicy rl = s2.Endpoints[0].RateLimit;
                    rl.Enabled = true;
                    rl.PermitLimit = 1;
                    rl.WindowSeconds = 60;
                    rl.Burst = 0;
                    rl.KeySource = RequestKeySourceEnum.AuthIdentity;
                }),

                ForwardCase("ApiKeyFirst", "With an API key also enabled, a valid key authenticates without a subrequest; a wrong key falls through to the service", null, async (h, auth) =>
                {
                    Reply keyed = await SendAsync(h, "GET", "/api/secure", "x-api-key", ApiKey).ConfigureAwait(false);
                    Check.Equal(200, keyed.Status, "api key");
                    Check.Equal(0, auth.Count(VerifyPath), "no subrequest");
                    Reply fallback = await SendAsync(h, "GET", "/api/secure", "x-api-key", "wrong-key-0123456789", "Authorization", "Bearer good").ConfigureAwait(false);
                    Check.Equal(200, fallback.Status, "service authenticates");
                    Check.Equal(1, auth.Count(VerifyPath), "one subrequest");
                    Reply denied = await SendAsync(h, "GET", "/api/secure", "x-api-key", "wrong-key-0123456789", "Authorization", "Bearer redirect").ConfigureAwait(false);
                    Check.Equal(302, denied.Status, "the service's answer decides when every method fails");
                }, s2 =>
                {
                    ApiKeyAuthSettings a = s2.Endpoints[0].Authentication.ApiKey;
                    a.Enabled = true;
                    a.UseCredentialStore = false;
                    a.Keys.Add(new StaticApiKey("svc", ApiKey));
                }),

                PolicyTestKit.AsyncCase(s, "CacheExpiry", "A cached success expires after CacheTtlSeconds (authenticator with a manual clock)", async () =>
                {
                    using (ScriptedOrigin service = NewAuthService())
                    {
                        PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                        using (ForwardAuthenticator fa = new ForwardAuthenticator(clock.Func()))
                        {
                            ForwardAuthSettings f = new ForwardAuthSettings
                            {
                                Enabled = true,
                                Url = "http://127.0.0.1:" + service.Port + VerifyPath,
                                CacheTtlSeconds = 30,
                                CacheKeyHeader = "Authorization"
                            };
                            f.ResponseHeaders.Add("Remote-User");
                            RequestFacts facts = PolicyTestKit.Facts(PolicyTestKit.Nvc("Authorization", "Bearer good"));
                            ForwardAuthResult a = await fa.AuthenticateAsync(facts, "/x", f, "ep").ConfigureAwait(false);
                            ForwardAuthResult b = await fa.AuthenticateAsync(facts, "/x", f, "ep").ConfigureAwait(false);
                            Check.True(a.Outcome == ForwardAuthOutcomeEnum.Allowed && !a.FromCache, "first from the service");
                            Check.True(b.FromCache, "second from the cache");
                            Check.Equal("alice", b.CopyHeaders.Get("Remote-User"), "cached headers");
                            ForwardAuthResult other = await fa.AuthenticateAsync(facts, "/x", f, "other-endpoint").ConfigureAwait(false);
                            Check.False(other.FromCache, "the cache is per endpoint");
                            clock.Advance(31);
                            ForwardAuthResult c = await fa.AuthenticateAsync(facts, "/x", f, "ep").ConfigureAwait(false);
                            Check.False(c.FromCache, "expired");
                            Check.Equal(3, service.Count(VerifyPath), "three subrequests");
                            fa.ClearCache();
                            Check.Equal(0, fa.CacheCount, "cleared");
                        }
                    }
                })
            });
        }

        #endregion

        #region Private-Methods-Integration

        private static TestCaseDescriptor BasicCase(string caseId, string displayName, Action<BasicAuthSettings>? tweak, Func<ProxyHarness, Task> body, Action<SwitchboardSettings>? more = null, bool management = false)
        {
            return new TestCaseDescriptor(BasicIntId, caseId, displayName, async ct =>
            {
                ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: management, configure: s =>
                {
                    BasicAuthSettings b = s.Endpoints[0].Authentication.Basic;
                    b.Enabled = true;
                    b.Realm = "Staging";
                    b.Users.Add(new BasicAuthUser("alice", PasswordHasher.Hash("wonderland", TestIterations)));
                    b.Users.Add(new BasicAuthUser("bob", PasswordHasher.Hash("builder99", TestIterations)) { Active = false });
                    tweak?.Invoke(b);
                    more?.Invoke(s);
                });
                try
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    await body(h).ConfigureAwait(false);
                }
                finally
                {
                    h.Dispose();
                }
            });
        }

        private static TestCaseDescriptor ForwardCase(string caseId, string displayName, Action<ForwardAuthSettings>? tweak, Func<ProxyHarness, ScriptedOrigin, Task> body, Action<SwitchboardSettings>? more = null)
        {
            return new TestCaseDescriptor(ForwardIntId, caseId, displayName, async ct =>
            {
                using (ScriptedOrigin service = NewAuthService())
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: s =>
                    {
                        ForwardAuthSettings f = s.Endpoints[0].Authentication.ForwardAuth;
                        f.Enabled = true;
                        f.Url = "http://127.0.0.1:" + service.Port + VerifyPath;
                        f.ResponseHeaders.Add("Remote-User");
                        f.ResponseHeaders.Add("Remote-Groups");
                        f.IdentityHeader = "Remote-Email";
                        tweak?.Invoke(f);
                        more?.Invoke(s);
                    });
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        await body(h, service).ConfigureAwait(false);
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }
            });
        }

        // The test authentication service: its answer depends on the Authorization header it receives.
        private static ScriptedOrigin NewAuthService()
        {
            ScriptedOrigin service = new ScriptedOrigin("auth");
            service.Map(VerifyPath, head =>
            {
                string authorization = ScriptedOrigin.HeaderValue(head, "Authorization") ?? "";
                switch (authorization)
                {
                    case "Bearer good":
                        return ScriptedResponse.Text(200, "text/plain", "ok")
                            .With("Remote-User", "alice")
                            .With("Remote-Groups", "admins")
                            .With("Remote-Email", "alice@example.com")
                            .With("X-Not-Copied", "x");
                    case "Bearer good-nogroups":
                        return ScriptedResponse.Text(204, null, "")
                            .With("Remote-User", "carol")
                            .With("Remote-Email", "carol@example.com");
                    case "Bearer redirect":
                        return ScriptedResponse.Text(302, "text/html", "<a href=\"https://login.example.com/\">login</a>")
                            .With("Location", "https://login.example.com/?rd=x")
                            .With("Set-Cookie", "state=abc; Path=/; HttpOnly")
                            .With("Set-Cookie", "nonce=def; Path=/; HttpOnly");
                    case "Bearer slow":
                        Thread.Sleep(2500);
                        return ScriptedResponse.Text(200, "text/plain", "too late");
                    default:
                        return ScriptedResponse.Text(401, "text/plain", "denied by auth")
                            .With("WWW-Authenticate", "Bearer realm=\"auth\"")
                            .With("X-Auth-Internal", "not relayed");
                }
            });
            return service;
        }

        private static GatewayService Gateway(ProxyHarness h)
        {
            FieldInfo field = typeof(SwitchboardDaemon).GetField("_GatewayService", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("SwitchboardDaemon._GatewayService not found");
            return (GatewayService)(field.GetValue(h.Daemon) ?? throw new InvalidOperationException("gateway not running"));
        }

        private static string BasicHeader(string user, string password)
        {
            return "Basic " + B64(user + ":" + password);
        }

        private static Task<Reply> SendAsync(ProxyHarness h, string method, string path, params string[] headers)
        {
            return SendAsync(h, method, path, null, headers);
        }

        private static async Task<Reply> SendAsync(ProxyHarness h, string method, string path, string? body, string[]? headers = null)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                if (headers != null)
                {
                    for (int i = 0; i + 1 < headers.Length; i += 2)
                        req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                }
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Reply ret = new Reply { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                    foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Headers.NonValidated)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Content.Headers.NonValidated)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    return ret;
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Reply
        {
            public int Status { get; set; } = 0;

            public string Body { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? v) ? v : null;
            }
        }

        #endregion
    }
}
