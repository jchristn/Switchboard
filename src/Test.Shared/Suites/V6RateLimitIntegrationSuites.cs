namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Integration suites for the v6 per-client rate limiter. Every case boots a real
    /// <see cref="SwitchboardDaemon"/> in front of live <see cref="OriginHost"/> backends and drives HTTP
    /// traffic through it, asserting 429 responses, the Retry-After and RateLimit-* headers, bucket
    /// partitioning per key source, refill, live policy changes, and error templates.
    /// </summary>
    public static class V6RateLimitIntegrationSuites
    {
        #region Public-Members

        /// <summary>
        /// All rate-limit integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    BasicsSuite(),
                    KeysSuite(),
                    LifecycleSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string _Basics = "V6Int_RateLimitBasics";
        private const string _Keys = "V6Int_RateLimitKeys";
        private const string _Lifecycle = "V6Int_RateLimitLifecycle";
        private const string _SecondEndpointId = "v6-rl-second";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30)
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Suites

        private static TestSuiteDescriptor BasicsSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Basics,
                displayName: "V6 Integration: rate limit basics",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Basics, "DisabledByDefault", "Rate limiting is disabled by default: many requests succeed with no RateLimit headers", 1, null,
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 25; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                Check.Equal(200, r.Status, "request " + i);
                                Check.True(r.Header("RateLimit-Limit") == null, "no RateLimit-Limit when disabled");
                                Check.True(r.Header("RateLimit-Remaining") == null, "no RateLimit-Remaining when disabled");
                                Check.True(r.Header("Retry-After") == null, "no Retry-After when disabled");
                            }
                        }),

                    IntCase(_Basics, "PermitLimitExhaustionReturns429", "PermitLimit=3 allows three requests then answers 429",
                        1, s => Limit(s, 3, 60),
                        async (h, ct) =>
                        {
                            List<int> statuses = await StatusesAsync(h, 5, "/api/users").ConfigureAwait(false);
                            Check.Equal("200,200,200,429,429", String.Join(",", statuses), "status sequence");
                        }),

                    IntCase(_Basics, "HeadersDecreaseOnAllowed", "Allowed responses carry RateLimit-Limit and a decreasing RateLimit-Remaining",
                        1, s => Limit(s, 4, 60),
                        async (h, ct) =>
                        {
                            List<int> remaining = new List<int>();
                            for (int i = 0; i < 4; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                Check.Equal(200, r.Status, "allowed " + i);
                                Check.Equal("4", r.Header("RateLimit-Limit"), "RateLimit-Limit");
                                remaining.Add(Int(r.Header("RateLimit-Remaining"), "RateLimit-Remaining"));
                                int reset = Int(r.Header("RateLimit-Reset"), "RateLimit-Reset");
                                Check.True(reset > 0 && reset <= 60, "RateLimit-Reset within window (" + reset + ")");
                            }
                            Check.Equal("3,2,1,0", String.Join(",", remaining), "remaining sequence");
                        }),

                    IntCase(_Basics, "ResetGrowsAsTokensAreSpent", "RateLimit-Reset grows as more tokens are consumed",
                        1, s => Limit(s, 4, 40),
                        async (h, ct) =>
                        {
                            Reply first = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Reply second = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Reply third = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            int a = Int(first.Header("RateLimit-Reset"), "reset 1");
                            int b = Int(second.Header("RateLimit-Reset"), "reset 2");
                            int c = Int(third.Header("RateLimit-Reset"), "reset 3");
                            Check.True(a < b && b < c, "reset increases (" + a + "," + b + "," + c + ")");
                            Check.True(c <= 40, "reset never exceeds the window to fully refill");
                        }),

                    IntCase(_Basics, "RejectionHeaders", "A 429 carries Retry-After plus RateLimit-Limit/Remaining=0/Reset",
                        1, s => Limit(s, 2, 60),
                        async (h, ct) =>
                        {
                            await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false);
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "limited");
                            int retryAfter = Int(r.Header("Retry-After"), "Retry-After");
                            Check.True(retryAfter >= 1 && retryAfter <= 30, "Retry-After within 1..30 (" + retryAfter + ")");
                            Check.Equal("2", r.Header("RateLimit-Limit"), "RateLimit-Limit");
                            Check.Equal("0", r.Header("RateLimit-Remaining"), "RateLimit-Remaining");
                            int reset = Int(r.Header("RateLimit-Reset"), "RateLimit-Reset");
                            Check.True(reset >= retryAfter, "full reset is no sooner than the next token (" + reset + " vs " + retryAfter + ")");
                        }),

                    IntCase(_Basics, "RetryAfterMatchesTokenRate", "Retry-After reflects the time to the next token (PermitLimit=1, WindowSeconds=10)",
                        1, s => Limit(s, 1, 10),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "first allowed");
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "second limited");
                            int retryAfter = Int(r.Header("Retry-After"), "Retry-After");
                            Check.True(retryAfter >= 8 && retryAfter <= 10, "Retry-After about 10s (" + retryAfter + ")");
                        }),

                    IntCase(_Basics, "IncludeHeadersFalseHidesRateLimitHeaders", "IncludeHeaders=false hides RateLimit-* on allowed and limited responses but keeps Retry-After",
                        1, s => { Limit(s, 2, 60); s.Endpoints[0].RateLimit.IncludeHeaders = false; },
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 2; i++)
                            {
                                Reply ok = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                Check.Equal(200, ok.Status, "allowed " + i);
                                Check.True(ok.Header("RateLimit-Limit") == null, "no RateLimit-Limit on allowed");
                                Check.True(ok.Header("RateLimit-Remaining") == null, "no RateLimit-Remaining on allowed");
                                Check.True(ok.Header("RateLimit-Reset") == null, "no RateLimit-Reset on allowed");
                            }
                            Reply limited = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, limited.Status, "limited");
                            Check.True(limited.Header("Retry-After") != null, "Retry-After still sent");
                            Check.True(limited.Header("RateLimit-Limit") == null, "no RateLimit-Limit on 429");
                            Check.True(limited.Header("RateLimit-Remaining") == null, "no RateLimit-Remaining on 429");
                            Check.True(limited.Header("RateLimit-Reset") == null, "no RateLimit-Reset on 429");
                        }),

                    IntCase(_Basics, "BurstAbovePermitLimit", "Burst=4 with PermitLimit=1 allows four back-to-back requests and reports Limit=4",
                        1, s => { Limit(s, 1, 60); s.Endpoints[0].RateLimit.Burst = 4; },
                        async (h, ct) =>
                        {
                            Reply first = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal("4", first.Header("RateLimit-Limit"), "limit is the burst capacity");
                            Check.Equal("3", first.Header("RateLimit-Remaining"), "remaining after first");
                            List<int> rest = await StatusesAsync(h, 4, "/api/users").ConfigureAwait(false);
                            Check.Equal("200,200,200,429", String.Join(",", rest), "remaining sequence");
                        }),

                    IntCase(_Basics, "BurstBelowPermitLimit", "Burst=2 with PermitLimit=10 caps back-to-back requests at two",
                        1, s => { Limit(s, 10, 60); s.Endpoints[0].RateLimit.Burst = 2; },
                        async (h, ct) =>
                        {
                            List<int> statuses = await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false);
                            Check.Equal("200,200,429", String.Join(",", statuses), "status sequence");
                        }),

                    IntCase(_Basics, "PermitLimitZeroClampsToOne", "PermitLimit=0 is clamped to 1: exactly one request is allowed",
                        1, s => Limit(s, 0, 60),
                        async (h, ct) =>
                        {
                            Check.Equal(1, h.Settings.Endpoints[0].RateLimit.PermitLimit, "clamped value");
                            List<int> statuses = await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false);
                            Check.Equal("200,429,429", String.Join(",", statuses), "status sequence");
                        }),

                    IntCase(_Basics, "DefaultErrorBody", "The default 429 body is the SlowDown JSON error with a request id and no origin id",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "limited");
                            Check.Contains(r.Body, "SlowDown", "error name in body");
                            Check.Contains(r.Header("Content-Type") ?? "", "application/json", "JSON content type");
                            Check.True(!String.IsNullOrEmpty(r.Header("x-sb-request-id")), "request id header present");
                            Check.True(r.Header("x-sb-origin-id") == null, "no origin id on a rejected request");
                        }),

                    IntCase(_Basics, "OriginNotHitWhenLimited", "Limited requests never reach an origin",
                        2, s => Limit(s, 3, 60),
                        async (h, ct) =>
                        {
                            ResetCounters(h);
                            List<int> statuses = await StatusesAsync(h, 10, "/api/users").ConfigureAwait(false);
                            Check.Equal(3, statuses.Count(x => x == 200), "allowed count");
                            Check.Equal(7, statuses.Count(x => x == 429), "limited count");
                            Check.Equal(3, h.Origins.Sum(o => o.RequestCount), "origins saw only allowed requests");
                        }),

                    IntCase(_Basics, "ErrorTemplateApplied", "A configured 429 error template renders the rejection and Retry-After is kept",
                        1, s =>
                        {
                            Limit(s, 1, 60);
                            s.ErrorResponses = new List<ErrorResponseTemplate>
                            {
                                new ErrorResponseTemplate(429, "text/plain", "slow down {status} {error} {path}")
                            };
                        },
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "limited");
                            Check.Equal("slow down 429 SlowDown /api/users", r.Body, "templated body");
                            Check.Contains(r.Header("Content-Type") ?? "", "text/plain", "template content type");
                            Check.True(r.Header("Retry-After") != null, "Retry-After kept");
                            Check.Equal("0", r.Header("RateLimit-Remaining"), "RateLimit headers kept");
                        }),

                    IntCase(_Basics, "JsonErrorTemplateApplied", "A JSON 429 template renders with escaped variables",
                        1, s =>
                        {
                            Limit(s, 1, 60);
                            s.ErrorResponses = new List<ErrorResponseTemplate>
                            {
                                new ErrorResponseTemplate(429, "application/json", "{\"code\":{status},\"kind\":\"{error}\",\"client\":\"{header:X-Client}\"}")
                            };
                        },
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Reply r = await SendAsync(h, "GET", "/api/users", "X-Client", "a\"b").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "limited");
                            using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(r.Body))
                            {
                                Check.Equal(429, doc.RootElement.GetProperty("code").GetInt32(), "code");
                                Check.Equal("SlowDown", doc.RootElement.GetProperty("kind").GetString(), "kind");
                                Check.Equal("a\"b", doc.RootElement.GetProperty("client").GetString(), "quote in header value escaped so JSON stays valid");
                            }
                        }),

                    IntCase(_Basics, "TemplateForOtherStatusIgnored", "A template for another status leaves the 429 body as the default JSON",
                        1, s =>
                        {
                            Limit(s, 1, 60);
                            s.ErrorResponses = new List<ErrorResponseTemplate>
                            {
                                new ErrorResponseTemplate(503, "text/plain", "unavailable")
                            };
                        },
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "limited");
                            Check.Contains(r.Body, "SlowDown", "default body");
                            Check.False(r.Body.Contains("unavailable"), "503 template not used");
                        }),

                    IntCase(_Basics, "MethodsShareBucket", "GET and POST on the same endpoint draw from the same bucket",
                        1, s => Limit(s, 2, 60),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "GET allowed");
                            Check.Equal(201, (await SendWithBodyAsync(h, "POST", "/api/users", "{}").ConfigureAwait(false)).Status, "POST allowed");
                            Check.Equal(429, (await SendWithBodyAsync(h, "POST", "/api/users", "{}").ConfigureAwait(false)).Status, "POST limited");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "GET limited");
                        }),

                    IntCase(_Basics, "RoutesShareBucket", "Different routes on one endpoint share the endpoint's bucket",
                        1, s => Limit(s, 2, 60),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "users allowed");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/data").ConfigureAwait(false)).Status, "data allowed");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/headers-test").ConfigureAwait(false)).Status, "third route limited");
                        }),

                    IntCase(_Basics, "UnmatchedRequestsDoNotConsume", "Requests that match no endpoint (400) do not consume tokens",
                        1, s => Limit(s, 2, 60),
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 5; i++)
                                Check.Equal(400, (await SendAsync(h, "GET", "/no/such/route").ConfigureAwait(false)).Status, "unmatched " + i);
                            List<int> statuses = await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false);
                            Check.Equal("200,200,429", String.Join(",", statuses), "full allowance remains");
                        }),

                    IntCase(_Basics, "AuthFailuresDoNotConsume", "Requests failing built-in authentication (401) do not consume tokens",
                        1, s => { Limit(s, 2, 60); ApiKeys(s); },
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 5; i++)
                                Check.Equal(401, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "wrong").ConfigureAwait(false)).Status, "bad key " + i);
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "key-alice").ConfigureAwait(false)).Status, "first good");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "key-alice").ConfigureAwait(false)).Status, "second good");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "key-alice").ConfigureAwait(false)).Status, "third limited");
                        }),

                    IntCase(_Basics, "MaintenanceDoesNotConsume", "Requests rejected by maintenance mode do not consume tokens",
                        1, s => { Limit(s, 2, 60); s.Endpoints[0].Maintenance.Enabled = true; },
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 4; i++)
                                Check.Equal(503, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "maintenance " + i);
                            h.Settings.Endpoints[0].Maintenance.Enabled = false;
                            List<int> statuses = await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false);
                            Check.Equal("200,200,429", String.Join(",", statuses), "full allowance after maintenance");
                        }),

                    IntCase(_Basics, "LimitCheckedBeforeBodySize", "A limited request with an oversized body gets 429, not 413",
                        1, s => { Limit(s, 1, 60); s.Endpoints[0].MaxRequestBodySize = 16; },
                        async (h, ct) =>
                        {
                            Check.Equal(413, (await SendWithBodyAsync(h, "POST", "/api/users", new string('x', 64)).ConfigureAwait(false)).Status, "oversized but allowed -> 413");
                            Check.Equal(429, (await SendWithBodyAsync(h, "POST", "/api/users", new string('x', 64)).ConfigureAwait(false)).Status, "oversized and limited -> 429");
                        }),

                    IntCase(_Basics, "ConcurrentRequestsExactAllowance", "Twenty concurrent requests with PermitLimit=5 yield exactly five successes",
                        2, s => Limit(s, 5, 60),
                        async (h, ct) =>
                        {
                            ResetCounters(h);
                            List<Task<Reply>> tasks = new List<Task<Reply>>();
                            for (int i = 0; i < 20; i++) tasks.Add(SendAsync(h, "GET", "/api/users"));
                            Reply[] replies = await Task.WhenAll(tasks).ConfigureAwait(false);
                            Check.Equal(5, replies.Count(r => r.Status == 200), "allowed");
                            Check.Equal(15, replies.Count(r => r.Status == 429), "limited");
                            Check.Equal(5, h.Origins.Sum(o => o.RequestCount), "origin requests");
                        })
                });
        }

        private static TestSuiteDescriptor KeysSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Keys,
                displayName: "V6 Integration: rate limit key sources",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Keys, "ClientIpDefaultSharesAcrossHeaders", "The default ClientIp key ignores headers: different X-Client-Id values share a bucket",
                        1, s => Limit(s, 2, 60),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "b").ConfigureAwait(false)).Status, "b");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "c").ConfigureAwait(false)).Status, "c limited");
                        }),

                    IntCase(_Keys, "HeaderKeysIndependent", "Header key: two header values have independent buckets",
                        1, s => Limit(s, 2, 60, RequestKeySourceEnum.Header, "X-Client-Id"),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users", "X-Client-Id", "alpha").ConfigureAwait(false)), "alpha exhausted");
                            Reply beta = await SendAsync(h, "GET", "/api/users", "X-Client-Id", "beta").ConfigureAwait(false);
                            Check.Equal(200, beta.Status, "beta allowed");
                            Check.Equal("1", beta.Header("RateLimit-Remaining"), "beta has its own full bucket");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "alpha").ConfigureAwait(false)).Status, "alpha still limited");
                        }),

                    IntCase(_Keys, "HeaderNameCaseInsensitive", "Header key name matching is case-insensitive",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.Header, "x-client-id"),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-CLIENT-ID", "k1").ConfigureAwait(false)).Status, "first");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "k1").ConfigureAwait(false)).Status, "same key different header case");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "x-client-id", "k2").ConfigureAwait(false)).Status, "other key");
                        }),

                    IntCase(_Keys, "HeaderValuesCaseSensitive", "Header key values are case-sensitive: 'Alice' and 'alice' are separate buckets",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.Header, "X-Client-Id"),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "Alice").ConfigureAwait(false)).Status, "Alice");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "alice").ConfigureAwait(false)).Status, "alice");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "Alice").ConfigureAwait(false)).Status, "Alice again");
                        }),

                    IntCase(_Keys, "MissingHeaderFallsBackToClientIp", "Header key: requests without the header share the client-IP bucket, independent of header buckets",
                        1, s => Limit(s, 2, 60, RequestKeySourceEnum.Header, "X-Client-Id"),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "headerless requests exhaust the IP bucket");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "with-header").ConfigureAwait(false)).Status, "header bucket unaffected");
                        }),

                    IntCase(_Keys, "QueryKeysIndependent", "Query key: different parameter values have independent buckets",
                        1, s => Limit(s, 2, 60, RequestKeySourceEnum.Query, "tenant"),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users?tenant=red").ConfigureAwait(false)), "red exhausted");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users?tenant=blue").ConfigureAwait(false)).Status, "blue allowed");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users?tenant=red&x=1").ConfigureAwait(false)).Status, "red with extra params still limited");
                        }),

                    IntCase(_Keys, "MissingQueryFallsBackToClientIp", "Query key: requests without the parameter share the client-IP bucket",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.Query, "tenant"),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "no param 1");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users?other=1").ConfigureAwait(false)).Status, "no tenant param shares the IP bucket");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users?tenant=x").ConfigureAwait(false)).Status, "tenant x independent");
                        }),

                    IntCase(_Keys, "CookieKeysIndependent", "Cookie key: different cookie values have independent buckets",
                        1, s => Limit(s, 2, 60, RequestKeySourceEnum.Cookie, "session"),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users", "Cookie", "theme=dark; session=s1").ConfigureAwait(false)), "s1 exhausted");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "Cookie", "session=s2").ConfigureAwait(false)).Status, "s2 allowed");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "Cookie", "session=s1").ConfigureAwait(false)).Status, "s1 still limited");
                        }),

                    IntCase(_Keys, "MissingCookieFallsBackToClientIp", "Cookie key: a request without the named cookie uses the client-IP bucket",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.Cookie, "session"),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "Cookie", "other=1").ConfigureAwait(false)).Status, "other cookie only");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "no cookie shares the IP bucket");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "Cookie", "session=z").ConfigureAwait(false)).Status, "session cookie independent");
                        }),

                    IntCase(_Keys, "RouteParameterKeysIndependent", "RouteParameter key: different route parameter values have independent buckets",
                        1, s => Limit(s, 2, 60, RequestKeySourceEnum.RouteParameter, "userId"),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/v2/users/100").ConfigureAwait(false)), "user 100 exhausted");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/v2/users/200").ConfigureAwait(false)).Status, "user 200 allowed");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/v2/users/100").ConfigureAwait(false)).Status, "user 100 still limited");
                        }),

                    IntCase(_Keys, "RouteParameterMissingFallsBackToClientIp", "RouteParameter key: routes without that parameter share the client-IP bucket",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.RouteParameter, "userId"),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "parameterless route 1");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/data").ConfigureAwait(false)).Status, "parameterless route 2 shares the IP bucket");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/v2/users/7").ConfigureAwait(false)).Status, "parameterized route independent");
                        }),

                    IntCase(_Keys, "AuthIdentityKeysIndependent", "AuthIdentity key: two API keys (identities) have independent buckets",
                        1, s => { Limit(s, 2, 60, RequestKeySourceEnum.AuthIdentity, null); ApiKeys(s); },
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/secure", "x-api-key", "key-alice").ConfigureAwait(false)), "alice exhausted");
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/secure", "x-api-key", "key-bob").ConfigureAwait(false)), "bob has his own bucket");
                        }),

                    IntCase(_Keys, "AuthIdentitySharedByName", "AuthIdentity key: two keys with the same identity name share one bucket",
                        1, s =>
                        {
                            Limit(s, 2, 60, RequestKeySourceEnum.AuthIdentity, null);
                            ApiKeys(s);
                            s.Endpoints[0].Authentication.ApiKey.Keys.Add(new StaticApiKey("alice", "key-alice-2"));
                        },
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "key-alice").ConfigureAwait(false)).Status, "key 1");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "key-alice-2").ConfigureAwait(false)).Status, "key 2");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/secure", "x-api-key", "key-alice").ConfigureAwait(false)).Status, "shared identity limited");
                        }),

                    IntCase(_Keys, "AuthIdentityUnauthenticatedRouteUsesClientIp", "AuthIdentity key on an unauthenticated route falls back to the client IP",
                        1, s => Limit(s, 2, 60, RequestKeySourceEnum.AuthIdentity, null),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "1");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/data", "X-Client-Id", "b").ConfigureAwait(false)).Status, "2");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "c").ConfigureAwait(false)).Status, "3 limited by IP");
                        }),

                    IntCase(_Keys, "GlobalSharedAcrossClients", "Global key: one bucket shared by every client and key value",
                        1, s => Limit(s, 3, 60, RequestKeySourceEnum.Global, null),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users?tenant=b").ConfigureAwait(false)).Status, "b");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "Cookie", "session=c").ConfigureAwait(false)).Status, "c");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "d").ConfigureAwait(false)).Status, "d limited");
                        }),

                    IntCase(_Keys, "GlobalIgnoresKeyName", "Global key ignores a configured KeyName header",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.Global, "X-Client-Id"),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "b").ConfigureAwait(false)).Status, "b shares the global bucket");
                        }),

                    IntCase(_Keys, "HeaderKeyWithoutNameUsesClientIp", "Header key with no KeyName falls back to the client IP for every request",
                        1, s => Limit(s, 1, 60, RequestKeySourceEnum.Header, null),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "b").ConfigureAwait(false)).Status, "b shares the IP bucket");
                        }),

                    IntCase(_Keys, "PerKeyRemainingHeaders", "RateLimit-Remaining is tracked per key",
                        1, s => Limit(s, 3, 60, RequestKeySourceEnum.Header, "X-Client-Id"),
                        async (h, ct) =>
                        {
                            Reply a1 = await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false);
                            Reply a2 = await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false);
                            Reply b1 = await SendAsync(h, "GET", "/api/users", "X-Client-Id", "b").ConfigureAwait(false);
                            Check.Equal("2", a1.Header("RateLimit-Remaining"), "a after 1");
                            Check.Equal("1", a2.Header("RateLimit-Remaining"), "a after 2");
                            Check.Equal("2", b1.Header("RateLimit-Remaining"), "b after 1");
                        })
                });
        }

        private static TestSuiteDescriptor LifecycleSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Lifecycle,
                displayName: "V6 Integration: rate limit refill, scope, and live changes",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Lifecycle, "RefillAfterWindow", "PermitLimit=2 WindowSeconds=1 refills after the window elapses",
                        1, s => Limit(s, 2, 1),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "exhausted");
                            await Task.Delay(1300, ct).ConfigureAwait(false);
                            Check.Equal("200,200", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "refilled");
                        }),

                    IntCase(_Lifecycle, "PartialRefill", "PermitLimit=2 WindowSeconds=4 refills one token about every two seconds",
                        1, s => Limit(s, 2, 4),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "exhausted");
                            await Task.Delay(2300, ct).ConfigureAwait(false);
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "one token refilled");
                        }),

                    IntCase(_Lifecycle, "RetryAfterIsHonest", "Waiting the advertised Retry-After lets the next request through",
                        1, s => Limit(s, 1, 2),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "first");
                            Reply limited = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, limited.Status, "limited");
                            int retryAfter = Int(limited.Header("Retry-After"), "Retry-After");
                            Check.True(retryAfter >= 1 && retryAfter <= 2, "Retry-After 1..2 (" + retryAfter + ")");
                            await Task.Delay(retryAfter * 1000 + 150, ct).ConfigureAwait(false);
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "allowed after Retry-After");
                        }),

                    IntCase(_Lifecycle, "SeparateEndpointsIndependent", "Two endpoints with identical policies keep separate buckets",
                        1, s => { Limit(s, 1, 60); AddSecondEndpoint(s, true); },
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "endpoint 1 allowed");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "endpoint 1 limited");
                            Check.Equal(200, (await SendAsync(h, "GET", "/second/a").ConfigureAwait(false)).Status, "endpoint 2 allowed");
                            Check.Equal(429, (await SendAsync(h, "GET", "/second/b").ConfigureAwait(false)).Status, "endpoint 2 limited");
                        }),

                    IntCase(_Lifecycle, "UnlimitedEndpointUnaffected", "An endpoint without a rate limit is unaffected by a limited neighbor",
                        1, s => { Limit(s, 1, 60); AddSecondEndpoint(s, false); },
                        async (h, ct) =>
                        {
                            await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false);
                            for (int i = 0; i < 10; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/second/" + i).ConfigureAwait(false);
                                Check.Equal(200, r.Status, "unlimited endpoint " + i);
                                Check.True(r.Header("RateLimit-Limit") == null, "no headers on unlimited endpoint");
                            }
                        }),

                    IntCase(_Lifecycle, "PolicyChangeResetsBucket", "Changing PermitLimit live resets the bucket to the new capacity",
                        1, s => Limit(s, 2, 60),
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "exhausted");
                            h.Settings.Endpoints[0].RateLimit.PermitLimit = 3;
                            Reply first = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(200, first.Status, "allowed after change");
                            Check.Equal("3", first.Header("RateLimit-Limit"), "new limit");
                            Check.Equal("2", first.Header("RateLimit-Remaining"), "fresh bucket");
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "new capacity enforced");
                        }),

                    IntCase(_Lifecycle, "WindowChangeResetsBucket", "Changing WindowSeconds live resets the bucket",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "exhausted");
                            h.Settings.Endpoints[0].RateLimit.WindowSeconds = 30;
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "fresh bucket");
                        }),

                    IntCase(_Lifecycle, "BurstChangeResetsBucket", "Changing Burst live resets the bucket",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "exhausted");
                            h.Settings.Endpoints[0].RateLimit.Burst = 3;
                            Check.Equal("200,200,200,429", String.Join(",", await StatusesAsync(h, 4, "/api/users").ConfigureAwait(false)), "fresh burst bucket");
                        }),

                    IntCase(_Lifecycle, "ReplacePolicyObjectLive", "Replacing the RateLimit policy object live takes effect immediately",
                        1, null,
                        async (h, ct) =>
                        {
                            Check.Equal("200,200,200", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "unlimited");
                            h.Settings.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 60 };
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "limited after replace");
                        }),

                    IntCase(_Lifecycle, "DisableLive", "Disabling the policy live lets requests through with no RateLimit headers",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "exhausted");
                            h.Settings.Endpoints[0].RateLimit.Enabled = false;
                            for (int i = 0; i < 5; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                Check.Equal(200, r.Status, "disabled " + i);
                                Check.True(r.Header("RateLimit-Limit") == null, "no headers when disabled");
                            }
                        }),

                    IntCase(_Lifecycle, "ReEnableIdenticalPolicyKeepsBucket", "Re-enabling an identical policy keeps the existing (exhausted) bucket",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            // Documented behavior: buckets are keyed by endpoint and client key and reset only
                            // when PermitLimit/WindowSeconds/Burst change, so toggling Enabled does not reset.
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "exhausted");
                            h.Settings.Endpoints[0].RateLimit.Enabled = false;
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "disabled");
                            h.Settings.Endpoints[0].RateLimit.Enabled = true;
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "still exhausted after re-enable");
                        }),

                    IntCase(_Lifecycle, "IncludeHeadersChangeKeepsBucket", "Toggling IncludeHeaders live does not reset the bucket",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            Check.Equal("200,429", String.Join(",", await StatusesAsync(h, 2, "/api/users").ConfigureAwait(false)), "exhausted");
                            h.Settings.Endpoints[0].RateLimit.IncludeHeaders = false;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(429, r.Status, "still limited");
                            Check.True(r.Header("RateLimit-Limit") == null, "headers now hidden");
                            Check.True(r.Header("Retry-After") != null, "Retry-After still present");
                        }),

                    IntCase(_Lifecycle, "KeySourceChangeLive", "Switching KeySource live from ClientIp to Header partitions clients",
                        1, s => Limit(s, 1, 60),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a via IP");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "b").ConfigureAwait(false)).Status, "b shares IP bucket");
                            h.Settings.Endpoints[0].RateLimit.KeySource = RequestKeySourceEnum.Header;
                            h.Settings.Endpoints[0].RateLimit.KeyName = "X-Client-Id";
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a header bucket");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "b").ConfigureAwait(false)).Status, "b header bucket");
                            Check.Equal(429, (await SendAsync(h, "GET", "/api/users", "X-Client-Id", "a").ConfigureAwait(false)).Status, "a exhausted");
                        }),

                    IntCase(_Lifecycle, "EnableLiveStartsFull", "Enabling a policy live starts with a full bucket",
                        1, null,
                        async (h, ct) =>
                        {
                            await StatusesAsync(h, 5, "/api/users").ConfigureAwait(false);
                            h.Settings.Endpoints[0].RateLimit.PermitLimit = 2;
                            h.Settings.Endpoints[0].RateLimit.WindowSeconds = 60;
                            h.Settings.Endpoints[0].RateLimit.Enabled = true;
                            Check.Equal("200,200,429", String.Join(",", await StatusesAsync(h, 3, "/api/users").ConfigureAwait(false)), "full allowance after enabling");
                        })
                });
        }

        #endregion

        #region Helpers

        private sealed class Reply
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, List<string>> Headers { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out List<string>? values) && values.Count > 0 ? values[0] : null;
            }
        }

        private static TestCaseDescriptor IntCase(
            string suiteId,
            string caseId,
            string displayName,
            int originCount,
            Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    List<string> names = new List<string>();
                    for (int i = 0; i < originCount; i++) names.Add("v6rl-" + (char)('a' + i));
                    ProxyHarness harness = new ProxyHarness(names, configure: s =>
                    {
                        foreach (OriginServer o in s.Origins) o.HealthyThreshold = 1;
                        configure?.Invoke(s);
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

        private static void Limit(SwitchboardSettings s, int permitLimit, int windowSeconds, RequestKeySourceEnum source = RequestKeySourceEnum.ClientIp, string? keyName = null)
        {
            RateLimitPolicy p = s.Endpoints[0].RateLimit;
            p.Enabled = true;
            p.PermitLimit = permitLimit;
            p.WindowSeconds = windowSeconds;
            p.KeySource = source;
            p.KeyName = keyName;
        }

        private static void ApiKeys(SwitchboardSettings s)
        {
            ApiKeyAuthSettings k = s.Endpoints[0].Authentication.ApiKey;
            k.Enabled = true;
            k.UseCredentialStore = false;
            k.Keys = new List<StaticApiKey>
            {
                new StaticApiKey("alice", "key-alice"),
                new StaticApiKey("bob", "key-bob")
            };
        }

        private static void AddSecondEndpoint(SwitchboardSettings s, bool limited)
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = _SecondEndpointId,
                Name = "Second endpoint",
                LoadBalancing = LoadBalancingMode.RoundRobin,
                TimeoutMs = 30000,
                Unauthenticated = new ApiEndpointGroup
                {
                    ParameterizedUrls = new Dictionary<string, List<string>>
                    {
                        { "GET", new List<string> { "/second/{x}" } }
                    }
                },
                OriginServers = s.Origins.Select(o => o.Identifier).ToList()
            };
            if (limited) ep.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 60 };
            s.Endpoints.Add(ep);
        }

        private static void ResetCounters(ProxyHarness h)
        {
            foreach (OriginHost o in h.Origins) o.ResetCounters();
        }

        private static int Int(string? value, string label)
        {
            if (value == null || !Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                throw new InvalidOperationException(label + ": expected an integer header value but got '" + (value ?? "(missing)") + "'");
            return n;
        }

        private static async Task<List<int>> StatusesAsync(ProxyHarness h, int count, string path, params string[] headerPairs)
        {
            List<int> ret = new List<int>();
            for (int i = 0; i < count; i++)
            {
                Reply r = await SendAsync(h, "GET", path, headerPairs).ConfigureAwait(false);
                ret.Add(r.Status);
            }
            return ret;
        }

        private static Task<Reply> SendAsync(ProxyHarness h, string method, string path, params string[] headerPairs)
        {
            return SendCoreAsync(h, method, path, null, headerPairs);
        }

        private static Task<Reply> SendWithBodyAsync(ProxyHarness h, string method, string path, string body)
        {
            return SendCoreAsync(h, method, path, body, Array.Empty<string>());
        }

        private static async Task<Reply> SendCoreAsync(ProxyHarness h, string method, string path, string? body, string[] headerPairs)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.Url(path)))
            {
                for (int i = 0; i + 1 < headerPairs.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headerPairs[i], headerPairs[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Reply ret = new Reply();
                    ret.Status = (int)resp.StatusCode;
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers)
                        ret.Headers[kvp.Key] = kvp.Value.ToList();
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Content.Headers)
                        ret.Headers[kvp.Key] = kvp.Value.ToList();
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ret;
                }
            }
        }

        #endregion
    }
}
