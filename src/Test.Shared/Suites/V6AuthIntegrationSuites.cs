namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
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
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Integration suites for v6 built-in endpoint authentication through the live proxy: API keys
    /// (static, hashed, custom header, query parameter, stripping, credential store scoping, callback
    /// chaining, identity-keyed rate limiting) and JWT bearer tokens (HS256 shared secret, RS256 via a
    /// local JWKS server, lifetime, issuer, audience, signature, required claims, forwarded claims,
    /// algorithm allow-list, combined API key + JWT). Each case boots its own harness.
    /// </summary>
    public static class V6AuthIntegrationSuites
    {
        #region Private-Members

        private const string ApiKeySuiteId = "V6Int_ApiKeyAuth";
        private const string JwtSuiteId = "V6Int_JwtAuth";
        private const string AdminToken = "sbadmin";
        private const string KeyAlpha = "static-key-alpha-0123456789";
        private const string KeyBravo = "static-key-bravo-0123456789";
        private const string HsSecret = "hs256-integration-signing-secret-0123456789abcdef";
        private const string OtherSecret = "another-hs256-secret-that-is-long-enough-0123456789";
        private const string Issuer = "https://issuer.v6.test";
        private const string Audience = "switchboard-v6-tests";

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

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

        #region Public-Members

        /// <summary>
        /// All authentication integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { ApiKeySuite(), JwtSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the API key authentication suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ApiKeySuite()
        {
            return new TestSuiteDescriptor(
                suiteId: ApiKeySuiteId,
                displayName: "v6 integration: API key authentication through the proxy",
                cases: new List<TestCaseDescriptor>
                {
                    ApiCase("ValidStaticKey", "A valid static key in x-api-key is accepted (200) and reaches the origin", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal(1, h.Origins[0].RequestCount, "origin saw the request");
                    }),

                    ApiCase("SecondStaticKey", "Any of several configured static keys is accepted", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyBravo).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    ApiCase("MissingKey", "A missing key is rejected with 401 AuthenticationFailed and no WWW-Authenticate", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "AuthenticationFailed", "error code in body");
                        Check.True(r.Header("WWW-Authenticate") == null, "no WWW-Authenticate for API key only");
                        Check.True(!String.IsNullOrEmpty(r.Header("x-sb-request-id")), "request id header on the error");
                    }),

                    ApiCase("WrongKey", "A wrong key is rejected with 401", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", "definitely-not-a-valid-key-123").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "AuthenticationFailed", "error code in body");
                    }),

                    ApiCase("KeyCaseSensitive", "Key comparison is case-sensitive (upper-cased valid key is rejected)", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha.ToUpperInvariant()).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    ApiCase("KeyPrefixRejected", "A prefix of a valid key is rejected", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha.Substring(0, KeyAlpha.Length - 1)).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    ApiCase("InactiveKey", "An inactive static key is rejected with 401 while an active one still works", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.Keys.Add(new StaticApiKey("inactive", KeyAlpha) { Active = false });
                        a.Keys.Add(new StaticApiKey("active", KeyBravo));
                    }, async h =>
                    {
                        V6Response inactive = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(401, inactive.Status, "inactive key status");
                        V6Response active = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyBravo).ConfigureAwait(false);
                        Check.Equal(200, active.Status, "active key status");
                    }),

                    ApiCase("KeySha256", "A KeySha256 entry accepts the raw key; presenting the hash itself is rejected", s =>
                    {
                        EnableApiKey(s).Keys.Add(new StaticApiKey { Name = "hashed", KeySha256 = ApiKeyAuthenticator.HashKey(KeyAlpha) });
                    }, async h =>
                    {
                        V6Response ok = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "raw key against hash");
                        V6Response hash = await Send(h, "GET", "/api/secure", null, "x-api-key", ApiKeyAuthenticator.HashKey(KeyAlpha)).ConfigureAwait(false);
                        Check.Equal(401, hash.Status, "hash presented as key");
                    }),

                    ApiCase("KeySha256Uppercase", "An upper-case hexadecimal KeySha256 is accepted", s =>
                    {
                        EnableApiKey(s).Keys.Add(new StaticApiKey { Name = "hashed", KeySha256 = ApiKeyAuthenticator.HashKey(KeyAlpha).ToUpperInvariant() });
                    }, async h =>
                    {
                        V6Response ok = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "status");
                    }),

                    ApiCase("KeySha256WinsOverKey", "When both Key and KeySha256 are set, KeySha256 is authoritative", s =>
                    {
                        EnableApiKey(s).Keys.Add(new StaticApiKey { Name = "both", Key = KeyBravo, KeySha256 = ApiKeyAuthenticator.HashKey(KeyAlpha) });
                    }, async h =>
                    {
                        V6Response hashed = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, hashed.Status, "key matching the hash");
                        V6Response plain = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyBravo).ConfigureAwait(false);
                        Check.Equal(401, plain.Status, "plain Key ignored when a hash is present");
                    }),

                    ApiCase("CustomHeaderName", "A custom HeaderName is honored and the default x-api-key is then ignored", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.HeaderName = "X-Custom-Key";
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response custom = await Send(h, "GET", "/api/secure", null, "X-Custom-Key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, custom.Status, "custom header");
                        V6Response dflt = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(401, dflt.Status, "default header ignored");
                    }),

                    ApiCase("HeaderNameCaseInsensitive", "The key header name matches case-insensitively", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "X-API-KEY", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    ApiCase("QueryParameter", "A key in the configured QueryParameter is accepted and stripped from the forwarded URL", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.QueryParameter = "api_key";
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure?a=1&api_key=" + KeyAlpha + "&b=2", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        string url = h.Origins[0].LastRequestUrl ?? "";
                        Check.False(url.Contains("api_key"), "api_key removed from forwarded URL: " + url);
                        Check.False(url.Contains(KeyAlpha), "key value not forwarded: " + url);
                        Check.Contains(url, "a=1", "other parameter a kept");
                        Check.Contains(url, "b=2", "other parameter b kept");
                    }),

                    ApiCase("QueryParameterOnlyKey", "A query string holding only the key is forwarded with no query at all", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.QueryParameter = "api_key";
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure?api_key=" + KeyAlpha, null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("/api/secure", h.Origins[0].LastRequestUrl, "forwarded URL");
                    }),

                    ApiCase("QueryNotAcceptedByDefault", "Without QueryParameter configured a key in the query string is not accepted", s =>
                    {
                        EnableApiKey(s).Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure?api_key=" + KeyAlpha, null).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    ApiCase("HeaderPrecedesQuery", "When both are present the header is used (wrong header + right query is rejected)", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.QueryParameter = "api_key";
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure?api_key=" + KeyAlpha, null, "x-api-key", "wrong-wrong-wrong-wrong").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        V6Response r2 = await Send(h, "GET", "/api/secure?api_key=wrong-value", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r2.Status, "right header + wrong query");
                    }),

                    ApiCase("StripHeaderDefault", "StripFromRequest (default true) removes the key header before the origin", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha, "X-Other", "kept").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(h.Origins[0].LastRequestHeader("x-api-key") == null, "key header stripped");
                        Check.Equal("kept", h.Origins[0].LastRequestHeader("X-Other"), "other header forwarded");
                    }),

                    ApiCase("StripCustomHeader", "StripFromRequest removes a custom key header", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.HeaderName = "X-Custom-Key";
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "X-Custom-Key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(h.Origins[0].LastRequestHeader("X-Custom-Key") == null, "custom key header stripped");
                    }),

                    ApiCase("NoStripForwardsHeaderAndQuery", "StripFromRequest false forwards the key header and query parameter", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.StripFromRequest = false;
                        a.QueryParameter = "api_key";
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "header status");
                        Check.Equal(KeyAlpha, h.Origins[0].LastRequestHeader("x-api-key"), "key header forwarded");
                        V6Response q = await Send(h, "GET", "/api/secure?api_key=" + KeyAlpha, null).ConfigureAwait(false);
                        Check.Equal(200, q.Status, "query status");
                        Check.Contains(h.Origins[0].LastRequestUrl ?? "", "api_key=" + KeyAlpha, "query parameter forwarded");
                    }),

                    ApiCase("StripAppliesOnUnauthenticatedRoutes", "With API key auth enabled, a key header sent to an unauthenticated route is also stripped", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/users", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(h.Origins[0].LastRequestHeader("x-api-key") == null, "header stripped on unauthenticated route");
                    }),

                    ApiCase("UnauthenticatedRouteNeedsNoKey", "Routes in the Unauthenticated group need no key", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    ApiCase("PostWithKey", "POST to an authenticated route with a valid key is proxied (201) with its body", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "POST", "/api/secure", "{\"x\":1}", "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(201, r.Status, "status");
                        Check.Equal("{\"x\":1}", h.Origins[0].LastRequestBody, "body forwarded");
                    }),

                    ApiCase("ParameterizedAuthenticatedRoute", "PUT /api/secure/{id} requires and accepts the key", StaticKeys(), async h =>
                    {
                        V6Response denied = await Send(h, "PUT", "/api/secure/42", "{}").ConfigureAwait(false);
                        Check.Equal(401, denied.Status, "without key");
                        V6Response ok = await Send(h, "PUT", "/api/secure/42", "{}", "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "with key");
                    }),

                    ApiCase("FailuresNeverReachOrigin", "Authentication failures never reach the origin", StaticKeys(), async h =>
                    {
                        h.Origins[0].ResetCounters();
                        for (int i = 0; i < 5; i++)
                        {
                            V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", "bad-key-" + i + "-xxxxxxxxxxxx").ConfigureAwait(false);
                            Check.Equal(401, r.Status, "attempt " + i);
                        }
                        V6Response none = await Send(h, "POST", "/api/secure", "{}").ConfigureAwait(false);
                        Check.Equal(401, none.Status, "missing key POST");
                        Check.Equal(0, h.Origins[0].RequestCount, "origin request count");
                    }),

                    ApiCase("BuiltInAuthBypassesCallback", "With InvokeCallback false a valid key suffices even without an Authorization header", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    ApiCase("AuthorizationAloneInsufficient", "With built-in API key auth, an Authorization header alone (which the callback accepts) is rejected", StaticKeys(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer anything").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    ApiCase("InvokeCallbackRequiresBoth", "InvokeCallback true also runs the callback: key + Authorization 200; key alone 401", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                        s.Endpoints[0].Authentication.InvokeCallback = true;
                    }, async h =>
                    {
                        V6Response keyOnly = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(401, keyOnly.Status, "key only");
                        V6Response both = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha, "Authorization", "Bearer anything").ConfigureAwait(false);
                        Check.Equal(200, both.Status, "key + Authorization");
                        V6Response authOnly = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer anything").ConfigureAwait(false);
                        Check.Equal(401, authOnly.Status, "Authorization only (built-in runs first)");
                    }),

                    ApiCase("CallbackWhenNoBuiltIn", "Without built-in auth the authenticated group still uses the callback", null, async h =>
                    {
                        V6Response none = await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        Check.Equal(401, none.Status, "no Authorization");
                        V6Response ok = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer anything").ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "Authorization present");
                    }),

                    ApiCase("CredentialStoreScopedToEndpoint", "A credential scoped to the endpoint id authenticates as an API key", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(h.Origins[0].LastRequestHeader("x-api-key") == null, "credential key stripped");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreWildcard", "A credential scoped to '*' authenticates on any endpoint", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "*" }, true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreNoScope", "A credential without ApiKeyEndpoints is not accepted as an API key", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string>(), true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreOtherEndpoint", "A credential scoped to a different endpoint is rejected", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "some-other-endpoint" }, true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreScopeCaseSensitive", "Endpoint scope matching is case-sensitive", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "TEST-ENDPOINT" }, true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreInactive", "An inactive scoped credential is rejected", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "*" }, false, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreExpired", "An expired scoped credential is rejected", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "*" }, true, DateTime.UtcNow.AddHours(-1)).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("CredentialStoreDisabled", "UseCredentialStore false ignores scoped credentials (static keys still work)", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "*" }, true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "credential status");
                        V6Response s2 = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, s2.Status, "static key status");
                    }, management: true, configureAfter: s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.UseCredentialStore = false;
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }),

                    ApiCase("CredentialAndStaticTogether", "Static keys and scoped credentials are both accepted on the same endpoint", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        V6Response c = await Send(h, "GET", "/api/secure", null, "x-api-key", token).ConfigureAwait(false);
                        Check.Equal(200, c.Status, "credential");
                        V6Response k = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, k.Status, "static key");
                    }, management: true, configureAfter: s => EnableApiKey(s).Keys.Add(new StaticApiKey("alpha", KeyAlpha))),

                    ApiCase("CredentialViaQueryParameter", "A scoped credential token is accepted via the query parameter", null, async h =>
                    {
                        string token = await CreateCredentialAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        V6Response r = await Send(h, "GET", "/api/secure?key=" + Uri.EscapeDataString(token), null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.False((h.Origins[0].LastRequestUrl ?? "").Contains("key="), "query key stripped");
                    }, management: true, configureAfter: s => EnableApiKey(s).QueryParameter = "key"),

                    ApiCase("ScopedCredentialRejectedByManagement", "A credential scoped as an API key cannot call the management API (401); an unscoped one can", null, async h =>
                    {
                        string scoped = await CreateCredentialAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        V6Response denied = await Send(h, "GET", "/_sb/v1.0/origins", null, "Authorization", "Bearer " + scoped).ConfigureAwait(false);
                        Check.Equal(401, denied.Status, "scoped credential on management API");
                        Check.True(denied.Body.Contains("gateway API key"), "401 explains the credential is gateway-only: " + denied.Body);
                        string wildcard = await CreateCredentialAsync(h, new List<string> { "*" }, true, null).ConfigureAwait(false);
                        V6Response deniedStar = await Send(h, "GET", "/_sb/v1.0/origins", null, "Authorization", "Bearer " + wildcard).ConfigureAwait(false);
                        Check.Equal(401, deniedStar.Status, "wildcard-scoped credential on management API");
                        string plain = await CreateCredentialAsync(h, new List<string>(), true, null).ConfigureAwait(false);
                        V6Response ok = await Send(h, "GET", "/_sb/v1.0/origins", null, "Authorization", "Bearer " + plain).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "unscoped credential on management API");
                        V6Response gw = await Send(h, "GET", "/api/secure", null, "x-api-key", scoped).ConfigureAwait(false);
                        Check.Equal(200, gw.Status, "scoped credential still works on the gateway");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("ManagementUnauthorizedReasons", "Management 401 responses say why: missing header, wrong scheme, unknown token", null, async h =>
                    {
                        V6Response none = await Send(h, "GET", "/_sb/v1.0/origins", null).ConfigureAwait(false);
                        Check.Equal(401, none.Status, "no header");
                        Check.True(none.Body.Contains("No Authorization header"), "missing header reason: " + none.Body);
                        V6Response basic = await Send(h, "GET", "/_sb/v1.0/origins", null, "Authorization", "Basic YTpi").ConfigureAwait(false);
                        Check.Equal(401, basic.Status, "basic scheme");
                        Check.True(basic.Body.Contains("Bearer scheme"), "scheme reason: " + basic.Body);
                        V6Response wrong = await Send(h, "GET", "/_sb/v1.0/origins", null, "Authorization", "Bearer not-a-real-token").ConfigureAwait(false);
                        Check.Equal(401, wrong.Status, "unknown token");
                        Check.True(wrong.Body.Contains("not recognized"), "unknown token reason: " + wrong.Body);
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("DeactivateCredentialImmediate", "Deactivating a credential via the management API rejects the very next proxied request", null, async h =>
                    {
                        CredentialInfo info = await CreateCredentialInfoAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "before (now cached)");
                        await UpdateCredentialAsync(h, info, false, new List<string> { "test-endpoint" }).ConfigureAwait(false);
                        Check.Equal(401, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "after deactivation");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("RescopeCredentialImmediate", "Removing the endpoint from ApiKeyEndpoints rejects the very next proxied request", null, async h =>
                    {
                        CredentialInfo info = await CreateCredentialInfoAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "before (now cached)");
                        await UpdateCredentialAsync(h, info, true, new List<string> { "another-endpoint" }).ConfigureAwait(false);
                        Check.Equal(401, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "after rescoping");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("GrantScopeImmediate", "Adding the endpoint to an unscoped credential is accepted on the very next request", null, async h =>
                    {
                        CredentialInfo info = await CreateCredentialInfoAsync(h, new List<string>(), true, null).ConfigureAwait(false);
                        Check.Equal(401, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "before (cached as unscoped)");
                        await UpdateCredentialAsync(h, info, true, new List<string> { "test-endpoint" }).ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "after granting scope");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("DeleteCredentialImmediate", "Deleting a credential via the management API rejects the very next proxied request", null, async h =>
                    {
                        CredentialInfo info = await CreateCredentialInfoAsync(h, new List<string> { "*" }, true, null).ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "before (now cached)");
                        V6Response d = await Send(h, "DELETE", "/_sb/v1.0/credentials/" + info.Guid, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                        Check.Equal(204, d.Status, "delete");
                        Check.Equal(401, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "after delete");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("RegenerateCredentialImmediate", "Regenerating a credential's token rejects the old token and accepts the new one immediately", null, async h =>
                    {
                        CredentialInfo info = await CreateCredentialInfoAsync(h, new List<string> { "test-endpoint" }, true, null).ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "before (now cached)");
                        V6Response r = await Send(h, "POST", "/_sb/v1.0/credentials/" + info.Guid + "/regenerate", null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "regenerate");
                        string newToken = JsonSerializer.Deserialize<Credential>(r.Body, _Json)!.BearerToken;
                        Check.True(newToken != info.Token, "token changed");
                        Check.Equal(401, (await Send(h, "GET", "/api/secure", null, "x-api-key", info.Token).ConfigureAwait(false)).Status, "old token");
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "x-api-key", newToken).ConfigureAwait(false)).Status, "new token");
                    }, management: true, configureAfter: s => EnableApiKey(s)),

                    ApiCase("RateLimitByApiKeyIdentity", "Rate limiting keyed on AuthIdentity counts each static key separately", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                        a.Keys.Add(new StaticApiKey("bravo", KeyBravo));
                        s.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 2, WindowSeconds = 3600, KeySource = RequestKeySourceEnum.AuthIdentity };
                    }, async h =>
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            V6Response ok = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                            Check.Equal(200, ok.Status, "alpha request " + (i + 1));
                        }
                        V6Response limited = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(429, limited.Status, "alpha third request");
                        V6Response other = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyBravo).ConfigureAwait(false);
                        Check.Equal(200, other.Status, "bravo has its own bucket");
                    }),

                    ApiCase("RateLimitNotChargedForAuthFailures", "Failed authentication does not consume the identity's rate-limit budget", s =>
                    {
                        ApiKeyAuthSettings a = EnableApiKey(s);
                        a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                        s.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 3600, KeySource = RequestKeySourceEnum.AuthIdentity };
                    }, async h =>
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            V6Response bad = await Send(h, "GET", "/api/secure", null, "x-api-key", "wrong-key-xxxxxxxxxxxxxx").ConfigureAwait(false);
                            Check.Equal(401, bad.Status, "bad key " + i);
                        }
                        V6Response ok = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "first valid request");
                    })
                });
        }

        /// <summary>
        /// Build the JWT authentication suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor JwtSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: JwtSuiteId,
                displayName: "v6 integration: JWT authentication through the proxy",
                cases: new List<TestCaseDescriptor>
                {
                    JwtCase("ValidHs256", "A valid HS256 token is accepted (200)", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("BearerSchemeCaseInsensitive", "The Bearer scheme is matched case-insensitively", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("MissingToken", "A missing token is rejected with 401 and WWW-Authenticate: Bearer", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Equal("Bearer", r.Header("WWW-Authenticate"), "challenge");
                        Check.Contains(r.Body, "AuthenticationFailed", "error code");
                    }),

                    JwtCase("NonBearerScheme", "A non-Bearer Authorization scheme is treated as a missing token", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Basic dXNlcjpwYXNz").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Equal("Bearer", r.Header("WWW-Authenticate"), "challenge");
                    }),

                    JwtCase("EmptyBearer", "An empty Bearer token is treated as missing", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer ").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "Bearer", "challenge");
                    }),

                    JwtCase("ExpiredToken", "An expired token is rejected with 401 TokenExpired and an invalid_token challenge", Hs(), async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(-30), null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "TokenExpired", "error code");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "Bearer", "challenge scheme");
                    }),

                    JwtCase("ExpiredWithinSkew", "A token expired 20s ago is still accepted under the default 60s clock skew", Hs(), async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddSeconds(-20), DateTime.UtcNow.AddMinutes(-5), null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("ExpiredZeroSkew", "With ClockSkewSeconds 0 a token expired 20s ago is rejected as TokenExpired", s =>
                    {
                        EnableJwt(s).ClockSkewSeconds = 0;
                    }, async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddSeconds(-20), DateTime.UtcNow.AddMinutes(-5), null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "TokenExpired", "error code");
                    }),

                    JwtCase("NotYetValid", "A token whose nbf is far in the future is rejected (AuthenticationFailed, not TokenExpired)", Hs(), async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddHours(2), DateTime.UtcNow.AddHours(1), null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "AuthenticationFailed", "error code");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                    }),

                    JwtCase("NoExpiration", "A token without exp is rejected", Hs(), async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), null, null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwtCase("WrongSignature", "A token signed with a different secret is rejected with invalid_token", Hs(), async h =>
                    {
                        string token = CreateToken(HsCredentials(OtherSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                        Check.Contains(r.Body, "AuthenticationFailed", "error code");
                    }),

                    JwtCase("TamperedPayload", "A token whose payload was altered after signing is rejected", Hs(), async h =>
                    {
                        string token = HsToken("alice");
                        string[] parts = token.Split('.');
                        string forged = Base64UrlEncoder.Encode("{\"sub\":\"mallory\",\"exp\":" + DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() + "}");
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + parts[0] + "." + forged + "." + parts[2]).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwtCase("UnsignedToken", "An unsigned (alg none) token is rejected", Hs(), async h =>
                    {
                        string header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
                        string payload = Base64UrlEncoder.Encode("{\"sub\":\"alice\",\"exp\":" + DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() + "}");
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + header + "." + payload + ".").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwtCase("MalformedToken", "A malformed token is rejected with invalid_token", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer not.a.jwt").ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                    }),

                    JwtCase("Base64SigningKey", "A base64:-prefixed SigningKey is decoded and used", s =>
                    {
                        EnableJwt(s).SigningKey = "base64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(HsSecret));
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("IssuerAccepted", "A token from a listed issuer is accepted", s => EnableJwt(s).ValidIssuers = new List<string> { Issuer }, async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, Issuer, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("WrongIssuer", "A token from an unlisted issuer is rejected", s => EnableJwt(s).ValidIssuers = new List<string> { Issuer }, async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, "https://evil.example", null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                    }),

                    JwtCase("MissingIssuer", "A token without iss is rejected when issuers are configured", s => EnableJwt(s).ValidIssuers = new List<string> { Issuer }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwtCase("AnyIssuerWhenUnconfigured", "Without ValidIssuers any issuer is accepted", Hs(), async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, "https://whatever.example", "whoever");
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("AudienceAccepted", "A token for a listed audience is accepted", s => EnableJwt(s).ValidAudiences = new List<string> { Audience }, async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, Audience);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("WrongAudience", "A token for another audience is rejected", s => EnableJwt(s).ValidAudiences = new List<string> { Audience }, async h =>
                    {
                        string token = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, "someone-else");
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                    }),

                    JwtCase("RequiredClaimValue", "RequiredClaims accepts a matching space-separated scope and rejects others with insufficient_scope", s =>
                    {
                        EnableJwt(s).RequiredClaims = new Dictionary<string, string> { { "scope", "read" } };
                    }, async h =>
                    {
                        Dictionary<string, object> good = Claims("alice");
                        good["scope"] = "read write";
                        V6Response ok = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + CreateToken(HsCredentials(HsSecret), good, DateTime.UtcNow.AddMinutes(10), null, null, null)).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "matching scope");

                        Dictionary<string, object> bad = Claims("alice");
                        bad["scope"] = "write";
                        V6Response denied = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + CreateToken(HsCredentials(HsSecret), bad, DateTime.UtcNow.AddMinutes(10), null, null, null)).ConfigureAwait(false);
                        Check.Equal(401, denied.Status, "wrong scope");
                        Check.Contains(denied.Header("WWW-Authenticate") ?? "", "insufficient_scope", "challenge");
                    }),

                    JwtCase("RequiredClaimMissing", "A token lacking a required claim is rejected", s =>
                    {
                        EnableJwt(s).RequiredClaims = new Dictionary<string, string> { { "role", "admin" } };
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "insufficient_scope", "challenge");
                        Check.Equal(0, h.Origins[0].RequestCount, "origin untouched");
                    }),

                    JwtCase("RequiredClaimWildcard", "A '*' required claim only requires presence", s =>
                    {
                        EnableJwt(s).RequiredClaims = new Dictionary<string, string> { { "tenant", "*" } };
                    }, async h =>
                    {
                        Dictionary<string, object> c = Claims("alice");
                        c["tenant"] = "anything";
                        V6Response ok = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + CreateToken(HsCredentials(HsSecret), c, DateTime.UtcNow.AddMinutes(10), null, null, null)).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "present");
                        V6Response missing = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(401, missing.Status, "absent");
                    }),

                    JwtCase("ForwardClaims", "ForwardClaims headers reach the origin and replace client-supplied same-named headers", s =>
                    {
                        EnableJwt(s).ForwardClaims = new Dictionary<string, string> { { "sub", "X-User-Id" }, { "email", "X-User-Email" } };
                    }, async h =>
                    {
                        Dictionary<string, object> c = Claims("alice");
                        c["email"] = "alice@example.com";
                        string token = CreateToken(HsCredentials(HsSecret), c, DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token, "X-User-Id", "mallory").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("alice", h.Origins[0].LastRequestHeader("X-User-Id"), "sub forwarded and spoof replaced");
                        Check.Equal("alice@example.com", h.Origins[0].LastRequestHeader("X-User-Email"), "email forwarded");
                        Check.False(r.Body.Contains("mallory"), "spoofed value never reached the origin");
                    }),

                    JwtCase("ForwardClaimsAbsentClaimRemovesSpoof", "When the mapped claim is absent the client-supplied header is removed, not forwarded", s =>
                    {
                        EnableJwt(s).ForwardClaims = new Dictionary<string, string> { { "email", "X-User-Email" } };
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice"), "X-User-Email", "spoof@example.com").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(h.Origins[0].LastRequestHeader("X-User-Email") == null, "spoofed header removed");
                    }),

                    JwtCase("ForwardClaimsSpoofOnUnauthenticatedRoute", "Forward-claim header names are removed from requests on unauthenticated routes too", s =>
                    {
                        EnableJwt(s).ForwardClaims = new Dictionary<string, string> { { "sub", "X-User-Id" } };
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/users", null, "X-User-Id", "mallory").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.True(h.Origins[0].LastRequestHeader("X-User-Id") == null, "spoofed identity header removed");
                    }),

                    JwtCase("AuthorizationForwarded", "The Authorization header carrying the JWT is forwarded to the origin", Hs(), async h =>
                    {
                        string token = HsToken("alice");
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("Bearer " + token, h.Origins[0].LastRequestHeader("Authorization"), "authorization forwarded");
                    }),

                    JwtCase("AllowedAlgorithmsRejectsOthers", "AllowedAlgorithms [RS256] rejects an otherwise valid HS256 token", s =>
                    {
                        EnableJwt(s).AllowedAlgorithms = new List<string> { "RS256" };
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwtCase("AllowedAlgorithmsAccepts", "AllowedAlgorithms [HS256] accepts an HS256 token", s =>
                    {
                        EnableJwt(s).AllowedAlgorithms = new List<string> { "HS256" };
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("UnauthenticatedRouteNeedsNoToken", "Routes in the Unauthenticated group need no token", Hs(), async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwtCase("FailuresNeverReachOrigin", "JWT failures never reach the origin", Hs(), async h =>
                    {
                        h.Origins[0].ResetCounters();
                        await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer garbage").ConfigureAwait(false);
                        string expired = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(-30), null, null);
                        await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + expired).ConfigureAwait(false);
                        Check.Equal(0, h.Origins[0].RequestCount, "origin request count");
                    }),

                    JwksCase("Rs256ViaJwks", "An RS256 token signed by a key published in the JWKS is accepted", async (h, jwks) =>
                    {
                        string token = CreateToken(RsCredentials(jwks, "k1"), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }),

                    JwksCase("Rs256SecondKey", "Any key in a multi-key JWKS validates its tokens", async (h, jwks) =>
                    {
                        string t1 = CreateToken(RsCredentials(jwks, "k1"), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        string t2 = CreateToken(RsCredentials(jwks, "k2"), Claims("bob"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r1 = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + t1).ConfigureAwait(false);
                        V6Response r2 = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + t2).ConfigureAwait(false);
                        Check.Equal(200, r1.Status, "k1");
                        Check.Equal(200, r2.Status, "k2");
                    }),

                    JwksCase("JwksCached", "The key set is fetched once and cached across requests", async (h, jwks) =>
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            string token = CreateToken(RsCredentials(jwks, "k1"), Claims("user" + i), DateTime.UtcNow.AddMinutes(10), null, null, null);
                            V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                            Check.Equal(200, r.Status, "request " + i);
                        }
                        Check.Equal(1, jwks.RequestCount, "JWKS fetch count");
                    }),

                    JwksCase("Rs256UnpublishedKey", "An RS256 token signed by an unpublished key is rejected", async (h, jwks) =>
                    {
                        jwks.AddKey("rogue", false);
                        string token = CreateToken(RsCredentials(jwks, "rogue"), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Header("WWW-Authenticate") ?? "", "invalid_token", "challenge");
                    }),

                    JwksCase("Rs256ForgedKid", "A token signed by an unknown key but claiming a published kid is rejected", async (h, jwks) =>
                    {
                        using (RSA rogue = RSA.Create(2048))
                        {
                            SigningCredentials creds = new SigningCredentials(new RsaSecurityKey(rogue) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256);
                            string token = CreateToken(creds, Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                            V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                            Check.Equal(401, r.Status, "status");
                        }
                    }),

                    JwksCase("Rs256ExpiredViaJwks", "An expired RS256 token is rejected with TokenExpired", async (h, jwks) =>
                    {
                        string token = CreateToken(RsCredentials(jwks, "k1"), Claims("alice"), DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(-30), null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "TokenExpired", "error code");
                    }),

                    JwksCase("Rs256ForwardClaims", "Claims from an RS256 token are forwarded to the origin", async (h, jwks) =>
                    {
                        Dictionary<string, object> c = Claims("carol");
                        c["tenant"] = "acme";
                        string token = CreateToken(RsCredentials(jwks, "k1"), c, DateTime.UtcNow.AddMinutes(10), null, Issuer, Audience);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token, "X-Tenant", "spoofed").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("carol", h.Origins[0].LastRequestHeader("X-User-Id"), "sub forwarded");
                        Check.Equal("acme", h.Origins[0].LastRequestHeader("X-Tenant"), "tenant forwarded, spoof replaced");
                    }, j =>
                    {
                        j.ValidIssuers = new List<string> { Issuer };
                        j.ValidAudiences = new List<string> { Audience };
                        j.ForwardClaims = new Dictionary<string, string> { { "sub", "X-User-Id" }, { "tenant", "X-Tenant" } };
                    }),

                    JwksCase("HsTokenAgainstJwksOnly", "An HS256 token is rejected when only a JWKS is configured", async (h, jwks) =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwksCase("JwksErrorStatus", "A JWKS endpoint returning 500 yields no keys and the token is rejected", async (h, jwks) =>
                    {
                        jwks.StatusCode = 500;
                        string token = CreateToken(RsCredentials(jwks, "k1"), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                    }),

                    JwtCase("JwksUnreachable", "An unreachable JwksUrl rejects tokens with 401 rather than failing the request", s =>
                    {
                        JwtAuthSettings j = EnableJwt(s);
                        j.SigningKey = null;
                        j.JwksUrl = "http://127.0.0.1:" + TestPorts.Next() + "/jwks.json";
                    }, async h =>
                    {
                        using (RSA rsa = RSA.Create(2048))
                        {
                            SigningCredentials creds = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256);
                            string token = CreateToken(creds, Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                            V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + token).ConfigureAwait(false);
                            Check.Equal(401, r.Status, "status");
                        }
                    }),

                    JwksCase("JwksAndSecretBoth", "With both SigningKey and JwksUrl, HS256 and RS256 tokens are both accepted", async (h, jwks) =>
                    {
                        V6Response hs = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, hs.Status, "HS256");
                        string rs = CreateToken(RsCredentials(jwks, "k1"), Claims("alice"), DateTime.UtcNow.AddMinutes(10), null, null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + rs).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "RS256");
                    }, j => j.SigningKey = HsSecret),

                    JwtCase("ApiKeyOrJwt", "With ApiKey and Jwt both enabled either credential works and neither yields 401 Bearer", s =>
                    {
                        EnableJwt(s);
                        EnableApiKey(s).Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        V6Response key = await Send(h, "GET", "/api/secure", null, "x-api-key", KeyAlpha).ConfigureAwait(false);
                        Check.Equal(200, key.Status, "API key only");
                        V6Response jwt = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, jwt.Status, "JWT only");
                        V6Response wrongKeyGoodJwt = await Send(h, "GET", "/api/secure", null, "x-api-key", "wrong-wrong-wrong-wrong", "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, wrongKeyGoodJwt.Status, "wrong key, good JWT");
                        V6Response neither = await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        Check.Equal(401, neither.Status, "neither");
                        Check.Equal("Bearer", neither.Header("WWW-Authenticate"), "Bearer challenge when JWT is enabled");
                    }),

                    JwtCase("ApiKeyAndJwtBothBad", "With both enabled, a wrong key and an expired JWT yields TokenExpired", s =>
                    {
                        EnableJwt(s);
                        EnableApiKey(s).Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                    }, async h =>
                    {
                        string expired = CreateToken(HsCredentials(HsSecret), Claims("alice"), DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(-30), null, null);
                        V6Response r = await Send(h, "GET", "/api/secure", null, "x-api-key", "wrong-wrong-wrong-wrong", "Authorization", "Bearer " + expired).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "status");
                        Check.Contains(r.Body, "TokenExpired", "error code");
                    }),

                    JwtCase("JwtWithInvokeCallback", "JWT + InvokeCallback: the Bearer header also satisfies the harness callback", s =>
                    {
                        EnableJwt(s);
                        s.Endpoints[0].Authentication.InvokeCallback = true;
                    }, async h =>
                    {
                        V6Response r = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + HsToken("alice")).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        V6Response bad = await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer garbage").ConfigureAwait(false);
                        Check.Equal(401, bad.Status, "invalid token fails before the callback");
                    }),

                    JwtCase("RateLimitByJwtIdentity", "Rate limiting keyed on AuthIdentity uses the JWT IdentityClaim", s =>
                    {
                        EnableJwt(s).IdentityClaim = "uid";
                        s.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 3600, KeySource = RequestKeySourceEnum.AuthIdentity };
                    }, async h =>
                    {
                        Dictionary<string, object> a = Claims("same-sub");
                        a["uid"] = "user-a";
                        Dictionary<string, object> b = Claims("same-sub");
                        b["uid"] = "user-b";
                        string ta = CreateToken(HsCredentials(HsSecret), a, DateTime.UtcNow.AddMinutes(10), null, null, null);
                        string tb = CreateToken(HsCredentials(HsSecret), b, DateTime.UtcNow.AddMinutes(10), null, null, null);
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + ta).ConfigureAwait(false)).Status, "user-a first");
                        Check.Equal(429, (await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + ta).ConfigureAwait(false)).Status, "user-a second");
                        Check.Equal(200, (await Send(h, "GET", "/api/secure", null, "Authorization", "Bearer " + tb).ConfigureAwait(false)).Status, "user-b first (separate bucket despite equal sub)");
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor ApiCase(
            string caseId,
            string displayName,
            Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, Task> body,
            bool management = false,
            Action<SwitchboardSettings>? configureAfter = null)
        {
            return new TestCaseDescriptor(
                suiteId: ApiKeySuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: ct => RunAsync(s =>
                {
                    configure?.Invoke(s);
                    configureAfter?.Invoke(s);
                }, body, management, ct));
        }

        private static TestCaseDescriptor JwtCase(string caseId, string displayName, Action<SwitchboardSettings> configure, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: JwtSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: ct => RunAsync(configure, body, false, ct));
        }

        private static TestCaseDescriptor JwksCase(string caseId, string displayName, Func<ProxyHarness, V6JwksServer, Task> body, Action<JwtAuthSettings>? tweak = null)
        {
            return new TestCaseDescriptor(
                suiteId: JwtSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    V6JwksServer jwks = new V6JwksServer("k1", "k2");
                    try
                    {
                        jwks.Start();
                        await RunAsync(s =>
                        {
                            JwtAuthSettings j = EnableJwt(s);
                            j.SigningKey = null;
                            j.JwksUrl = jwks.JwksUrl;
                            tweak?.Invoke(j);
                        }, h => body(h, jwks), false, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        jwks.Dispose();
                    }
                });
        }

        private static async Task RunAsync(Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body, bool management, CancellationToken ct)
        {
            ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: management, configure: configure);
            try
            {
                await harness.StartAsync(ct).ConfigureAwait(false);
                await body(harness).ConfigureAwait(false);
            }
            finally
            {
                harness.Dispose();
            }
        }

        private static Action<SwitchboardSettings> StaticKeys()
        {
            return s =>
            {
                ApiKeyAuthSettings a = EnableApiKey(s);
                a.Keys.Add(new StaticApiKey("alpha", KeyAlpha));
                a.Keys.Add(new StaticApiKey("bravo", KeyBravo));
            };
        }

        private static Action<SwitchboardSettings> Hs()
        {
            return s => EnableJwt(s);
        }

        private static ApiKeyAuthSettings EnableApiKey(SwitchboardSettings s)
        {
            ApiKeyAuthSettings a = s.Endpoints[0].Authentication.ApiKey;
            a.Enabled = true;
            return a;
        }

        private static JwtAuthSettings EnableJwt(SwitchboardSettings s)
        {
            JwtAuthSettings j = s.Endpoints[0].Authentication.Jwt;
            j.Enabled = true;
            if (j.SigningKey == null && j.JwksUrl == null) j.SigningKey = HsSecret;
            return j;
        }

        private static Dictionary<string, object> Claims(string sub)
        {
            return new Dictionary<string, object> { { "sub", sub } };
        }

        private static SigningCredentials HsCredentials(string secret)
        {
            return new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256);
        }

        private static SigningCredentials RsCredentials(V6JwksServer jwks, string kid)
        {
            return new SigningCredentials(new RsaSecurityKey(jwks.GetKey(kid)) { KeyId = kid }, SecurityAlgorithms.RsaSha256);
        }

        private static string HsToken(string sub)
        {
            return CreateToken(HsCredentials(HsSecret), Claims(sub), DateTime.UtcNow.AddMinutes(10), null, null, null);
        }

        private static string CreateToken(
            SigningCredentials credentials,
            Dictionary<string, object> claims,
            DateTime? expires,
            DateTime? notBefore,
            string? issuer,
            string? audience)
        {
            JsonWebTokenHandler handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
            SecurityTokenDescriptor descriptor = new SecurityTokenDescriptor
            {
                Claims = claims,
                SigningCredentials = credentials,
                Expires = expires,
                NotBefore = notBefore,
                Issuer = issuer,
                Audience = audience
            };
            return handler.CreateToken(descriptor);
        }

        private static async Task<string> CreateCredentialAsync(ProxyHarness h, List<string> scopes, bool active, DateTime? expiresUtc)
        {
            CredentialInfo info = await CreateCredentialInfoAsync(h, scopes, active, expiresUtc).ConfigureAwait(false);
            return info.Token;
        }

        private static async Task<CredentialInfo> CreateCredentialInfoAsync(ProxyHarness h, List<string> scopes, bool active, DateTime? expiresUtc)
        {
            string username = "apikey-user-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            V6Response user = await Send(h, "POST", "/_sb/v1.0/users",
                JsonSerializer.Serialize(new { Username = username, Email = username + "@example.com", FirstName = "Api", LastName = "Key", Active = true, IsAdmin = false }),
                "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
            Check.Equal(201, user.Status, "create user: " + user.Body);
            UserRef? u = JsonSerializer.Deserialize<UserRef>(user.Body, _Json);

            string payload = JsonSerializer.Serialize(new
            {
                UserGUID = u!.GUID,
                Name = "api-key-credential",
                Active = active,
                ExpiresUtc = expiresUtc,
                ApiKeyEndpoints = scopes
            });
            V6Response created = await Send(h, "POST", "/_sb/v1.0/credentials", payload, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
            Check.Equal(201, created.Status, "create credential: " + created.Body);
            Credential? c = JsonSerializer.Deserialize<Credential>(created.Body, _Json);
            Check.True(c != null && !String.IsNullOrEmpty(c.BearerToken), "credential token returned");
            Check.Equal(scopes.Count, c!.ApiKeyEndpoints.Count, "scopes round-tripped");
            return new CredentialInfo { Token = c.BearerToken, Guid = c.GUID.ToString(), UserGuid = u.GUID };
        }

        private static async Task<V6Response> UpdateCredentialAsync(ProxyHarness h, CredentialInfo info, bool active, List<string> scopes)
        {
            string payload = JsonSerializer.Serialize(new
            {
                UserGUID = info.UserGuid,
                Name = "api-key-credential",
                BearerToken = info.Token,
                Active = active,
                ApiKeyEndpoints = scopes
            });
            V6Response r = await Send(h, "PUT", "/_sb/v1.0/credentials/" + info.Guid, payload, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
            Check.Equal(200, r.Status, "update credential: " + r.Body);
            return r;
        }

        private static async Task<V6Response> Send(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    V6Response ret = new V6Response();
                    ret.Status = (int)resp.StatusCode;
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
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

        private sealed class V6Response
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? v) ? v : null;
            }
        }

        private sealed class CredentialInfo
        {
            public string Token { get; set; } = "";

            public string Guid { get; set; } = "";

            public string UserGuid { get; set; } = "";
        }

        private sealed class UserRef
        {
            public string GUID { get; set; } = "";
        }

        #endregion
    }
}
