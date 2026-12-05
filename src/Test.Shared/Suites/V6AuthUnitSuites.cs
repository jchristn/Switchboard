namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Microsoft.IdentityModel.JsonWebTokens;
    using Microsoft.IdentityModel.Tokens;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for v6 built-in authentication (<see cref="ApiKeyAuthenticator"/>,
    /// <see cref="JwtAuthenticator"/>, <see cref="CachedCredentialLookup"/>) and the
    /// <see cref="ErrorResponseRenderer"/>.
    /// </summary>
    public static class V6AuthUnitSuites
    {
        private const string ApiKeySuite = "V6Unit_ApiKey";
        private const string JwtSuite = "V6Unit_Jwt";
        private const string CacheSuite = "V6Unit_CredentialCache";
        private const string RendererSuite = "V6Unit_ErrorRenderer";

        private const string Secret = "0123456789abcdef0123456789abcdef-hmac-secret";
        private const string JwksUrl = "https://idp.example.com/.well-known/jwks.json";
        private const string LongKey = "sk_live_0123456789abcdef";

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    ApiKeySuiteDescriptor(),
                    JwtSuiteDescriptor(),
                    CacheSuiteDescriptor(),
                    RendererSuiteDescriptor()
                };
            }
        }

        #region API-Key

        /// <summary>
        /// API key authenticator suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ApiKeySuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(ApiKeySuite, "ReadHeader", "ReadKey reads the default x-api-key header", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings();
                    Check.Equal("abc", ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(PolicyTestKit.Nvc("x-api-key", "abc")), s), "key");
                }),
                C(ApiKeySuite, "ReadHeaderCaseInsensitive", "ReadKey matches a custom header name case-insensitively", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { HeaderName = "X-Custom-Key" };
                    Check.Equal("abc", ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(PolicyTestKit.Nvc("x-custom-key", "abc")), s), "key");
                    Check.True(ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(PolicyTestKit.Nvc("x-api-key", "abc")), s) == null, "default header ignored when renamed");
                }),
                C(ApiKeySuite, "ReadHeaderTrimmed", "ReadKey trims surrounding whitespace", () =>
                {
                    Check.Equal("abc", ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(PolicyTestKit.Nvc("x-api-key", "  abc  ")), new ApiKeyAuthSettings()), "trimmed");
                }),
                C(ApiKeySuite, "ReadQueryFallback", "ReadKey falls back to the configured query parameter", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { QueryParameter = "api_key" };
                    Check.Equal("q1", ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(null, PolicyTestKit.Nvc("api_key", "q1")), s), "query key");
                }),
                C(ApiKeySuite, "ReadHeaderBeatsQuery", "ReadKey prefers the header over the query parameter", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { QueryParameter = "api_key" };
                    RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("x-api-key", "h1"), PolicyTestKit.Nvc("api_key", "q1"));
                    Check.Equal("h1", ApiKeyAuthenticator.ReadKey(f, s), "header wins");
                }),
                C(ApiKeySuite, "ReadBlankHeaderUsesQuery", "A blank header falls through to the query parameter", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { QueryParameter = "api_key" };
                    RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("x-api-key", "   "), PolicyTestKit.Nvc("api_key", "q1"));
                    Check.Equal("q1", ApiKeyAuthenticator.ReadKey(f, s), "query used");
                }),
                C(ApiKeySuite, "ReadQueryNotConfigured", "Without QueryParameter the query string is ignored", () =>
                {
                    RequestFacts f = PolicyTestKit.Facts(null, PolicyTestKit.Nvc("x-api-key", "q1", "api_key", "q2"));
                    Check.True(ApiKeyAuthenticator.ReadKey(f, new ApiKeyAuthSettings()) == null, "null");
                }),
                C(ApiKeySuite, "ReadQueryNameTrimmed", "The query parameter name is trimmed", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { QueryParameter = "  key  " };
                    Check.Equal("q", ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(null, PolicyTestKit.Nvc("key", "q")), s), "trimmed name");
                }),
                C(ApiKeySuite, "ReadBlankQueryNull", "A blank query value yields null", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { QueryParameter = "key" };
                    Check.True(ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(null, PolicyTestKit.Nvc("key", " ")), s) == null, "null");
                }),
                C(ApiKeySuite, "ReadNullFacts", "ReadKey returns null for null facts", () =>
                {
                    Check.True(ApiKeyAuthenticator.ReadKey(null, new ApiKeyAuthSettings()) == null, "null");
                }),
                C(ApiKeySuite, "ReadNullSettingsThrows", "ReadKey throws for null settings", () =>
                {
                    Check.Throws<ArgumentNullException>(() => ApiKeyAuthenticator.ReadKey(PolicyTestKit.Facts(), null!), "throws");
                }),
                A(ApiKeySuite, "AuthNullSettingsThrows", "AuthenticateAsync throws for null settings", async () =>
                {
                    await Check.ThrowsAsync<ArgumentNullException>(() => ApiKeyAuthenticator.AuthenticateAsync(PolicyTestKit.Facts(), null!, "ep-1", null), "throws").ConfigureAwait(false);
                }),
                A(ApiKeySuite, "MissingKey", "A missing key fails with a missing-key reason", async () =>
                {
                    AuthenticationOutcome o = await ApiKeyAuthenticator.AuthenticateAsync(PolicyTestKit.Facts(), KeySettings(new StaticApiKey("svc", LongKey)), "ep-1", null).ConfigureAwait(false);
                    Check.False(o.Success, "failed");
                    Check.Equal("API key is missing.", o.FailureReason, "reason");
                    Check.True(o.Identity == null && o.Method == null && o.Challenge == null, "no identity, method, or challenge");
                }),
                A(ApiKeySuite, "StaticPlainMatch", "A matching plaintext static key succeeds with Method ApiKey and the key name", async () =>
                {
                    AuthenticationOutcome o = await Auth(LongKey, KeySettings(new StaticApiKey("billing-service", LongKey))).ConfigureAwait(false);
                    Check.True(o.Success, "success");
                    Check.Equal("ApiKey", o.Method, "method");
                    Check.Equal("billing-service", o.Identity, "identity");
                    Check.True(o.FailureReason == null && o.Claims == null, "no reason or claims");
                }),
                A(ApiKeySuite, "StaticShaLowerMatch", "A lowercase KeySha256 matches", async () =>
                {
                    StaticApiKey k = new StaticApiKey { Name = "hashed", KeySha256 = ApiKeyAuthenticator.HashKey(LongKey) };
                    AuthenticationOutcome o = await Auth(LongKey, KeySettings(k)).ConfigureAwait(false);
                    Check.True(o.Success, "success");
                    Check.Equal("hashed", o.Identity, "identity");
                }),
                A(ApiKeySuite, "StaticShaUpperMatch", "An uppercase, padded KeySha256 matches", async () =>
                {
                    StaticApiKey k = new StaticApiKey { Name = "hashed", KeySha256 = "  " + ApiKeyAuthenticator.HashKey(LongKey).ToUpperInvariant() + " " };
                    Check.True((await Auth(LongKey, KeySettings(k)).ConfigureAwait(false)).Success, "success");
                }),
                A(ApiKeySuite, "StaticShaWrong", "A KeySha256 of a different key fails", async () =>
                {
                    StaticApiKey k = new StaticApiKey { Name = "hashed", KeySha256 = ApiKeyAuthenticator.HashKey("other-key-0000000000") };
                    Check.False((await Auth(LongKey, KeySettings(k)).ConfigureAwait(false)).Success, "failed");
                }),
                A(ApiKeySuite, "StaticShaInvalidFallsBackToKey", "An invalid KeySha256 is ignored and the plaintext Key is used", async () =>
                {
                    StaticApiKey k = new StaticApiKey { Name = "both", KeySha256 = "not-hex", Key = LongKey };
                    Check.True((await Auth(LongKey, KeySettings(k)).ConfigureAwait(false)).Success, "plaintext used");
                }),
                A(ApiKeySuite, "StaticShaTakesPrecedence", "A valid KeySha256 takes precedence over Key", async () =>
                {
                    StaticApiKey k = new StaticApiKey { Name = "both", KeySha256 = ApiKeyAuthenticator.HashKey("hash-key-0000000000"), Key = LongKey };
                    Check.False((await Auth(LongKey, KeySettings(k)).ConfigureAwait(false)).Success, "plaintext not consulted");
                    Check.True((await Auth("hash-key-0000000000", KeySettings(k)).ConfigureAwait(false)).Success, "hash used");
                }),
                A(ApiKeySuite, "StaticInactive", "An inactive static key is rejected", async () =>
                {
                    StaticApiKey k = new StaticApiKey("svc", LongKey) { Active = false };
                    AuthenticationOutcome o = await Auth(LongKey, KeySettings(k)).ConfigureAwait(false);
                    Check.False(o.Success, "failed");
                    Check.Equal("API key is not valid for this endpoint.", o.FailureReason, "reason");
                }),
                A(ApiKeySuite, "StaticWrong", "A wrong key is rejected", async () =>
                {
                    AuthenticationOutcome o = await Auth("wrong-key-000000000", KeySettings(new StaticApiKey("svc", LongKey))).ConfigureAwait(false);
                    Check.False(o.Success, "failed");
                    Check.Equal("API key is not valid for this endpoint.", o.FailureReason, "reason");
                }),
                A(ApiKeySuite, "StaticCaseSensitive", "Static key comparison is case-sensitive", async () =>
                {
                    Check.False((await Auth(LongKey.ToUpperInvariant(), KeySettings(new StaticApiKey("svc", LongKey))).ConfigureAwait(false)).Success, "case differs");
                }),
                A(ApiKeySuite, "StaticSecondKeyMatches", "The matching key among several determines the identity", async () =>
                {
                    ApiKeyAuthSettings s = KeySettings(new StaticApiKey("first", "first-key-000000000"), new StaticApiKey("second", LongKey));
                    AuthenticationOutcome o = await Auth(LongKey, s).ConfigureAwait(false);
                    Check.Equal("second", o.Identity, "identity");
                }),
                A(ApiKeySuite, "StaticNullAndEmptyEntriesSkipped", "Null entries and keys without Key or hash are skipped", async () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { Enabled = true };
                    s.Keys.Add(null!);
                    s.Keys.Add(new StaticApiKey { Name = "empty" });
                    s.Keys.Add(new StaticApiKey("real", LongKey));
                    AuthenticationOutcome o = await Auth(LongKey, s).ConfigureAwait(false);
                    Check.True(o.Success, "success");
                    Check.Equal("real", o.Identity, "identity");
                }),
                A(ApiKeySuite, "StaticWinsBeforeLookup", "A static match short-circuits the credential lookup", async () =>
                {
                    int calls = 0;
                    Func<string, CancellationToken, Task<Credential?>> lookup = (k, t) => { calls++; return Task.FromResult<Credential?>(null); };
                    AuthenticationOutcome o = await ApiKeyAuthenticator.AuthenticateAsync(KeyFacts(LongKey), KeySettings(new StaticApiKey("svc", LongKey)), "ep-1", lookup).ConfigureAwait(false);
                    Check.True(o.Success, "success");
                    Check.Equal(0, calls, "lookup not called");
                }),
                A(ApiKeySuite, "QueryKeyAuthenticates", "A key supplied by query parameter authenticates", async () =>
                {
                    ApiKeyAuthSettings s = KeySettings(new StaticApiKey("svc", LongKey));
                    s.QueryParameter = "api_key";
                    AuthenticationOutcome o = await ApiKeyAuthenticator.AuthenticateAsync(PolicyTestKit.Facts(null, PolicyTestKit.Nvc("api_key", LongKey)), s, "ep-1", null).ConfigureAwait(false);
                    Check.True(o.Success, "success");
                }),
                A(ApiKeySuite, "CredentialScopedToEndpoint", "A valid credential scoped to the endpoint succeeds with Method Credential and its name", async () =>
                {
                    Credential cred = Cred("ci-pipeline", "ep-1");
                    AuthenticationOutcome o = await AuthWithStore("store-key", cred).ConfigureAwait(false);
                    Check.True(o.Success, "success");
                    Check.Equal("Credential", o.Method, "method");
                    Check.Equal("ci-pipeline", o.Identity, "identity");
                }),
                A(ApiKeySuite, "CredentialWithoutNameUsesGuid", "A credential without a name is identified by its GUID", async () =>
                {
                    Credential cred = Cred(null, "ep-1");
                    AuthenticationOutcome o = await AuthWithStore("store-key", cred).ConfigureAwait(false);
                    Check.Equal(cred.GUID.ToString(), o.Identity, "guid identity");
                    Credential blank = Cred("   ", "ep-1");
                    AuthenticationOutcome o2 = await AuthWithStore("store-key", blank).ConfigureAwait(false);
                    Check.Equal(blank.GUID.ToString(), o2.Identity, "whitespace name uses guid");
                }),
                A(ApiKeySuite, "CredentialWildcardScope", "A credential scoped to '*' is accepted on any endpoint", async () =>
                {
                    Check.True((await AuthWithStore("store-key", Cred("any", "*")).ConfigureAwait(false)).Success, "wildcard");
                }),
                A(ApiKeySuite, "CredentialOtherEndpoint", "A credential scoped to another endpoint is rejected", async () =>
                {
                    AuthenticationOutcome o = await AuthWithStore("store-key", Cred("other", "ep-2")).ConfigureAwait(false);
                    Check.False(o.Success, "rejected");
                    Check.Equal("API key is not valid for this endpoint.", o.FailureReason, "reason");
                }),
                A(ApiKeySuite, "CredentialUnscoped", "A credential with no ApiKeyEndpoints is never an API key", async () =>
                {
                    Check.False((await AuthWithStore("store-key", Cred("unscoped")).ConfigureAwait(false)).Success, "rejected");
                }),
                A(ApiKeySuite, "CredentialInactive", "An inactive credential is rejected", async () =>
                {
                    Credential c = Cred("inactive", "ep-1");
                    c.Active = false;
                    Check.False((await AuthWithStore("store-key", c).ConfigureAwait(false)).Success, "rejected");
                }),
                A(ApiKeySuite, "CredentialExpired", "An expired credential is rejected", async () =>
                {
                    Credential c = Cred("expired", "ep-1");
                    c.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
                    Check.False((await AuthWithStore("store-key", c).ConfigureAwait(false)).Success, "rejected");
                    c.ExpiresUtc = DateTime.UtcNow.AddHours(1);
                    Check.True((await AuthWithStore("store-key", c).ConfigureAwait(false)).Success, "future expiry accepted");
                }),
                A(ApiKeySuite, "CredentialStoreDisabled", "UseCredentialStore=false never calls the lookup", async () =>
                {
                    int calls = 0;
                    Func<string, CancellationToken, Task<Credential?>> lookup = (k, t) => { calls++; return Task.FromResult<Credential?>(Cred("x", "*")); };
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings { Enabled = true, UseCredentialStore = false };
                    AuthenticationOutcome o = await ApiKeyAuthenticator.AuthenticateAsync(KeyFacts("store-key"), s, "ep-1", lookup).ConfigureAwait(false);
                    Check.False(o.Success, "rejected");
                    Check.Equal(0, calls, "lookup not called");
                }),
                A(ApiKeySuite, "CredentialNullLookup", "A null lookup function is tolerated", async () =>
                {
                    AuthenticationOutcome o = await ApiKeyAuthenticator.AuthenticateAsync(KeyFacts("store-key"), new ApiKeyAuthSettings { Enabled = true }, "ep-1", null).ConfigureAwait(false);
                    Check.False(o.Success, "rejected");
                }),
                A(ApiKeySuite, "CredentialLookupReturnsNull", "A lookup that finds nothing fails", async () =>
                {
                    Check.False((await AuthWithStore("store-key", null).ConfigureAwait(false)).Success, "rejected");
                }),
                A(ApiKeySuite, "CredentialLookupReceivesTrimmedKey", "The lookup receives the trimmed key and the cancellation token", async () =>
                {
                    string? seen = null;
                    CancellationToken seenToken = CancellationToken.None;
                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        Func<string, CancellationToken, Task<Credential?>> lookup = (k, t) => { seen = k; seenToken = t; return Task.FromResult<Credential?>(null); };
                        await ApiKeyAuthenticator.AuthenticateAsync(KeyFacts("  padded-key  "), new ApiKeyAuthSettings { Enabled = true }, "ep-1", lookup, cts.Token).ConfigureAwait(false);
                        Check.Equal("padded-key", seen, "trimmed key");
                        Check.True(seenToken == cts.Token, "token passed");
                    }
                }),
                C(ApiKeySuite, "IsScopedToTable", "IsScopedTo handles null, blanks, trimming, case, and wildcard", () =>
                {
                    Check.False(ApiKeyAuthenticator.IsScopedTo(null, "ep-1"), "null credential");
                    Check.False(ApiKeyAuthenticator.IsScopedTo(Cred("c"), "ep-1"), "no scopes");
                    Check.True(ApiKeyAuthenticator.IsScopedTo(Cred("c", " ep-1 "), "ep-1"), "trimmed scope");
                    Check.False(ApiKeyAuthenticator.IsScopedTo(Cred("c", "EP-1"), "ep-1"), "case-sensitive");
                    Check.False(ApiKeyAuthenticator.IsScopedTo(Cred("c", "", "  "), "ep-1"), "blank scopes ignored");
                    Check.True(ApiKeyAuthenticator.IsScopedTo(Cred("c", "", "ep-1"), "ep-1"), "blank then match");
                    Check.True(ApiKeyAuthenticator.IsScopedTo(Cred("c", " * "), null), "wildcard with null endpoint");
                    Check.False(ApiKeyAuthenticator.IsScopedTo(Cred("c", "ep-1"), null), "null endpoint without wildcard");
                    Check.True(ApiKeyAuthenticator.IsScopedTo(Cred("c", "ep-2", "ep-1"), "ep-1"), "second entry");
                    Check.False(ApiKeyAuthenticator.IsScopedTo(Cred("c", "ep-10"), "ep-1"), "no prefix match");
                }),
                C(ApiKeySuite, "HashKeyKnownVector", "HashKey produces the lowercase SHA-256 hex digest", () =>
                {
                    Check.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ApiKeyAuthenticator.HashKey("abc"), "sha256(abc)");
                    Check.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", ApiKeyAuthenticator.HashKey(""), "sha256(empty)");
                    Check.Throws<ArgumentNullException>(() => ApiKeyAuthenticator.HashKey(null!), "null throws");
                }),
                C(ApiKeySuite, "IsSha256HexTable", "IsSha256Hex accepts exactly 64 hex characters (trimmed, any case)", () =>
                {
                    string good = ApiKeyAuthenticator.HashKey("x");
                    Check.True(ApiKeyAuthenticator.IsSha256Hex(good), "lowercase");
                    Check.True(ApiKeyAuthenticator.IsSha256Hex(good.ToUpperInvariant()), "uppercase");
                    Check.True(ApiKeyAuthenticator.IsSha256Hex(" " + good + " "), "padded");
                    Check.False(ApiKeyAuthenticator.IsSha256Hex(null), "null");
                    Check.False(ApiKeyAuthenticator.IsSha256Hex(""), "empty");
                    Check.False(ApiKeyAuthenticator.IsSha256Hex(good.Substring(1)), "63 chars");
                    Check.False(ApiKeyAuthenticator.IsSha256Hex(good + "a"), "65 chars");
                    Check.False(ApiKeyAuthenticator.IsSha256Hex("g" + good.Substring(1)), "non-hex char");
                })
            };

            return new TestSuiteDescriptor(suiteId: ApiKeySuite, displayName: "v6 API Key Authentication (unit)", cases: cases);
        }

        private static ApiKeyAuthSettings KeySettings(params StaticApiKey[] keys)
        {
            ApiKeyAuthSettings s = new ApiKeyAuthSettings { Enabled = true };
            s.Keys.AddRange(keys);
            return s;
        }

        private static RequestFacts KeyFacts(string key)
        {
            return PolicyTestKit.Facts(PolicyTestKit.Nvc("x-api-key", key));
        }

        private static Task<AuthenticationOutcome> Auth(string key, ApiKeyAuthSettings settings)
        {
            return ApiKeyAuthenticator.AuthenticateAsync(KeyFacts(key), settings, "ep-1", null);
        }

        private static Task<AuthenticationOutcome> AuthWithStore(string key, Credential? credential)
        {
            Func<string, CancellationToken, Task<Credential?>> lookup = (k, t) => Task.FromResult(k == key ? credential : null);
            return ApiKeyAuthenticator.AuthenticateAsync(KeyFacts(key), new ApiKeyAuthSettings { Enabled = true }, "ep-1", lookup);
        }

        private static Credential Cred(string? name, params string[] scopes)
        {
            Credential c = new Credential(Guid.NewGuid(), "token-" + Guid.NewGuid().ToString("N"));
            c.Name = name;
            c.ApiKeyEndpoints = new List<string>(scopes);
            return c;
        }

        #endregion

        #region JWT

        /// <summary>
        /// JWT authenticator suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor JwtSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(JwtSuite, "ReadBearerVariants", "ReadBearerToken handles scheme case, whitespace, and other schemes", () =>
                {
                    Check.Equal("abc", JwtAuthenticator.ReadBearerToken(BearerFacts("Bearer abc")), "standard");
                    Check.Equal("abc", JwtAuthenticator.ReadBearerToken(BearerFacts("bearer abc")), "lowercase scheme");
                    Check.Equal("abc", JwtAuthenticator.ReadBearerToken(BearerFacts("BEARER   abc  ")), "upper scheme, extra spaces");
                    Check.Equal("abc", JwtAuthenticator.ReadBearerToken(BearerFacts("  Bearer abc")), "leading whitespace");
                    Check.True(JwtAuthenticator.ReadBearerToken(BearerFacts("Basic dXNlcjpwYXNz")) == null, "basic scheme");
                    Check.True(JwtAuthenticator.ReadBearerToken(BearerFacts("Bearer")) == null, "scheme only");
                    Check.True(JwtAuthenticator.ReadBearerToken(BearerFacts("Bearer    ")) == null, "scheme and spaces");
                    Check.True(JwtAuthenticator.ReadBearerToken(BearerFacts("Bearerabc")) == null, "no separator");
                    Check.True(JwtAuthenticator.ReadBearerToken(BearerFacts("")) == null, "empty");
                    Check.True(JwtAuthenticator.ReadBearerToken(PolicyTestKit.Facts()) == null, "absent");
                    Check.True(JwtAuthenticator.ReadBearerToken(null) == null, "null facts");
                }),
                C(JwtSuite, "DecodeSecretTable", "DecodeSecret handles UTF-8, base64: prefix (any case), and malformed input", () =>
                {
                    Check.True(JwtAuthenticator.DecodeSecret(null) == null, "null");
                    Check.True(JwtAuthenticator.DecodeSecret("") == null, "empty");
                    Check.Equal("hello", Encoding.UTF8.GetString(JwtAuthenticator.DecodeSecret("hello")!), "utf8");
                    Check.Equal(5, JwtAuthenticator.DecodeSecret("é€")!.Length, "multi-byte utf8 length");
                    byte[] raw = new byte[] { 0, 1, 2, 250, 255 };
                    Check.True(Same(raw, JwtAuthenticator.DecodeSecret("base64:" + Convert.ToBase64String(raw))!), "base64");
                    Check.True(Same(raw, JwtAuthenticator.DecodeSecret("BASE64:" + Convert.ToBase64String(raw))!), "prefix case-insensitive");
                    Check.True(JwtAuthenticator.DecodeSecret("base64:!!!not base64") == null, "malformed base64");
                    Check.Equal(0, JwtAuthenticator.DecodeSecret("base64:")!.Length, "empty base64 payload");
                }),
                C(JwtSuite, "CtorNullFetcherThrows", "The test constructor rejects a null fetcher", () =>
                {
                    Check.Throws<ArgumentNullException>(() => new JwtAuthenticator(null!, null), "throws");
                    using (JwtAuthenticator a = new JwtAuthenticator((u, t) => Task.FromResult("{}"), null)) { }
                }),
                A(JwtSuite, "NullSettingsThrows", "AuthenticateAsync and ValidateAsync throw for null settings", async () =>
                {
                    using (JwtAuthenticator a = new JwtAuthenticator((u, t) => Task.FromResult("{}")))
                    {
                        await Check.ThrowsAsync<ArgumentNullException>(() => a.AuthenticateAsync(PolicyTestKit.Facts(), null!), "authenticate").ConfigureAwait(false);
                        await Check.ThrowsAsync<ArgumentNullException>(() => a.ValidateAsync("x", null!), "validate").ConfigureAwait(false);
                    }
                }),
                A(JwtSuite, "MissingBearer", "A missing bearer token fails with a bare Bearer challenge", async () =>
                {
                    using (JwtAuthenticator a = NewAuth(new PolicyTestKit.ManualClock()))
                    {
                        AuthenticationOutcome o = await a.AuthenticateAsync(PolicyTestKit.Facts(), HsSettings()).ConfigureAwait(false);
                        Check.False(o.Success, "failed");
                        Check.Equal("Bearer token is missing.", o.FailureReason, "reason");
                        Check.Equal("Bearer", o.Challenge, "challenge");
                        Check.False(o.Expired, "not expired");
                        AuthenticationOutcome o2 = await a.ValidateAsync("   ", HsSettings()).ConfigureAwait(false);
                        Check.Equal("Bearer", o2.Challenge, "blank token challenge");
                    }
                }),
                A(JwtSuite, "Hs256Valid", "An HS256 token signed with the UTF-8 SigningKey is accepted", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"));
                        AuthenticationOutcome o = await a.AuthenticateAsync(BearerFacts("Bearer " + jwt), HsSettings()).ConfigureAwait(false);
                        Check.True(o.Success, "success: " + o.FailureReason);
                        Check.Equal("Jwt", o.Method, "method");
                        Check.Equal("alice", o.Identity, "identity from sub");
                        Check.True(o.Claims != null && o.Claims["sub"] == "alice", "claims include sub");
                        Check.True(o.Challenge == null && o.FailureReason == null, "no challenge on success");
                    }
                }),
                A(JwtSuite, "Hs256Base64Key", "An HS256 token validates with a base64: SigningKey", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    byte[] key = new byte[48];
                    for (int i = 0; i < key.Length; i++) key[i] = (byte)(i * 7 + 3);
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Token(clock.Now, Claims("sub", "bob"), new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256));
                        JwtAuthSettings s = new JwtAuthSettings { Enabled = true, SigningKey = "base64:" + Convert.ToBase64String(key) };
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, s).ConfigureAwait(false);
                        Check.True(o.Success, "success: " + o.FailureReason);
                        Check.Equal("bob", o.Identity, "identity");
                    }
                }),
                A(JwtSuite, "Hs512Valid", "An HS512 token validates with the same secret", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Token(clock.Now, Claims("sub", "x"), new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret + Secret)), SecurityAlgorithms.HmacSha512));
                        JwtAuthSettings s = new JwtAuthSettings { Enabled = true, SigningKey = Secret + Secret };
                        Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "success");
                    }
                }),
                A(JwtSuite, "Hs256WrongSecret", "A token signed with a different secret is rejected with a challenge", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"), "another-secret-another-secret-another-secret");
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false);
                        Check.False(o.Success, "rejected");
                        Check.False(o.Expired, "not expired");
                        Check.Contains(o.Challenge ?? "", "Bearer error=\"invalid_token\"", "challenge");
                        Check.Contains(o.Challenge ?? "", "error_description=\"" + o.FailureReason + "\"", "challenge carries reason");
                    }
                }),
                A(JwtSuite, "TamperedPayload", "A token whose payload was altered is rejected", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"));
                        string[] parts = jwt.Split('.');
                        string payload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1])).Replace("alice", "mallory");
                        string forged = parts[0] + "." + Base64UrlEncoder.Encode(payload) + "." + parts[2];
                        Check.False((await a.ValidateAsync(forged, HsSettings()).ConfigureAwait(false)).Success, "rejected");
                    }
                }),
                A(JwtSuite, "Malformed", "Garbage tokens are rejected as malformed without throwing", async () =>
                {
                    using (JwtAuthenticator a = NewAuth(new PolicyTestKit.ManualClock()))
                    {
                        foreach (string bad in new[] { "not-a-jwt", "a.b.c", "....", "eyJ.eyJ.sig" })
                        {
                            AuthenticationOutcome o = await a.ValidateAsync(bad, HsSettings()).ConfigureAwait(false);
                            Check.False(o.Success, "rejected: " + bad);
                            Check.True(o.Challenge != null && o.Challenge.StartsWith("Bearer error=\"invalid_token\"", StringComparison.Ordinal), "challenge for " + bad);
                        }
                        AuthenticationOutcome m = await a.ValidateAsync("not-a-jwt", HsSettings()).ConfigureAwait(false);
                        Check.Equal("Token is malformed.", m.FailureReason, "malformed reason");
                    }
                }),
                A(JwtSuite, "AlgNoneRejected", "An unsigned alg=none token is rejected", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        long exp = new DateTimeOffset(clock.Now.AddHours(1)).ToUnixTimeSeconds();
                        string header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
                        string payload = Base64UrlEncoder.Encode("{\"sub\":\"alice\",\"exp\":" + exp + "}");
                        AuthenticationOutcome o = await a.ValidateAsync(header + "." + payload + ".", HsSettings()).ConfigureAwait(false);
                        Check.False(o.Success, "unsigned rejected");
                        AuthenticationOutcome o2 = await a.ValidateAsync(header + "." + payload + ".", new JwtAuthSettings { Enabled = true, SigningKey = Secret, AllowedAlgorithms = new List<string> { "none" } }).ConfigureAwait(false);
                        Check.False(o2.Success, "unsigned rejected even when 'none' is listed");
                    }
                }),
                A(JwtSuite, "AllowedAlgorithmsReject", "A token whose alg is not in AllowedAlgorithms is rejected", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"));
                        JwtAuthSettings s = HsSettings();
                        s.AllowedAlgorithms = new List<string> { "RS256" };
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, s).ConfigureAwait(false);
                        Check.False(o.Success, "rejected");
                        // IdentityModel filters keys by algorithm, so the failure surfaces as an unmatched key.
                        Check.True(o.FailureReason == "Token signing algorithm is not accepted." || o.FailureReason == "Token signing key is not recognized.", "reason: " + o.FailureReason);
                        Check.False(o.Expired, "not expired");
                    }
                }),
                A(JwtSuite, "AllowedAlgorithmsAccept", "A token whose alg is listed in AllowedAlgorithms is accepted", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.AllowedAlgorithms = new List<string> { "RS256", "HS256" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a")), s).ConfigureAwait(false)).Success, "accepted");
                    }
                }),
                A(JwtSuite, "IssuerValidated", "ValidIssuers accepts a listed issuer and rejects others", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.ValidIssuers = new List<string> { "https://idp.example.com", "https://idp2.example.com" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a"), issuer: "https://idp2.example.com"), s).ConfigureAwait(false)).Success, "listed issuer");
                        AuthenticationOutcome bad = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a"), issuer: "https://evil.example.com"), s).ConfigureAwait(false);
                        Check.False(bad.Success, "other issuer rejected");
                        Check.Equal("Token issuer is not accepted.", bad.FailureReason, "reason");
                        AuthenticationOutcome none = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a")), s).ConfigureAwait(false);
                        Check.False(none.Success, "missing issuer rejected");
                    }
                }),
                A(JwtSuite, "IssuerNotValidatedWhenEmpty", "With no ValidIssuers any issuer is accepted", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a"), issuer: "https://whoever"), HsSettings()).ConfigureAwait(false)).Success, "accepted");
                    }
                }),
                A(JwtSuite, "AudienceValidated", "ValidAudiences accepts a listed audience and rejects others", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.ValidAudiences = new List<string> { "api://orders" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a"), audience: "api://orders"), s).ConfigureAwait(false)).Success, "listed audience");
                        AuthenticationOutcome bad = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a"), audience: "api://billing"), s).ConfigureAwait(false);
                        Check.False(bad.Success, "other audience rejected");
                        Check.Equal("Token audience is not accepted.", bad.FailureReason, "reason");
                        Dictionary<string, object> multi = Claims("sub", "a");
                        multi["aud"] = new List<string> { "api://billing", "api://orders" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, multi), s).ConfigureAwait(false)).Success, "one of several audiences matches");
                    }
                }),
                A(JwtSuite, "AudienceNotValidatedWhenEmpty", "With no ValidAudiences any audience is accepted", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a"), audience: "anything"), HsSettings()).ConfigureAwait(false)).Success, "accepted");
                    }
                }),
                A(JwtSuite, "ExpRequired", "A token without exp is rejected", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = HsNoTimes(Claims("sub", "alice"));
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false);
                        Check.False(o.Success, "rejected");
                        Check.False(o.Expired, "not reported as expired");
                        Check.Contains(o.FailureReason ?? "", "expiration", "reason mentions expiration");
                    }
                }),
                A(JwtSuite, "Expired", "An expired token fails with Expired=true and an invalid_token challenge", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"), expiresInSeconds: 300);
                        clock.Advance(300 + 61);
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false);
                        Check.False(o.Success, "rejected");
                        Check.True(o.Expired, "expired flag");
                        Check.Equal("Token has expired.", o.FailureReason, "reason");
                        Check.Equal("Bearer error=\"invalid_token\", error_description=\"Token has expired.\"", o.Challenge, "challenge");
                    }
                }),
                A(JwtSuite, "ExpiredWithinSkew", "A token expired by less than ClockSkewSeconds is still accepted", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"), expiresInSeconds: 300);
                        clock.Advance(300 + 30);
                        Check.True((await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false)).Success, "within default 60s skew");
                        JwtAuthSettings strict = HsSettings();
                        strict.ClockSkewSeconds = 0;
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, strict).ConfigureAwait(false);
                        Check.True(!o.Success && o.Expired, "zero skew rejects as expired");
                    }
                }),
                A(JwtSuite, "ExpBoundary", "With zero skew a token is rejected exactly at exp and accepted one second before", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"), expiresInSeconds: 100);
                        JwtAuthSettings strict = HsSettings();
                        strict.ClockSkewSeconds = 0;
                        clock.Advance(99);
                        Check.True((await a.ValidateAsync(jwt, strict).ConfigureAwait(false)).Success, "1s before exp");
                        clock.Advance(1);
                        Check.True((await a.ValidateAsync(jwt, strict).ConfigureAwait(false)).Expired, "at exp");
                    }
                }),
                A(JwtSuite, "NotBefore", "A token used before nbf (beyond skew) is rejected as not yet valid", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"), notBeforeOffsetSeconds: 120);
                        AuthenticationOutcome o = await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false);
                        Check.False(o.Success, "rejected");
                        Check.False(o.Expired, "not expired");
                        Check.Equal("Token is not yet valid.", o.FailureReason, "reason");
                        clock.Advance(61);
                        Check.True((await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false)).Success, "accepted once within skew of nbf");
                    }
                }),
                A(JwtSuite, "NotBeforeWithinSkew", "A token whose nbf is within the skew is accepted; zero skew rejects", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"), notBeforeOffsetSeconds: 30);
                        Check.True((await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false)).Success, "within skew");
                        JwtAuthSettings strict = HsSettings();
                        strict.ClockSkewSeconds = 0;
                        Check.False((await a.ValidateAsync(jwt, strict).ConfigureAwait(false)).Success, "zero skew");
                    }
                }),
                A(JwtSuite, "LifetimeUsesInjectedClock", "Lifetime validation uses the injected clock, not the system clock", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock { Now = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        string jwt = Hs(clock.Now, Claims("sub", "alice"));
                        Check.True((await a.ValidateAsync(jwt, HsSettings()).ConfigureAwait(false)).Success, "valid at injected time though long expired in real time");
                    }
                }),
                A(JwtSuite, "RequiredClaimPresence", "A RequiredClaims value of '*' requires only presence", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.RequiredClaims = new Dictionary<string, string> { ["tenant"] = "*" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "tenant", "t1")), s).ConfigureAwait(false)).Success, "present");
                        AuthenticationOutcome o = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a")), s).ConfigureAwait(false);
                        Check.False(o.Success, "missing");
                        Check.Equal("Required claim 'tenant' is missing.", o.FailureReason, "reason");
                        Check.Equal("Bearer error=\"insufficient_scope\"", o.Challenge, "insufficient_scope challenge");
                        Check.False(o.Expired, "not expired");
                    }
                }),
                A(JwtSuite, "RequiredClaimExact", "A RequiredClaims value must equal a claim value", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.RequiredClaims = new Dictionary<string, string> { ["role"] = "admin" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "role", "admin")), s).ConfigureAwait(false)).Success, "equal");
                        AuthenticationOutcome o = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "role", "Admin")), s).ConfigureAwait(false);
                        Check.False(o.Success, "case differs");
                        Check.Equal("Required claim 'role' does not have the expected value.", o.FailureReason, "reason");
                        Check.Equal("Bearer error=\"insufficient_scope\"", o.Challenge, "challenge");
                        Check.False((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "role", "administrator")), s).ConfigureAwait(false)).Success, "no substring match");
                    }
                }),
                A(JwtSuite, "RequiredClaimSpaceSeparated", "A required value matches one entry of a space-separated scope claim", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.RequiredClaims = new Dictionary<string, string> { ["scope"] = "orders:write" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "scope", "orders:read orders:write profile")), s).ConfigureAwait(false)).Success, "in scope list");
                        Check.False((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "scope", "orders:read profile")), s).ConfigureAwait(false)).Success, "absent from scope list");
                        Check.False((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "scope", "orders:writer")), s).ConfigureAwait(false)).Success, "not a prefix match");
                    }
                }),
                A(JwtSuite, "RequiredClaimMultiValued", "A required value matches any value of a multi-valued claim", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.RequiredClaims = new Dictionary<string, string> { ["roles"] = "editor" };
                        Dictionary<string, object> claims = Claims("sub", "a");
                        claims["roles"] = new List<string> { "viewer", "editor" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, claims), s).ConfigureAwait(false)).Success, "array member");
                    }
                }),
                A(JwtSuite, "RequiredClaimsAll", "All required claims must be satisfied and blank keys are ignored", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.RequiredClaims = new Dictionary<string, string> { ["tenant"] = "*", ["role"] = "admin", [" "] = "x" };
                        Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "tenant", "t", "role", "admin")), s).ConfigureAwait(false)).Success, "all satisfied");
                        Check.False((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "tenant", "t")), s).ConfigureAwait(false)).Success, "one missing");
                    }
                }),
                A(JwtSuite, "IdentityClaim", "IdentityClaim selects the claim that becomes the identity", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        JwtAuthSettings s = HsSettings();
                        s.IdentityClaim = "email";
                        AuthenticationOutcome o = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a", "email", "a@example.com")), s).ConfigureAwait(false);
                        Check.Equal("a@example.com", o.Identity, "identity");
                        s.IdentityClaim = "missing";
                        AuthenticationOutcome o2 = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a")), s).ConfigureAwait(false);
                        Check.True(o2.Success, "success without identity claim");
                        Check.True(o2.Identity == null, "identity null when claim absent");
                    }
                }),
                A(JwtSuite, "ClaimsDictionary", "Claims include standard and custom claims; multi-valued claims are comma-joined", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        Dictionary<string, object> claims = Claims("sub", "alice", "tenant", "t-9");
                        claims["roles"] = new List<string> { "a", "b", "c" };
                        AuthenticationOutcome o = await a.ValidateAsync(Hs(clock.Now, claims, issuer: "https://idp"), HsSettings()).ConfigureAwait(false);
                        Check.True(o.Success, "success");
                        Check.Equal("t-9", o.Claims!["tenant"], "custom claim");
                        Check.Equal("a,b,c", o.Claims["roles"], "multi-valued joined");
                        Check.Equal("https://idp", o.Claims["iss"], "issuer claim");
                        Check.True(o.Claims.ContainsKey("exp"), "exp claim present");
                        Check.False(o.Claims.ContainsKey("Tenant"), "claim names are case-sensitive");
                    }
                }),
                A(JwtSuite, "Rs256Jwks", "An RS256 token validates against a JWKS document", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", rsa)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            string jwt = Rs(clock.Now, rsa, "k1", Claims("sub", "svc"));
                            AuthenticationOutcome o = await a.ValidateAsync(jwt, JwksSettings()).ConfigureAwait(false);
                            Check.True(o.Success, "success: " + o.FailureReason);
                            Check.Equal("svc", o.Identity, "identity");
                            Check.Equal(1, fake.Calls, "one fetch");
                            Check.Equal(JwksUrl, fake.LastUrl, "url fetched");
                        }
                    }
                }),
                A(JwtSuite, "Rs256WrongKey", "An RS256 token signed by a key not in the JWKS is rejected", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA published = RSA.Create(2048))
                    using (RSA attacker = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", published)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            string jwt = Rs(clock.Now, attacker, "k1", Claims("sub", "svc"));
                            AuthenticationOutcome o = await a.ValidateAsync(jwt, JwksSettings()).ConfigureAwait(false);
                            Check.False(o.Success, "rejected");
                            Check.Equal("Token signature is not valid.", o.FailureReason, "reason");
                        }
                    }
                }),
                A(JwtSuite, "JwksCached", "The JWKS is fetched once and cached until JwksRefreshSeconds elapse", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", rsa)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            JwtAuthSettings s = JwksSettings();
                            s.JwksRefreshSeconds = 600;
                            string jwt = Rs(clock.Now, rsa, "k1", Claims("sub", "svc"), expiresInSeconds: 7200);
                            for (int i = 0; i < 5; i++) Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "valid " + i);
                            Check.Equal(1, fake.Calls, "cached");
                            clock.Advance(599);
                            await a.ValidateAsync(jwt, s).ConfigureAwait(false);
                            Check.Equal(1, fake.Calls, "still cached just before refresh");
                            clock.Advance(2);
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "valid after refresh");
                            Check.Equal(2, fake.Calls, "refreshed after JwksRefreshSeconds");
                        }
                    }
                }),
                A(JwtSuite, "JwksCachePerUrl", "JWKS documents are cached per URL", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", rsa)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            string jwt = Rs(clock.Now, rsa, "k1", Claims("sub", "svc"));
                            await a.ValidateAsync(jwt, JwksSettings()).ConfigureAwait(false);
                            JwtAuthSettings other = JwksSettings();
                            other.JwksUrl = "https://other.example.com/jwks";
                            Check.True((await a.ValidateAsync(jwt, other).ConfigureAwait(false)).Success, "second url valid");
                            Check.Equal(2, fake.Calls, "one fetch per url");
                            Check.Equal("https://other.example.com/jwks", fake.LastUrl, "second url fetched");
                        }
                    }
                }),
                A(JwtSuite, "UnknownKidRefreshes", "A token with an unknown kid triggers one early JWKS refresh", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA k1 = RSA.Create(2048))
                    using (RSA k2 = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", k1)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            JwtAuthSettings s = JwksSettings();
                            Check.True((await a.ValidateAsync(Rs(clock.Now, k1, "k1", Claims("sub", "a"), expiresInSeconds: 7200), s).ConfigureAwait(false)).Success, "k1 valid");
                            Check.Equal(1, fake.Calls, "initial fetch");

                            // The identity provider rotates in k2.
                            fake.Json = Jwks(new KeyPair("k1", k1), new KeyPair("k2", k2));
                            clock.Advance(31);
                            string t2 = Rs(clock.Now, k2, "k2", Claims("sub", "b"));
                            AuthenticationOutcome o = await a.ValidateAsync(t2, s).ConfigureAwait(false);
                            Check.True(o.Success, "k2 accepted after early refresh: " + o.FailureReason);
                            Check.Equal(2, fake.Calls, "exactly one refresh");
                            Check.True((await a.ValidateAsync(t2, s).ConfigureAwait(false)).Success, "k2 still valid");
                            Check.Equal(2, fake.Calls, "no further fetch once known");
                        }
                    }
                }),
                A(JwtSuite, "UnknownKidRateLimited", "Unknown-kid refreshes happen at most once every 30 seconds", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA k1 = RSA.Create(2048))
                    using (RSA k9 = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", k1)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            JwtAuthSettings s = JwksSettings();
                            await a.ValidateAsync(Rs(clock.Now, k1, "k1", Claims("sub", "a")), s).ConfigureAwait(false);
                            Check.Equal(1, fake.Calls, "initial fetch");

                            string bogus = Rs(clock.Now, k9, "k9", Claims("sub", "x"), expiresInSeconds: 7200);
                            AuthenticationOutcome first = await a.ValidateAsync(bogus, s).ConfigureAwait(false);
                            Check.False(first.Success, "unknown kid rejected");
                            Check.Equal(1, fake.Calls, "no refresh within 30s of the last fetch");

                            clock.Advance(31);
                            await a.ValidateAsync(bogus, s).ConfigureAwait(false);
                            Check.Equal(2, fake.Calls, "refresh allowed after 30s");
                            for (int i = 0; i < 5; i++) await a.ValidateAsync(bogus, s).ConfigureAwait(false);
                            clock.Advance(29);
                            await a.ValidateAsync(bogus, s).ConfigureAwait(false);
                            Check.Equal(2, fake.Calls, "repeated unknown kids do not hammer the JWKS endpoint");
                            clock.Advance(2);
                            AuthenticationOutcome later = await a.ValidateAsync(bogus, s).ConfigureAwait(false);
                            Check.Equal(3, fake.Calls, "next refresh after another 30s");
                            Check.Equal("Token signing key is not recognized.", later.FailureReason, "reason");
                        }
                    }
                }),
                A(JwtSuite, "FetchFailureKeepsKeys", "A failed refresh keeps serving the last good key set", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", rsa)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            JwtAuthSettings s = JwksSettings();
                            s.JwksRefreshSeconds = 60;
                            string jwt = Rs(clock.Now, rsa, "k1", Claims("sub", "a"), expiresInSeconds: 7200);
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "initial");
                            fake.Failure = new HttpRequestException("idp down");
                            clock.Advance(61);
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "still valid after failed refresh");
                            Check.Equal(2, fake.Calls, "refresh attempted");
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "still valid");
                            Check.Equal(2, fake.Calls, "no retry within 30s of a failed attempt");
                            fake.Failure = null;
                            clock.Advance(31);
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "valid after recovery");
                            Check.Equal(3, fake.Calls, "retried after 30s");
                        }
                    }
                }),
                A(JwtSuite, "GarbageJwksKeepsKeys", "A refresh returning invalid JSON keeps the last good key set", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", rsa)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            JwtAuthSettings s = JwksSettings();
                            s.JwksRefreshSeconds = 60;
                            string jwt = Rs(clock.Now, rsa, "k1", Claims("sub", "a"), expiresInSeconds: 7200);
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "initial");
                            fake.Json = "<html>not json</html>";
                            clock.Advance(61);
                            Check.True((await a.ValidateAsync(jwt, s).ConfigureAwait(false)).Success, "still valid");
                            Check.Equal(2, fake.Calls, "refresh attempted");
                        }
                    }
                }),
                A(JwtSuite, "FetchFailureNoKeys", "When the first JWKS fetch fails the token is rejected without throwing", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake("{}") { Failure = new HttpRequestException("down") };
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            AuthenticationOutcome o = await a.ValidateAsync(Rs(clock.Now, rsa, "k1", Claims("sub", "a")), JwksSettings()).ConfigureAwait(false);
                            Check.False(o.Success, "rejected");
                            Check.True(o.Challenge != null && o.Challenge.Contains("invalid_token"), "challenge");
                        }
                    }
                }),
                A(JwtSuite, "JwksAndSecretCombined", "JWKS and SigningKey can be configured together", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (RSA rsa = RSA.Create(2048))
                    {
                        JwksFake fake = new JwksFake(Jwks(new KeyPair("k1", rsa)));
                        using (JwtAuthenticator a = new JwtAuthenticator(fake.Fetch, clock.Func()))
                        {
                            JwtAuthSettings s = JwksSettings();
                            s.SigningKey = Secret;
                            Check.True((await a.ValidateAsync(Rs(clock.Now, rsa, "k1", Claims("sub", "a")), s).ConfigureAwait(false)).Success, "rsa via jwks");
                            Check.True((await a.ValidateAsync(Hs(clock.Now, Claims("sub", "b")), s).ConfigureAwait(false)).Success, "hmac via secret");
                        }
                    }
                }),
                A(JwtSuite, "NoKeysConfigured", "A token is rejected when neither JWKS nor SigningKey is configured", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        AuthenticationOutcome o = await a.ValidateAsync(Hs(clock.Now, Claims("sub", "a")), new JwtAuthSettings { Enabled = true }).ConfigureAwait(false);
                        Check.False(o.Success, "rejected");
                    }
                }),
                A(JwtSuite, "ChallengeQuotesSanitized", "The challenge never contains an unescaped double quote from the reason", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    using (JwtAuthenticator a = NewAuth(clock))
                    {
                        AuthenticationOutcome o = await a.ValidateAsync("x.y.z", HsSettings()).ConfigureAwait(false);
                        string inner = o.Challenge!.Substring(o.Challenge.IndexOf("error_description=\"", StringComparison.Ordinal) + 19);
                        Check.True(inner.EndsWith("\"", StringComparison.Ordinal), "closing quote");
                        Check.False(inner.Substring(0, inner.Length - 1).Contains('"'), "no inner quotes");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: JwtSuite, displayName: "v6 JWT Authentication (unit)", cases: cases);
        }

        private static JwtAuthenticator NewAuth(PolicyTestKit.ManualClock clock)
        {
            return new JwtAuthenticator((u, t) => Task.FromResult("{\"keys\":[]}"), clock.Func());
        }

        private static JwtAuthSettings HsSettings()
        {
            return new JwtAuthSettings { Enabled = true, SigningKey = Secret };
        }

        private static JwtAuthSettings JwksSettings()
        {
            return new JwtAuthSettings { Enabled = true, JwksUrl = JwksUrl };
        }

        private static RequestFacts BearerFacts(string authorization)
        {
            return PolicyTestKit.Facts(PolicyTestKit.Nvc("Authorization", authorization));
        }

        private static Dictionary<string, object> Claims(params string[] pairs)
        {
            Dictionary<string, object> ret = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < pairs.Length; i += 2) ret[pairs[i]] = pairs[i + 1];
            return ret;
        }

        private static string Hs(DateTime now, Dictionary<string, object> claims, string secret = Secret, string? issuer = null, string? audience = null, int expiresInSeconds = 3600, int notBeforeOffsetSeconds = 0)
        {
            SigningCredentials creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256);
            return Token(now, claims, creds, issuer, audience, expiresInSeconds, notBeforeOffsetSeconds);
        }

        private static string HsNoTimes(Dictionary<string, object> claims)
        {
            JsonWebTokenHandler handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
            SecurityTokenDescriptor d = new SecurityTokenDescriptor
            {
                Claims = claims,
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256)
            };
            return handler.CreateToken(d);
        }

        private static string Rs(DateTime now, RSA rsa, string kid, Dictionary<string, object> claims, int expiresInSeconds = 3600)
        {
            RsaSecurityKey key = new RsaSecurityKey(rsa) { KeyId = kid };
            return Token(now, claims, new SigningCredentials(key, SecurityAlgorithms.RsaSha256), null, null, expiresInSeconds, 0);
        }

        private static string Token(DateTime now, Dictionary<string, object> claims, SigningCredentials creds, string? issuer = null, string? audience = null, int expiresInSeconds = 3600, int notBeforeOffsetSeconds = 0)
        {
            JsonWebTokenHandler handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
            SecurityTokenDescriptor d = new SecurityTokenDescriptor
            {
                Claims = claims,
                IssuedAt = now,
                NotBefore = now.AddSeconds(notBeforeOffsetSeconds),
                Expires = now.AddSeconds(expiresInSeconds),
                Issuer = issuer,
                Audience = audience,
                SigningCredentials = creds
            };
            return handler.CreateToken(d);
        }

        private static string Jwks(params KeyPair[] keys)
        {
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>();
            foreach (KeyPair kp in keys)
            {
                RsaSecurityKey pub = new RsaSecurityKey(kp.Rsa.ExportParameters(false)) { KeyId = kp.Kid };
                JsonWebKey jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(pub);
                list.Add(new Dictionary<string, string>
                {
                    ["kty"] = jwk.Kty,
                    ["kid"] = jwk.Kid,
                    ["use"] = "sig",
                    ["alg"] = "RS256",
                    ["n"] = jwk.N,
                    ["e"] = jwk.E
                });
            }
            return JsonSerializer.Serialize(new Dictionary<string, object> { ["keys"] = list });
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private sealed class KeyPair
        {
            public string Kid { get; }

            public RSA Rsa { get; }

            public KeyPair(string kid, RSA rsa)
            {
                Kid = kid;
                Rsa = rsa;
            }
        }

        private sealed class JwksFake
        {
            public string Json { get; set; }

            public Exception? Failure { get; set; } = null;

            public int Calls { get; private set; } = 0;

            public string? LastUrl { get; private set; } = null;

            public JwksFake(string json)
            {
                Json = json;
            }

            public Task<string> Fetch(string url, CancellationToken token)
            {
                Calls++;
                LastUrl = url;
                if (Failure != null) return Task.FromException<string>(Failure);
                return Task.FromResult(Json);
            }
        }

        #endregion

        #region Credential-Cache

        /// <summary>
        /// Credential lookup cache suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor CacheSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(CacheSuite, "Defaults", "Defaults: 30s positive, 5s negative, 10,000 entries", () =>
                {
                    CachedCredentialLookup c = new CachedCredentialLookup((k, t) => Task.FromResult<Credential?>(null));
                    Check.Equal(TimeSpan.FromSeconds(30), c.PositiveTtl, "positive");
                    Check.Equal(TimeSpan.FromSeconds(5), c.NegativeTtl, "negative");
                    Check.Equal(10000, c.MaxEntries, "max");
                }),
                C(CacheSuite, "NullInnerThrows", "A null inner lookup is rejected", () =>
                {
                    Check.Throws<ArgumentNullException>(() => new CachedCredentialLookup(null!), "throws");
                }),
                A(CacheSuite, "PositiveCached", "A found credential is cached for PositiveTtl", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    f.Store["k1"] = Cred("one", "*");
                    Credential? a = await f.Cache.LookupAsync("k1", CancellationToken.None).ConfigureAwait(false);
                    Credential? b = await f.Cache.LookupAsync("k1", CancellationToken.None).ConfigureAwait(false);
                    Check.True(a != null && ReferenceEquals(a, b), "same credential");
                    Check.Equal(1, f.Calls, "inner called once");
                    f.Clock.Advance(29);
                    await f.Cache.LookupAsync("k1", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(1, f.Calls, "cached at 29s");
                    f.Clock.Advance(1);
                    await f.Cache.LookupAsync("k1", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(2, f.Calls, "refetched at 30s");
                }),
                A(CacheSuite, "NegativeCached", "A missing credential is cached for NegativeTtl", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    Check.True(await f.Cache.LookupAsync("nope", CancellationToken.None).ConfigureAwait(false) == null, "null");
                    await f.Cache.LookupAsync("nope", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(1, f.Calls, "negative cached");
                    f.Clock.Advance(4.9);
                    await f.Cache.LookupAsync("nope", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(1, f.Calls, "cached at 4.9s");
                    f.Store["nope"] = Cred("late", "*");
                    f.Clock.Advance(0.2);
                    Credential? found = await f.Cache.LookupAsync("nope", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(2, f.Calls, "refetched after 5s");
                    Check.True(found != null, "newly created credential found");
                }),
                A(CacheSuite, "CustomTtl", "Custom TTLs are honored", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    f.Cache.PositiveTtl = TimeSpan.FromSeconds(2);
                    f.Cache.NegativeTtl = TimeSpan.Zero;
                    f.Store["k"] = Cred("k", "*");
                    await f.Cache.LookupAsync("k", CancellationToken.None).ConfigureAwait(false);
                    await f.Cache.LookupAsync("missing", CancellationToken.None).ConfigureAwait(false);
                    await f.Cache.LookupAsync("missing", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(3, f.Calls, "zero negative TTL never caches misses");
                    f.Clock.Advance(2);
                    await f.Cache.LookupAsync("k", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(4, f.Calls, "positive expired at 2s");
                }),
                A(CacheSuite, "Clear", "Clear forces fresh lookups", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    f.Store["k"] = Cred("k", "*");
                    await f.Cache.LookupAsync("k", CancellationToken.None).ConfigureAwait(false);
                    await f.Cache.LookupAsync("x", CancellationToken.None).ConfigureAwait(false);
                    f.Cache.Clear();
                    await f.Cache.LookupAsync("k", CancellationToken.None).ConfigureAwait(false);
                    await f.Cache.LookupAsync("x", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(4, f.Calls, "both refetched");
                }),
                A(CacheSuite, "MaxEntries", "Reaching MaxEntries clears the cache before inserting", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    f.Cache.MaxEntries = 2;
                    await f.Cache.LookupAsync("a", CancellationToken.None).ConfigureAwait(false);
                    await f.Cache.LookupAsync("b", CancellationToken.None).ConfigureAwait(false);
                    await f.Cache.LookupAsync("a", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(2, f.Calls, "two entries cached");
                    await f.Cache.LookupAsync("c", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(3, f.Calls, "third key fetched");
                    await f.Cache.LookupAsync("c", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(3, f.Calls, "newest entry survives the clear");
                    await f.Cache.LookupAsync("a", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal(4, f.Calls, "older entry was evicted");
                }),
                A(CacheSuite, "EmptyKey", "Null or empty keys return null without calling the store", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    Check.True(await f.Cache.LookupAsync("", CancellationToken.None).ConfigureAwait(false) == null, "empty");
                    Check.True(await f.Cache.LookupAsync(null!, CancellationToken.None).ConfigureAwait(false) == null, "null");
                    Check.Equal(0, f.Calls, "store not called");
                }),
                A(CacheSuite, "KeysIndependent", "Different keys are cached independently", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    f.Store["a"] = Cred("A", "*");
                    f.Store["b"] = Cred("B", "*");
                    Credential? a = await f.Cache.LookupAsync("a", CancellationToken.None).ConfigureAwait(false);
                    Credential? b = await f.Cache.LookupAsync("b", CancellationToken.None).ConfigureAwait(false);
                    Check.Equal("A", a!.Name, "a");
                    Check.Equal("B", b!.Name, "b");
                    Check.Equal(2, f.Calls, "two lookups");
                }),
                A(CacheSuite, "CachedCredentialExpires", "A cached credential whose ExpiresUtc passes is not returned", async () =>
                {
                    CacheFixture f = new CacheFixture();
                    Credential c = Cred("short", "*");
                    c.ExpiresUtc = f.Clock.Now.AddSeconds(10);
                    f.Store["k"] = c;
                    Check.True(await f.Cache.LookupAsync("k", CancellationToken.None).ConfigureAwait(false) != null, "valid initially");
                    f.Clock.Advance(10);
                    Check.True(await f.Cache.LookupAsync("k", CancellationToken.None).ConfigureAwait(false) == null, "expired while cached");
                    Check.Equal(1, f.Calls, "no extra store call");
                }),
                A(CacheSuite, "TokenPassedThrough", "The cancellation token is passed to the inner lookup", async () =>
                {
                    CancellationToken seen = CancellationToken.None;
                    CachedCredentialLookup c = new CachedCredentialLookup((k, t) => { seen = t; return Task.FromResult<Credential?>(null); });
                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        await c.LookupAsync("k", cts.Token).ConfigureAwait(false);
                        Check.True(seen == cts.Token, "token passed");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: CacheSuite, displayName: "v6 Credential Lookup Cache (unit)", cases: cases);
        }

        private sealed class CacheFixture
        {
            public PolicyTestKit.ManualClock Clock { get; } = new PolicyTestKit.ManualClock();

            public Dictionary<string, Credential> Store { get; } = new Dictionary<string, Credential>();

            public int Calls { get; private set; } = 0;

            public CachedCredentialLookup Cache { get; }

            public CacheFixture()
            {
                Cache = new CachedCredentialLookup((k, t) =>
                {
                    Calls++;
                    return Task.FromResult<Credential?>(Store.TryGetValue(k, out Credential? c) ? c : null);
                }, Clock.Func());
            }
        }

        #endregion

        #region Error-Renderer

        /// <summary>
        /// Error response renderer suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RendererSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(RendererSuite, "NullErrorThrows", "Render throws for a null error", () =>
                {
                    Check.Throws<ArgumentNullException>(() => ErrorResponseRenderer.Render(null!, 0, null, null), "throws");
                }),
                C(RendererSuite, "TemplateVariablesList", "TemplateVariables lists status, error, message, description", () =>
                {
                    Check.Equal("status,error,message,description", String.Join(",", ErrorResponseRenderer.TemplateVariables), "variables");
                }),
                C(RendererSuite, "BuiltInShape", "Without templates the built-in JSON body has Error, Message, StatusCode, Context, Description", () =>
                {
                    ApiErrorResponse err = new ApiErrorResponse(ApiErrorEnum.SlowDown, null, "too many");
                    RenderedResponse r = ErrorResponseRenderer.Render(err, 0, null, null);
                    Check.Equal(429, r.StatusCode, "status from error");
                    Check.Equal("application/json", r.ContentType, "content type");
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                    {
                        JsonElement root = doc.RootElement;
                        Check.Equal("SlowDown", root.GetProperty("Error").GetString(), "Error");
                        Check.Equal(err.Message, root.GetProperty("Message").GetString(), "Message");
                        Check.Equal(429, root.GetProperty("StatusCode").GetInt32(), "StatusCode");
                        Check.Equal(JsonValueKind.Null, root.GetProperty("Context").ValueKind, "Context null");
                        Check.Equal("too many", root.GetProperty("Description").GetString(), "Description");
                    }
                }),
                C(RendererSuite, "BuiltInStatusOverride", "A non-zero statusCode overrides the error's own status", () =>
                {
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.BadRequest), 418, null, null);
                    Check.Equal(418, r.StatusCode, "status");
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                        Check.Equal(418, doc.RootElement.GetProperty("StatusCode").GetInt32(), "body status");
                }),
                C(RendererSuite, "BuiltInContext", "Context objects are serialized in the built-in body", () =>
                {
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.BadGateway, new Dictionary<string, string> { ["origin"] = "o1" }), 0, new List<ErrorResponseTemplate>(), null);
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                        Check.Equal("o1", doc.RootElement.GetProperty("Context").GetProperty("origin").GetString(), "context");
                }),
                C(RendererSuite, "DefaultSerializer", "A supplied default serializer is used when no template applies", () =>
                {
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.NotFound), 0, null, null, e => "custom:" + e.Error);
                    Check.Equal("custom:NotFound", r.Body, "body");
                    Check.Equal(404, r.StatusCode, "status");
                    Check.Equal("application/json", r.ContentType, "content type");
                }),
                C(RendererSuite, "SerializerSkippedOnStatusOverride", "With a status override the built-in body (matching the override) is used instead of the default serializer", () =>
                {
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.ServiceUnavailable), 418, null, null, e => "custom");
                    Check.Equal(418, r.StatusCode, "status");
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                        Check.Equal(418, doc.RootElement.GetProperty("StatusCode").GetInt32(), "body agrees with status");
                    RenderedResponse same = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.ServiceUnavailable), 503, null, null, e => "custom");
                    Check.Equal("custom", same.Body, "serializer used when override equals the error status");
                }),
                C(RendererSuite, "TemplateBeatsSerializer", "A matching template takes precedence over the default serializer", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(404, "text/plain", "gone") };
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.NotFound), 0, t, null, e => "custom");
                    Check.Equal("gone", r.Body, "template used");
                    Check.Equal("text/plain", r.ContentType, "template content type");
                }),
                C(RendererSuite, "TemplateSelectedByStatus", "Only a template for the rendered status applies", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(503, "text/plain", "maint") };
                    Check.Equal("maint", ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.ServiceUnavailable), 0, t, null).Body, "503 matched");
                    Check.False(ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.BadGateway), 0, t, null).Body == "maint", "502 not matched");
                    Check.Equal("maint", ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.BadGateway), 503, t, null).Body, "status override selects template");
                }),
                C(RendererSuite, "LastTemplateWins", "When several templates share a status the last one wins; null entries are skipped", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate>
                    {
                        new ErrorResponseTemplate(429, "text/plain", "first"),
                        new ErrorResponseTemplate(429, "text/plain", "second"),
                        null!
                    };
                    Check.Equal("second", ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.SlowDown), 0, t, null).Body, "last wins");
                }),
                C(RendererSuite, "ErrorVariables", "Templates expand status, error, message, and description", () =>
                {
                    ApiErrorResponse err = new ApiErrorResponse(ApiErrorEnum.Forbidden, null, "blocked by ip filter");
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(403, "text/plain", "{status}|{error}|{message}|{description}|{STATUS}") };
                    RenderedResponse r = ErrorResponseRenderer.Render(err, 0, t, null);
                    Check.Equal("403|Forbidden|" + err.Message + "|blocked by ip filter|403", r.Body, "expanded (variables case-insensitive)");
                }),
                C(RendererSuite, "RequestVariables", "Templates expand request facts variables", () =>
                {
                    RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Tenant", "acme", "Cookie", "sid=abc"), PolicyTestKit.Nvc("q", "1"));
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate>
                    {
                        new ErrorResponseTemplate(404, "text/plain", "{request_id} {method} {path} {endpoint} {origin} {identity} {client_ip} {peer_ip} {host} {scheme} {header:x-tenant} {query:q} {cookie:sid}")
                    };
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.NotFound), 0, t, f);
                    Check.Equal("req-1 GET /api/items/42 ep-1 origin-1 alice 203.0.113.7 10.0.0.1 api.example.com https acme 1 abc", r.Body, "expanded");
                }),
                C(RendererSuite, "NullFacts", "Request variables expand to empty when facts are null", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(404, "application/json", "{\"id\":\"{request_id}\",\"h\":\"{header:x}\",\"s\":{status}}") };
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.NotFound), 0, t, null);
                    Check.Equal("{\"id\":\"\",\"h\":\"\",\"s\":404}", r.Body, "empty request vars");
                }),
                C(RendererSuite, "NullDescriptionEmpty", "A null description expands to an empty string", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(500, "text/plain", "[{description}]") };
                    Check.Equal("[]", ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.InternalError), 0, t, null).Body, "empty");
                }),
                C(RendererSuite, "UnknownVariableKept", "Unknown variables are left unchanged", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(500, "text/plain", "{nope} {status}") };
                    Check.Equal("{nope} 500", ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.InternalError), 0, t, null).Body, "kept");
                }),
                C(RendererSuite, "JsonEscapesErrorVariables", "JSON templates escape quotes, backslashes, and newlines in error variables", () =>
                {
                    ApiErrorResponse err = new ApiErrorResponse(ApiErrorEnum.BadRequest, null, "bad \"value\"\nline2\\end");
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(400, "application/json", "{\"detail\":\"{description}\"}") };
                    RenderedResponse r = ErrorResponseRenderer.Render(err, 0, t, null);
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                        Check.Equal("bad \"value\"\nline2\\end", doc.RootElement.GetProperty("detail").GetString(), "round-trips through JSON");
                    Check.False(r.Body.Contains('\n'), "no raw newline in the JSON body");
                }),
                C(RendererSuite, "JsonEscapesRequestValues", "JSON templates escape header, query, path, identity, endpoint, and origin values", () =>
                {
                    RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Evil", "a\"},\"admin\":true,\"x\":\"", "Cookie", "c=q\"uote"), PolicyTestKit.Nvc("q", "x\"y"));
                    f.Path = "/p\"ath";
                    f.Identity = "id\"entity";
                    f.EndpointId = "ep\"1";
                    f.OriginId = "o\\1";
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate>
                    {
                        new ErrorResponseTemplate(401, "application/json", "{\"h\":\"{header:x-evil}\",\"q\":\"{query:q}\",\"p\":\"{path}\",\"i\":\"{identity}\",\"e\":\"{endpoint}\",\"o\":\"{origin}\",\"c\":\"{cookie:c}\"}")
                    };
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.AuthenticationFailed), 0, t, f);
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                    {
                        JsonElement root = doc.RootElement;
                        Check.Equal("a\"},\"admin\":true,\"x\":\"", root.GetProperty("h").GetString(), "header injected text stays a string");
                        Check.False(root.TryGetProperty("admin", out _), "no injected property");
                        Check.Equal("x\"y", root.GetProperty("q").GetString(), "query");
                        Check.Equal("/p\"ath", root.GetProperty("p").GetString(), "path");
                        Check.Equal("id\"entity", root.GetProperty("i").GetString(), "identity");
                        Check.Equal("ep\"1", root.GetProperty("e").GetString(), "endpoint");
                        Check.Equal("o\\1", root.GetProperty("o").GetString(), "origin");
                        Check.Equal("q\"uote", root.GetProperty("c").GetString(), "cookie");
                    }
                    Check.Equal("/p\"ath", f.Path, "original facts not mutated");
                }),
                C(RendererSuite, "JsonContentTypeVariants", "Any content type containing 'json' (case-insensitive) is escaped", () =>
                {
                    ApiErrorResponse err = new ApiErrorResponse(ApiErrorEnum.BadRequest, null, "q\"d");
                    foreach (string ct in new[] { "application/problem+json", "APPLICATION/JSON; charset=utf-8", "text/json" })
                    {
                        List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(400, ct, "{description}") };
                        RenderedResponse r = ErrorResponseRenderer.Render(err, 0, t, null);
                        Check.False(r.Body.Contains('"'), "no raw quote for " + ct);
                        Check.Equal("q\"d", JsonSerializer.Deserialize<string>("\"" + r.Body + "\""), "valid JSON string content for " + ct);
                        Check.Equal(ct, r.ContentType, "content type kept");
                    }
                }),
                C(RendererSuite, "PlainTextNotEscaped", "Non-JSON templates insert values verbatim, including quotes and newlines", () =>
                {
                    ApiErrorResponse err = new ApiErrorResponse(ApiErrorEnum.BadRequest, null, "a \"b\"\nc");
                    RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-V", "<x>\"y\""));
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(400, "text/html", "{description}|{header:x-v}") };
                    RenderedResponse r = ErrorResponseRenderer.Render(err, 0, t, f);
                    Check.Equal("a \"b\"\nc|<x>\"y\"", r.Body, "verbatim");
                    Check.Equal("text/html", r.ContentType, "content type");
                }),
                C(RendererSuite, "TemplateStatusReported", "The rendered status equals the requested status with a template", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(504, "text/plain", "slow") };
                    RenderedResponse r = ErrorResponseRenderer.Render(new ApiErrorResponse(ApiErrorEnum.GatewayTimeout), 0, t, null);
                    Check.Equal(504, r.StatusCode, "status");
                }),
                C(RendererSuite, "RenderedResponseDefaults", "RenderedResponse defaults to 500, application/json, empty body", () =>
                {
                    RenderedResponse r = new RenderedResponse();
                    Check.Equal(500, r.StatusCode, "status");
                    Check.Equal("application/json", r.ContentType, "content type");
                    Check.Equal("", r.Body, "body");
                })
            };

            return new TestSuiteDescriptor(suiteId: RendererSuite, displayName: "v6 Error Response Renderer (unit)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor C(string suite, string id, string name, Action body)
        {
            return PolicyTestKit.Case(suite, id, name, body);
        }

        private static TestCaseDescriptor A(string suite, string id, string name, Func<Task> body)
        {
            return PolicyTestKit.AsyncCase(suite, id, name, body);
        }

        #endregion
    }
}
