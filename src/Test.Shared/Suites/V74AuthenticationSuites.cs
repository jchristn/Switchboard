#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: HTTP Basic authentication (<see cref="BasicAuthSettings"/>, <see cref="BasicAuthenticator"/>) and forward
    /// authentication (<see cref="ForwardAuthSettings"/>, <see cref="ForwardAuthenticator"/>) as endpoint authentication
    /// modes. The unit suites cover defaults, validation, hashing and verification, the verification cache, the
    /// subrequest headers, and the header copy rules; the integration suites (<c>V74AuthenticationSuites.Integration.cs</c>)
    /// run both modes through the live proxy.
    /// </summary>
    public static partial class V74AuthenticationSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { BasicUnitSuite(), ForwardUnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { BasicIntegrationSuite(), ForwardIntegrationSuite() };

        #endregion

        #region Private-Members

        private const string BasicUnitId = "V74Unit_BasicAuth";
        private const string ForwardUnitId = "V74Unit_ForwardAuth";

        // Few iterations keep the unit cases fast; the format and the comparison are the same as the default.
        private const int TestIterations = 1000;

        #endregion

        #region Basic-Unit

        private static TestSuiteDescriptor BasicUnitSuite()
        {
            string s = BasicUnitId;
            return new TestSuiteDescriptor(s, "7.4.0 HTTP Basic authentication (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Basic and forward authentication are off by default and a 7.3 policy is unchanged", () =>
                {
                    EndpointAuthenticationPolicy p = new EndpointAuthenticationPolicy();
                    Check.False(p.Basic.Enabled, "basic off");
                    Check.False(p.ForwardAuth.Enabled, "forward off");
                    Check.Equal("Switchboard", p.Basic.Realm, "realm");
                    Check.True(p.Basic.StripFromRequest, "strip default");
                    Check.Equal(0, p.Basic.Users.Count, "no users");
                    Check.False(p.AnyBuiltInEnabled, "nothing built in");
                    p.Basic = null!;
                    p.ForwardAuth = null!;
                    Check.True(p.Basic != null && p.ForwardAuth != null, "null coalesced");
                    p = new EndpointAuthenticationPolicy();
                    p.Basic.Enabled = true;
                    Check.True(p.AnyBuiltInEnabled, "basic counts as built in");
                    p.Basic.Enabled = false;
                    p.ForwardAuth.Enabled = true;
                    Check.True(p.AnyBuiltInEnabled, "forward auth counts as built in");
                    p.Basic.Realm = "  ";
                    Check.Equal("Switchboard", p.Basic.Realm, "blank realm restores the default");
                }),

                PolicyTestKit.Case(s, "HashAndVerify", "PasswordHasher hashes in the pbkdf2-sha256 format, verifies, and rejects malformed hashes", () =>
                {
                    string hash = PasswordHasher.Hash("correct horse", TestIterations);
                    Check.True(hash.StartsWith("pbkdf2-sha256$1000$", StringComparison.Ordinal), "format");
                    Check.True(PasswordHasher.IsWellFormed(hash), "well formed");
                    Check.True(PasswordHasher.Verify("correct horse", hash), "verifies");
                    Check.False(PasswordHasher.Verify("correct horsE", hash), "wrong password");
                    Check.False(hash == PasswordHasher.Hash("correct horse", TestIterations), "new salt each time");
                    Check.False(PasswordHasher.IsWellFormed(null), "null");
                    Check.False(PasswordHasher.IsWellFormed("sha256$1$a$b"), "prefix");
                    Check.False(PasswordHasher.IsWellFormed("pbkdf2-sha256$x$AAAA$AAAA"), "iterations");
                    Check.False(PasswordHasher.IsWellFormed("pbkdf2-sha256$0$AAAA$AAAA"), "zero iterations");
                    Check.False(PasswordHasher.IsWellFormed("pbkdf2-sha256$1000$!!!$AAAA"), "salt base64");
                    Check.False(PasswordHasher.IsWellFormed("pbkdf2-sha256$1000$AAAA"), "parts");
                    Check.True(PasswordHasher.IsWellFormed(BasicAuthenticator.HashPassword("hunter22")), "HashPassword output");
                    Check.True(BasicAuthenticator.HashPassword("hunter22").StartsWith("pbkdf2-sha256$" + PasswordHasher.DefaultIterations + "$", StringComparison.Ordinal), "default iterations");
                    Check.Throws<ArgumentException>(() => BasicAuthenticator.HashPassword(""), "empty password");
                    Check.Throws<ArgumentException>(() => BasicAuthenticator.HashPassword(new string('a', 257)), "too long");
                    Check.Throws<ArgumentOutOfRangeException>(() => PasswordHasher.Hash("x", 0), "iterations range");
                }),

                PolicyTestKit.Case(s, "ParseHeader", "Authorization: Basic is decoded as UTF-8 and split at the first colon", () =>
                {
                    Check.True(BasicAuthenticator.TryParseHeader("Basic " + B64("alice:s3cret"), out string? u, out string? p), "parsed");
                    Check.Equal("alice", u, "user");
                    Check.Equal("s3cret", p, "password");
                    Check.True(BasicAuthenticator.TryParseHeader("basic   " + B64("bob:a:b:c"), out u, out p), "scheme any case, password with colons");
                    Check.Equal("bob", u, "user 2");
                    Check.Equal("a:b:c", p, "password keeps colons");
                    Check.True(BasicAuthenticator.TryParseHeader("Basic " + B64("josé:päss"), out u, out p), "utf-8");
                    Check.Equal("josé", u, "utf-8 user");
                    Check.Equal("päss", p, "utf-8 password");
                    Check.True(BasicAuthenticator.TryParseHeader("Basic " + B64("carol:"), out u, out p), "empty password parses");
                    Check.Equal("", p, "empty password");
                    Check.False(BasicAuthenticator.TryParseHeader("Basic " + B64("nocolon"), out _, out _), "no colon");
                    Check.False(BasicAuthenticator.TryParseHeader("Basic !!!notbase64", out _, out _), "bad base64");
                    Check.False(BasicAuthenticator.TryParseHeader("Bearer abc", out _, out _), "bearer");
                    Check.False(BasicAuthenticator.TryParseHeader("Basic ", out _, out _), "empty");
                    Check.False(BasicAuthenticator.TryParseHeader(null, out _, out _), "null");
                    Check.False(BasicAuthenticator.TryParseHeader("Basic " + Convert.ToBase64String(new byte[] { 0xff, 0x3a, 0x41 }), out _, out _), "invalid utf-8");
                }),

                PolicyTestKit.Case(s, "Challenge", "The challenge names the realm with UTF-8 and never carries quotes or backslashes", () =>
                {
                    Check.Equal("Basic realm=\"Staging\", charset=\"UTF-8\"", BasicAuthenticator.Challenge("Staging"), "plain");
                    Check.Equal("Basic realm=\"Switchboard\", charset=\"UTF-8\"", BasicAuthenticator.Challenge(null), "default");
                    Check.Equal("Basic realm=\"ab\", charset=\"UTF-8\"", BasicAuthenticator.Challenge("a\"\\b"), "escaped by removal");
                }),

                PolicyTestKit.Case(s, "Authenticate", "Good, wrong, missing, unknown, inactive, and case-sensitive user names", () =>
                {
                    BasicAuthSettings settings = Settings(U("alice", "wonderland", true), U("bob", "builder99", false));
                    BasicAuthenticator auth = new BasicAuthenticator();

                    AuthenticationOutcome ok = auth.Authenticate(FactsWith("alice", "wonderland"), settings);
                    Check.True(ok.Success, "good");
                    Check.Equal("alice", ok.Identity, "identity");
                    Check.Equal("Basic", ok.Method, "method");

                    AuthenticationOutcome wrong = auth.Authenticate(FactsWith("alice", "wonderlanD"), settings);
                    Check.False(wrong.Success, "wrong");
                    Check.Equal("invalid", wrong.FailureCode, "wrong code");
                    Check.Equal(BasicAuthenticator.Challenge("Switchboard"), wrong.Challenge, "challenge");

                    AuthenticationOutcome missing = auth.Authenticate(PolicyTestKit.Facts(), settings);
                    Check.False(missing.Success, "missing");
                    Check.Equal("missing", missing.FailureCode, "missing code");
                    Check.True(missing.Challenge != null, "missing has a challenge");

                    Check.Equal("invalid", auth.Authenticate(FactsWith("mallory", "wonderland"), settings).FailureCode, "unknown user");
                    Check.Equal("inactive", auth.Authenticate(FactsWith("bob", "builder99"), settings).FailureCode, "inactive user with the right password");
                    Check.Equal("invalid", auth.Authenticate(FactsWith("bob", "wrong-one"), settings).FailureCode, "inactive user with a wrong password reads as invalid");
                    Check.False(auth.Authenticate(FactsWith("Alice", "wonderland"), settings).Success, "user names are case-sensitive");
                }),

                PolicyTestKit.Case(s, "VerificationCache", "A credential is hashed once; a new password or a changed stored hash is hashed again; the cache is bounded", () =>
                {
                    BasicAuthSettings settings = Settings(U("alice", "wonderland", true));
                    BasicAuthenticator auth = new BasicAuthenticator();

                    Check.True(auth.Authenticate(FactsWith("alice", "wonderland"), settings).Success, "first");
                    Check.True(auth.Authenticate(FactsWith("alice", "wonderland"), settings).Success, "second");
                    Check.Equal(1L, auth.HashComputations, "hashed once");

                    Check.False(auth.Authenticate(FactsWith("alice", "nope-nope"), settings).Success, "wrong");
                    Check.False(auth.Authenticate(FactsWith("alice", "nope-nope"), settings).Success, "wrong again");
                    Check.Equal(2L, auth.HashComputations, "a failure is cached too");

                    settings.Users[0].PasswordHash = PasswordHasher.Hash("new-password", TestIterations);
                    Check.False(auth.Authenticate(FactsWith("alice", "wonderland"), settings).Success, "old password after the hash changed");
                    Check.True(auth.Authenticate(FactsWith("alice", "new-password"), settings).Success, "new password");
                    Check.Equal(4L, auth.HashComputations, "a changed stored hash is verified again");

                    auth.CacheMaxEntries = 2;
                    for (int i = 0; i < 5; i++) auth.Authenticate(FactsWith("alice", "guess-" + i), settings);
                    Check.True(auth.CacheCount <= 2, "bounded: " + auth.CacheCount);
                    auth.ClearCache();
                    Check.Equal(0, auth.CacheCount, "cleared");
                }),

                PolicyTestKit.Case(s, "Validation", "Enabled Basic needs users with unique names, no colons, well-formed hashes, and a plain realm", () =>
                {
                    ApiEndpoint ok = Endpoint();
                    ok.Authentication.Basic = Settings(U("alice", "wonderland", true));
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ok).Count, "valid: " + PolicyTestKit.Join(PolicyValidator.ValidateEndpoint(ok)));

                    ApiEndpoint none = Endpoint();
                    none.Authentication.Basic.Enabled = true;
                    Check.True(HasError(none, "no users"), "no users");

                    ApiEndpoint bad = Endpoint();
                    bad.Authentication.Basic = Settings(U("alice", "wonderland", true));
                    bad.Authentication.Basic.Users.Add(new BasicAuthUser("alice", PasswordHasher.Hash("x", TestIterations)));
                    bad.Authentication.Basic.Users.Add(new BasicAuthUser("ca:rol", PasswordHasher.Hash("x", TestIterations)));
                    bad.Authentication.Basic.Users.Add(new BasicAuthUser("dave", "plaintext-password"));
                    bad.Authentication.Basic.Users.Add(new BasicAuthUser("", PasswordHasher.Hash("x", TestIterations)));
                    bad.Authentication.Basic.Users.Add(new BasicAuthUser("erin", ""));
                    bad.Authentication.Basic.Realm = "say \"hi\"";
                    List<string> errors = PolicyValidator.ValidateEndpoint(bad);
                    Check.True(errors.Any(e => e.Contains("duplicate")), "duplicate");
                    Check.True(errors.Any(e => e.Contains("colon")), "colon");
                    Check.True(errors.Any(e => e.Contains("'dave'") && e.Contains("PasswordHash")), "plaintext is not a hash");
                    Check.True(errors.Any(e => e.Contains("needs a Username")), "empty user name");
                    Check.True(errors.Any(e => e.Contains("'erin'") && e.Contains("needs a PasswordHash")), "empty hash");
                    Check.True(errors.Any(e => e.Contains("Realm")), "realm");

                    ApiEndpoint many = Endpoint();
                    many.Authentication.Basic = Settings(U("alice", "wonderland", true));
                    string h = many.Authentication.Basic.Users[0].PasswordHash;
                    for (int i = 0; i < PolicyValidator.MaxBasicUsers; i++) many.Authentication.Basic.Users.Add(new BasicAuthUser("u" + i, h));
                    Check.True(HasError(many, "Authentication.Basic.Users"), "count cap");

                    ApiEndpoint off = Endpoint();
                    off.Authentication.Basic.Users.Add(new BasicAuthUser("x:y", "junk"));
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(off).Count, "a disabled mode is not validated");
                }),

                PolicyTestKit.Case(s, "CloneAndJson", "Basic and forward authentication survive PolicyCloner and JSON without duplicating default lists", () =>
                {
                    ApiEndpoint e = Endpoint();
                    e.Authentication.Basic = Settings(U("alice", "wonderland", true));
                    e.Authentication.Basic.Realm = "Ops";
                    e.Authentication.ForwardAuth.Enabled = true;
                    e.Authentication.ForwardAuth.Url = "http://auth.local/verify";
                    e.Authentication.ForwardAuth.ResponseHeaders.Add("Remote-User");
                    e.Authentication.ForwardAuth.Tls.ServerName = "auth.internal";

                    ApiEndpoint copy = Endpoint();
                    PolicyCloner.CopyEndpointPolicies(e, copy);
                    Check.Equal("Ops", copy.Authentication.Basic.Realm, "realm");
                    Check.Equal("alice", copy.Authentication.Basic.Users[0].Username, "user");
                    Check.Equal(e.Authentication.Basic.Users[0].PasswordHash, copy.Authentication.Basic.Users[0].PasswordHash, "hash");
                    Check.Equal("http://auth.local/verify", copy.Authentication.ForwardAuth.Url, "url");
                    Check.Equal(2, copy.Authentication.ForwardAuth.RequestHeaders.Count, "default request headers not duplicated");
                    Check.Equal("auth.internal", copy.Authentication.ForwardAuth.Tls.ServerName, "tls");
                    Check.False(ReferenceEquals(e.Authentication.Basic.Users, copy.Authentication.Basic.Users), "independent copy");

                    string json = JsonSerializer.Serialize(new EndpointAuthenticationPolicy(), PolicyCloner.JsonOptions);
                    EndpointAuthenticationPolicy back = JsonSerializer.Deserialize<EndpointAuthenticationPolicy>(json, PolicyCloner.JsonOptions)!;
                    Check.Equal(2, back.ForwardAuth.RequestHeaders.Count, "round trip keeps two request headers");
                    EndpointAuthenticationPolicy legacy = JsonSerializer.Deserialize<EndpointAuthenticationPolicy>("{\"ApiKey\":{\"Enabled\":true},\"InvokeCallback\":false}", PolicyCloner.JsonOptions)!;
                    Check.False(legacy.Basic.Enabled || legacy.ForwardAuth.Enabled, "a 7.3 policy reads with both modes off");
                })
            });
        }

        #endregion

        #region Forward-Unit

        private static TestSuiteDescriptor ForwardUnitSuite()
        {
            string s = ForwardUnitId;
            return new TestSuiteDescriptor(s, "7.4.0 forward authentication (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "DefaultsAndClamps", "Defaults, normalization, and clamped numbers", () =>
                {
                    ForwardAuthSettings f = new ForwardAuthSettings();
                    Check.False(f.Enabled, "off");
                    Check.True(f.Url == null, "no url");
                    Check.Equal("GET", f.Method, "method");
                    Check.Equal("Authorization,Cookie", String.Join(",", f.RequestHeaders), "request headers");
                    Check.Equal(0, f.ResponseHeaders.Count, "response headers");
                    Check.Equal(5000, f.TimeoutMs, "timeout");
                    Check.Equal(0, f.CacheTtlSeconds, "cache off");
                    Check.Equal(10000, f.CacheMaxEntries, "cache cap");
                    Check.True(f.Tls != null && f.Tls.IsDefault, "tls defaults");
                    f.Method = " post ";
                    Check.Equal("POST", f.Method, "method upper-cased");
                    f.TimeoutMs = 1; Check.Equal(100, f.TimeoutMs, "timeout min");
                    f.TimeoutMs = 999999; Check.Equal(60000, f.TimeoutMs, "timeout max");
                    f.CacheTtlSeconds = -5; Check.Equal(0, f.CacheTtlSeconds, "ttl min");
                    f.CacheTtlSeconds = 99999; Check.Equal(3600, f.CacheTtlSeconds, "ttl max");
                    f.CacheMaxEntries = 0; Check.Equal(1, f.CacheMaxEntries, "cache cap min");
                    f.IdentityHeader = " "; Check.True(f.IdentityHeader == null, "blank identity header");
                    f.Url = "  "; Check.True(f.Url == null, "blank url");
                    f.RequestHeaders = null!; Check.True(f.RequestHeaders != null, "null list");
                }),

                PolicyTestKit.Case(s, "BuildRequest", "The subrequest carries only allow-listed client headers and Switchboard's X-Forwarded-* values", () =>
                {
                    ForwardAuthSettings f = new ForwardAuthSettings { Url = "http://auth.local:9091/verify", Method = "HEAD" };
                    f.RequestHeaders.Add("X-Tenant");
                    f.RequestHeaders.Add("X-Forwarded-For");
                    f.RequestHeaders.Add("Connection");
                    f.RequestHeaders.Add("Host");
                    RequestFacts facts = PolicyTestKit.Facts(PolicyTestKit.Nvc(
                        "Authorization", "Bearer abc",
                        "Cookie", "sid=1",
                        "X-Tenant", "t1",
                        "X-Other", "not sent",
                        "X-Forwarded-For", "6.6.6.6",
                        "X-Forwarded-Uri", "/forged",
                        "Connection", "close",
                        "Host", "api.example.com"));
                    facts.Method = "DELETE";
                    facts.Port = 8443;
                    facts.TrustedForwardedFor = "198.51.100.9";

                    using (HttpRequestMessage req = ForwardAuthenticator.BuildRequest(facts, "/api/items/42?x=1", f, new Uri(f.Url!)))
                    {
                        Check.Equal("HEAD", req.Method.Method, "method");
                        Check.Equal("http://auth.local:9091/verify", req.RequestUri!.ToString(), "url");
                        Check.Equal("Bearer abc", Header(req, "Authorization"), "authorization");
                        Check.Equal("sid=1", Header(req, "Cookie"), "cookie");
                        Check.Equal("t1", Header(req, "X-Tenant"), "allow-listed");
                        Check.True(Header(req, "X-Other") == null, "not allow-listed");
                        Check.True(Header(req, "Connection") == null, "hop-by-hop never sent");
                        Check.True(Header(req, "Host") == null, "client Host never sent");
                        Check.Equal("DELETE", Header(req, "X-Forwarded-Method"), "method header");
                        Check.Equal("https", Header(req, "X-Forwarded-Proto"), "proto");
                        Check.Equal("api.example.com:8443", Header(req, "X-Forwarded-Host"), "host with a non-default port");
                        Check.Equal("/api/items/42?x=1", Header(req, "X-Forwarded-Uri"), "uri replaces the client's copy");
                        Check.Equal("198.51.100.9, 10.0.0.1", Header(req, "X-Forwarded-For"), "for: trusted chain plus peer, not the client's copy");
                        Check.Equal("req-1", Header(req, Constants.RequestIdHeader), "request id");
                        Check.True(req.Content == null, "no body");
                    }

                    facts.Port = 443;
                    facts.TrustedForwardedFor = null;
                    using (HttpRequestMessage req = ForwardAuthenticator.BuildRequest(facts, null, f, new Uri(f.Url!)))
                    {
                        Check.Equal("api.example.com", Header(req, "X-Forwarded-Host"), "default port omitted");
                        Check.Equal("/api/items/42", Header(req, "X-Forwarded-Uri"), "path when no uri");
                        Check.Equal("10.0.0.1", Header(req, "X-Forwarded-For"), "peer only");
                    }
                }),

                PolicyTestKit.Case(s, "CopyRules", "Only allow-listed answer headers are copied, every value kept, line breaks removed, protected names refused", () =>
                {
                    ForwardAuthSettings f = new ForwardAuthSettings { IdentityHeader = "Remote-Email" };
                    f.ResponseHeaders.AddRange(new[] { "Remote-User", "Remote-Groups", "Transfer-Encoding", "Host" });
                    using (HttpResponseMessage resp = new HttpResponseMessage(HttpStatusCode.OK))
                    {
                        resp.Headers.TryAddWithoutValidation("Remote-User", "alice");
                        resp.Headers.TryAddWithoutValidation("Remote-Groups", "admins");
                        resp.Headers.TryAddWithoutValidation("Remote-Groups", "dev");
                        resp.Headers.TryAddWithoutValidation("X-Secret", "never copied");
                        resp.Headers.TryAddWithoutValidation("Host", "evil");
                        NameValueCollection copied = ForwardAuthenticator.SelectCopiedHeaders(resp, f);
                        Check.Equal("alice", copied.Get("remote-user"), "copied");
                        Check.Equal(2, copied.GetValues("Remote-Groups")!.Length, "every value");
                        Check.True(copied.Get("X-Secret") == null, "not allow-listed");
                        Check.True(copied.Get("Host") == null, "Host refused");
                        Check.True(copied.Get("Transfer-Encoding") == null, "framing refused");
                    }

                    Check.False(ForwardAuthenticator.IsCopyable("Host"), "host");
                    Check.False(ForwardAuthenticator.IsCopyable("connection"), "connection");
                    Check.False(ForwardAuthenticator.IsCopyable("Content-Length"), "content-length");
                    Check.False(ForwardAuthenticator.IsCopyable("bad header"), "token");
                    Check.True(ForwardAuthenticator.IsCopyable("X-Auth-Request-User"), "ordinary");

                    HashSet<string> owned = ForwardAuthenticator.ProtectedRequestHeaders(f);
                    Check.True(owned.Contains("remote-user") && owned.Contains("REMOTE-GROUPS") && owned.Contains("Remote-Email"), "identity header and copied headers are protected");
                }),

                PolicyTestKit.Case(s, "CacheCredential", "The cache key comes from the configured header, else the cookie, else nothing", () =>
                {
                    ForwardAuthSettings f = new ForwardAuthSettings { CacheKeyHeader = "Authorization", CacheKeyCookie = "sid" };
                    Check.Equal("h:Bearer t", ForwardAuthenticator.CacheCredential(PolicyTestKit.Facts(PolicyTestKit.Nvc("Authorization", "Bearer t", "Cookie", "sid=9")), f), "header first");
                    Check.Equal("c:9", ForwardAuthenticator.CacheCredential(PolicyTestKit.Facts(PolicyTestKit.Nvc("Cookie", "a=1; sid=9")), f), "cookie");
                    Check.True(ForwardAuthenticator.CacheCredential(PolicyTestKit.Facts(), f) == null, "none");
                    Check.True(ForwardAuthenticator.CacheCredential(PolicyTestKit.Facts(PolicyTestKit.Nvc("Authorization", "x")), new ForwardAuthSettings()) == null, "not configured");
                }),

                PolicyTestKit.Case(s, "Url", "The service URL must be absolute http or https without user information", () =>
                {
                    Check.True(ForwardAuthenticator.TryParseUrl("http://auth:9091/api/verify?rd=x", out Uri? u) && u != null, "http");
                    Check.True(ForwardAuthenticator.TryParseUrl("https://auth.example.com/", out _), "https");
                    Check.False(ForwardAuthenticator.TryParseUrl("ftp://auth/", out _), "scheme");
                    Check.False(ForwardAuthenticator.TryParseUrl("/relative", out _), "relative");
                    Check.False(ForwardAuthenticator.TryParseUrl("http://user:pw@auth/", out _), "user info");
                    Check.False(ForwardAuthenticator.TryParseUrl(null, out _), "null");
                }),

                PolicyTestKit.Case(s, "Validation", "Enabled forward authentication needs a URL, a supported method, valid header names, and a cache key for a cache", () =>
                {
                    ApiEndpoint ok = Endpoint();
                    ForwardAuthSettings f = ok.Authentication.ForwardAuth;
                    f.Enabled = true;
                    f.Url = "http://auth.local/verify";
                    f.ResponseHeaders.Add("Remote-User");
                    f.IdentityHeader = "Remote-User";
                    f.CacheTtlSeconds = 30;
                    f.CacheKeyCookie = "authelia_session";
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ok).Count, "valid: " + PolicyTestKit.Join(PolicyValidator.ValidateEndpoint(ok)));

                    ApiEndpoint noUrl = Endpoint();
                    noUrl.Authentication.ForwardAuth.Enabled = true;
                    Check.True(HasError(noUrl, "requires Url"), "url required");

                    ApiEndpoint bad = Endpoint();
                    ForwardAuthSettings b = bad.Authentication.ForwardAuth;
                    b.Enabled = true;
                    b.Url = "ftp://auth/";
                    b.Method = "PUT";
                    b.RequestHeaders.Add("bad header");
                    b.ResponseHeaders.Add("Transfer-Encoding");
                    b.ResponseHeaders.Add("Host");
                    b.IdentityHeader = "a b";
                    b.CacheTtlSeconds = 10;
                    b.Tls.ClientKeyFile = "/tmp/key.pem";
                    List<string> errors = PolicyValidator.ValidateEndpoint(bad);
                    Check.True(errors.Any(e => e.Contains("absolute http or https")), "url");
                    Check.True(errors.Any(e => e.Contains("GET, HEAD, or POST")), "method");
                    Check.True(errors.Any(e => e.Contains("request header 'bad header'")), "request header");
                    Check.True(errors.Any(e => e.Contains("'Transfer-Encoding' targets a protected header")), "framing");
                    Check.True(errors.Any(e => e.Contains("'Host' targets a protected header")), "host");
                    Check.True(errors.Any(e => e.Contains("IdentityHeader")), "identity header");
                    Check.True(errors.Any(e => e.Contains("CacheTtlSeconds requires")), "cache key");
                    Check.True(errors.Any(e => e.Contains("ClientKeyFile requires")), "tls");

                    ApiEndpoint many = Endpoint();
                    for (int i = 0; i <= PolicyValidator.MaxForwardAuthHeaders; i++) many.Authentication.ForwardAuth.ResponseHeaders.Add("X-H" + i);
                    Check.True(HasError(many, "Authentication.ForwardAuth.ResponseHeaders"), "count cap applies even when off");
                }),

                PolicyTestKit.Case(s, "Redaction", "The cache key header is treated as a credential in logs and history when forward authentication is on", () =>
                {
                    ApiEndpoint e = Endpoint();
                    e.Authentication.ForwardAuth.CacheKeyHeader = "X-Session";
                    Check.False(SecretRedactor.IsSensitiveHeader("X-Session", e), "off: not sensitive");
                    e.Authentication.ForwardAuth.Enabled = true;
                    Check.True(SecretRedactor.IsSensitiveHeader("x-session", e), "on: sensitive");
                    Check.True(SecretRedactor.IsSensitiveHeader("Authorization", e), "authorization always");
                })
            });
        }

        #endregion

        #region Private-Methods

        private static string B64(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }

        private static BasicAuthSettings Settings(params BasicAuthUser[] users)
        {
            BasicAuthSettings s = new BasicAuthSettings { Enabled = true };
            s.Users.AddRange(users);
            return s;
        }

        private static BasicAuthUser U(string user, string password, bool active)
        {
            return new BasicAuthUser(user, PasswordHasher.Hash(password, TestIterations)) { Active = active };
        }

        private static RequestFacts FactsWith(string user, string password)
        {
            return PolicyTestKit.Facts(PolicyTestKit.Nvc("Authorization", "Basic " + B64(user + ":" + password)));
        }

        private static ApiEndpoint Endpoint()
        {
            return new ApiEndpoint { Identifier = "ep-v74" };
        }

        private static bool HasError(ApiEndpoint e, string fragment)
        {
            return PolicyValidator.ValidateEndpoint(e).Any(x => x.Contains(fragment, StringComparison.Ordinal));
        }

        private static string? Header(HttpRequestMessage req, string name)
        {
            return req.Headers.NonValidated.TryGetValues(name, out System.Net.Http.Headers.HeaderStringValues v) ? String.Join(", ", v) : null;
        }

        #endregion
    }
}
