namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Security.Authentication;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Microsoft.IdentityModel.JsonWebTokens;
    using Microsoft.IdentityModel.Tokens;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Coverage for the v6 telemetry gap fixes: origin LogRequest/LogResponse, the bounded labels added to
    /// existing metrics (rejection policy, auth scheme/reason, rate-limit key source, health-check reason,
    /// WebSocket result/origin), the new instruments (maintenance, CORS, affinity, rendezvous, route no-match,
    /// untrusted forwarding headers, Retry-After, retry delay, tunnel duration), and the span attributes on proxy
    /// and rejection spans. Unit suites ("V6Unit_") are network-free; integration suites ("V6Int_") drive real
    /// traffic through a <see cref="ProxyHarness"/> and observe the Switchboard meter with a <see cref="MeterListener"/>.
    /// </summary>
    public static class V6TelemetryFixSuites
    {
        #region Private-Members

        private const string UnitInstruments = "V6Unit_TelemetryInstruments";
        private const string UnitReasons = "V6Unit_TelemetryReasons";
        private const string UnitOriginLogFlags = "V6Unit_OriginLogFlags";
        private const string IntOriginLogging = "V6Int_OriginLogging";
        private const string IntRejections = "V6Int_TelemetryRejections";
        private const string IntAuth = "V6Int_TelemetryAuth";
        private const string IntTraffic = "V6Int_TelemetryTraffic";
        private const string IntHealth = "V6Int_TelemetryHealth";
        private const string IntWebSocket = "V6Int_TelemetryWebSocket";

        private const string JwtSecret = "telemetry-fix-hs256-signing-secret-0123456789abcdef";
        private const string OtherSecret = "a-different-hs256-signing-secret-0123456789abcdef!!";

        private static readonly LoggingModule _QuietLogging = CreateQuietLogging();

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites (instrument shapes, reason classification, origin log-flag persistence on a temporary database).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { InstrumentSuite(), ReasonSuite(), OriginLogFlagSuite() }; }
        }

        /// <summary>
        /// Integration suites (real proxy and origins on loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    OriginLoggingSuite(),
                    RejectionSuite(),
                    AuthSuite(),
                    TrafficSuite(),
                    HealthSuite(),
                    WebSocketSuite()
                };
            }
        }

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return Unit.Concat(Integration).ToList(); }
        }

        #endregion

        #region Unit-Instruments

        private static TestSuiteDescriptor InstrumentSuite()
        {
            const string S = UnitInstruments;
            return new TestSuiteDescriptor(S, "Telemetry instruments and labels (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(S, "RejectionLabels", "gateway_rejections_total carries reason (status), endpoint, and policy", () =>
                {
                    Metrics m = Metrics.Capture(() => SwitchboardTelemetry.RecordRejection(403, "u-rej", TelemetryLabels.Policy.IpFilter));
                    Sample s = m.Single("switchboard_gateway_rejections_total", "endpoint", "u-rej");
                    Check.Equal("403", s.Tag("reason"), "reason is the status code");
                    Check.Equal("ip_filter", s.Tag("policy"), "policy label");
                    Check.Equal(1.0, s.Value, "one rejection");
                }),

                PolicyTestKit.Case(S, "RejectionLegacyOverload", "The status-only RecordRejection overload labels endpoint none and policy unknown", () =>
                {
                    Metrics m = Metrics.Capture(() => SwitchboardTelemetry.RecordRejection(418));
                    Sample s = m.Where("switchboard_gateway_rejections_total").Single(x => x.Tag("reason") == "418");
                    Check.Equal("none", s.Tag("endpoint"), "endpoint none");
                    Check.Equal("unknown", s.Tag("policy"), "policy unknown");
                }),

                PolicyTestKit.Case(S, "RejectionStatusOutOfCacheRange", "Status codes outside the cached range still format correctly", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordRejection(999, "u-range", "x");
                        SwitchboardTelemetry.RecordRejection(-1, "u-range", "x");
                        SwitchboardTelemetry.RecordRejection(0, "u-range", "x");
                    });
                    List<string> reasons = m.Where("switchboard_gateway_rejections_total").Where(x => x.Tag("endpoint") == "u-range").Select(x => x.Tag("reason") ?? "").ToList();
                    Check.True(reasons.SequenceEqual(new[] { "999", "-1", "0" }), "reasons " + String.Join(",", reasons));
                }),

                PolicyTestKit.Case(S, "AuthFailureSchemeAndReason", "auth_failures_total carries scheme, method (same value), and reason", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordAuthFailure("u-auth", "ApiKey+Jwt", TelemetryLabels.AuthReason.Expired);
                        SwitchboardTelemetry.RecordAuthFailure("u-auth-legacy", "Jwt");
                    });
                    Sample s = m.Single("switchboard_auth_failures_total", "endpoint", "u-auth");
                    Check.Equal("ApiKey+Jwt", s.Tag("scheme"), "scheme");
                    Check.Equal("ApiKey+Jwt", s.Tag("method"), "method kept for compatibility");
                    Check.Equal("expired", s.Tag("reason"), "reason");
                    Sample legacy = m.Single("switchboard_auth_failures_total", "endpoint", "u-auth-legacy");
                    Check.Equal("invalid", legacy.Tag("reason"), "legacy overload reason");
                    Check.Equal("Jwt", legacy.Tag("scheme"), "legacy overload scheme");
                }),

                PolicyTestKit.Case(S, "RateLimitedKeySource", "rate_limited_total carries key_source; the legacy overload records unknown", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordRateLimited("u-rl", "Header");
                        SwitchboardTelemetry.RecordRateLimited("u-rl-legacy");
                    });
                    Check.Equal("Header", m.Single("switchboard_rate_limited_total", "endpoint", "u-rl").Tag("key_source"), "key source");
                    Check.Equal("unknown", m.Single("switchboard_rate_limited_total", "endpoint", "u-rl-legacy").Tag("key_source"), "legacy key source");
                }),

                PolicyTestKit.Case(S, "MaintenanceResponses", "maintenance_responses_total carries endpoint and status", () =>
                {
                    Metrics m = Metrics.Capture(() => SwitchboardTelemetry.RecordMaintenanceResponse("u-mnt", 503));
                    Check.Equal("503", m.Single("switchboard_maintenance_responses_total", "endpoint", "u-mnt").Tag("status"), "status");
                }),

                PolicyTestKit.Case(S, "HealthCheckReasonLabels", "origin_health_checks_total carries reason: none on success, the cause on failure, error for the legacy failure overload", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordHealthCheck("u-hc-ok", true, TelemetryLabels.HealthReason.Timeout);
                        SwitchboardTelemetry.RecordHealthCheck("u-hc-bad", false, TelemetryLabels.HealthReason.BodyMismatch);
                        SwitchboardTelemetry.RecordHealthCheck("u-hc-legacy", false);
                        SwitchboardTelemetry.RecordHealthCheck("u-hc-null", false, null!);
                    });
                    Sample ok = m.Single("switchboard_origin_health_checks_total", "origin", "u-hc-ok");
                    Check.Equal("success", ok.Tag("result"), "success result");
                    Check.Equal("none", ok.Tag("reason"), "success always reports reason none");
                    Sample bad = m.Single("switchboard_origin_health_checks_total", "origin", "u-hc-bad");
                    Check.Equal("failure", bad.Tag("result"), "failure result");
                    Check.Equal("body_mismatch", bad.Tag("reason"), "failure reason");
                    Check.Equal("error", m.Single("switchboard_origin_health_checks_total", "origin", "u-hc-legacy").Tag("reason"), "legacy failure reason");
                    Check.Equal("error", m.Single("switchboard_origin_health_checks_total", "origin", "u-hc-null").Tag("reason"), "null reason");
                }),

                PolicyTestKit.Case(S, "WebSocketInstruments", "WebSocket connections carry result and origin, active carries origin, tunnel duration is a histogram", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordWebSocketConnection("u-ws", "o9", TelemetryLabels.WebSocketResult.RejectedByOrigin);
                        SwitchboardTelemetry.RecordWebSocketActive("u-ws", "o9", 1);
                        SwitchboardTelemetry.RecordWebSocketActive("u-ws", "o9", -1);
                        SwitchboardTelemetry.RecordWebSocketTunnelDuration("u-ws", 12.5);
                        SwitchboardTelemetry.RecordWebSocketBytes("u-ws", 10, 0);
                        SwitchboardTelemetry.RecordWebSocket("u-ws-legacy", "o8", 1);
                    });
                    Sample conn = m.Single("switchboard_websocket_connections_total", "endpoint", "u-ws");
                    Check.Equal("o9", conn.Tag("origin"), "origin");
                    Check.Equal("rejected_by_origin", conn.Tag("result"), "result");
                    List<Sample> active = m.Where("switchboard_websocket_connections_active").Where(x => x.Tag("endpoint") == "u-ws").ToList();
                    Check.Equal(2, active.Count, "two active adjustments");
                    Check.True(active.All(a => a.Tag("origin") == "o9"), "active carries origin");
                    Check.Equal(0.0, active.Sum(a => a.Value), "balanced");
                    Check.Equal(12.5, m.Single("switchboard_websocket_tunnel_duration_seconds", "endpoint", "u-ws").Value, "duration");
                    Check.Equal(1, m.Where("switchboard_websocket_bytes_total").Count(x => x.Tag("endpoint") == "u-ws"), "only the non-zero direction recorded");
                    Sample legacy = m.Single("switchboard_websocket_connections_total", "endpoint", "u-ws-legacy");
                    Check.Equal("upgraded", legacy.Tag("result"), "legacy open counts as upgraded");
                    Check.Equal("o8", m.Single("switchboard_websocket_connections_active", "endpoint", "u-ws-legacy").Tag("origin"), "legacy active carries origin");
                }),

                PolicyTestKit.Case(S, "CorsInstruments", "cors_preflights_total carries result; cors_rejections_total carries endpoint", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordCorsPreflight("u-cors", true);
                        SwitchboardTelemetry.RecordCorsPreflight("u-cors", false);
                        SwitchboardTelemetry.RecordCorsRejection("u-cors");
                    });
                    List<string> results = m.Where("switchboard_cors_preflights_total").Where(x => x.Tag("endpoint") == "u-cors").Select(x => x.Tag("result") ?? "").ToList();
                    Check.True(results.SequenceEqual(new[] { "allowed", "rejected" }), "preflight results " + String.Join(",", results));
                    Check.Equal(1.0, m.Single("switchboard_cors_rejections_total", "endpoint", "u-cors").Value, "one rejection");
                }),

                PolicyTestKit.Case(S, "AffinityRoutingForwardingRetryInstruments", "affinity, rendezvous, route no-match, untrusted forwarding, Retry-After, and retry-delay instruments record their labels", () =>
                {
                    Metrics m = Metrics.Capture(() =>
                    {
                        SwitchboardTelemetry.RecordAffinityCookie("u-aff", TelemetryLabels.AffinityResult.InvalidSignature);
                        SwitchboardTelemetry.RecordRendezvousSelection("u-aff");
                        SwitchboardTelemetry.RecordRouteNoMatch(TelemetryLabels.NoMatchReason.Predicate);
                        SwitchboardTelemetry.RecordUntrustedForwardedHeaders("u-fwd");
                        SwitchboardTelemetry.RecordRetryAfterHonored("u-retry");
                        SwitchboardTelemetry.RecordRetryDelay("u-retry", 1.25);
                    });
                    Check.Equal("invalid_signature", m.Single("switchboard_affinity_cookie_total", "endpoint", "u-aff").Tag("result"), "affinity result");
                    Check.Equal(1.0, m.Single("switchboard_rendezvous_selections_total", "endpoint", "u-aff").Value, "rendezvous");
                    Check.True(m.Where("switchboard_route_no_match_total").Any(x => x.Tag("reason") == "predicate"), "no-match reason");
                    Check.Equal(1.0, m.Single("switchboard_untrusted_forwarded_headers_total", "endpoint", "u-fwd").Value, "untrusted forwarded");
                    Check.Equal(1.0, m.Single("switchboard_retry_after_honored_total", "endpoint", "u-retry").Value, "retry-after honored");
                    Check.Equal(1.25, m.Single("switchboard_retry_delay_seconds", "endpoint", "u-retry").Value, "retry delay");
                }),

                PolicyTestKit.Case(S, "HistogramBuckets", "Retry delay uses the latency buckets; tunnel duration has its own validated long-lived buckets", () =>
                {
                    Check.True(SwitchboardTelemetry.DurationHistogramNames.Contains("switchboard_retry_delay_seconds"), "retry delay uses duration buckets");
                    Check.True(SwitchboardTelemetry.TunnelDurationHistogramNames.Contains("switchboard_websocket_tunnel_duration_seconds"), "tunnel duration has tunnel buckets");
                    Check.False(SwitchboardTelemetry.DurationHistogramNames.Contains("switchboard_websocket_tunnel_duration_seconds"), "tunnel duration not on request buckets");
                    double[] original = SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds;
                    Check.Equal(0.1, original[0], "first tunnel bucket");
                    Check.Equal(86400.0, original[original.Length - 1], "last tunnel bucket");
                    Check.Throws<ArgumentException>(() => SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds = new double[] { 5, 1 }, "descending rejected");
                    Check.Throws<ArgumentException>(() => SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds = new double[0], "empty rejected");
                    try
                    {
                        SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds = new double[] { 1, 10 };
                        Check.Equal(2, SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds.Length, "custom buckets applied");
                    }
                    finally
                    {
                        SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds = original;
                    }
                }),

                PolicyTestKit.Case(S, "LabelVocabularyBounded", "Every label vocabulary value is lower-case snake case with no raw data", () =>
                {
                    List<string> values = new List<string>();
                    foreach (Type t in typeof(TelemetryLabels).GetNestedTypes())
                        foreach (System.Reflection.FieldInfo f in t.GetFields())
                            if (f.IsLiteral) values.Add((string)f.GetValue(null)!);
                    Check.True(values.Count >= 40, "vocabulary populated (" + values.Count + ")");
                    foreach (string v in values)
                        Check.True(v.Length > 0 && v.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'), "bounded label value '" + v + "'");
                })
            });
        }

        #endregion

        #region Unit-Reasons

        private static TestSuiteDescriptor ReasonSuite()
        {
            const string S = UnitReasons;
            return new TestSuiteDescriptor(S, "Telemetry reason classification (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(S, "ProbeStatusMismatch", "A non-2xx probe without rules fails with status_mismatch; the legacy overload still gives the text reason", () =>
                {
                    Check.False(HealthProbeEvaluator.Evaluate(500, null, null, out string? text, out string? code), "500 unhealthy");
                    Check.Equal("status_mismatch", code, "code");
                    Check.Contains(text ?? "", "HTTP 500", "text");
                    Check.False(HealthProbeEvaluator.Evaluate(500, null, null, out string? legacy), "legacy overload unhealthy");
                    Check.Contains(legacy ?? "", "HTTP 500", "legacy text");
                }),

                PolicyTestKit.Case(S, "ProbeRedirect", "A 3xx outside the expected set fails with redirect", () =>
                {
                    HealthCheckRules rules = new HealthCheckRules { ExpectedStatusCodes = "200" };
                    Check.False(HealthProbeEvaluator.Evaluate(302, null, rules, out _, out string? code), "302 unhealthy");
                    Check.Equal("redirect", code, "code");
                    Check.False(HealthProbeEvaluator.Evaluate(301, null, null, out _, out string? code2), "301 without rules unhealthy");
                    Check.Equal("redirect", code2, "code without rules");
                }),

                PolicyTestKit.Case(S, "ProbeBodyMismatch", "A body check miss fails with body_mismatch; success has no code", () =>
                {
                    HealthCheckRules rules = new HealthCheckRules { BodyContains = "READY" };
                    Check.False(HealthProbeEvaluator.Evaluate(200, "starting", rules, out _, out string? code), "body miss unhealthy");
                    Check.Equal("body_mismatch", code, "code");
                    Check.True(HealthProbeEvaluator.Evaluate(200, "READY", rules, out string? text, out string? none), "body hit healthy");
                    Check.True(none == null && text == null, "no code or text on success");
                }),

                PolicyTestKit.Case(S, "ProbeExceptionClassification", "Probe exceptions map to dns_error, tls_error, timeout, or connection_error", () =>
                {
                    Check.Equal("dns_error", HealthCheckService.ClassifyProbeException(new HttpRequestException("x", new SocketException((int)SocketError.HostNotFound))), "host not found");
                    Check.Equal("dns_error", HealthCheckService.ClassifyProbeException(new SocketException((int)SocketError.TryAgain)), "try again");
                    Check.Equal("dns_error", HealthCheckService.ClassifyProbeException(new HttpRequestException(HttpRequestError.NameResolutionError, "x")), "name resolution error code");
                    Check.Equal("connection_error", HealthCheckService.ClassifyProbeException(new HttpRequestException("x", new SocketException((int)SocketError.ConnectionRefused))), "refused");
                    Check.Equal("tls_error", HealthCheckService.ClassifyProbeException(new HttpRequestException("x", new AuthenticationException("bad cert"))), "tls");
                    Check.Equal("tls_error", HealthCheckService.ClassifyProbeException(new HttpRequestException(HttpRequestError.SecureConnectionError, "x")), "secure connection error code");
                    Check.Equal("timeout", HealthCheckService.ClassifyProbeException(new HttpRequestException("x", new TimeoutException())), "timeout");
                    Check.Equal("connection_error", HealthCheckService.ClassifyProbeException(new HttpRequestException("too many redirects")), "plain http error");
                }),

                PolicyTestKit.Case(S, "OutcomeDefaultCode", "AuthenticationOutcome.Fail defaults the failure code to invalid; success has none", () =>
                {
                    Check.Equal("invalid", AuthenticationOutcome.Fail("x").FailureCode, "default code");
                    Check.Equal("claim", AuthenticationOutcome.Fail("x", null, "claim").FailureCode, "explicit code");
                    Check.True(AuthenticationOutcome.Succeed("id", "ApiKey").FailureCode == null, "no code on success");
                }),

                PolicyTestKit.AsyncCase(S, "ApiKeyFailureCodes", "API key failures report missing, invalid, inactive, expired, and endpoint_not_allowed", async () =>
                {
                    ApiKeyAuthSettings settings = new ApiKeyAuthSettings
                    {
                        Enabled = true,
                        UseCredentialStore = true,
                        Keys = new List<StaticApiKey>
                        {
                            new StaticApiKey("live", "live-key"),
                            new StaticApiKey("old", "old-key") { Active = false }
                        }
                    };

                    Dictionary<string, Credential> store = new Dictionary<string, Credential>
                    {
                        ["cred-off"] = new Credential { Name = "off", Active = false, ApiKeyEndpoints = new List<string> { "*" } },
                        ["cred-expired"] = new Credential { Name = "exp", ExpiresUtc = DateTime.UtcNow.AddDays(-1), ApiKeyEndpoints = new List<string> { "*" } },
                        ["cred-other"] = new Credential { Name = "other", ApiKeyEndpoints = new List<string> { "other-endpoint" } },
                        ["cred-ok"] = new Credential { Name = "ok", ApiKeyEndpoints = new List<string> { "ep" } }
                    };
                    Func<string, CancellationToken, Task<Credential?>> lookup = (k, t) => Task.FromResult(store.TryGetValue(k, out Credential? c) ? c : null);

                    async Task<AuthenticationOutcome> Auth(string? key)
                    {
                        NameValueCollectionBuilder h = new NameValueCollectionBuilder();
                        if (key != null) h.Add(settings.HeaderName, key);
                        return await ApiKeyAuthenticator.AuthenticateAsync(PolicyTestKit.Facts(h.Build()), settings, "ep", lookup).ConfigureAwait(false);
                    }

                    Check.Equal("missing", (await Auth(null)).FailureCode, "missing");
                    Check.Equal("invalid", (await Auth("nope")).FailureCode, "unknown key");
                    Check.Equal("inactive", (await Auth("old-key")).FailureCode, "inactive static key");
                    Check.Equal("inactive", (await Auth("cred-off")).FailureCode, "inactive credential");
                    Check.Equal("expired", (await Auth("cred-expired")).FailureCode, "expired credential");
                    Check.Equal("endpoint_not_allowed", (await Auth("cred-other")).FailureCode, "credential scoped elsewhere");
                    AuthenticationOutcome live = await Auth("live-key");
                    Check.True(live.Success && live.FailureCode == null, "active static key succeeds");
                    AuthenticationOutcome ok = await Auth("cred-ok");
                    Check.True(ok.Success && ok.FailureCode == null, "scoped credential succeeds");
                }),

                PolicyTestKit.AsyncCase(S, "InactiveStaticKeyDoesNotShadowActiveDuplicate", "An inactive key sharing a secret with an active key does not block authentication", async () =>
                {
                    ApiKeyAuthSettings settings = new ApiKeyAuthSettings
                    {
                        Enabled = true,
                        Keys = new List<StaticApiKey>
                        {
                            new StaticApiKey("retired", "shared-key") { Active = false },
                            new StaticApiKey("current", "shared-key")
                        }
                    };
                    NameValueCollectionBuilder h = new NameValueCollectionBuilder();
                    h.Add(settings.HeaderName, "shared-key");
                    AuthenticationOutcome outcome = await ApiKeyAuthenticator.AuthenticateAsync(PolicyTestKit.Facts(h.Build()), settings, "ep", null).ConfigureAwait(false);
                    Check.True(outcome.Success, "authenticated");
                    Check.Equal("current", outcome.Identity, "active key identity");
                }),

                PolicyTestKit.AsyncCase(S, "JwtFailureCodes", "JWT failures report missing, expired, not_yet_valid, signature, issuer, audience, claim, and malformed", async () =>
                {
                    DateTime now = DateTime.UtcNow;
                    using (JwtAuthenticator jwt = new JwtAuthenticator((u, t) => Task.FromResult("{\"keys\":[]}"), () => now))
                    {
                        JwtAuthSettings settings = new JwtAuthSettings { Enabled = true, SigningKey = JwtSecret, ClockSkewSeconds = 0 };
                        JwtAuthSettings strict = new JwtAuthSettings
                        {
                            Enabled = true,
                            SigningKey = JwtSecret,
                            ValidIssuers = new List<string> { "https://issuer.test" },
                            ValidAudiences = new List<string> { "api" }
                        };
                        JwtAuthSettings claims = new JwtAuthSettings
                        {
                            Enabled = true,
                            SigningKey = JwtSecret,
                            RequiredClaims = new Dictionary<string, string> { ["scope"] = "admin" }
                        };

                        Check.Equal("missing", (await jwt.ValidateAsync(null, settings).ConfigureAwait(false)).FailureCode, "missing");
                        Check.Equal("missing", (await jwt.AuthenticateAsync(PolicyTestKit.Facts(), settings).ConfigureAwait(false)).FailureCode, "no Authorization header");
                        Check.Equal("expired", (await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(-10), now.AddMinutes(-20)), settings).ConfigureAwait(false)).FailureCode, "expired");
                        Check.Equal("not_yet_valid", (await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(20), now.AddMinutes(10)), settings).ConfigureAwait(false)).FailureCode, "not yet valid");
                        Check.Equal("signature", (await jwt.ValidateAsync(Token(OtherSecret, now.AddMinutes(10), null), settings).ConfigureAwait(false)).FailureCode, "wrong key");
                        Check.Equal("issuer", (await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(10), null, "https://evil.test", "api"), strict).ConfigureAwait(false)).FailureCode, "issuer");
                        Check.Equal("audience", (await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(10), null, "https://issuer.test", "other"), strict).ConfigureAwait(false)).FailureCode, "audience");
                        Check.Equal("claim", (await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(10), null), claims).ConfigureAwait(false)).FailureCode, "missing claim");
                        Check.Equal("claim", (await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(10), null, null, null, "scope", "read"), claims).ConfigureAwait(false)).FailureCode, "wrong claim value");
                        string malformed = (await jwt.ValidateAsync("not-a-jwt", settings).ConfigureAwait(false)).FailureCode ?? "";
                        Check.True(malformed == "malformed" || malformed == "invalid", "malformed token code (" + malformed + ")");
                        AuthenticationOutcome good = await jwt.ValidateAsync(Token(JwtSecret, now.AddMinutes(10), null), settings).ConfigureAwait(false);
                        Check.True(good.Success && good.FailureCode == null, "valid token succeeds");
                    }
                })
            });
        }

        #endregion

        #region Unit-Origin-Log-Flags

        private static TestSuiteDescriptor OriginLogFlagSuite()
        {
            const string S = UnitOriginLogFlags;
            return new TestSuiteDescriptor(S, "Origin LogRequest/LogResponse persistence and projection (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(S, "ReloadAppliesLogFlags", "Configuration reload copies LogRequest and LogResponse onto the runtime origin, both on and off", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        OriginServerConfig cfg = await db.Client.OriginServers.CreateAsync(new OriginServerConfig
                        {
                            Identifier = "logged",
                            Hostname = "localhost",
                            Port = 9100,
                            LogRequest = true,
                            LogResponse = true
                        }).ConfigureAwait(false);

                        SwitchboardSettings settings = new SwitchboardSettings();
                        using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _QuietLogging))
                        {
                            await svc.ReloadAsync().ConfigureAwait(false);
                            OriginServer origin = settings.Origins.Single(o => o.Identifier == "logged");
                            Check.True(origin.LogRequest, "LogRequest applied");
                            Check.True(origin.LogResponse, "LogResponse applied");
                            Check.False(origin.LogRequestBody, "LogRequestBody untouched");

                            cfg.LogRequest = false;
                            cfg.LogResponse = false;
                            cfg.LogResponseBody = true;
                            await db.Client.OriginServers.UpdateAsync(cfg).ConfigureAwait(false);
                            await svc.ReloadAsync().ConfigureAwait(false);
                            origin = settings.Origins.Single(o => o.Identifier == "logged");
                            Check.False(origin.LogRequest, "LogRequest cleared");
                            Check.False(origin.LogResponse, "LogResponse cleared");
                            Check.True(origin.LogResponseBody, "LogResponseBody applied");
                        }
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(S, "ImportCopiesLogFlags", "Importing origins from the settings file keeps LogRequest and LogResponse", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Origins.Add(new OriginServer { Identifier = "imp-on", Name = "imp-on", Hostname = "localhost", Port = 9101, LogRequest = true, LogResponse = true });
                        settings.Origins.Add(new OriginServer { Identifier = "imp-off", Name = "imp-off", Hostname = "localhost", Port = 9102 });
                        SettingsImportService import = new SettingsImportService(settings, db.Client, _QuietLogging);
                        await import.ImportAsync().ConfigureAwait(false);

                        OriginServerConfig? on = await db.Client.OriginServers.GetByIdentifierAsync("imp-on").ConfigureAwait(false);
                        OriginServerConfig? off = await db.Client.OriginServers.GetByIdentifierAsync("imp-off").ConfigureAwait(false);
                        Check.True(on != null && on.LogRequest && on.LogResponse, "flags imported on");
                        Check.True(off != null && !off.LogRequest && !off.LogResponse, "flags imported off");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.Case(S, "RuntimeDefaultsOff", "A runtime origin logs neither requests nor responses by default", () =>
                {
                    OriginServer o = new OriginServer();
                    Check.False(o.LogRequest, "LogRequest default off");
                    Check.False(o.LogResponse, "LogResponse default off");
                })
            });
        }

        #endregion

        #region Integration-Origin-Logging

        private static TestSuiteDescriptor OriginLoggingSuite()
        {
            const string S = IntOriginLogging;
            return new TestSuiteDescriptor(S, "Origin LogRequest/LogResponse (integration)", new List<TestCaseDescriptor>
            {
                Run(S, "RequestAndResponseLogged", "LogRequest and LogResponse log method, origin URL, endpoint, request id, client, status, duration, and size", 1,
                    s => { Ep(s, "olog"); s.Origins[0].LogRequest = true; s.Origins[0].LogResponse = true; },
                    async (h, m, logs) =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users?page=2").ConfigureAwait(false);
                        V6IntKit.Status(200, r, "proxied");
                        string requestId = r.Header("x-sb-request-id") ?? "";
                        Check.True(requestId.Length > 0, "request id returned");

                        string req = await logs.WaitForAsync(l => l.Contains("origin o1 request:")).ConfigureAwait(false);
                        Check.Contains(req, "GET http://127.0.0.1:", "method and origin URL");
                        Check.Contains(req, "/api/users?page=2", "path and query");
                        Check.Contains(req, "endpoint olog", "endpoint");
                        Check.Contains(req, "request " + requestId, "request id");
                        Check.Contains(req, "client 127.0.0.1", "client");
                        Check.Contains(req, "attempt 1", "attempt");

                        string resp = await logs.WaitForAsync(l => l.Contains("origin o1 response:")).ConfigureAwait(false);
                        Check.Contains(resp, "status 200", "status");
                        Check.Contains(resp, "ms, ", "duration");
                        Check.Contains(resp, r.Body.Length + " bytes", "relayed size matches body");
                        Check.Contains(resp, "request " + requestId, "response request id");
                    }),

                Run(S, "FlagsOffNothingLogged", "With LogRequest and LogResponse off, no per-origin request or response lines are logged", 1,
                    s => Ep(s, "olog-off"),
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                        await logs.WaitForAsync(l => l.Contains("completed request")).ConfigureAwait(false);
                        Check.False(logs.Any(l => l.Contains("origin o1 request:")), "no request line");
                        Check.False(logs.Any(l => l.Contains("origin o1 response:")), "no response line");
                    }),

                Run(S, "RequestOnly", "LogRequest alone logs the request but not the response", 1,
                    s => { Ep(s, "olog-req"); s.Origins[0].LogRequest = true; },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                        await logs.WaitForAsync(l => l.Contains("origin o1 request:")).ConfigureAwait(false);
                        await logs.WaitForAsync(l => l.Contains("completed request")).ConfigureAwait(false);
                        Check.False(logs.Any(l => l.Contains("origin o1 response:")), "no response line");
                    }),

                Run(S, "ResponseOnlyPostBody", "LogResponse alone logs the response; the request line is absent", 1,
                    s => { Ep(s, "olog-resp"); s.Origins[0].LogResponse = true; },
                    async (h, m, logs) =>
                    {
                        V6Response r = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{\"name\":\"x\"}").ConfigureAwait(false);
                        V6IntKit.Status(201, r, "proxied POST");
                        string resp = await logs.WaitForAsync(l => l.Contains("origin o1 response:")).ConfigureAwait(false);
                        Check.Contains(resp, "status 201", "status");
                        Check.False(logs.Any(l => l.Contains("origin o1 request:")), "no request line");
                    }),

                Run(S, "TimeoutResponseLogged", "LogResponse logs the timeout phase when the origin never answers", 1,
                    s => { Ep(s, "olog-to").Timeouts.ResponseHeadersTimeoutMs = 300; s.Origins[0].LogResponse = true; },
                    async (h, m, logs) =>
                    {
                        h.Origins[0].ArtificialDelayMs = 2000;
                        V6IntKit.Status(504, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "timed out");
                        string resp = await logs.WaitForAsync(l => l.Contains("origin o1 response:")).ConfigureAwait(false);
                        Check.Contains(resp, "response: none", "no response");
                        Check.Contains(resp, "response_headers timeout", "phase");
                    }),

                Run(S, "OtherOriginNotLogged", "Only the origin with the flag logs; requests to other origins are silent", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "olog-two");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.OriginBindings = new List<OriginBinding> { new OriginBinding("o2") };
                        s.Origins[0].LogRequest = true;
                    },
                    async (h, m, logs) =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "served by o2");
                        await logs.WaitForAsync(l => l.Contains("completed request")).ConfigureAwait(false);
                        Check.False(logs.Any(l => l.Contains(" request: GET")), "no origin request line for o2");
                    })
            });
        }

        #endregion

        #region Integration-Rejections

        private static TestSuiteDescriptor RejectionSuite()
        {
            const string S = IntRejections;
            return new TestSuiteDescriptor(S, "Gateway rejection policy labels (integration)", new List<TestCaseDescriptor>
            {
                Run(S, "NoRoutePath", "An unknown path is counted as route_no_match{reason=path} and rejection{policy=no_route,endpoint=none}", 1,
                    s => Ep(s, "rej-path"),
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/no/such/route").ConfigureAwait(false), "no route");
                        Check.Equal(1.0, m.Sum("switchboard_route_no_match_total", "reason", "path"), "no-match path");
                        Sample rej = m.Single("switchboard_gateway_rejections_total", "policy", "no_route");
                        Check.Equal("none", rej.Tag("endpoint"), "endpoint none");
                        Check.Equal("400", rej.Tag("reason"), "status");
                    }),

                Run(S, "NoRouteHost", "A route whose endpoint rejects the Host is counted as reason=host, policy=host_mismatch", 1,
                    s => Ep(s, "rej-host").Hosts = new List<string> { "api.example.test" },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(400, await V6IntKit.GetHostAsync(h, "other.example.test", "/api/users").ConfigureAwait(false), "host mismatch");
                        Check.Equal(1.0, m.Sum("switchboard_route_no_match_total", "reason", "host"), "no-match host");
                        Check.Equal(1.0, m.Sum("switchboard_gateway_rejections_total", "policy", "host_mismatch"), "host_mismatch rejection");
                        V6IntKit.Status(200, await V6IntKit.GetHostAsync(h, "api.example.test", "/api/users").ConfigureAwait(false), "matching host proxied");
                        Check.Equal(1.0, m.Sum("switchboard_route_no_match_total"), "matching host not counted");
                    }),

                Run(S, "NoRoutePredicate", "A route and host match but a match condition fails: reason=predicate, policy=predicate_mismatch", 1,
                    s => Ep(s, "rej-pred").MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "x-tenant", MatchConditionOperatorEnum.Equals, "blue") },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/api/users", "x-tenant", "red").ConfigureAwait(false), "predicate mismatch");
                        Check.Equal(1.0, m.Sum("switchboard_route_no_match_total", "reason", "predicate"), "no-match predicate");
                        Check.Equal(1.0, m.Sum("switchboard_gateway_rejections_total", "policy", "predicate_mismatch"), "predicate_mismatch rejection");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "x-tenant", "blue").ConfigureAwait(false), "matching predicate proxied");
                    }),

                Run(S, "IpFilterDenied", "An IP-filter denial is a rejection with policy=ip_filter and the endpoint", 1,
                    s => Ep(s, "rej-ip").IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.1/32" } },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "denied");
                        Sample rej = m.Single("switchboard_gateway_rejections_total", "policy", "ip_filter");
                        Check.Equal("rej-ip", rej.Tag("endpoint"), "endpoint");
                        Check.Equal("403", rej.Tag("reason"), "status");
                    }),

                Run(S, "MaintenanceDefaultBody", "Maintenance counts maintenance_responses_total{endpoint,status}, one rejection with policy=maintenance, and logs a line", 1,
                    s => Ep(s, "rej-mnt").Maintenance = new MaintenancePolicy { Enabled = true, RetryAfterSeconds = 30 },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "maintenance");
                        Sample mnt = m.Single("switchboard_maintenance_responses_total", "endpoint", "rej-mnt");
                        Check.Equal("503", mnt.Tag("status"), "status");
                        Check.Equal(1, m.Where("switchboard_gateway_rejections_total").Count(x => x.Tag("policy") == "maintenance"), "exactly one rejection");
                        string line = await logs.WaitForAsync(l => l.Contains("in maintenance")).ConfigureAwait(false);
                        Check.Contains(line, "rej-mnt", "endpoint in log");
                        Check.Contains(line, "/api/users", "path in log");
                        Check.Contains(line, "with 503", "status in log");
                        Check.Equal(0, h.Origins[0].RequestCount, "origin not called");
                    }),

                Run(S, "MaintenanceCustomBody", "A custom maintenance body and status are counted once with the configured status", 1,
                    s => Ep(s, "rej-mnt2").Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 418, Body = "{\"down\":true}", ContentType = "application/json" },
                    async (h, m, logs) =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(418, r, "custom maintenance");
                        Check.Equal("418", m.Single("switchboard_maintenance_responses_total", "endpoint", "rej-mnt2").Tag("status"), "status");
                        Sample rej = m.Single("switchboard_gateway_rejections_total", "policy", "maintenance");
                        Check.Equal("418", rej.Tag("reason"), "rejection status");
                    }),

                Run(S, "BodyTooLarge", "An oversized body is a rejection with policy=body_too_large", 1,
                    s => { ApiEndpoint ep = Ep(s, "rej-big"); ep.MaxRequestBodySize = 16; },
                    async (h, m, logs) =>
                    {
                        V6Response r = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, new string('x', 200)).ConfigureAwait(false);
                        V6IntKit.Status(413, r, "too large");
                        Check.Equal("413", m.Single("switchboard_gateway_rejections_total", "policy", "body_too_large").Tag("reason"), "status");
                    }),

                Run(S, "TimeoutPolicyAndSpans", "An origin timeout is a rejection with policy=timeout; the proxy span carries the timeout phase and a reject span is emitted", 1,
                    s => Ep(s, "rej-to").Timeouts.ResponseHeadersTimeoutMs = 300,
                    async (h, m, logs) =>
                    {
                        h.Origins[0].ArtificialDelayMs = 2000;
                        using (Spans spans = new Spans())
                        {
                            V6IntKit.Status(504, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "timeout");
                            Check.Equal("504", m.Single("switchboard_gateway_rejections_total", "policy", "timeout").Tag("reason"), "status");
                            Check.Equal(1.0, m.Sum("switchboard_timeouts_total", "phase", "response_headers"), "timeout counted");
                            Activity proxy = await spans.WaitForAsync("proxy rej-to").ConfigureAwait(false);
                            Check.Equal("response_headers", proxy.GetTagItem("switchboard.timeout.phase") as string, "timeout phase on proxy span");
                            Check.Equal(ActivityStatusCode.Error, proxy.Status, "proxy span error");
                            Activity reject = await spans.WaitForAsync("reject rej-to").ConfigureAwait(false);
                            Check.Equal("timeout", reject.GetTagItem("switchboard.rejection.policy") as string, "reject policy");
                            Check.Equal(504, (int)(reject.GetTagItem("http.response.status_code") ?? 0), "reject status");
                            Check.Equal(ActivityStatusCode.Error, reject.Status, "5xx reject span is an error");
                        }
                    }),

                Run(S, "RejectSpanFor4xx", "A 4xx rejection produces a reject span with policy, status, path, and request id, without error status", 1,
                    s => Ep(s, "rej-span").IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.1/32" } },
                    async (h, m, logs) =>
                    {
                        using (Spans spans = new Spans())
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users", "traceparent", "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01").ConfigureAwait(false);
                            V6IntKit.Status(403, r, "denied");
                            Activity reject = await spans.WaitForAsync("reject rej-span").ConfigureAwait(false);
                            Check.Equal("ip_filter", reject.GetTagItem("switchboard.rejection.policy") as string, "policy");
                            Check.Equal(403, (int)(reject.GetTagItem("http.response.status_code") ?? 0), "status");
                            Check.Equal("/api/users", reject.GetTagItem("url.path") as string, "path");
                            Check.Equal(r.Header("x-sb-request-id"), reject.GetTagItem("switchboard.request_id") as string, "request id");
                            Check.Equal(ActivityStatusCode.Unset, reject.Status, "4xx not an error");
                            Check.Equal("4bf92f3577b34da6a3ce929d0e0e4736", reject.TraceId.ToHexString(), "continues the client's trace");
                            Check.Equal(0, spans.Count("proxy rej-span"), "no proxy span");
                        }
                    }),

                Run(S, "NoOriginPolicy", "An endpoint with no available origin is a rejection with policy=no_origin", 1,
                    s => Ep(s, "rej-none").OriginServers = new List<string> { "missing-origin" },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(502, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "no origin");
                        Check.Equal("rej-none", m.Single("switchboard_gateway_rejections_total", "policy", "no_origin").Tag("endpoint"), "endpoint");
                    }),

                Run(S, "PinnedUnavailablePolicy", "A Reject pinning rule whose origin is down is a rejection with policy=pinned_unavailable", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "rej-pin");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.PinningRules = new List<PinningRule>
                        {
                            new PinningRule { Name = "to-o2", KeySource = RequestKeySourceEnum.Header, KeyName = "x-pin", Values = new List<string> { "v" }, Origin = "o2", Fallback = PinningFallbackEnum.Reject }
                        };
                    },
                    async (h, m, logs) =>
                    {
                        h.Origins[1].HealthStatusCode = 500;
                        await WaitUntilAsync(() => !h.Settings.Origins[1].Healthy, "o2 unhealthy", 20000).ConfigureAwait(false);
                        V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/api/users", "x-pin", "v").ConfigureAwait(false), "pinned origin down");
                        Check.Equal("503", m.Single("switchboard_gateway_rejections_total", "policy", "pinned_unavailable").Tag("reason"), "status");
                    }),

                Run(S, "OriginCapacityPolicy", "Exceeding an origin's request threshold is a rejection with policy=origin_capacity", 1,
                    s => { Ep(s, "rej-cap"); s.Origins[0].RateLimitRequestsThreshold = 1; },
                    async (h, m, logs) =>
                    {
                        h.Origins[0].ArtificialDelayMs = 2000;
                        List<Task<V6Response>> burst = new List<Task<V6Response>>();
                        for (int i = 0; i < 5; i++) burst.Add(V6IntKit.GetAsync(h, "/api/users"));
                        V6Response[] results = await Task.WhenAll(burst).ConfigureAwait(false);
                        int limited = results.Count(r => r.Status == 429);
                        Check.True(limited >= 1, "at least one 429 (" + String.Join(",", results.Select(r => r.Status)) + ")");
                        Check.Equal((double)limited, m.Sum("switchboard_gateway_rejections_total", "policy", "origin_capacity"), "each 429 labeled origin_capacity");
                    })
            });
        }

        #endregion

        #region Integration-Auth

        private static TestSuiteDescriptor AuthSuite()
        {
            const string S = IntAuth;
            return new TestSuiteDescriptor(S, "Auth failure scheme and reason labels (integration)", new List<TestCaseDescriptor>
            {
                Run(S, "ApiKeyReasons", "API key failures are labeled scheme=ApiKey with reason missing, invalid, inactive; success is not counted", 1,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "auth-key");
                        ep.Authentication.ApiKey = new ApiKeyAuthSettings
                        {
                            Enabled = true,
                            Keys = new List<StaticApiKey> { new StaticApiKey("good", "good-key"), new StaticApiKey("old", "old-key") { Active = false } }
                        };
                    },
                    async (h, m, logs) =>
                    {
                        string header = h.Settings.Endpoints[0].Authentication.ApiKey.HeaderName;
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false), "missing");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", header, "bad-key").ConfigureAwait(false), "invalid");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", header, "old-key").ConfigureAwait(false), "inactive");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/secure", header, "good-key").ConfigureAwait(false), "valid");

                        List<Sample> failures = m.Where("switchboard_auth_failures_total").Where(x => x.Tag("endpoint") == "auth-key").ToList();
                        Check.True(failures.Select(f => f.Tag("reason")).SequenceEqual(new[] { "missing", "invalid", "inactive" }), "reasons " + String.Join(",", failures.Select(f => f.Tag("reason"))));
                        Check.True(failures.All(f => f.Tag("scheme") == "ApiKey" && f.Tag("method") == "ApiKey"), "scheme and method");
                        Check.Equal(3.0, m.Sum("switchboard_gateway_rejections_total", "policy", "auth"), "three auth rejections");
                    }),

                Run(S, "JwtReasons", "JWT failures are labeled scheme=Jwt with reason missing, expired, signature, claim", 1,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "auth-jwt");
                        ep.Authentication.Jwt = new JwtAuthSettings
                        {
                            Enabled = true,
                            SigningKey = JwtSecret,
                            RequiredClaims = new Dictionary<string, string> { ["scope"] = "api" }
                        };
                    },
                    async (h, m, logs) =>
                    {
                        DateTime now = DateTime.UtcNow;
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false), "missing");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", "Authorization", "Bearer " + Token(JwtSecret, now.AddMinutes(-10), now.AddMinutes(-30), null, null, "scope", "api")).ConfigureAwait(false), "expired");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", "Authorization", "Bearer " + Token(OtherSecret, now.AddMinutes(10), null, null, null, "scope", "api")).ConfigureAwait(false), "signature");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", "Authorization", "Bearer " + Token(JwtSecret, now.AddMinutes(10), null)).ConfigureAwait(false), "claim");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/secure", "Authorization", "Bearer " + Token(JwtSecret, now.AddMinutes(10), null, null, null, "scope", "api")).ConfigureAwait(false), "valid");

                        List<Sample> failures = m.Where("switchboard_auth_failures_total").Where(x => x.Tag("endpoint") == "auth-jwt").ToList();
                        Check.True(failures.Select(f => f.Tag("reason")).SequenceEqual(new[] { "missing", "expired", "signature", "claim" }), "reasons " + String.Join(",", failures.Select(f => f.Tag("reason"))));
                        Check.True(failures.All(f => f.Tag("scheme") == "Jwt"), "scheme Jwt");
                    }),

                Run(S, "CombinedSchemeReason", "With ApiKey+Jwt the more specific reason wins over a missing credential of the other scheme", 1,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "auth-both");
                        ep.Authentication.ApiKey = new ApiKeyAuthSettings { Enabled = true, Keys = new List<StaticApiKey> { new StaticApiKey("good", "good-key") } };
                        ep.Authentication.Jwt = new JwtAuthSettings { Enabled = true, SigningKey = JwtSecret };
                    },
                    async (h, m, logs) =>
                    {
                        string header = h.Settings.Endpoints[0].Authentication.ApiKey.HeaderName;
                        DateTime now = DateTime.UtcNow;
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false), "nothing presented");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", "Authorization", "Bearer " + Token(JwtSecret, now.AddMinutes(-10), now.AddMinutes(-30))).ConfigureAwait(false), "expired jwt, no key");
                        V6IntKit.Status(401, await V6IntKit.GetAsync(h, "/api/secure", header, "bad-key").ConfigureAwait(false), "bad key, no jwt");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/secure", header, "good-key").ConfigureAwait(false), "key succeeds");

                        List<Sample> failures = m.Where("switchboard_auth_failures_total").Where(x => x.Tag("endpoint") == "auth-both").ToList();
                        Check.True(failures.Select(f => f.Tag("reason")).SequenceEqual(new[] { "missing", "expired", "invalid" }), "reasons " + String.Join(",", failures.Select(f => f.Tag("reason"))));
                        Check.True(failures.All(f => f.Tag("scheme") == "ApiKey+Jwt"), "combined scheme");
                    }),

                Run(S, "CallbackFailureIsAuthRejection", "A callback authentication failure is a rejection with policy=auth but not a built-in auth failure", 1,
                    s => Ep(s, "auth-cb"),
                    async (h, m, logs) =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false);
                        Check.True(r.Status == 401 || r.Status == 403, "callback denied (" + r.Status + ")");
                        Check.Equal(1.0, m.Sum("switchboard_gateway_rejections_total", "policy", "auth"), "auth rejection");
                        Check.Equal(0.0, m.Sum("switchboard_auth_failures_total"), "built-in counter untouched");
                    }),

                Run(S, "AuthSchemeOnProxySpan", "A request authenticated by API key carries switchboard.auth.scheme on its proxy span", 1,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "auth-span");
                        ep.Authentication.ApiKey = new ApiKeyAuthSettings { Enabled = true, Keys = new List<StaticApiKey> { new StaticApiKey("good", "good-key") } };
                    },
                    async (h, m, logs) =>
                    {
                        using (Spans spans = new Spans())
                        {
                            string header = h.Settings.Endpoints[0].Authentication.ApiKey.HeaderName;
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/secure", header, "good-key").ConfigureAwait(false), "valid");
                            Activity proxy = await spans.WaitForAsync("proxy auth-span").ConfigureAwait(false);
                            Check.Equal("ApiKey", proxy.GetTagItem("switchboard.auth.scheme") as string, "auth scheme");
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "unauthenticated route");
                            await WaitUntilAsync(() => spans.Count("proxy auth-span") == 2, "second span").ConfigureAwait(false);
                            Check.True(spans.Named("proxy auth-span")[1].GetTagItem("switchboard.auth.scheme") == null, "no scheme without auth");
                        }
                    })
            });
        }

        #endregion

        #region Integration-Traffic

        private static TestSuiteDescriptor TrafficSuite()
        {
            const string S = IntTraffic;
            return new TestSuiteDescriptor(S, "Rate limit, CORS, affinity, forwarding, and retry telemetry (integration)", new List<TestCaseDescriptor>
            {
                Run(S, "RateLimitKeySourceHeader", "A header-keyed rate limit labels rate_limited_total{key_source=Header} and the proxy span key source", 1,
                    s => Ep(s, "tr-rl").RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 60, KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant" },
                    async (h, m, logs) =>
                    {
                        using (Spans spans = new Spans())
                        {
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "x-tenant", "acme").ConfigureAwait(false), "first allowed");
                            V6IntKit.Status(429, await V6IntKit.GetAsync(h, "/api/users", "x-tenant", "acme").ConfigureAwait(false), "second limited");
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "x-tenant", "other").ConfigureAwait(false), "other tenant allowed");
                            Sample rl = m.Single("switchboard_rate_limited_total", "endpoint", "tr-rl");
                            Check.Equal("Header", rl.Tag("key_source"), "key source");
                            Check.True(!rl.Tags.Values.Any(v => v.Contains("acme")), "raw key never a label");
                            Check.Equal("429", m.Single("switchboard_gateway_rejections_total", "policy", "rate_limit").Tag("reason"), "rejection");
                            Activity proxy = await spans.WaitForAsync("proxy tr-rl").ConfigureAwait(false);
                            Check.Equal("Header", proxy.GetTagItem("switchboard.ratelimit.key_source") as string, "span key source");
                        }
                    }),

                Run(S, "RateLimitKeySourceGlobal", "A global rate limit labels key_source=Global", 1,
                    s => Ep(s, "tr-rlg").RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 60, KeySource = RequestKeySourceEnum.Global },
                    async (h, m, logs) =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(429, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "limited");
                        Check.Equal("Global", m.Single("switchboard_rate_limited_total", "endpoint", "tr-rlg").Tag("key_source"), "key source");
                    }),

                Run(S, "CorsPreflightsAndRejections", "Preflights are counted allowed/rejected; a disallowed simple request counts cors_rejections_total; same-policy allowed requests do not", 1,
                    s => Ep(s, "tr-cors").Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://good.example" }, AllowedMethods = new List<string> { "GET" } },
                    async (h, m, logs) =>
                    {
                        V6Response okPre = await V6IntKit.SendAsync(h, HttpMethod.Options, "/api/users", null, null, "Origin", "https://good.example", "Access-Control-Request-Method", "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, okPre, "allowed preflight");
                        V6Response badPre = await V6IntKit.SendAsync(h, HttpMethod.Options, "/api/users", null, null, "Origin", "https://evil.example", "Access-Control-Request-Method", "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, badPre, "rejected preflight still 204");
                        List<string> results = m.Where("switchboard_cors_preflights_total").Where(x => x.Tag("endpoint") == "tr-cors").Select(x => x.Tag("result") ?? "").ToList();
                        Check.True(results.SequenceEqual(new[] { "allowed", "rejected" }), "preflight results " + String.Join(",", results));
                        Check.Equal("204", m.Single("switchboard_gateway_rejections_total", "policy", "cors_preflight_rejected").Tag("reason"), "rejected preflight is a rejection");

                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "Origin", "https://good.example").ConfigureAwait(false), "allowed simple");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "no origin header");
                        Check.Equal(0.0, m.Sum("switchboard_cors_rejections_total"), "nothing rejected yet");
                        V6Response bad = await V6IntKit.GetAsync(h, "/api/users", "Origin", "https://evil.example").ConfigureAwait(false);
                        V6IntKit.Status(200, bad, "disallowed simple request still proxied");
                        V6IntKit.NoHeader(bad, "Access-Control-Allow-Origin", "no ACAO");
                        Check.Equal(1.0, m.Single("switchboard_cors_rejections_total", "endpoint", "tr-cors").Value, "one CORS rejection");
                    }),

                Run(S, "AffinityCookieOutcomes", "Affinity cookies count miss+issued, hit (no reissue), and invalid_signature+issued", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "tr-aff");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-aff" };
                        s.AffinityCookieSecret = "telemetry-affinity-secret";
                    },
                    async (h, m, logs) =>
                    {
                        V6Response first = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(200, first, "first");
                        string setCookie = first.Header("Set-Cookie") ?? "";
                        Check.Contains(setCookie, "sb-aff=", "cookie issued");
                        string cookie = setCookie.Split(';')[0];
                        Check.True(AffinityResults(m, "tr-aff").SequenceEqual(new[] { "miss", "issued" }), "first: " + String.Join(",", AffinityResults(m, "tr-aff")));

                        V6Response second = await V6IntKit.GetAsync(h, "/api/users", "Cookie", cookie).ConfigureAwait(false);
                        V6IntKit.ServedBy(first.OriginId!, second, "sticky by cookie");
                        Check.True(second.Header("Set-Cookie") == null, "no reissue");
                        Check.True(AffinityResults(m, "tr-aff").SequenceEqual(new[] { "miss", "issued", "hit" }), "second: " + String.Join(",", AffinityResults(m, "tr-aff")));

                        V6Response tampered = await V6IntKit.GetAsync(h, "/api/users", "Cookie", "sb-aff=forged.value").ConfigureAwait(false);
                        V6IntKit.Status(200, tampered, "tampered still served");
                        Check.True(AffinityResults(m, "tr-aff").SequenceEqual(new[] { "miss", "issued", "hit", "invalid_signature", "issued" }), "tampered: " + String.Join(",", AffinityResults(m, "tr-aff")));
                    }),

                Run(S, "AffinityCookieStale", "A valid cookie naming an unavailable origin counts stale and a new cookie is issued", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "tr-stale");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.OriginBindings = new List<OriginBinding> { new OriginBinding("o1") { Priority = 0 }, new OriginBinding("o2") { Priority = 1 } };
                        ep.Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-aff" };
                        s.AffinityCookieSecret = "telemetry-affinity-secret";
                    },
                    async (h, m, logs) =>
                    {
                        V6Response first = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.ServedBy("o1", first, "first on o1");
                        string cookie = (first.Header("Set-Cookie") ?? "").Split(';')[0];
                        h.Origins[0].HealthStatusCode = 500;
                        await WaitUntilAsync(() => !h.Settings.Origins[0].Healthy, "o1 unhealthy", 20000).ConfigureAwait(false);
                        V6Response second = await V6IntKit.GetAsync(h, "/api/users", "Cookie", cookie).ConfigureAwait(false);
                        V6IntKit.ServedBy("o2", second, "failed over to o2");
                        Check.Contains(second.Header("Set-Cookie") ?? "", "sb-aff=", "reissued");
                        Check.True(AffinityResults(m, "tr-stale").SequenceEqual(new[] { "miss", "issued", "stale", "issued" }), "results: " + String.Join(",", AffinityResults(m, "tr-stale")));
                    }),

                Run(S, "RendezvousSelections", "Sticky (rendezvous-hash) selections are counted per endpoint; plain load balancing is not", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "tr-rv");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.StickySessionEnabled = true;
                        ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                        ep.Affinity.KeyName = "x-user";
                    },
                    async (h, m, logs) =>
                    {
                        for (int i = 0; i < 4; i++)
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "x-user", "user-" + i).ConfigureAwait(false), "sticky " + i);
                        Check.Equal(4, m.Where("switchboard_rendezvous_selections_total").Count(x => x.Tag("endpoint") == "tr-rv"), "one sample per selection");
                        Check.Equal(4.0, m.Sum("switchboard_rendezvous_selections_total", "endpoint", "tr-rv"), "four rendezvous selections");
                        Check.Equal(4.0, m.Sum("switchboard_lb_selections_total", "endpoint", "tr-rv"), "selections still counted");
                    }),

                Run(S, "UntrustedForwardedHeaders", "Forwarding headers from an untrusted peer are counted once per request; requests without them are not", 1,
                    s => Ep(s, "tr-fwd"),
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "plain");
                        Check.Equal(0.0, m.Sum("switchboard_untrusted_forwarded_headers_total"), "plain not counted");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "6.6.6.6", "X-Forwarded-Host", "spoof.example").ConfigureAwait(false), "spoofed xff");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "Forwarded", "for=6.6.6.6").ConfigureAwait(false), "spoofed forwarded");
                        Check.Equal(2, m.Where("switchboard_untrusted_forwarded_headers_total").Count(x => x.Tag("endpoint") == "tr-fwd"), "one sample per request");
                        Check.Equal(2.0, m.Sum("switchboard_untrusted_forwarded_headers_total", "endpoint", "tr-fwd"), "two requests counted");
                    }),

                Run(S, "TrustedForwardedHeadersNotCounted", "Forwarding headers from a trusted proxy are not counted", 1,
                    s => { Ep(s, "tr-fwdt"); s.Forwarding.TrustedProxies = new List<string> { "127.0.0.1/32", "::1/128" }; },
                    async (h, m, logs) =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false), "trusted xff");
                        Check.Equal(0.0, m.Sum("switchboard_untrusted_forwarded_headers_total"), "not counted");
                    }),

                Run(S, "RetryAfterHonored", "A Retry-After within the cap is counted as honored, the retry delay is recorded, and spans carry attempt and retry count", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "tr-ra");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.OriginBindings = new List<OriginBinding> { new OriginBinding("o1") { Priority = 0 }, new OriginBinding("o2") { Priority = 1 } };
                        ep.MaxRetries = 1;
                        ep.RetryOn5xx = true;
                        ep.RetryPolicy.MaxRetryAfterMs = 3000;
                    },
                    async (h, m, logs) =>
                    {
                        h.Origins[0].ForcedStatusCode = 503;
                        h.Origins[0].ExtraResponseHeaders["Retry-After"] = "1";
                        using (Spans spans = new Spans())
                        {
                            V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "retried to o2");
                            Check.Equal(1.0, m.Single("switchboard_retry_after_honored_total", "endpoint", "tr-ra").Value, "honored");
                            double delay = m.Single("switchboard_retry_delay_seconds", "endpoint", "tr-ra").Value;
                            Check.True(delay >= 0.99 && delay < 3.0, "delay " + delay);
                            await WaitUntilAsync(() => spans.Count("proxy tr-ra") == 2, "two proxy spans").ConfigureAwait(false);
                            List<Activity> attempts = spans.Named("proxy tr-ra").OrderBy(a => (int)(a.GetTagItem("switchboard.attempt") ?? 0)).ToList();
                            Check.Equal(1, (int)(attempts[0].GetTagItem("switchboard.attempt") ?? 0), "first attempt");
                            Check.Equal(0, (int)(attempts[0].GetTagItem("switchboard.retry_count") ?? -1), "first retry count");
                            Check.Equal("o1", attempts[0].GetTagItem("switchboard.origin") as string, "first origin");
                            Check.Equal(2, (int)(attempts[1].GetTagItem("switchboard.attempt") ?? 0), "second attempt");
                            Check.Equal(1, (int)(attempts[1].GetTagItem("switchboard.retry_count") ?? -1), "second retry count");
                            Check.Equal("o2", attempts[1].GetTagItem("switchboard.origin") as string, "second origin");
                        }
                    }),

                Run(S, "RetryWithoutRetryAfter", "A retry without Retry-After records a delay but nothing honored; a Retry-After above the cap is not honored", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "tr-rd");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.OriginBindings = new List<OriginBinding> { new OriginBinding("o1") { Priority = 0 }, new OriginBinding("o2") { Priority = 1 } };
                        ep.MaxRetries = 1;
                        ep.RetryOn5xx = true;
                        ep.RetryPolicy.MaxRetryAfterMs = 1000;
                    },
                    async (h, m, logs) =>
                    {
                        h.Origins[0].ForcedStatusCode = 503;
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "retried");
                        Check.Equal(1, m.Where("switchboard_retry_delay_seconds").Count(x => x.Tag("endpoint") == "tr-rd"), "delay recorded");
                        Check.Equal(0.0, m.Sum("switchboard_retry_after_honored_total"), "nothing honored");

                        h.Origins[0].ExtraResponseHeaders["Retry-After"] = "30";
                        V6Response forwarded = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(503, forwarded, "above cap forwarded");
                        Check.Equal(0.0, m.Sum("switchboard_retry_after_honored_total"), "above cap not honored");
                    }),

                Run(S, "PinningRuleOnSpan", "A pinning rule match is counted and named on the proxy span", 2,
                    s =>
                    {
                        ApiEndpoint ep = Ep(s, "tr-pin");
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.PinningRules = new List<PinningRule>
                        {
                            new PinningRule { Name = "beta-testers", KeySource = RequestKeySourceEnum.Header, KeyName = "x-ring", Values = new List<string> { "beta" }, Origin = "o2" }
                        };
                    },
                    async (h, m, logs) =>
                    {
                        using (Spans spans = new Spans())
                        {
                            V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "x-ring", "beta").ConfigureAwait(false), "pinned");
                            Check.Equal("o2", m.Single("switchboard_pinned_requests_total", "endpoint", "tr-pin").Tag("origin"), "pinned counted");
                            Activity proxy = await spans.WaitForAsync("proxy tr-pin").ConfigureAwait(false);
                            Check.Equal("beta-testers", proxy.GetTagItem("switchboard.pinning.rule") as string, "rule on span");
                            Check.True(proxy.GetTagItem("switchboard.ratelimit.key_source") == null, "no rate-limit tag when disabled");
                        }
                    })
            });
        }

        #endregion

        #region Integration-Health

        private static TestSuiteDescriptor HealthSuite()
        {
            const string S = IntHealth;
            return new TestSuiteDescriptor(S, "Health-check failure reasons (integration)", new List<TestCaseDescriptor>
            {
                Run(S, "StatusMismatchReasonAndLogs", "A 5xx probe is counted with reason=status_mismatch, logged at debug on every failure, and the transition is still logged", 1,
                    s => Ep(s, "hc-status"),
                    async (h, m, logs) =>
                    {
                        h.Origins[0].HealthStatusCode = 503;
                        await WaitUntilAsync(() => !h.Settings.Origins[0].Healthy, "o1 unhealthy", 20000).ConfigureAwait(false);
                        await WaitUntilAsync(() => FailureReasons(m, h.Settings.Origins[0].Identifier).Count >= 3, "three failed probes", 20000).ConfigureAwait(false);
                        Check.True(FailureReasons(m, h.Settings.Origins[0].Identifier).All(r => r == "status_mismatch"), "reasons " + String.Join(",", FailureReasons(m, h.Settings.Origins[0].Identifier)));
                        Check.True(logs.Count(l => l.Contains("health check failed") && l.Contains("reason status_mismatch")) >= 3, "debug line per failure");
                        Check.True(logs.Any(l => l.Contains("origin " + h.Settings.Origins[0].Identifier + " is now unhealthy")), "transition still logged");
                        Check.True(m.Where("switchboard_origin_health_checks_total").Where(x => x.Tag("result") == "success").All(x => x.Tag("reason") == "none"), "successes carry reason none");
                    },
                    originPrefix: "hcstatus"),

                Run(S, "BodyMismatchReason", "A probe whose body lacks the expected text is counted with reason=body_mismatch", 1,
                    s => { Ep(s, "hc-body"); s.Origins[0].HealthCheckRules = new HealthCheckRules { BodyContains = "READY" }; },
                    async (h, m, logs) =>
                    {
                        // Healthy at start requires the body to match.
                        h.Origins[0].HealthBody = "NOT YET";
                        await WaitUntilAsync(() => FailureReasons(m, h.Settings.Origins[0].Identifier).Count >= 2, "two failed probes", 20000).ConfigureAwait(false);
                        Check.True(FailureReasons(m, h.Settings.Origins[0].Identifier).All(r => r == "body_mismatch"), "reasons " + String.Join(",", FailureReasons(m, h.Settings.Origins[0].Identifier)));
                    },
                    beforeStart: h => h.Origins[0].HealthBody = "READY",
                    originPrefix: "hcbody"),

                Run(S, "RedirectReason", "A 3xx probe with an explicit expected status set is counted with reason=redirect", 1,
                    s => { Ep(s, "hc-redir"); s.Origins[0].HealthCheckRules = new HealthCheckRules { ExpectedStatusCodes = "200" }; },
                    async (h, m, logs) =>
                    {
                        h.Origins[0].HealthStatusCode = 302;
                        await WaitUntilAsync(() => FailureReasons(m, h.Settings.Origins[0].Identifier).Count >= 2, "two failed probes", 20000).ConfigureAwait(false);
                        Check.True(FailureReasons(m, h.Settings.Origins[0].Identifier).All(r => r == "redirect"), "reasons " + String.Join(",", FailureReasons(m, h.Settings.Origins[0].Identifier)));
                    },
                    originPrefix: "hcredir"),

                Run(S, "ConnectionErrorReason", "A stopped origin is counted with reason=connection_error", 1,
                    s => Ep(s, "hc-conn"),
                    async (h, m, logs) =>
                    {
                        h.Origins[0].Stop();
                        await WaitUntilAsync(() => FailureReasons(m, h.Settings.Origins[0].Identifier).Count >= 2, "two failed probes", 20000).ConfigureAwait(false);
                        List<string> reasons = FailureReasons(m, h.Settings.Origins[0].Identifier);
                        Check.True(reasons.All(r => r == "connection_error" || r == "timeout"), "reasons " + String.Join(",", reasons));
                        Check.True(reasons.Contains("connection_error"), "connection error seen");
                        Check.True(logs.Any(l => l.Contains("health check failed") && l.Contains("reason connection_error")), "debug line");
                    },
                    originPrefix: "hcconn")
            });
        }

        #endregion

        #region Integration-WebSocket

        private static TestSuiteDescriptor WebSocketSuite()
        {
            const string S = IntWebSocket;
            return new TestSuiteDescriptor(S, "WebSocket result, origin, duration, and incremental bytes (integration)", new List<TestCaseDescriptor>
            {
                Ws(S, "UpgradedLabelsDurationAndLiveBytes", "An upgrade is counted result=upgraded with its origin; active carries origin; bytes are recorded while open; duration on close", null,
                    async (rig, m, logs, ct) =>
                    {
                        string ep = rig.EndpointId;
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", ct).ConfigureAwait(false))
                        {
                            await WaitUntilAsync(() => m.Where("switchboard_websocket_connections_total").Any(x => x.Tag("endpoint") == ep), "connection counted").ConfigureAwait(false);
                            Sample conn = m.Single("switchboard_websocket_connections_total", "endpoint", ep);
                            Check.Equal("upgraded", conn.Tag("result"), "result");
                            Check.Equal("ws-a", conn.Tag("origin"), "origin");
                            Check.Equal(1.0, m.Where("switchboard_websocket_connections_active").Where(x => x.Tag("endpoint") == ep && x.Tag("origin") == "ws-a").Sum(x => x.Value), "active while open");

                            await V6WebSocketIntegrationSuites.SendTextAsync(ws, "live-bytes", ct).ConfigureAwait(false);
                            await V6WebSocketIntegrationSuites.ReceiveAsync(ws, ct).ConfigureAwait(false);
                            await WaitUntilAsync(() => BytesSum(m, ep, "client_to_origin") > 0 && BytesSum(m, ep, "origin_to_client") > 0, "bytes recorded before close").ConfigureAwait(false);
                            Check.Equal(0, m.Where("switchboard_websocket_tunnel_duration_seconds").Count(x => x.Tag("endpoint") == ep), "no duration while open");
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                        }

                        await WaitUntilAsync(() => m.Where("switchboard_websocket_tunnel_duration_seconds").Any(x => x.Tag("endpoint") == ep), "duration recorded").ConfigureAwait(false);
                        Check.True(m.Single("switchboard_websocket_tunnel_duration_seconds", "endpoint", ep).Value > 0, "positive duration");
                        await WaitUntilAsync(() => m.Where("switchboard_websocket_connections_active").Where(x => x.Tag("endpoint") == ep).Sum(x => x.Value) == 0, "active back to zero").ConfigureAwait(false);
                        Check.Equal(1, m.Where("switchboard_websocket_connections_total").Count(x => x.Tag("endpoint") == ep), "counted once");
                    }),

                Ws(S, "RejectedByOrigin", "An origin's non-101 answer is counted result=rejected_by_origin and never active", null,
                    async (rig, m, logs, ct) =>
                    {
                        using (V6WebSocketIntegrationSuites.RawResponse r = await V6WebSocketIntegrationSuites.RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/reject", null, ct).ConfigureAwait(false))
                            Check.Equal(403, r.Status, "rejected");
                        await WaitUntilAsync(() => m.Where("switchboard_websocket_connections_total").Any(x => x.Tag("endpoint") == rig.EndpointId), "counted").ConfigureAwait(false);
                        Sample conn = m.Single("switchboard_websocket_connections_total", "endpoint", rig.EndpointId);
                        Check.Equal("rejected_by_origin", conn.Tag("result"), "result");
                        Check.Equal("ws-a", conn.Tag("origin"), "origin");
                        Check.Equal(0, m.Where("switchboard_websocket_connections_active").Count(x => x.Tag("endpoint") == rig.EndpointId), "never active");
                        Check.Equal(0, m.Where("switchboard_websocket_tunnel_duration_seconds").Count(x => x.Tag("endpoint") == rig.EndpointId), "no tunnel duration");
                    }),

                Ws(S, "PolicyDenied", "An upgrade denied by the IP filter is counted result=policy_denied with origin none", (ep, s) =>
                    ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.1/32" } },
                    async (rig, m, logs, ct) =>
                    {
                        using (V6WebSocketIntegrationSuites.RawResponse r = await V6WebSocketIntegrationSuites.RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                            Check.Equal(403, r.Status, "denied");
                        Sample conn = m.Single("switchboard_websocket_connections_total", "endpoint", rig.EndpointId);
                        Check.Equal("policy_denied", conn.Tag("result"), "result");
                        Check.Equal("none", conn.Tag("origin"), "origin none");
                        Check.Equal(rig.EndpointId, m.Single("switchboard_gateway_rejections_total", "policy", "ip_filter").Tag("endpoint"), "rejection endpoint");
                    }),

                Ws(S, "OriginUnreachableError", "An upgrade that cannot reach any origin is counted result=error", null,
                    async (rig, m, logs, ct) =>
                    {
                        rig.Ws[0].Dispose();
                        using (V6WebSocketIntegrationSuites.RawResponse r = await V6WebSocketIntegrationSuites.RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                            Check.True(r.Status == 502 || r.Status == 504, "gateway error (" + r.Status + ")");
                        Sample conn = m.Single("switchboard_websocket_connections_total", "endpoint", rig.EndpointId);
                        Check.Equal("error", conn.Tag("result"), "result");
                        Check.True(conn.Tag("origin") == "ws-a" || conn.Tag("origin") == "none", "origin " + conn.Tag("origin"));
                        Check.Equal(0, m.Where("switchboard_websocket_connections_total").Count(x => x.Tag("result") == "policy_denied"), "not counted as policy denial");
                    }),

                Ws(S, "OriginLogFlags", "LogRequest/LogResponse on a WebSocket origin log the upgrade request and the 101 response", (ep, s) =>
                    {
                        OriginServer o = s.Origins.Single(x => x.Identifier == "ws-a");
                        o.LogRequest = true;
                        o.LogResponse = true;
                    },
                    async (rig, m, logs, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", ct).ConfigureAwait(false))
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                        string req = await logs.WaitForAsync(l => l.Contains("origin ws-a request:")).ConfigureAwait(false);
                        Check.Contains(req, "(websocket upgrade)", "upgrade marked");
                        Check.Contains(req, "endpoint " + rig.EndpointId, "endpoint");
                        Check.Contains(req, "client 127.0.0.1", "client");
                        string resp = await logs.WaitForAsync(l => l.Contains("origin ws-a response:")).ConfigureAwait(false);
                        Check.Contains(resp, "status 101", "status");
                        Check.Contains(resp, "tunnel closed", "tunnel lifetime logged");
                    })
            });
        }

        #endregion

        #region Harness-Helpers

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        // Replace the stock endpoints with one endpoint (identifier id) bound to o1 serving the common routes.
        private static ApiEndpoint Ep(SwitchboardSettings s, string id)
        {
            ApiEndpoint ep = V6IntKit.Endpoint(id, s.Origins[0].Identifier, "/api/users", "/api/items/{id}");
            V6IntKit.Routes(ep, "POST", "/api/users");
            V6IntKit.Authenticated(ep, "GET", "/api/secure");
            s.Endpoints.Clear();
            s.Endpoints.Add(ep);
            return ep;
        }

        private static TestCaseDescriptor Run(
            string suiteId,
            string caseId,
            string displayName,
            int origins,
            Action<SwitchboardSettings> configure,
            Func<ProxyHarness, Metrics, LogCapture, Task> body,
            Action<ProxyHarness>? beforeStart = null,
            string? originPrefix = null)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                // Origin names default to o1..oN. Cases that assert per-origin metrics recorded in the background
                // (health checks) pass a unique prefix, because a just-disposed harness's monitor can still emit
                // a final probe for its own o1.
                List<string> names = originPrefix == null
                    ? V6IntKit.Names(origins)
                    : Enumerable.Range(1, origins).Select(i => originPrefix + i).ToList();
                ProxyHarness harness = new ProxyHarness(names, configure: settings =>
                {
                    foreach (OriginServer o in settings.Origins)
                    {
                        o.HealthyThreshold = 1;
                        o.MaxFailures = 0;
                    }
                    configure(settings);
                });
                try
                {
                    if (beforeStart != null) await StartWithAsync(harness, beforeStart, ct).ConfigureAwait(false);
                    else await harness.StartAsync(ct).ConfigureAwait(false);

                    using (LogCapture logs = LogCapture.Attach(harness.Daemon!))
                    using (Metrics m = new Metrics())
                    {
                        await body(harness, m, logs).ConfigureAwait(false);
                    }
                }
                finally
                {
                    harness.Dispose();
                }
            });
        }

        // Start a harness whose origins need state set before the first health probe (for example a body the
        // health rules require). The harness starts origins and the daemon together, so retry the setup until the
        // origins exist, then wait for health.
        private static async Task StartWithAsync(ProxyHarness harness, Action<ProxyHarness> beforeStart, CancellationToken ct)
        {
            Task start = harness.StartAsync(ct);
            await WaitUntilAsync(() => harness.Origins.Count > 0, "origins created", 30000).ConfigureAwait(false);
            beforeStart(harness);
            await start.ConfigureAwait(false);
        }

        private sealed class WsRig : IDisposable
        {
            public ProxyHarness Harness = null!;
            public List<V6WebSocketOriginHost> Ws = new List<V6WebSocketOriginHost>();
            public string EndpointId = "";

            public async Task<ClientWebSocket> ConnectAsync(string path, CancellationToken ct)
            {
                ClientWebSocket ws = new ClientWebSocket();
                try
                {
                    using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                        await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + Harness.ProxyPort + path), cts.Token).ConfigureAwait(false);
                    return ws;
                }
                catch
                {
                    ws.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                Harness?.Dispose();
                foreach (V6WebSocketOriginHost o in Ws) o.Dispose();
            }
        }

        private static TestCaseDescriptor Ws(
            string suiteId,
            string caseId,
            string displayName,
            Action<ApiEndpoint, SwitchboardSettings>? configure,
            Func<WsRig, Metrics, LogCapture, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                WsRig rig = new WsRig();
                try
                {
                    rig.EndpointId = "tfx-ws-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    V6WebSocketOriginHost host = new V6WebSocketOriginHost("ws-a");
                    host.Start();
                    rig.Ws.Add(host);

                    rig.Harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6WebSocketIntegrationSuites.BuildEndpoint(rig.EndpointId, rig.Ws);
                        foreach (V6WebSocketOriginHost h in rig.Ws) settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(h));
                        settings.Endpoints.Add(ep);
                        configure?.Invoke(ep, settings);
                    });
                    await rig.Harness.StartAsync(ct).ConfigureAwait(false);

                    using (LogCapture logs = LogCapture.Attach(rig.Harness.Daemon!))
                    using (Metrics m = new Metrics())
                    {
                        await body(rig, m, logs, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    rig.Dispose();
                }
            });
        }

        private static async Task WaitUntilAsync(Func<bool> condition, string label, int timeoutMs = 10000)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for: " + label);
                await Task.Delay(25).ConfigureAwait(false);
            }
        }

        private static List<string> AffinityResults(Metrics m, string endpoint)
        {
            return m.Where("switchboard_affinity_cookie_total").Where(x => x.Tag("endpoint") == endpoint).Select(x => x.Tag("result") ?? "").ToList();
        }

        private static List<string> FailureReasons(Metrics m, string origin)
        {
            return m.Where("switchboard_origin_health_checks_total")
                .Where(x => x.Tag("origin") == origin && x.Tag("result") == "failure")
                .Select(x => x.Tag("reason") ?? "")
                .ToList();
        }

        private static double BytesSum(Metrics m, string endpoint, string direction)
        {
            return m.Where("switchboard_websocket_bytes_total").Where(x => x.Tag("endpoint") == endpoint && x.Tag("direction") == direction).Sum(x => x.Value);
        }

        private static string Token(string secret, DateTime expires, DateTime? notBefore, string? issuer = null, string? audience = null, params string[] claimPairs)
        {
            Dictionary<string, object> claims = new Dictionary<string, object>(StringComparer.Ordinal) { ["sub"] = "telemetry-user" };
            for (int i = 0; i + 1 < claimPairs.Length; i += 2) claims[claimPairs[i]] = claimPairs[i + 1];
            JsonWebTokenHandler handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
            SecurityTokenDescriptor d = new SecurityTokenDescriptor
            {
                Claims = claims,
                Expires = expires,
                NotBefore = notBefore,
                Issuer = issuer,
                Audience = audience,
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256)
            };
            return handler.CreateToken(d);
        }

        #endregion

        #region Collectors

        private sealed class NameValueCollectionBuilder
        {
            private readonly List<string> _Pairs = new List<string>();

            public void Add(string name, string value)
            {
                _Pairs.Add(name);
                _Pairs.Add(value);
            }

            public System.Collections.Specialized.NameValueCollection Build()
            {
                return PolicyTestKit.Nvc(_Pairs.ToArray());
            }
        }

        private sealed class Sample
        {
            public string Name = "";
            public double Value;
            public Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.Ordinal);

            public string? Tag(string key)
            {
                return Tags.TryGetValue(key, out string? value) ? value : null;
            }
        }

        // Accumulates Switchboard meter measurements from any thread.
        private sealed class Metrics : IDisposable
        {
            private readonly MeterListener _Listener;
            private readonly List<Sample> _Samples = new List<Sample>();
            private readonly object _Lock = new object();

            public Metrics()
            {
                _Listener = new MeterListener();
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName) l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) => Add(instrument.Name, measurement, tags));
                _Listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, state) => Add(instrument.Name, measurement, tags));
                _Listener.Start();
            }

            public static Metrics Capture(Action record)
            {
                Metrics m = new Metrics();
                try
                {
                    record();
                }
                finally
                {
                    m._Listener.Dispose();
                }
                return m;
            }

            public List<Sample> Where(string name)
            {
                lock (_Lock) return _Samples.Where(s => s.Name == name).ToList();
            }

            public double Sum(string name)
            {
                lock (_Lock) return _Samples.Where(s => s.Name == name).Sum(s => s.Value);
            }

            public double Sum(string name, string tagKey, string tagValue)
            {
                lock (_Lock) return _Samples.Where(s => s.Name == name && s.Tag(tagKey) == tagValue).Sum(s => s.Value);
            }

            public Sample Single(string name, string tagKey, string tagValue)
            {
                List<Sample> matches = Where(name).Where(s => s.Tag(tagKey) == tagValue).ToList();
                if (matches.Count != 1)
                    throw new InvalidOperationException("expected exactly one '" + name + "' sample with " + tagKey + "=" + tagValue + " but found " + matches.Count
                        + ": " + String.Join(" | ", matches.Select(x => String.Join(",", x.Tags.Select(t => t.Key + "=" + t.Value)))));
                return matches[0];
            }

            private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                Sample sample = new Sample { Name = name, Value = value };
                foreach (KeyValuePair<string, object?> tag in tags)
                    sample.Tags[tag.Key] = tag.Value?.ToString() ?? "";
                lock (_Lock) _Samples.Add(sample);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        // Collects stopped Switchboard spans.
        private sealed class Spans : IDisposable
        {
            private readonly ActivityListener _Listener;
            private readonly List<Activity> _Activities = new List<Activity>();
            private readonly object _Lock = new object();

            public Spans()
            {
                _Listener = new ActivityListener
                {
                    ShouldListenTo = source => source.Name == SwitchboardTelemetry.SourceName,
                    Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
                    ActivityStopped = activity =>
                    {
                        lock (_Lock) _Activities.Add(activity);
                    }
                };
                ActivitySource.AddActivityListener(_Listener);
            }

            public List<Activity> Named(string operationName)
            {
                lock (_Lock) return _Activities.Where(a => a.OperationName == operationName).ToList();
            }

            public int Count(string operationName)
            {
                return Named(operationName).Count;
            }

            public async Task<Activity> WaitForAsync(string operationName)
            {
                await WaitUntilAsync(() => Count(operationName) > 0, "span " + operationName).ConfigureAwait(false);
                return Named(operationName)[0];
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        /// <summary>
        /// Captures every log line the daemon writes, by swapping in a debug-level logging module (no console,
        /// no file) whose <c>MessageLogged</c> event feeds a queue. The daemon propagates the module to every
        /// service, so gateway and health-check lines are captured.
        /// </summary>
        private sealed class LogCapture : IDisposable
        {
            private readonly ConcurrentQueue<string> _Lines = new ConcurrentQueue<string>();
            private readonly LoggingModule _Module;
            private readonly SwitchboardDaemon _Daemon;
            private readonly LoggingModule _Previous;

            private LogCapture(SwitchboardDaemon daemon)
            {
                _Daemon = daemon;
                _Previous = daemon.Logging;
                _Module = new LoggingModule();
                _Module.Settings.EnableConsole = false;
                _Module.Settings.MinimumSeverity = Severity.Debug;
                _Module.MessageLogged += entry =>
                {
                    if (entry?.Message != null) _Lines.Enqueue(entry.Message);
                };
                daemon.Logging = _Module;
            }

            public static LogCapture Attach(SwitchboardDaemon daemon)
            {
                return new LogCapture(daemon);
            }

            public List<string> Lines
            {
                get { return _Lines.ToList(); }
            }

            public bool Any(Func<string, bool> predicate)
            {
                return _Lines.Any(predicate);
            }

            public int Count(Func<string, bool> predicate)
            {
                return _Lines.Count(predicate);
            }

            public async Task<string> WaitForAsync(Func<string, bool> predicate, int timeoutMs = 10000)
            {
                string? found = null;
                await WaitUntilAsync(() => (found = _Lines.FirstOrDefault(predicate)) != null, "log line", timeoutMs).ConfigureAwait(false);
                return found!;
            }

            public void Dispose()
            {
                try { _Daemon.Logging = _Previous; } catch (Exception) { }
            }
        }

        #endregion
    }
}
