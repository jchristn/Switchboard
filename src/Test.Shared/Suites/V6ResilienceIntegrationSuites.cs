namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Integration suites for v6 resilience features: retry refinements (status codes, idempotency,
    /// Retry-After, backoff, retry budget), phase-specific timeouts (response headers, connect, idle), and
    /// per-origin connection settings. Every case boots a real <see cref="SwitchboardDaemon"/> in front of
    /// live <see cref="OriginHost"/> backends. Retry cases bind origins with distinct priorities so the
    /// failover order is deterministic (a, then b, then c) and assert the sequence via request counts.
    /// </summary>
    public static class V6ResilienceIntegrationSuites
    {
        #region Public-Members

        /// <summary>
        /// All resilience integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    RetrySuite(),
                    TimeoutSuite(),
                    ConnectionSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string _Retry = "V6Int_Retry";
        private const string _Timeouts = "V6Int_Timeouts";
        private const string _Connection = "V6Int_Connection";
        private const string _A = "v6rs-a";
        private const string _B = "v6rs-b";
        private const string _C = "v6rs-c";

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

        private static TestSuiteDescriptor RetrySuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Retry,
                displayName: "V6 Integration: retry refinements",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Retry, "FailoverSequence", "GET with MaxRetries=2 and RetryOn5xx: a(503) -> b(503) -> c(200), each origin hit once",
                        s => Retries(s, 2),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[1].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "client sees success");
                            Check.Equal(_C, r.Origin, "served by c");
                            Check.Equal("1,1,1", Counts(h), "a, b and c each tried once");
                        }),

                    IntCase(_Retry, "StopsAtFirstSuccess", "A single failing origin is retried once on the next origin; the third is untouched",
                        s => Retries(s, 2),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "success");
                            Check.Equal(_B, r.Origin, "served by b");
                            Check.Equal("1,1,0", Counts(h), "sequence a -> b");
                        }),

                    IntCase(_Retry, "MaxRetriesLimitsAttempts", "MaxRetries=1 makes at most two attempts; the last attempt's 503 is forwarded",
                        s => Retries(s, 1),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[1].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "last attempt forwarded");
                            Check.Equal(_B, r.Origin, "from b");
                            Check.Equal("1,1,0", Counts(h), "c never tried");
                        }),

                    IntCase(_Retry, "LastAttemptResponseForwarded", "When every attempt fails, the last attempt's own response (status, headers, body) is forwarded",
                        s => Retries(s, 2),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 500;
                            h.Origins[1].ForcedStatusCode = 502;
                            h.Origins[2].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "c's status");
                            Check.Equal(_C, r.Origin, "origin id of the last attempt");
                            Check.Equal(_C, r.Header("X-Origin-Server"), "upstream header from c");
                            Check.Contains(r.Body, _C, "upstream body from c");
                            Check.Equal("1,1,1", Counts(h), "all tried");
                        }),

                    IntCase(_Retry, "NoRetriesByDefault", "MaxRetries=0 (default) forwards the first 503 without retrying",
                        s => Retries(s, 0),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "single attempt");
                        }),

                    IntCase(_Retry, "RetryOn5xxFalse", "RetryOn5xx=false with no RetryOnStatusCodes does not retry a 503",
                        s => { Retries(s, 2); s.Endpoints[0].RetryOn5xx = false; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "single attempt");
                        }),

                    IntCase(_Retry, "NonRetryable4xxForwarded", "RetryOn5xx does not retry 4xx responses",
                        s => Retries(s, 2),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 404;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(404, r.Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "single attempt");
                        }),

                    IntCase(_Retry, "StatusCodesListRetries502", "RetryOnStatusCodes=[502] retries a 502",
                        s => { Retries(s, 2); s.Endpoints[0].RetryPolicy.RetryOnStatusCodes = new List<int> { 502 }; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 502;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "retried");
                            Check.Equal("1,1,0", Counts(h), "a -> b");
                        }),

                    IntCase(_Retry, "StatusCodesListSkips503", "RetryOnStatusCodes=[502] does not retry a 503 even with RetryOn5xx=true",
                        s => { Retries(s, 2); s.Endpoints[0].RetryPolicy.RetryOnStatusCodes = new List<int> { 502 }; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "single attempt");
                        }),

                    IntCase(_Retry, "StatusCodesListOverridesRetryOn5xxFalse", "RetryOnStatusCodes applies even when RetryOn5xx=false",
                        s =>
                        {
                            Retries(s, 1);
                            s.Endpoints[0].RetryOn5xx = false;
                            s.Endpoints[0].RetryPolicy.RetryOnStatusCodes = new List<int> { 502 };
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 502;
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "retried");
                            Check.Equal("1,1,0", Counts(h), "a -> b");
                        }),

                    IntCase(_Retry, "StatusCodesListCanInclude4xx", "RetryOnStatusCodes may list a 4xx such as 429",
                        s => { Retries(s, 1); s.Endpoints[0].RetryPolicy.RetryOnStatusCodes = new List<int> { 429 }; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 429;
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "retried");
                            Check.Equal("1,1,0", Counts(h), "a -> b");
                        }),

                    IntCase(_Retry, "PostNotRetried", "POST is never retried: the 503 is forwarded and no other origin is contacted",
                        s => Retries(s, 2),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "POST", "/api/users").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "single attempt");
                        }),

                    IntCase(_Retry, "PatchNotRetried", "PATCH is never retried",
                        s => Retries(s, 2),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Check.Equal(503, (await SendAsync(h, "PATCH", "/api/users/1").ConfigureAwait(false)).Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "single attempt");
                        }),

                    IntCase(_Retry, "PutAndDeleteRetried", "Idempotent PUT and DELETE are retried",
                        s => Retries(s, 1),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply put = await SendAsync(h, "PUT", "/api/users/1").ConfigureAwait(false);
                            Check.Equal(200, put.Status, "PUT retried");
                            Check.Equal(_B, put.Origin, "PUT served by b");
                            Reply del = await SendAsync(h, "DELETE", "/api/users/1").ConfigureAwait(false);
                            Check.Equal(204, del.Status, "DELETE retried");
                            Check.Equal(_B, del.Origin, "DELETE served by b");
                            Check.Equal("2,2,0", Counts(h), "each method: a then b");
                        }),

                    IntCase(_Retry, "RetryAfterWithinCapDelays", "Retry-After: 1 within MaxRetryAfterMs delays the retry by at least one second",
                        s => { Retries(s, 1); s.Endpoints[0].RetryPolicy.MaxRetryAfterMs = 2000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "1";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.Equal(_B, r.Origin, "served by b");
                            Check.True(sw.ElapsedMilliseconds >= 950, "waited for Retry-After (" + sw.ElapsedMilliseconds + "ms)");
                            Check.True(sw.ElapsedMilliseconds < 5000, "did not wait excessively (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "RetryAfterAboveCapForwarded", "Retry-After above MaxRetryAfterMs is not retried: the response and its Retry-After are forwarded promptly",
                        s => { Retries(s, 2); s.Endpoints[0].RetryPolicy.MaxRetryAfterMs = 1000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "5";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(503, r.Status, "forwarded");
                            Check.Equal("5", r.Header("Retry-After"), "upstream Retry-After forwarded");
                            Check.Equal("1,0,0", Counts(h), "no retry");
                            Check.True(sw.ElapsedMilliseconds < 3000, "no waiting (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "RetryAfterEqualToCapRetried", "Retry-After exactly equal to MaxRetryAfterMs is honored and retried",
                        s => { Retries(s, 1); s.Endpoints[0].RetryPolicy.MaxRetryAfterMs = 1000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "1";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.True(sw.ElapsedMilliseconds >= 950, "waited (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "MaxRetryAfterZeroRejectsAnyDelay", "MaxRetryAfterMs=0 forwards any response carrying a positive Retry-After",
                        s => { Retries(s, 1); s.Endpoints[0].RetryPolicy.MaxRetryAfterMs = 0; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "1";
                            Check.Equal(503, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "no retry");
                        }),

                    IntCase(_Retry, "RespectRetryAfterFalse", "RespectRetryAfter=false ignores a large Retry-After and retries immediately",
                        s => { Retries(s, 1); s.Endpoints[0].RetryPolicy.RespectRetryAfter = false; s.Endpoints[0].RetryPolicy.MaxRetryAfterMs = 500; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "3";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.Equal(_B, r.Origin, "served by b");
                            Check.True(sw.ElapsedMilliseconds < 2000, "no Retry-After wait (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "RetryAfterZeroImmediate", "Retry-After: 0 retries immediately",
                        s => Retries(s, 1),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "0";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.True(sw.ElapsedMilliseconds < 900, "immediate (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "RetryAfterPastDateImmediate", "A Retry-After HTTP-date in the past retries immediately",
                        s => Retries(s, 1),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "Wed, 21 Oct 2015 07:28:00 GMT";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.True(sw.ElapsedMilliseconds < 900, "immediate (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "RetryAfterFutureDateBeyondCap", "A Retry-After HTTP-date far in the future exceeds the cap: forwarded without retry",
                        s => { Retries(s, 1); s.Endpoints[0].RetryPolicy.MaxRetryAfterMs = 2000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = DateTime.UtcNow.AddHours(1).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                            Check.Equal(503, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "forwarded");
                            Check.Equal("1,0,0", Counts(h), "no retry");
                        }),

                    IntCase(_Retry, "RetryAfterInvalidIgnored", "An unparseable Retry-After is ignored and the retry proceeds immediately",
                        s => Retries(s, 1),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "soon";
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.True(sw.ElapsedMilliseconds < 900, "immediate (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "BackoffDelaysRetry", "BackoffBaseMs=800 without jitter delays the first retry by at least 800ms",
                        s =>
                        {
                            Retries(s, 1);
                            s.Endpoints[0].RetryPolicy.BackoffBaseMs = 800;
                            s.Endpoints[0].RetryPolicy.Jitter = false;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.True(sw.ElapsedMilliseconds >= 750, "backoff applied (" + sw.ElapsedMilliseconds + "ms)");
                            Check.True(sw.ElapsedMilliseconds < 4000, "bounded (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "BackoffExponentialCapped", "Two retries with base 400ms back off 400 then 800ms (capped by BackoffMaxMs)",
                        s =>
                        {
                            Retries(s, 2);
                            s.Endpoints[0].RetryPolicy.BackoffBaseMs = 400;
                            s.Endpoints[0].RetryPolicy.BackoffMaxMs = 800;
                            s.Endpoints[0].RetryPolicy.Jitter = false;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[1].ForcedStatusCode = 503;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "succeeded on c");
                            Check.True(sw.ElapsedMilliseconds >= 1150, "400 + 800ms of backoff (" + sw.ElapsedMilliseconds + "ms)");
                            Check.True(sw.ElapsedMilliseconds < 5000, "bounded (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "BackoffJitterAtLeastHalf", "With jitter the backoff is at least half the base",
                        s =>
                        {
                            Retries(s, 1);
                            s.Endpoints[0].RetryPolicy.BackoffBaseMs = 1000;
                            s.Endpoints[0].RetryPolicy.Jitter = true;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.True(sw.ElapsedMilliseconds >= 450, "jittered backoff >= base/2 (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "RetryAfterAndBackoffUseLarger", "Retry-After and backoff combine as the larger of the two",
                        s =>
                        {
                            Retries(s, 1);
                            s.Endpoints[0].RetryPolicy.BackoffBaseMs = 100;
                            s.Endpoints[0].RetryPolicy.Jitter = false;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            h.Origins[0].ExtraResponseHeaders["Retry-After"] = "1";
                            Stopwatch sw = Stopwatch.StartNew();
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "retried");
                            sw.Stop();
                            Check.True(sw.ElapsedMilliseconds >= 950, "Retry-After dominates (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Retry, "BudgetZeroMinPreventsRetries", "BudgetPercent=1 with BudgetMinRetries=0 prevents retries; the 503 is forwarded",
                        s =>
                        {
                            Retries(s, 2);
                            s.Endpoints[0].RetryPolicy.BudgetPercent = 1;
                            s.Endpoints[0].RetryPolicy.BudgetMinRetries = 0;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            for (int i = 0; i < 3; i++)
                                Check.Equal(503, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "forwarded " + i);
                            Check.Equal("3,0,0", Counts(h), "no retries");
                        }),

                    IntCase(_Retry, "BudgetMinRetriesAllowsOne", "BudgetMinRetries=1 with BudgetPercent=1 allows exactly one retry in the window",
                        s =>
                        {
                            Retries(s, 1);
                            s.Endpoints[0].RetryPolicy.BudgetPercent = 1;
                            s.Endpoints[0].RetryPolicy.BudgetMinRetries = 1;
                            s.Endpoints[0].RetryPolicy.BudgetWindowSeconds = 60;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "first request retried");
                            Check.Equal(503, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "second request: budget exhausted");
                            Check.Equal(503, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "third request: budget exhausted");
                            Check.Equal("3,1,0", Counts(h), "only one retry reached b");
                        }),

                    IntCase(_Retry, "BudgetHundredPercent", "BudgetPercent=100 with BudgetMinRetries=0 allows one retry per request",
                        s =>
                        {
                            Retries(s, 1);
                            s.Endpoints[0].RetryPolicy.BudgetPercent = 100;
                            s.Endpoints[0].RetryPolicy.BudgetMinRetries = 0;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            for (int i = 0; i < 5; i++)
                                Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "retried " + i);
                            Check.Equal("5,5,0", Counts(h), "every request retried once");
                        }),

                    IntCase(_Retry, "BudgetDisabledByDefault", "BudgetPercent=0 (default) never limits retries",
                        s => Retries(s, 1),
                        async (h, ct) =>
                        {
                            h.Origins[0].ForcedStatusCode = 503;
                            for (int i = 0; i < 8; i++)
                                Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "retried " + i);
                            Check.Equal("8,8,0", Counts(h), "all retried");
                        }),

                    IntCase(_Retry, "ConnectionRefusedRetried", "A connection-refused origin is retried on the next origin",
                        s => { Retries(s, 1); foreach (OriginServer o in s.Origins) o.UnhealthyThreshold = 1000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].Stop();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "retried");
                            Check.Equal(_B, r.Origin, "served by b");
                        }),

                    IntCase(_Retry, "ConnectionRefusedNoRetryIs502", "A connection-refused origin without retries yields 502 BadGateway (not 504)",
                        s => { Retries(s, 0); foreach (OriginServer o in s.Origins) o.UnhealthyThreshold = 1000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].Stop();
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(502, r.Status, "bad gateway");
                            Check.Contains(r.Body, "BadGateway", "error name");
                            Check.True(sw.ElapsedMilliseconds < 3000, "fails fast (" + sw.ElapsedMilliseconds + "ms)");
                        })
                });
        }

        private static TestSuiteDescriptor TimeoutSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Timeouts,
                displayName: "V6 Integration: granular timeouts",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Timeouts, "ResponseHeadersTimeout504", "ResponseHeadersTimeoutMs=500 against a 3s origin answers 504 GatewayTimeout quickly",
                        s => { Single(s); s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 500; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 3000;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.Contains(r.Body, "GatewayTimeout", "error name");
                            Check.Contains(r.Body, "response headers", "phase in description");
                            Check.True(sw.ElapsedMilliseconds >= 400 && sw.ElapsedMilliseconds < 2500, "timed out near 500ms (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "EndpointTimeoutSmallerWins", "Endpoint TimeoutMs=400 wins over a larger ResponseHeadersTimeoutMs",
                        s => { Single(s); s.Endpoints[0].TimeoutMs = 400; s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 10000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 3000;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.True(sw.ElapsedMilliseconds < 2500, "endpoint timeout applied (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "PolicyTimeoutSmallerWins", "ResponseHeadersTimeoutMs=400 wins over a larger endpoint TimeoutMs",
                        s => { Single(s); s.Endpoints[0].TimeoutMs = 30000; s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 400; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 3000;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.True(sw.ElapsedMilliseconds < 2500, "policy timeout applied (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "FastResponseUnderTimeout", "A response arriving before the headers timeout is proxied normally",
                        s => { Single(s); s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 2000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 200;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "ok");
                        }),

                    IntCase(_Timeouts, "TimeoutRetriesToFastOrigin", "A GET that times out on a slow origin is retried on a fast one",
                        s => { Retries(s, 1); s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 500; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 3000;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, r.Status, "retried");
                            Check.Equal(_B, r.Origin, "served by the fast origin");
                            Check.True(sw.ElapsedMilliseconds < 2500, "did not wait for the slow origin (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "PostTimeoutNotRetried", "A POST that times out is not retried and answers 504",
                        s => { Retries(s, 2); s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 500; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 2000;
                            Reply r = await SendAsync(h, "POST", "/api/users").ConfigureAwait(false);
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.Equal(0, h.Origins[1].RequestCount + h.Origins[2].RequestCount, "no other origin contacted");
                        }),

                    IntCase(_Timeouts, "AllOriginsSlow504", "When every attempt times out the client receives 504",
                        s => { Retries(s, 2); s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 300; },
                        async (h, ct) =>
                        {
                            foreach (OriginHost o in h.Origins) o.ArtificialDelayMs = 2000;
                            Stopwatch sw = Stopwatch.StartNew();
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.True(sw.ElapsedMilliseconds < 4000, "three short timeouts (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "TimeoutUsesErrorTemplate", "A 504 timeout is rendered through the 504 error template",
                        s =>
                        {
                            Single(s);
                            s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 300;
                            s.ErrorResponses = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(504, "text/plain", "too slow: {error} {path}") };
                        },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 2000;
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.Equal("too slow: GatewayTimeout /api/users", r.Body, "templated");
                        }),

                    IntCase(_Timeouts, "HeadersTimeoutDoesNotCutStream", "The headers timeout stops once headers arrive: a slow chunked body still completes",
                        s => { Single(s); s.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 500; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ChunkDelayMs = 400;
                            StreamResult res = await ReadStreamAsync(h, "/chunked-download").ConfigureAwait(false);
                            Check.Equal(200, res.Status, "ok");
                            Check.True(res.Complete, "stream completed (" + res.Error + ")");
                            Check.Contains(res.Body, "Chunk 4", "final chunk received");
                        }),

                    IntCase(_Timeouts, "IdleTimeoutAbortsSlowStream", "IdleTimeoutMs=600 aborts a chunked download that stalls mid-stream; the client connection is aborted so the truncation is detectable",
                        s => { Single(s); s.Endpoints[0].Timeouts.IdleTimeoutMs = 600; },
                        async (h, ct) =>
                        {
                            Stopwatch sw = Stopwatch.StartNew();
                            StreamResult res = await ReadStallingStreamAsync(h).ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, res.Status, "headers were already sent");
                            Check.Contains(res.Body, "Chunk 1", "early data delivered");
                            Check.False(res.Body.Contains("Chunk 4"), "final chunk never delivered");
                            // The proxy aborts the client connection so truncation is detectable.
                            Check.False(res.Complete, "stream did not end cleanly (client can detect truncation)");
                            Check.True(sw.ElapsedMilliseconds < 2500, "aborted before the origin finished (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "IdleTimeoutAfterFirstChunkAborts", "An idle timeout after the first chunk was relayed aborts the started stream",
                        s => { Single(s); s.Endpoints[0].Timeouts.IdleTimeoutMs = 400; },
                        async (h, ct) =>
                        {
                            // The first chunk is relayed at once (nothing is held back), so the 1.5s gap after it
                            // expires the idle timer on a stream that already started: it is aborted, not a 504.
                            h.Origins[0].ChunkDelayMs = 1500;
                            Stopwatch sw = Stopwatch.StartNew();
                            StreamResult res = await ReadStreamAsync(h, "/chunked-download").ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(200, res.Status, "stream had started");
                            Check.False(res.Complete, "stream aborted");
                            Check.True(res.Body.StartsWith(OriginHost.DownloadChunks[0], StringComparison.Ordinal), "first chunk was relayed: " + res.Body);
                            Check.True(sw.ElapsedMilliseconds < 1400, "aborted near 400ms (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Timeouts, "IdleTimeoutAllowsFastStream", "IdleTimeoutMs=1000 lets a stream with 50ms chunk gaps complete",
                        s => { Single(s); s.Endpoints[0].Timeouts.IdleTimeoutMs = 1000; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ChunkDelayMs = 50;
                            StreamResult res = await ReadStreamAsync(h, "/chunked-download").ConfigureAwait(false);
                            Check.True(res.Complete, "stream completed (" + res.Error + ")");
                            Check.Equal(String.Concat(OriginHost.DownloadChunks), res.Body, "all chunks in order");
                        }),

                    IntCase(_Timeouts, "IdleTimeoutDisabledAllowsSlowStream", "IdleTimeoutMs=0 (default) lets a slow stream complete",
                        s => Single(s),
                        async (h, ct) =>
                        {
                            h.Origins[0].ChunkDelayMs = 600;
                            StreamResult res = await ReadStreamAsync(h, "/chunked-download").ConfigureAwait(false);
                            Check.True(res.Complete, "stream completed (" + res.Error + ")");
                            Check.Contains(res.Body, "Chunk 4", "final chunk received");
                        }),

                    IntCase(_Timeouts, "IdleTimeoutNotRetried", "An idle timeout after the response started is never retried on another origin",
                        s => { Retries(s, 2); s.Endpoints[0].Timeouts.IdleTimeoutMs = 600; },
                        async (h, ct) =>
                        {
                            StreamResult res = await ReadStallingStreamAsync(h).ConfigureAwait(false);
                            Check.Contains(res.Body, "Chunk 1", "partial data delivered");
                            Check.False(res.Body.Contains("Chunk 4"), "truncated");
                            await Task.Delay(300, ct).ConfigureAwait(false);
                            Check.Equal(0, h.Origins[1].RequestCount + h.Origins[2].RequestCount, "no retry after bytes were sent");
                        }),

                    new TestCaseDescriptor(_Timeouts, "ConnectTimeout504", "ConnectTimeoutMs=300 against an unroutable origin (10.255.255.1) answers 504 near the connect timeout",
                        executeAsync: async ct =>
                        {
                            ProxyHarness h = NewHarness(s => Single(s));
                            try
                            {
                                await h.StartAsync(ct).ConfigureAwait(false);
                                OriginServer dead = AddUnroutableOrigin(h);
                                ApiEndpoint ep = h.Settings.Endpoints[0];
                                ep.OriginBindings = new List<OriginBinding> { new OriginBinding(dead.Identifier) };
                                ep.Timeouts.ConnectTimeoutMs = 300;

                                Stopwatch sw = Stopwatch.StartNew();
                                Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                sw.Stop();
                                if (r.Status == 502)
                                {
                                    // Hosts without a default route fail the connect immediately (network
                                    // unreachable), which is a connection failure rather than a timeout.
                                    Check.True(sw.ElapsedMilliseconds < 250, "502 only when the network reports unreachable immediately (" + sw.ElapsedMilliseconds + "ms)");
                                }
                                else
                                {
                                    Check.Equal(504, r.Status, "gateway timeout");
                                    Check.Contains(r.Body, "connect", "connect phase in description");
                                    Check.True(sw.ElapsedMilliseconds >= 250 && sw.ElapsedMilliseconds < 3000, "near the 300ms connect timeout (" + sw.ElapsedMilliseconds + "ms)");
                                }
                            }
                            finally
                            {
                                h.Dispose();
                            }
                        }),

                    new TestCaseDescriptor(_Timeouts, "ConnectTimeoutRetriesToHealthyOrigin", "A GET whose connect times out is retried on a reachable origin",
                        executeAsync: async ct =>
                        {
                            ProxyHarness h = NewHarness(s => Retries(s, 1));
                            try
                            {
                                await h.StartAsync(ct).ConfigureAwait(false);
                                OriginServer dead = AddUnroutableOrigin(h);
                                ApiEndpoint ep = h.Settings.Endpoints[0];
                                ep.OriginBindings = new List<OriginBinding>
                                {
                                    new OriginBinding(dead.Identifier) { Priority = 0 },
                                    new OriginBinding(_A) { Priority = 1 }
                                };
                                ep.Timeouts.ConnectTimeoutMs = 300;

                                Stopwatch sw = Stopwatch.StartNew();
                                Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                sw.Stop();
                                Check.Equal(200, r.Status, "retried");
                                Check.Equal(_A, r.Origin, "served by the reachable origin");
                                Check.True(sw.ElapsedMilliseconds < 3000, "connect timeout kept the retry fast (" + sw.ElapsedMilliseconds + "ms)");
                            }
                            finally
                            {
                                h.Dispose();
                            }
                        })
                });
        }

        private static TestSuiteDescriptor ConnectionSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Connection,
                displayName: "V6 Integration: origin connection settings",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Connection, "CustomSettingsServeRequests", "DnsRefreshSeconds=1, IdleConnectionSeconds=1, MaxConnections=2 are accepted and requests succeed",
                        s =>
                        {
                            foreach (OriginServer o in s.Origins)
                                o.Connection = new OriginConnectionSettings { DnsRefreshSeconds = 1, IdleConnectionSeconds = 1, MaxConnections = 2 };
                        },
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 15; i++)
                                Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "request " + i);
                            await Task.Delay(1300, ct).ConfigureAwait(false);
                            for (int i = 0; i < 6; i++)
                                Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "after pooled connections expire " + i);
                        }),

                    IntCase(_Connection, "DnsRefreshZeroServes", "DnsRefreshSeconds=0 (infinite pooled lifetime) works",
                        s => { foreach (OriginServer o in s.Origins) o.Connection.DnsRefreshSeconds = 0; },
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 9; i++)
                                Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "request " + i);
                        }),

                    IntCase(_Connection, "MaxConnectionsOneServesConcurrent", "MaxConnections=1 still serves concurrent requests, queuing them on one connection",
                        s => { Single(s); s.Origins[0].Connection.MaxConnections = 1; },
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 400;
                            Stopwatch sw = Stopwatch.StartNew();
                            List<Task<Reply>> tasks = new List<Task<Reply>>();
                            for (int i = 0; i < 5; i++) tasks.Add(SendAsync(h, "GET", "/api/users"));
                            Reply[] replies = await Task.WhenAll(tasks).ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(5, replies.Count(r => r.Status == 200), "all succeeded");
                            Check.True(sw.ElapsedMilliseconds >= 1400, "requests were serialized on one connection (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Connection, "UnlimitedConnectionsParallel", "MaxConnections=0 (unlimited) runs concurrent requests in parallel",
                        s => Single(s),
                        async (h, ct) =>
                        {
                            h.Origins[0].ArtificialDelayMs = 400;
                            Stopwatch sw = Stopwatch.StartNew();
                            List<Task<Reply>> tasks = new List<Task<Reply>>();
                            for (int i = 0; i < 5; i++) tasks.Add(SendAsync(h, "GET", "/api/users"));
                            Reply[] replies = await Task.WhenAll(tasks).ConfigureAwait(false);
                            sw.Stop();
                            Check.Equal(5, replies.Count(r => r.Status == 200), "all succeeded");
                            Check.True(sw.ElapsedMilliseconds < 1400, "requests ran in parallel (" + sw.ElapsedMilliseconds + "ms)");
                        }),

                    IntCase(_Connection, "StableSettingsReuseClient", "Unchanged connection settings reuse one pooled client per origin",
                        s => Single(s),
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            int baseline = ClientCount(h);
                            Check.Equal(1, baseline, "one pooled client after first request");
                            for (int i = 0; i < 10; i++) await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(baseline, ClientCount(h), "no new clients");
                        }),

                    IntCase(_Connection, "LiveConnectionChangeNewClient", "Changing an origin's Connection settings live creates a new pooled client and requests still succeed",
                        s => Single(s),
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            int baseline = ClientCount(h);
                            h.Settings.Origins[0].Connection = new OriginConnectionSettings { MaxConnections = 3, IdleConnectionSeconds = 5, DnsRefreshSeconds = 10 };
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "served with new settings");
                            Check.Equal(baseline + 1, ClientCount(h), "new client created");
                            h.Settings.Origins[0].Connection.MaxConnections = 4;
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "served after in-place mutation");
                            Check.Equal(baseline + 2, ClientCount(h), "mutating a field also selects a new client");
                        }),

                    IntCase(_Connection, "ConnectTimeoutChangeNewClient", "Changing the endpoint ConnectTimeoutMs selects a distinct pooled client",
                        s => Single(s),
                        async (h, ct) =>
                        {
                            await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            int baseline = ClientCount(h);
                            h.Settings.Endpoints[0].Timeouts.ConnectTimeoutMs = 2000;
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users").ConfigureAwait(false)).Status, "served");
                            Check.Equal(baseline + 1, ClientCount(h), "new client for the new connect timeout");
                        }),

                    IntCase(_Connection, "PerOriginClients", "Each origin gets its own pooled client",
                        null,
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 6; i++) await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            Check.Equal(3, ClientCount(h), "one client per origin");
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

            public string? Origin
            {
                get => Header("x-sb-origin-id");
            }

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out List<string>? values) && values.Count > 0 ? values[0] : null;
            }
        }

        private sealed class StreamResult
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public bool Complete { get; set; }

            public string? Error { get; set; }
        }

        private static ProxyHarness NewHarness(Action<SwitchboardSettings>? configure)
        {
            return new ProxyHarness(new List<string> { _A, _B, _C }, configure: s =>
            {
                foreach (OriginServer o in s.Origins)
                {
                    o.HealthyThreshold = 1;
                    o.MaxFailures = 0;
                }
                configure?.Invoke(s);
            });
        }

        private static TestCaseDescriptor IntCase(
            string suiteId,
            string caseId,
            string displayName,
            Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = NewHarness(configure);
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

        // Bind a, b, c with priorities 0, 1, 2 so selection (and failover) order is deterministic.
        private static void Retries(SwitchboardSettings s, int maxRetries)
        {
            ApiEndpoint ep = s.Endpoints[0];
            ep.MaxRetries = maxRetries;
            ep.RetryOn5xx = true;
            ep.OriginBindings = new List<OriginBinding>
            {
                new OriginBinding(_A) { Priority = 0 },
                new OriginBinding(_B) { Priority = 1 },
                new OriginBinding(_C) { Priority = 2 }
            };
        }

        // Route all traffic to origin a only.
        private static void Single(SwitchboardSettings s)
        {
            s.Endpoints[0].OriginBindings = new List<OriginBinding> { new OriginBinding(_A) };
        }

        private static string Counts(ProxyHarness h)
        {
            return String.Join(",", h.Origins.Select(o => o.RequestCount));
        }

        // Add an origin on an unroutable address after start. It is not health-monitored (the health
        // service only tracks origins present at startup), so mark it healthy directly.
        private static OriginServer AddUnroutableOrigin(ProxyHarness h)
        {
            OriginServer dead = new OriginServer
            {
                Identifier = "v6rs-unroutable",
                Name = "v6rs-unroutable",
                Hostname = "10.255.255.1",
                Port = 81,
                Ssl = false,
                MaxFailures = 0
            };
            PropertyInfo healthy = typeof(OriginServer).GetProperty(nameof(OriginServer.Healthy))!;
            healthy.SetValue(dead, true);
            h.Settings.Origins.Add(dead);
            return dead;
        }

        private static int ClientCount(ProxyHarness h)
        {
            FieldInfo field = typeof(SwitchboardDaemon).GetField("_GatewayService", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("SwitchboardDaemon._GatewayService not found");
            GatewayService gateway = (GatewayService)(field.GetValue(h.Daemon) ?? throw new InvalidOperationException("gateway not running"));
            return gateway.HttpClients.Count;
        }

        // Read /chunked-download from origin a while it stalls mid-stream: chunks start 400ms apart (under
        // a 600ms idle timeout) and 600ms in, after the second chunk, the gap before the fourth chunk grows
        // to 2s, so the relay's idle timer fires after the client already received data.
        private static async Task<StreamResult> ReadStallingStreamAsync(ProxyHarness h)
        {
            h.Origins[0].ChunkDelayMs = 400;
            Task stall = Task.Run(async () =>
            {
                await Task.Delay(600).ConfigureAwait(false);
                h.Origins[0].ChunkDelayMs = 2000;
            });
            StreamResult res = await ReadStreamAsync(h, "/chunked-download").ConfigureAwait(false);
            await stall.ConfigureAwait(false);
            return res;
        }

        private static async Task<StreamResult> ReadStreamAsync(ProxyHarness h, string path)
        {
            StreamResult ret = new StreamResult();
            StringBuilder sb = new StringBuilder();
            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url(path)))
            {
                try
                {
                    using (HttpResponseMessage resp = await _Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                    {
                        ret.Status = (int)resp.StatusCode;
                        using (Stream stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[4096];
                            while (true)
                            {
                                int read = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                                if (read <= 0) break;
                                
                                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                            }
                        }
                        ret.Complete = true;
                    }
                }
                catch (Exception e) when (e is IOException || e is HttpRequestException || e is OperationCanceledException)
                {
                    ret.Complete = false;
                    ret.Error = e.GetType().Name + ": " + e.Message;
                }
            }
            ret.Body = sb.ToString();
            return ret;
        }

        private static async Task<Reply> SendAsync(ProxyHarness h, string method, string path, params string[] headerPairs)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.Url(path)))
            {
                for (int i = 0; i + 1 < headerPairs.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headerPairs[i], headerPairs[i + 1]);
                if (method == "POST" || method == "PUT" || method == "PATCH") req.Content = new StringContent("{}", Encoding.UTF8, "application/json");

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
