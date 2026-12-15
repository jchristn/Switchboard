#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Globalization;
    using System.Threading;

    /// <summary>
    /// Process-wide OpenTelemetry instrument registry for Switchboard. Holds the shared
    /// <see cref="System.Diagnostics.Metrics.Meter"/> and <see cref="System.Diagnostics.ActivitySource"/>
    /// plus every metric instrument. Instruments are created once and are inert no-ops until a provider
    /// (built by <c>TelemetryService</c>) begins listening, so the hot path can record unconditionally.
    /// </summary>
    /// <remarks>
    /// Thread safety: instrument recording is thread-safe. Observable gauges snapshot the settings reference
    /// set by <see cref="SetSettings(Switchboard.Core.SwitchboardSettings)"/> at collection time; per-origin
    /// double state (EWMA latency) is read under the origin lock.
    /// </remarks>
    public static class SwitchboardTelemetry
    {
        #region Public-Members

        /// <summary>
        /// The name shared by the meter and activity source ("Switchboard").
        /// </summary>
        public const string SourceName = "Switchboard";

        /// <summary>
        /// The shared activity source used to create request/proxy spans.
        /// </summary>
        public static readonly ActivitySource ActivitySource = new ActivitySource(SourceName, Constants.SoftwareVersion);

        /// <summary>
        /// The shared meter that owns all Switchboard metric instruments.
        /// </summary>
        public static readonly Meter Meter = new Meter(SourceName, Constants.SoftwareVersion);

        /// <summary>
        /// Span attribute that carries the identifier of the HTTP listener that received the request
        /// (<c>switchboard.listener.id</c>), set on every gateway server span.
        /// </summary>
        public const string ListenerIdAttribute = "switchboard.listener.id";

        /// <summary>
        /// The <c>listener</c> label value used when a request did not arrive through a configured listener (for
        /// example a gateway embedded without listeners): <c>none</c>.
        /// </summary>
        public const string NoListener = "none";

        /// <summary>
        /// Histogram bucket boundaries, in seconds, applied to the latency histograms
        /// (switchboard_request_duration_seconds and Watson's http.server.request.duration).
        /// The OpenTelemetry default boundaries (0, 5, 10, ... 10000) are sized for milliseconds, so
        /// without these nearly every request falls into the first bucket and quantiles are meaningless.
        /// Default spans 1 ms to 60 s. Must be non-empty, positive, and strictly ascending. Set before the
        /// telemetry service starts; later changes do not affect a running meter provider.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when the value is null, empty, non-positive, or not strictly ascending.</exception>
        public static double[] DurationBucketBoundariesSeconds
        {
            get => (double[])_DurationBucketBoundariesSeconds.Clone();
            set => _DurationBucketBoundariesSeconds = ValidateBoundaries(value, nameof(DurationBucketBoundariesSeconds));
        }

        /// <summary>
        /// Histogram bucket boundaries, in bytes, applied to the request and response body-size histograms
        /// (Switchboard's and Watson's). Default spans 64 B to 64 MiB in powers of four. Must be non-empty,
        /// positive, and strictly ascending. Set before the telemetry service starts.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when the value is null, empty, non-positive, or not strictly ascending.</exception>
        public static double[] SizeBucketBoundariesBytes
        {
            get => (double[])_SizeBucketBoundariesBytes.Clone();
            set => _SizeBucketBoundariesBytes = ValidateBoundaries(value, nameof(SizeBucketBoundariesBytes));
        }

        /// <summary>
        /// Instrument names that receive <see cref="DurationBucketBoundariesSeconds"/>.
        /// </summary>
        public static readonly IReadOnlyList<string> DurationHistogramNames = new List<string>
        {
            "switchboard_request_duration_seconds",
            "switchboard_retry_delay_seconds",
            "http.server.request.duration",
            "switchboard_shared_state_operation_duration_seconds",
            "switchboard_dns_resolution_duration_seconds",
            "switchboard_tcp_connect_duration_seconds",
            "switchboard_analytics_flush_duration_seconds",
            "switchboard_hook_duration_seconds",
            "switchboard_forward_auth_duration_seconds",
            "switchboard_origin_wait_duration_seconds"
        };

        /// <summary>
        /// Histogram bucket boundaries, in seconds, applied to WebSocket tunnel lifetimes
        /// (switchboard_websocket_tunnel_duration_seconds) and TCP connection lifetimes
        /// (switchboard_tcp_connection_duration_seconds). Tunnels live far longer than requests, so the default
        /// spans 100 ms to 24 h. Must be non-empty, positive, and strictly ascending. Set before the telemetry
        /// service starts.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when the value is null, empty, non-positive, or not strictly ascending.</exception>
        public static double[] TunnelDurationBucketBoundariesSeconds
        {
            get => (double[])_TunnelDurationBucketBoundariesSeconds.Clone();
            set => _TunnelDurationBucketBoundariesSeconds = ValidateBoundaries(value, nameof(TunnelDurationBucketBoundariesSeconds));
        }

        /// <summary>
        /// Instrument names that receive <see cref="TunnelDurationBucketBoundariesSeconds"/>.
        /// </summary>
        public static readonly IReadOnlyList<string> TunnelDurationHistogramNames = new List<string>
        {
            "switchboard_websocket_tunnel_duration_seconds",
            "switchboard_tcp_connection_duration_seconds"
        };

        /// <summary>
        /// Instrument names that receive <see cref="SizeBucketBoundariesBytes"/>.
        /// </summary>
        public static readonly IReadOnlyList<string> SizeHistogramNames = new List<string>
        {
            "switchboard_request_body_bytes",
            "switchboard_response_body_bytes",
            "http.server.request.body.size",
            "http.server.response.body.size"
        };

        /// <summary>
        /// Histogram bucket boundaries, in bytes, applied to the bytes relayed over one TCP connection in each direction
        /// (switchboard_tcp_connection_bytes). Powers of two from 64 B to 64 GiB, since TCP sessions range from a few
        /// bytes to bulk transfers. Must be non-empty, positive, and strictly ascending. Set before the telemetry
        /// service starts.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when the value is null, empty, non-positive, or not strictly ascending.</exception>
        public static double[] ConnectionBytesBucketBoundaries
        {
            get => (double[])_ConnectionBytesBucketBoundaries.Clone();
            set => _ConnectionBytesBucketBoundaries = ValidateBoundaries(value, nameof(ConnectionBytesBucketBoundaries));
        }

        /// <summary>
        /// Instrument names that receive <see cref="ConnectionBytesBucketBoundaries"/>.
        /// </summary>
        public static readonly IReadOnlyList<string> ConnectionBytesHistogramNames = new List<string>
        {
            "switchboard_tcp_connection_bytes"
        };

        #endregion

        #region Private-Members

        private static double[] _ConnectionBytesBucketBoundaries = PowersOfTwo(6, 36);

        private static double[] _DurationBucketBoundariesSeconds = new double[]
        {
            0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10, 30, 60
        };

        private static double[] _TunnelDurationBucketBoundariesSeconds = new double[]
        {
            0.1, 1, 5, 15, 30, 60, 300, 900, 1800, 3600, 7200, 14400, 43200, 86400
        };

        private static double[] _SizeBucketBoundariesBytes = new double[]
        {
            64, 256, 1024, 4096, 16384, 65536, 262144, 1048576, 4194304, 16777216, 67108864
        };

        private static readonly Counter<long> _RequestsTotal = Meter.CreateCounter<long>(
            "switchboard_requests_total", "requests", "Total requests handled by the gateway, by endpoint, method, and response code.");
        private static readonly Counter<long> _GatewayRejectionsTotal = Meter.CreateCounter<long>(
            "switchboard_gateway_rejections_total", "requests", "Requests answered by the gateway itself instead of a proxied origin response, by status code (reason), endpoint, and policy.");
        private static readonly Counter<long> _OriginRequestsTotal = Meter.CreateCounter<long>(
            "switchboard_origin_requests_total", "requests", "Requests proxied to origin servers, by origin and response code.");
        private static readonly Counter<long> _OriginHealthChecksTotal = Meter.CreateCounter<long>(
            "switchboard_origin_health_checks_total", "checks", "Active health-check probes, by origin, result (success/failure), and failure reason.");
        private static readonly Counter<long> _OriginEjectionsTotal = Meter.CreateCounter<long>(
            "switchboard_origin_ejections_total", "ejections", "Passive-health ejections of an origin from routing, by origin.");
        private static readonly Counter<long> _OriginEjectionEarlyReturnsTotal = Meter.CreateCounter<long>(
            "switchboard_origin_ejection_early_returns_total", "returns", "Passive-health ejections ended early because the origin's active health check passed its healthy threshold, by origin.");
        private static readonly Counter<long> _OriginEjectionBackoffsTotal = Meter.CreateCounter<long>(
            "switchboard_origin_ejection_backoffs_total", "ejections", "Passive-health ejections lengthened by backoff because the origin was ejected again soon after returning, by origin.");
        private static readonly Counter<long> _LbSelectionsTotal = Meter.CreateCounter<long>(
            "switchboard_lb_selections_total", "selections", "Load-balancer origin selections, by endpoint and origin.");
        private static readonly Counter<long> _RetriesTotal = Meter.CreateCounter<long>(
            "switchboard_retries_total", "retries", "Additional proxy attempts beyond the first, by endpoint.");
        private static readonly Counter<long> _FailoversTotal = Meter.CreateCounter<long>(
            "switchboard_failovers_total", "failovers", "Failed attempts that fell over to another origin, by endpoint.");

        private static readonly Counter<long> _RateLimitedTotal = Meter.CreateCounter<long>(
            "switchboard_rate_limited_total", "requests", "Requests rejected by an endpoint's per-client rate limit, by endpoint and configured key source.");
        private static readonly Counter<long> _RetryBudgetExhaustedTotal = Meter.CreateCounter<long>(
            "switchboard_retry_budget_exhausted_total", "retries", "Retries skipped because the endpoint's retry budget was exhausted, by endpoint.");
        private static readonly Counter<long> _AuthFailuresTotal = Meter.CreateCounter<long>(
            "switchboard_auth_failures_total", "requests", "Requests rejected by built-in authentication, by endpoint, scheme (ApiKey, Jwt, Basic, ForwardAuth, or the enabled schemes joined with '+', for example ApiKey+Jwt; 'method' carries the same value for compatibility), and reason.");
        private static readonly Counter<long> _ForwardAuthTotal = Meter.CreateCounter<long>(
            "switchboard_forward_auth_total", "requests", "Forward authentication checks, by endpoint and outcome (allowed, cached, denied, timeout, unavailable).");
        private static readonly Histogram<double> _ForwardAuthDurationSeconds = Meter.CreateHistogram<double>(
            "switchboard_forward_auth_duration_seconds", "s", "Time taken by forward authentication subrequests in seconds (cached results excluded), by endpoint and outcome.");
        private static readonly Counter<long> _ManagementLoginsTotal = Meter.CreateCounter<long>(
            "switchboard_management_logins_total", "attempts", "Management API sign-in attempts (POST /login), by result (success, failure, inactive, throttled, bad_request).");
        private static readonly Counter<long> _TimeoutsTotal = Meter.CreateCounter<long>(
            "switchboard_timeouts_total", "requests", "Proxy attempts that timed out, by endpoint and phase (connect, response_headers, idle).");
        private static readonly Counter<long> _PinnedTotal = Meter.CreateCounter<long>(
            "switchboard_pinned_requests_total", "requests", "Requests routed by an explicit pinning rule, by endpoint and origin.");
        private static readonly Counter<long> _WebSocketConnectionsTotal = Meter.CreateCounter<long>(
            "switchboard_websocket_connections_total", "connections", "WebSocket upgrade requests, by endpoint, origin ('none' when no origin was reached), and result (upgraded, rejected_by_origin, error, policy_denied).");
        private static readonly UpDownCounter<long> _WebSocketActive = Meter.CreateUpDownCounter<long>(
            "switchboard_websocket_connections_active", "connections", "WebSocket tunnels currently open, by endpoint and origin.");
        private static readonly Counter<long> _CompressedResponsesTotal = Meter.CreateCounter<long>(
            "switchboard_compressed_responses_total", "{response}", "Responses compressed by the gateway, by endpoint and encoding (br, gzip, deflate).");

        private static readonly Counter<long> _CompressionBytesTotal = Meter.CreateCounter<long>(
            "switchboard_compression_bytes_total", "By", "Response body bytes before and after gateway compression, by endpoint, encoding, and stage (original, compressed).");

        private static readonly Counter<long> _DecompressedRequestsTotal = Meter.CreateCounter<long>(
            "switchboard_decompressed_requests_total", "{request}", "Request bodies decoded by the gateway before forwarding, by endpoint and encoding (the Content-Encoding the client sent).");

        private static readonly Counter<long> _CompressionSkippedTotal = Meter.CreateCounter<long>(
            "switchboard_compression_skipped_total", "{response}", "Responses relayed uncompressed on endpoints with compression enabled, by endpoint and reason.");

        private static readonly Counter<long> _CacheRequestsTotal = Meter.CreateCounter<long>(
            "switchboard_cache_requests_total", "{request}", "Requests on endpoints with caching enabled, by endpoint and result (hit, miss, revalidated, bypass, unavailable).");

        private static readonly Counter<long> _CacheBytesServedTotal = Meter.CreateCounter<long>(
            "switchboard_cache_bytes_served_total", "By", "Response body bytes served from the cache, by endpoint.");

        private static readonly Counter<long> _CacheStoresTotal = Meter.CreateCounter<long>(
            "switchboard_cache_stores_total", "{response}", "Origin responses written to the cache, by endpoint.");

        private static readonly Counter<long> _CacheNotStoredTotal = Meter.CreateCounter<long>(
            "switchboard_cache_not_stored_total", "{response}", "Origin responses on caching endpoints that were not stored, by endpoint and reason.");

        private static readonly Counter<long> _AcmeRenewalsTotal = Meter.CreateCounter<long>(
            "switchboard_acme_renewals_total", "{attempt}", "Attempts to obtain a TLS certificate with ACME, by result (success, failure).");

        private static readonly Counter<long> _TlsSelectionsTotal = Meter.CreateCounter<long>(
            "switchboard_tls_certificate_selections_total", "{handshake}", "TLS handshakes on listeners that choose certificates per name, by what was served (exact, wildcard, on_demand, default).");

        private static readonly Counter<long> _TlsOnDemandTotal = Meter.CreateCounter<long>(
            "switchboard_tls_on_demand_total", "{name}", "On-demand TLS decisions for names without a certificate, by result (issued, refused, negative_cache, rate_limited, failed, timeout, limit_reached).");

        private static readonly Counter<long> _TlsIssuancesTotal = Meter.CreateCounter<long>(
            "switchboard_tls_certificate_issuances_total", "{certificate}", "Per-name certificates obtained or renewed, by issuer (acme, internal) and result (success, failure).");

        private static readonly Counter<long> _CachePurgedTotal = Meter.CreateCounter<long>(
            "switchboard_cache_purged_total", "{entry}", "Cache entries deleted by purges and by invalidation after unsafe requests, by reason (purge, invalidation).");

        private static readonly Counter<long> _WebSocketBytesTotal = Meter.CreateCounter<long>(
            "switchboard_websocket_bytes_total", "By", "Bytes relayed over WebSocket tunnels as they flow, by endpoint and direction (client_to_origin, origin_to_client).");
        private static readonly Histogram<double> _WebSocketTunnelDurationSeconds = Meter.CreateHistogram<double>(
            "switchboard_websocket_tunnel_duration_seconds", "s", "Lifetime of upgraded WebSocket tunnels in seconds, recorded when the tunnel closes, by endpoint.");
        private static readonly Counter<long> _MaintenanceResponsesTotal = Meter.CreateCounter<long>(
            "switchboard_maintenance_responses_total", "requests", "Responses served by an endpoint's maintenance mode, by endpoint and status code.");
        private static readonly Counter<long> _StaticResponsesTotal = Meter.CreateCounter<long>(
            "switchboard_static_responses_total", "requests", "Requests answered by an endpoint's own action (Respond or Redirect) without an origin, by endpoint, action, and status code.");
        private static readonly Counter<long> _ResponseRulesTotal = Meter.CreateCounter<long>(
            "switchboard_response_rules_total", "responses", "Origin responses replaced by a response rule, by endpoint, rule, action (Respond, Redirect, Template, Forward), and the origin's status code.");
        private static readonly Counter<long> _CorsPreflightsTotal = Meter.CreateCounter<long>(
            "switchboard_cors_preflights_total", "requests", "CORS preflight requests answered by the gateway, by endpoint and result (allowed, rejected).");
        private static readonly Counter<long> _CorsRejectionsTotal = Meter.CreateCounter<long>(
            "switchboard_cors_rejections_total", "requests", "Non-preflight responses to a cross-origin request whose Origin the CORS policy does not permit (no Access-Control-Allow-Origin was sent), by endpoint.");
        private static readonly Counter<long> _AffinityCookieTotal = Meter.CreateCounter<long>(
            "switchboard_affinity_cookie_total", "requests", "Affinity-cookie outcomes, by endpoint and result (hit, miss, stale, invalid_signature, issued).");
        private static readonly Counter<long> _RendezvousSelectionsTotal = Meter.CreateCounter<long>(
            "switchboard_rendezvous_selections_total", "selections", "Origin selections made by sticky (rendezvous-hash) affinity, by endpoint.");
        private static readonly Counter<long> _RouteNoMatchTotal = Meter.CreateCounter<long>(
            "switchboard_route_no_match_total", "requests", "Requests that matched no endpoint, by reason (path, host, predicate).");
        private static readonly Counter<long> _UntrustedForwardedHeadersTotal = Meter.CreateCounter<long>(
            "switchboard_untrusted_forwarded_headers_total", "requests", "Requests from untrusted peers carrying X-Forwarded-* or Forwarded headers, which were ignored and not forwarded as sent, by endpoint.");
        private static readonly Counter<long> _RetryAfterHonoredTotal = Meter.CreateCounter<long>(
            "switchboard_retry_after_honored_total", "retries", "Retries delayed by an origin's Retry-After header, by endpoint.");
        private static readonly Histogram<double> _RetryDelaySeconds = Meter.CreateHistogram<double>(
            "switchboard_retry_delay_seconds", "s", "Delay before each retry attempt in seconds (the larger of backoff and Retry-After), by endpoint.");
        private static readonly Counter<long> _OriginWaitsTotal = Meter.CreateCounter<long>(
            "switchboard_origin_waits_total", "requests", "Requests held because no origin was available (RetryPolicy.WaitForOriginMs, 7.4.0), by endpoint and outcome (available, timeout, client_disconnected).");
        private static readonly Histogram<double> _OriginWaitDurationSeconds = Meter.CreateHistogram<double>(
            "switchboard_origin_wait_duration_seconds", "s", "Time requests were held waiting for an available origin (RetryPolicy.WaitForOriginMs, 7.4.0), in seconds, by endpoint and outcome.");
        private static readonly Counter<long> _HistoryRecordsTotal = Meter.CreateCounter<long>(
            "switchboard_history_records_total", "{record}", "Request history records by outcome (written, sampled_out, disabled, dropped).");

        private static readonly Counter<long> _DnsResolutionsTotal = Meter.CreateCounter<long>(
            "switchboard_dns_resolutions_total", "{resolution}", "DNS resolutions of origins expanded from DNS, by origin and outcome (success, empty, failure).");
        private static readonly Histogram<double> _DnsResolutionDurationSeconds = Meter.CreateHistogram<double>(
            "switchboard_dns_resolution_duration_seconds", "s", "Time taken by DNS resolutions of origins expanded from DNS, in seconds, by origin.");
        private static readonly Counter<long> _OriginInstanceChangesTotal = Meter.CreateCounter<long>(
            "switchboard_origin_instance_changes_total", "{change}", "Instances of origins expanded from DNS added, draining (address left DNS), restored, and removed, by origin and change.");
        private static readonly Counter<long> _OriginHttp3DowngradesTotal = Meter.CreateCounter<long>(
            "switchboard_origin_http3_downgrades_total", "requests", "HTTP/3 requests to an https origin sent as HTTP/2 instead (HTTP/1.1 with ProtocolFallback), because their Host (PreserveHost or a Host header rule) names another server than the origin's TLS name, by origin.");

        private static readonly Counter<long> _ResponseModeResolvedTotal = Meter.CreateCounter<long>(
            "switchboard_response_mode_resolved_total", "responses", "Origin responses to requests whose decision asked for a response transform, by endpoint, the mode the decision asked for (requested, for example ByContentType), and the mode the response went through (resolved: HeadersOnly, Buffered, EventStream, Stream, or Unbufferable when it was answered with 502).");

        private static readonly Histogram<double> _RequestDurationSeconds = Meter.CreateHistogram<double>(
            "switchboard_request_duration_seconds", "s", "Proxied-request latency in seconds, by endpoint and origin.");
        private static readonly Histogram<long> _RequestBodyBytes = Meter.CreateHistogram<long>(
            "switchboard_request_body_bytes", "By", "Request body size in bytes, by endpoint.");
        private static readonly Histogram<long> _ResponseBodyBytes = Meter.CreateHistogram<long>(
            "switchboard_response_body_bytes", "By", "Response body size in bytes, by endpoint.");

        // Status-code label strings for 0..599, so recording a code does not allocate.
        private static readonly string[] _StatusText = BuildStatusText();

        private static SwitchboardSettings? _Settings = null;
        private static OriginLabelIndex? _OriginIndex = null;
        private const string _OriginLabelSpanPrefix = "switchboard.origin.label.";
        private static long _AcmeNotAfterTicks = 0;

        #endregion

        #region Constructors-and-Factories

        static SwitchboardTelemetry()
        {
            Meter.CreateObservableGauge<long>("switchboard_build_info", ObserveBuildInfo, null, "Static build information; value is always 1, version carried as a label.");
            Meter.CreateObservableGauge<long>("switchboard_config_origins", ObserveConfigOrigins, "origins", "Number of configured origin servers.");
            Meter.CreateObservableGauge<long>("switchboard_config_endpoints", ObserveConfigEndpoints, "endpoints", "Number of configured API endpoints.");
            Meter.CreateObservableGauge<long>("switchboard_origin_up", ObserveOriginUp, null, "Origin health, 1 if healthy else 0, by origin and origin_type (http, tcp).");
            Meter.CreateObservableGauge<long>("switchboard_origin_ejected", ObserveOriginEjected, null, "Origin ejection state, 1 if ejected from routing else 0, by origin.");
            Meter.CreateObservableGauge<long>("switchboard_origin_active_requests", ObserveOriginActive, "requests", "In-flight requests being served by the origin, by origin.");
            Meter.CreateObservableGauge<long>("switchboard_origin_pending_requests", ObserveOriginPending, "requests", "Requests queued for the origin, by origin.");
            Meter.CreateObservableGauge<double>("switchboard_origin_ewma_latency_seconds", ObserveOriginEwma, "s", "Exponentially-weighted moving average of origin latency in seconds, by origin.");
            Meter.CreateObservableGauge<double>("switchboard_origin_uptime_ratio", ObserveOriginUptime, null, "Fraction of monitored time the origin has been healthy (0.0-1.0), by origin.");
            Meter.CreateObservableGauge<long>("switchboard_origin_draining", ObserveOriginDraining, null, "Origin drain state, 1 if the origin takes no new requests because it, its HealthFrom source, or its expanded parent is draining, else 0, by origin.");
            Meter.CreateObservableGauge<long>("switchboard_origin_instances", ObserveOriginInstances, "{instance}", "Virtual instances of an origin expanded from DNS (Connection.ExpandAddresses or Connection.Srv), including instances still draining, by origin.");
            Meter.CreateObservableGauge<double>("switchboard_acme_certificate_expiry_seconds", ObserveAcmeExpiry, "s", "Seconds until the ACME-issued TLS certificate expires (negative once expired). Absent while no certificate has been issued.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the live settings whose origins/endpoints the observable gauges snapshot at collection time.
        /// </summary>
        /// <param name="settings">The active settings; may not be null.</param>
        public static void SetSettings(SwitchboardSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Interlocked.Exchange(ref _Settings, settings);
        }

        /// <summary>
        /// Clear the settings reference so observable gauges report nothing. Called when telemetry is disposed.
        /// </summary>
        public static void ClearSettings()
        {
            Interlocked.Exchange(ref _Settings, null);
        }

        /// <summary>
        /// Record a completed gateway request.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier, or a bounded placeholder such as "none".</param>
        /// <param name="method">HTTP method.</param>
        /// <param name="statusCode">Final response status code.</param>
        public static void RecordRequest(string endpoint, string method, int statusCode)
        {
            RecordRequest(endpoint, method, statusCode, NoListener);
        }

        /// <summary>
        /// Record a completed gateway request received on a listener.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier, or a bounded placeholder such as "none".</param>
        /// <param name="method">HTTP method.</param>
        /// <param name="statusCode">Final response status code.</param>
        /// <param name="listener">Listener identifier (the <c>listener</c> label); null or empty is <see cref="NoListener"/>.</param>
        public static void RecordRequest(string endpoint, string method, int statusCode, string? listener)
        {
            _RequestsTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("method", method),
                new KeyValuePair<string, object?>("code", StatusText(statusCode)),
                new KeyValuePair<string, object?>("listener", ListenerLabel(listener)));
        }

        /// <summary>
        /// The <c>listener</c> label value for a listener identifier. Listener identifiers come from the settings file,
        /// so the label's cardinality is bounded by the configured listeners.
        /// </summary>
        /// <param name="listenerId">Listener identifier; may be null.</param>
        /// <returns>The identifier, or <see cref="NoListener"/> when it is null or empty. Never null.</returns>
        public static string ListenerLabel(string? listenerId)
        {
            return String.IsNullOrEmpty(listenerId) ? NoListener : listenerId;
        }

        /// <summary>
        /// Record a gateway rejection (e.g., 400/401/413/429/502/505) with no endpoint or policy context.
        /// Prefer <see cref="RecordRejection(int, string, string)"/>.
        /// </summary>
        /// <param name="statusCode">The rejection status code, used as the bounded "reason" label.</param>
        public static void RecordRejection(int statusCode)
        {
            RecordRejection(statusCode, "none", "unknown");
        }

        /// <summary>
        /// Record a response the gateway produced itself instead of a proxied origin response.
        /// </summary>
        /// <param name="statusCode">Response status code (the "reason" label, kept for compatibility).</param>
        /// <param name="endpoint">Endpoint identifier, or "none" when no endpoint matched.</param>
        /// <param name="policy">Bounded policy name; see <see cref="TelemetryLabels.Policy"/>.</param>
        public static void RecordRejection(int statusCode, string endpoint, string policy)
        {
            _GatewayRejectionsTotal.Add(1,
                new KeyValuePair<string, object?>("reason", StatusText(statusCode)),
                new KeyValuePair<string, object?>("endpoint", endpoint ?? "none"),
                new KeyValuePair<string, object?>("policy", policy ?? "unknown"));
        }

        /// <summary>
        /// Record a response served by an endpoint's maintenance mode.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="statusCode">Maintenance response status code.</param>
        public static void RecordMaintenanceResponse(string endpoint, int statusCode)
        {
            _MaintenanceResponsesTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("status", StatusText(statusCode)));
        }

        /// <summary>
        /// Record a request answered by an endpoint's own action (7.4.0).
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="action">Action (Respond or Redirect).</param>
        /// <param name="statusCode">Status code sent.</param>
        public static void RecordStaticResponse(string endpoint, string action, int statusCode)
        {
            _StaticResponsesTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("action", action),
                new KeyValuePair<string, object?>("status", StatusText(statusCode)));
        }

        /// <summary>
        /// Record an origin response replaced by a response rule (7.4.0).
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="rule">Rule label (its name, or its position such as <c>#1</c>).</param>
        /// <param name="action">Rule action.</param>
        /// <param name="originStatusCode">The origin's status code.</param>
        public static void RecordResponseRule(string endpoint, string rule, string action, int originStatusCode)
        {
            _ResponseRulesTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("rule", rule),
                new KeyValuePair<string, object?>("action", action),
                new KeyValuePair<string, object?>("origin_status", StatusText(originStatusCode)));
        }

        /// <summary>
        /// Record a proxied request to an origin.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="statusCode">Response status code from the origin (0 if none).</param>
        public static void RecordOriginRequest(string origin, int statusCode)
        {
            RecordOriginRequest(origin, statusCode, "1.1");
        }

        /// <summary>
        /// Record a proxied request to an origin, with the HTTP version used to reach it.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="statusCode">Response status code from the origin (0 if none).</param>
        /// <param name="protocol">Negotiated HTTP version: "1.1", "2", "3", or "unknown" when no response arrived.</param>
        public static void RecordOriginRequest(string origin, int statusCode, string protocol)
        {
            TagList tags = new TagList
            {
                { "origin", origin },
                { "code", StatusText(statusCode) },
                { "protocol", String.IsNullOrEmpty(protocol) ? "unknown" : protocol }
            };
            AddOriginLabels(ref tags, origin);
            _OriginRequestsTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record proxied-request latency.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="seconds">Latency in seconds.</param>
        public static void RecordDuration(string endpoint, string origin, double seconds)
        {
            RecordDuration(endpoint, origin, seconds, NoListener);
        }

        /// <summary>
        /// Record proxied-request latency for a request received on a listener.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="seconds">Latency in seconds.</param>
        /// <param name="listener">Listener identifier (the <c>listener</c> label); null or empty is <see cref="NoListener"/>.</param>
        public static void RecordDuration(string endpoint, string origin, double seconds, string? listener)
        {
            _RequestDurationSeconds.Record(seconds,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("origin", origin),
                new KeyValuePair<string, object?>("listener", ListenerLabel(listener)));
        }

        /// <summary>
        /// Record request and response body sizes for an endpoint.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="requestBytes">Request body size in bytes (negative values ignored).</param>
        /// <param name="responseBytes">Response body size in bytes (negative values ignored).</param>
        public static void RecordBodySizes(string endpoint, long requestBytes, long responseBytes)
        {
            RecordBodySizes(endpoint, requestBytes, responseBytes, NoListener);
        }

        /// <summary>
        /// Record request and response body sizes for an endpoint, for a request received on a listener.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="requestBytes">Request body size in bytes (negative values ignored).</param>
        /// <param name="responseBytes">Response body size in bytes (negative values ignored).</param>
        /// <param name="listener">Listener identifier (the <c>listener</c> label); null or empty is <see cref="NoListener"/>.</param>
        public static void RecordBodySizes(string endpoint, long requestBytes, long responseBytes, string? listener)
        {
            KeyValuePair<string, object?> endpointTag = new KeyValuePair<string, object?>("endpoint", endpoint);
            KeyValuePair<string, object?> listenerTag = new KeyValuePair<string, object?>("listener", ListenerLabel(listener));
            if (requestBytes >= 0) _RequestBodyBytes.Record(requestBytes, endpointTag, listenerTag);
            if (responseBytes >= 0) _ResponseBodyBytes.Record(responseBytes, endpointTag, listenerTag);
        }

        /// <summary>
        /// Record a health-check probe result.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="success">True if the probe succeeded.</param>
        public static void RecordHealthCheck(string origin, bool success)
        {
            RecordHealthCheck(origin, success, success ? TelemetryLabels.HealthReason.None : TelemetryLabels.HealthReason.Error);
        }

        /// <summary>
        /// Record a health-check probe result with a bounded failure reason.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="success">True if the probe succeeded.</param>
        /// <param name="reason">Failure reason (see <see cref="TelemetryLabels.HealthReason"/>); "none" on success.</param>
        public static void RecordHealthCheck(string origin, bool success, string reason)
        {
            TagList tags = new TagList
            {
                { "origin", origin },
                { "result", success ? "success" : "failure" },
                { "reason", success ? TelemetryLabels.HealthReason.None : (reason ?? TelemetryLabels.HealthReason.Error) }
            };
            AddOriginLabels(ref tags, origin);
            _OriginHealthChecksTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record a passive-health ejection of an origin.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        public static void RecordEjection(string origin)
        {
            TagList tags = new TagList { { "origin", origin } };
            AddOriginLabels(ref tags, origin);
            _OriginEjectionsTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record a passive-health ejection that ended early because the origin's active health check passed its
        /// healthy threshold.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        public static void RecordEjectionEarlyReturn(string origin)
        {
            TagList tags = new TagList { { "origin", origin } };
            AddOriginLabels(ref tags, origin);
            _OriginEjectionEarlyReturnsTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record a passive-health ejection lengthened by backoff (the origin was ejected again within its
        /// <c>EjectionBackoffWindowMs</c> of returning).
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        public static void RecordEjectionBackoff(string origin)
        {
            TagList tags = new TagList { { "origin", origin } };
            AddOriginLabels(ref tags, origin);
            _OriginEjectionBackoffsTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record a load-balancer origin selection.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        public static void RecordSelection(string endpoint, string origin)
        {
            TagList tags = new TagList
            {
                { "endpoint", endpoint },
                { "origin", origin }
            };
            AddOriginLabels(ref tags, origin);
            _LbSelectionsTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record an additional proxy attempt beyond the first for an endpoint.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordRetry(string endpoint)
        {
            _RetriesTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a failover to another origin after a failed attempt.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordFailover(string endpoint)
        {
            _FailoversTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a failover to another origin after a failed attempt against <paramref name="failedOrigin"/>. The
        /// failed origin's labels (see <see cref="OriginServer.Labels"/>) are added as attributes; the origin
        /// identifier itself is not, so the series stay per endpoint unless labels are configured.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="failedOrigin">Identifier of the origin whose attempt failed. May be null.</param>
        public static void RecordFailover(string endpoint, string? failedOrigin)
        {
            TagList tags = new TagList { { "endpoint", endpoint } };
            AddOriginLabels(ref tags, failedOrigin);
            _FailoversTotal.Add(1, in tags);
        }

        /// <summary>
        /// Add the labels of an origin to a span as <c>switchboard.origin.label.&lt;key&gt;</c> attributes. Does
        /// nothing when the span is null, the origin is unknown, or it has no labels. Never throws.
        /// </summary>
        /// <param name="activity">Span; may be null.</param>
        /// <param name="origin">Origin identifier; may be null.</param>
        public static void TagOriginLabels(Activity? activity, string? origin)
        {
            if (activity == null) return;
            OriginServer? server = FindOrigin(origin);
            if (server == null) return;
            try
            {
                foreach (KeyValuePair<string, string> label in ValidLabels(server))
                    activity.SetTag(_OriginLabelSpanPrefix + label.Key, label.Value);
            }
            catch (InvalidOperationException)
            {
                // Labels were replaced in place while being read; instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Record one DNS resolution of an origin expanded from DNS. Best-effort; never throws.
        /// </summary>
        /// <param name="origin">Origin identifier (the configured origin, not an instance).</param>
        /// <param name="outcome">success, empty, or failure.</param>
        /// <param name="seconds">How long the resolution took, in seconds.</param>
        public static void RecordDnsResolution(string origin, string outcome, double seconds)
        {
            try
            {
                TagList tags = new TagList { { "origin", origin ?? "unknown" }, { "outcome", outcome ?? "unknown" } };
                AddOriginLabels(ref tags, origin);
                _DnsResolutionsTotal.Add(1, tags);
                TagList durationTags = new TagList { { "origin", origin ?? "unknown" } };
                AddOriginLabels(ref durationTags, origin);
                _DnsResolutionDurationSeconds.Record(seconds < 0 ? 0 : seconds, durationTags);
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Record a change to the instances of an origin expanded from DNS. Best-effort; never throws.
        /// </summary>
        /// <param name="origin">Configured origin identifier.</param>
        /// <param name="change">added, draining, restored, or removed.</param>
        public static void RecordOriginInstanceChange(string origin, string change)
        {
            try
            {
                TagList tags = new TagList { { "origin", origin ?? "unknown" }, { "change", change ?? "unknown" } };
                AddOriginLabels(ref tags, origin);
                _OriginInstanceChangesTotal.Add(1, tags);
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Record an HTTP/3 request to an origin sent as HTTP/2 because its <c>Host</c> names another server than the
        /// origin's TLS name. Best-effort; never throws.
        /// </summary>
        /// <param name="origin">Origin identifier.</param>
        public static void RecordOriginHttp3Downgrade(string origin)
        {
            try
            {
                TagList tags = new TagList { { "origin", origin ?? "unknown" } };
                AddOriginLabels(ref tags, origin);
                _OriginHttp3DowngradesTotal.Add(1, tags);
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Start a <c>dns resolve</c> span for the resolution of an origin expanded from DNS, or null when no tracing
        /// provider is listening. The caller sets the status and disposes it.
        /// </summary>
        /// <param name="origin">Configured origin identifier.</param>
        /// <param name="hostname">Hostname being resolved.</param>
        /// <returns>The span, or null.</returns>
        public static Activity? StartDnsActivity(string origin, string hostname)
        {
            try
            {
                if (!ActivitySource.HasListeners()) return null;
                Activity? activity = ActivitySource.StartActivity("dns resolve", ActivityKind.Client);
                if (activity == null) return null;
                activity.SetTag("switchboard.origin", origin);
                activity.SetTag("dns.question.name", hostname);
                TagOriginLabels(activity, origin);
                return activity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Record a request rejected by an endpoint's per-client rate limit.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordRateLimited(string endpoint)
        {
            RecordRateLimited(endpoint, "unknown");
        }

        /// <summary>
        /// Record a request rejected by an endpoint's per-client rate limit.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="keySource">Configured key source (ClientIp, Header, Cookie, Query, RouteParameter, AuthIdentity, Global).</param>
        public static void RecordRateLimited(string endpoint, string keySource)
        {
            _RateLimitedTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("key_source", keySource ?? "unknown"));
        }

        /// <summary>
        /// Record a retry skipped because the retry budget was exhausted.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordRetryBudgetExhausted(string endpoint)
        {
            _RetryBudgetExhaustedTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a request rejected by built-in authentication.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="method">Authentication method (ApiKey, Jwt, or ApiKey+Jwt).</param>
        public static void RecordAuthFailure(string endpoint, string method)
        {
            RecordAuthFailure(endpoint, method, TelemetryLabels.AuthReason.Invalid);
        }

        /// <summary>
        /// Record a request rejected by built-in authentication with a bounded reason. The scheme is recorded
        /// both as <c>scheme</c> (preferred) and <c>method</c> (kept for existing dashboards).
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="scheme">Authentication scheme (ApiKey, Jwt, or ApiKey+Jwt).</param>
        /// <param name="reason">Failure reason; see <see cref="TelemetryLabels.AuthReason"/>.</param>
        public static void RecordAuthFailure(string endpoint, string scheme, string reason)
        {
            TagList tags = new TagList
            {
                { "endpoint", endpoint },
                { "method", scheme },
                { "scheme", scheme },
                { "reason", reason ?? TelemetryLabels.AuthReason.Invalid }
            };
            _AuthFailuresTotal.Add(1, in tags);
        }

        /// <summary>
        /// Record a management API sign-in attempt.
        /// </summary>
        /// <param name="result">Result; see <see cref="TelemetryLabels.LoginResult"/>.</param>
        public static void RecordManagementLogin(string result)
        {
            _ManagementLoginsTotal.Add(1, new KeyValuePair<string, object?>("result", result ?? TelemetryLabels.LoginResult.Failure));
        }

        /// <summary>
        /// Record a proxy attempt that timed out.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="phase">Phase: connect, response_headers, or idle.</param>
        public static void RecordTimeout(string endpoint, string phase)
        {
            _TimeoutsTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("phase", phase));
        }

        /// <summary>
        /// Record a request routed by an explicit pinning rule.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        public static void RecordPinned(string endpoint, string origin)
        {
            _PinnedTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("origin", origin));
        }

        /// <summary>
        /// Record a WebSocket tunnel opening (delta 1) or closing (delta -1). Kept for compatibility: an opening
        /// counts as an upgraded connection. Prefer <see cref="RecordWebSocketConnection"/> and
        /// <see cref="RecordWebSocketActive"/>.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="delta">1 when opening, -1 when closing.</param>
        public static void RecordWebSocket(string endpoint, string origin, int delta)
        {
            if (delta > 0) RecordWebSocketConnection(endpoint, origin, TelemetryLabels.WebSocketResult.Upgraded);
            RecordWebSocketActive(endpoint, origin, delta);
        }

        /// <summary>
        /// Record the outcome of a WebSocket upgrade request.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier, or "none".</param>
        /// <param name="origin">Origin identifier, or "none" when no origin was reached.</param>
        /// <param name="result">Result; see <see cref="TelemetryLabels.WebSocketResult"/>.</param>
        public static void RecordWebSocketConnection(string endpoint, string origin, string result)
        {
            _WebSocketConnectionsTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("origin", origin),
                new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Adjust the number of open WebSocket tunnels.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="delta">1 when a tunnel opens, -1 when it closes.</param>
        public static void RecordWebSocketActive(string endpoint, string origin, int delta)
        {
            _WebSocketActive.Add(delta,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("origin", origin));
        }

        /// <summary>
        /// Record the lifetime of an upgraded WebSocket tunnel when it closes.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="seconds">Tunnel lifetime in seconds.</param>
        public static void RecordWebSocketTunnelDuration(string endpoint, double seconds)
        {
            _WebSocketTunnelDurationSeconds.Record(seconds, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record bytes relayed over a WebSocket tunnel. Called per relayed chunk while the tunnel runs.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="clientToOrigin">Bytes from client to origin.</param>
        /// <param name="originToClient">Bytes from origin to client.</param>
        public static void RecordWebSocketBytes(string endpoint, long clientToOrigin, long originToClient)
        {
            if (clientToOrigin > 0)
                _WebSocketBytesTotal.Add(clientToOrigin,
                    new KeyValuePair<string, object?>("endpoint", endpoint),
                    new KeyValuePair<string, object?>("direction", "client_to_origin"));
            if (originToClient > 0)
                _WebSocketBytesTotal.Add(originToClient,
                    new KeyValuePair<string, object?>("endpoint", endpoint),
                    new KeyValuePair<string, object?>("direction", "origin_to_client"));
        }

        /// <summary>
        /// Record a response compressed by the gateway.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="encoding">Content-coding token (br, gzip, deflate).</param>
        /// <param name="originalBytes">Body bytes before compression.</param>
        /// <param name="compressedBytes">Body bytes after compression.</param>
        public static void RecordCompression(string endpoint, string encoding, long originalBytes, long compressedBytes)
        {
            _CompressedResponsesTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("encoding", encoding));
            _CompressionBytesTotal.Add(originalBytes,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("encoding", encoding),
                new KeyValuePair<string, object?>("stage", "original"));
            _CompressionBytesTotal.Add(compressedBytes,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("encoding", encoding),
                new KeyValuePair<string, object?>("stage", "compressed"));
        }

        /// <summary>
        /// Record a request body decoded before forwarding (<c>Compression.DecompressRequests</c>).
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="encoding">The client's Content-Encoding, normalized (for example <c>gzip</c> or <c>gzip, br</c>).</param>
        public static void RecordRequestDecompressed(string endpoint, string encoding)
        {
            _DecompressedRequestsTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("encoding", encoding));
        }

        /// <summary>
        /// Record a response relayed uncompressed on an endpoint with compression enabled.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="reason">A <see cref="TelemetryLabels.CompressionSkip"/> value.</param>
        public static void RecordCompressionSkipped(string endpoint, string reason)
        {
            _CompressionSkippedTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("reason", reason));
        }

        /// <summary>
        /// Record a request on an endpoint with caching enabled.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="result">Result label (see <see cref="TelemetryLabels.CacheResult"/>).</param>
        public static void RecordCacheRequest(string endpoint, string result)
        {
            _CacheRequestsTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Record body bytes served from the cache.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="bytes">Body bytes.</param>
        public static void RecordCacheBytesServed(string endpoint, long bytes)
        {
            _CacheBytesServedTotal.Add(bytes, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record the mode an origin response went through for a response transform (plan item SB-2) on
        /// <c>switchboard_response_mode_resolved_total</c>.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="requested">The mode the decision asked for.</param>
        /// <param name="resolved">The mode the response went through, or <c>Unbufferable</c> for a 502.</param>
        public static void RecordResponseModeResolved(string endpoint, string requested, string resolved)
        {
            try
            {
                _ResponseModeResolvedTotal.Add(1,
                    new KeyValuePair<string, object?>("endpoint", endpoint),
                    new KeyValuePair<string, object?>("requested", requested),
                    new KeyValuePair<string, object?>("resolved", resolved));
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        /// <summary>
        /// Record an origin response written to the cache.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordCacheStore(string endpoint)
        {
            _CacheStoresTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record an origin response on a caching endpoint that was not stored.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="reason">Reason label, such as <c>no_store</c> or <c>private</c>.</param>
        public static void RecordCacheNotStored(string endpoint, string reason)
        {
            _CacheNotStoredTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("reason", reason));
        }

        /// <summary>
        /// Record cache entries deleted.
        /// </summary>
        /// <param name="reason">Reason (purge, invalidation).</param>
        /// <param name="count">Entries deleted.</param>
        public static void RecordCachePurged(string reason, long count)
        {
            if (count <= 0) return;
            _CachePurgedTotal.Add(count, new KeyValuePair<string, object?>("reason", reason));
        }

        /// <summary>
        /// Record an attempt to obtain a TLS certificate with ACME.
        /// </summary>
        /// <param name="result">Result; see <see cref="TelemetryLabels.AcmeResult"/>.</param>
        public static void RecordAcmeRenewal(string result)
        {
            _AcmeRenewalsTotal.Add(1, new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Count a certificate selection for <c>switchboard_tls_certificate_selections_total</c> (7.4.0).
        /// </summary>
        /// <param name="result">A <see cref="TelemetryLabels.TlsSelection"/> value.</param>
        public static void RecordTlsSelection(string result)
        {
            _TlsSelectionsTotal.Add(1, new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Count an on-demand TLS decision for <c>switchboard_tls_on_demand_total</c> (7.4.0).
        /// </summary>
        /// <param name="result">A <see cref="TelemetryLabels.TlsOnDemand"/> value.</param>
        public static void RecordTlsOnDemand(string result)
        {
            _TlsOnDemandTotal.Add(1, new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Count a per-name certificate issuance for <c>switchboard_tls_certificate_issuances_total</c> (7.4.0).
        /// </summary>
        /// <param name="issuer"><c>acme</c> or <c>internal</c>.</param>
        /// <param name="result">A <see cref="TelemetryLabels.AcmeResult"/> value (<c>success</c>, <c>failure</c>).</param>
        public static void RecordTlsIssuance(string issuer, string result)
        {
            _TlsIssuancesTotal.Add(1, new KeyValuePair<string, object?>("issuer", issuer), new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Set the expiry of the ACME-issued certificate being served, for <c>switchboard_acme_certificate_expiry_seconds</c>.
        /// </summary>
        /// <param name="notAfterUtc">Expiry (UTC), or null when there is no issued certificate.</param>
        public static void SetAcmeCertificate(DateTime? notAfterUtc)
        {
            Interlocked.Exchange(ref _AcmeNotAfterTicks, notAfterUtc?.ToUniversalTime().Ticks ?? 0);
        }

        /// <summary>
        /// Record a CORS preflight answered by the gateway.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier, or "none".</param>
        /// <param name="allowed">True when the requesting origin is permitted.</param>
        public static void RecordCorsPreflight(string endpoint, bool allowed)
        {
            _CorsPreflightsTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("result", allowed ? TelemetryLabels.CorsResult.Allowed : TelemetryLabels.CorsResult.Rejected));
        }

        /// <summary>
        /// Record a cross-origin (non-preflight) response sent without CORS headers because the origin is not permitted.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier, or "none".</param>
        public static void RecordCorsRejection(string endpoint)
        {
            _CorsRejectionsTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record an affinity-cookie outcome.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="result">Result; see <see cref="TelemetryLabels.AffinityResult"/>.</param>
        public static void RecordAffinityCookie(string endpoint, string result)
        {
            _AffinityCookieTotal.Add(1,
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("result", result));
        }

        /// <summary>
        /// Record an origin selection made by sticky (rendezvous-hash) affinity.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordRendezvousSelection(string endpoint)
        {
            _RendezvousSelectionsTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a request that matched no endpoint.
        /// </summary>
        /// <param name="reason">Reason; see <see cref="TelemetryLabels.NoMatchReason"/>.</param>
        public static void RecordRouteNoMatch(string reason)
        {
            _RouteNoMatchTotal.Add(1, new KeyValuePair<string, object?>("reason", reason));
        }

        /// <summary>
        /// Record a request from an untrusted peer that carried client-supplied forwarding headers.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordUntrustedForwardedHeaders(string endpoint)
        {
            _UntrustedForwardedHeadersTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a retry delayed by an origin's Retry-After header.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordRetryAfterHonored(string endpoint)
        {
            _RetryAfterHonoredTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a forward authentication check (7.4.0).
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="outcome">Outcome; see <see cref="TelemetryLabels.ForwardAuthOutcome"/>.</param>
        /// <param name="seconds">Subrequest duration in seconds; null for a cached result (no duration sample).</param>
        public static void RecordForwardAuth(string endpoint, string outcome, double? seconds)
        {
            TagList tags = new TagList
            {
                { "endpoint", endpoint },
                { "outcome", outcome }
            };
            _ForwardAuthTotal.Add(1, in tags);
            if (seconds.HasValue) _ForwardAuthDurationSeconds.Record(seconds.Value, in tags);
        }

        /// <summary>
        /// Record the delay applied before a retry attempt.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="seconds">Delay in seconds (zero when the retry was immediate).</param>
        public static void RecordRetryDelay(string endpoint, double seconds)
        {
            _RetryDelaySeconds.Record(seconds, new KeyValuePair<string, object?>("endpoint", endpoint));
        }

        /// <summary>
        /// Record a request held because no origin was available (hold-until-available, 7.4.0).
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="outcome">Outcome; see <see cref="TelemetryLabels.OriginWaitOutcome"/>.</param>
        /// <param name="seconds">Time held, in seconds.</param>
        public static void RecordOriginWait(string endpoint, string outcome, double seconds)
        {
            KeyValuePair<string, object?>[] tags = new KeyValuePair<string, object?>[]
            {
                new KeyValuePair<string, object?>("endpoint", endpoint),
                new KeyValuePair<string, object?>("outcome", outcome)
            };
            _OriginWaitsTotal.Add(1, tags);
            _OriginWaitDurationSeconds.Record(seconds, tags);
        }

        /// <summary>
        /// Record the outcome of one request history record.
        /// </summary>
        /// <param name="outcome">Outcome; see <see cref="TelemetryLabels.HistoryOutcome"/>.</param>
        public static void RecordHistoryRecord(string outcome)
        {
            _HistoryRecordsTotal.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        }

        /// <summary>
        /// Count several request history records with one outcome (a written batch, for example).
        /// </summary>
        /// <param name="outcome">One of <see cref="TelemetryLabels.HistoryOutcome"/>.</param>
        /// <param name="count">Number of records; zero or less records nothing.</param>
        public static void RecordHistoryRecord(string outcome, long count)
        {
            if (count <= 0) return;
            _HistoryRecordsTotal.Add(count, new KeyValuePair<string, object?>("outcome", outcome));
        }

        #endregion

        #region Private-Methods

        private static string[] BuildStatusText()
        {
            string[] ret = new string[600];
            for (int i = 0; i < ret.Length; i++) ret[i] = i.ToString(CultureInfo.InvariantCulture);
            return ret;
        }

        private static string StatusText(int statusCode)
        {
            return statusCode >= 0 && statusCode < _StatusText.Length
                ? _StatusText[statusCode]
                : statusCode.ToString(CultureInfo.InvariantCulture);
        }

        private static double[] PowersOfTwo(int fromExponent, int toExponent)
        {
            double[] boundaries = new double[toExponent - fromExponent + 1];
            for (int i = 0; i < boundaries.Length; i++) boundaries[i] = Math.Pow(2, fromExponent + i);
            return boundaries;
        }

        private static double[] ValidateBoundaries(double[] value, string name)
        {
            if (value == null || value.Length == 0)
                throw new ArgumentException("Bucket boundaries must contain at least one value.", name);

            for (int i = 0; i < value.Length; i++)
            {
                if (!(value[i] > 0) || Double.IsInfinity(value[i]))
                    throw new ArgumentException("Bucket boundaries must be positive finite numbers; found " + value[i] + " at index " + i + ".", name);
                if (i > 0 && value[i] <= value[i - 1])
                    throw new ArgumentException("Bucket boundaries must be strictly ascending; " + value[i] + " at index " + i + " does not exceed " + value[i - 1] + ".", name);
            }

            return (double[])value.Clone();
        }

        private static IEnumerable<Measurement<double>> ObserveAcmeExpiry()
        {
            long ticks = Interlocked.Read(ref _AcmeNotAfterTicks);
            if (ticks == 0) yield break;
            yield return new Measurement<double>((new DateTime(ticks, DateTimeKind.Utc) - DateTime.UtcNow).TotalSeconds);
        }

        private static IEnumerable<Measurement<long>> ObserveBuildInfo()
        {
            yield return new Measurement<long>(1, new KeyValuePair<string, object?>("version", Constants.SoftwareVersion));
        }

        private static IEnumerable<Measurement<long>> ObserveConfigOrigins()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            yield return new Measurement<long>(settings.Origins.Count);
        }

        private static IEnumerable<Measurement<long>> ObserveConfigEndpoints()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            yield return new Measurement<long>(settings.Endpoints.Count);
        }

        private static IEnumerable<Measurement<long>> ObserveOriginUp()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                KeyValuePair<string, object?>[] originTags = OriginTags(origin);
                KeyValuePair<string, object?>[] tags = new KeyValuePair<string, object?>[originTags.Length + 1];
                originTags.CopyTo(tags, 0);
                tags[originTags.Length] = new KeyValuePair<string, object?>("origin_type", origin.Type == OriginTypeEnum.Tcp ? "tcp" : "http");
                yield return new Measurement<long>(origin.StateOwner.Healthy ? 1 : 0, tags);
            }
        }

        private static IEnumerable<Measurement<long>> ObserveOriginEjected()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            DateTime now = DateTime.UtcNow;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                bool ejected;
                OriginServer owner = origin.StateOwner;
                lock (owner.Lock)
                {
                    ejected = owner.EjectedUntilUtc.HasValue && owner.EjectedUntilUtc.Value > now;
                }
                yield return new Measurement<long>(ejected ? 1 : 0, OriginTags(origin));
            }
        }

        private static IEnumerable<Measurement<long>> ObserveOriginActive()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                yield return new Measurement<long>(Volatile.Read(ref origin.ActiveRequests), OriginTags(origin));
            }
        }

        private static IEnumerable<Measurement<long>> ObserveOriginPending()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                yield return new Measurement<long>(Volatile.Read(ref origin.PendingRequests), OriginTags(origin));
            }
        }

        private static IEnumerable<Measurement<double>> ObserveOriginEwma()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                double ewmaMs;
                lock (origin.Lock)
                {
                    ewmaMs = origin.EwmaLatencyMs;
                }
                yield return new Measurement<double>(ewmaMs / 1000.0, OriginTags(origin));
            }
        }

        private static IEnumerable<Measurement<double>> ObserveOriginUptime()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            DateTime now = DateTime.UtcNow;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                long up;
                long down;
                OriginServer owner = origin.StateOwner;
                lock (owner.Lock)
                {
                    // Includes the current, still-open period (same computation as the health API). A HealthFrom
                    // follower reports its source's uptime.
                    owner.ComputeUptime(now, out up, out down);
                }

                // Nothing is known until the first health check; report no value rather than a false 0%.
                long total = up + down;
                if (total <= 0) continue;
                yield return new Measurement<double>((double)up / total, OriginTags(origin));
            }
        }

        private static IEnumerable<Measurement<long>> ObserveOriginDraining()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            foreach (OriginServer origin in LiveOrigins(settings))
            {
                yield return new Measurement<long>(origin.IsDraining ? 1 : 0, OriginTags(origin));
            }
        }

        private static IEnumerable<Measurement<long>> ObserveOriginInstances()
        {
            SwitchboardSettings? settings = _Settings;
            if (settings == null) yield break;
            foreach (OriginServer origin in settings.Origins)
            {
                if (origin == null || !origin.Connection.Expands) continue;
                yield return new Measurement<long>(origin.Instances.Count, OriginTags(origin));
            }
        }

        // The origins that take traffic: configured origins, with an origin expanded from DNS replaced by its
        // instances (named origin@address), so per-origin gauges use the instance name.
        private static List<OriginServer> LiveOrigins(SwitchboardSettings settings)
        {
            List<OriginServer> live = new List<OriginServer>();
            List<OriginServer>? origins = settings.Origins;
            if (origins == null) return live;
            try
            {
                foreach (OriginServer origin in origins)
                {
                    if (origin == null) continue;
                    IReadOnlyList<OriginServer> instances = origin.Instances;
                    if (instances.Count == 0) live.Add(origin);
                    else live.AddRange(instances);
                }
            }
            catch (InvalidOperationException)
            {
                // The list changed while it was read; the next collection sees the new one.
            }
            return live;
        }

        private static KeyValuePair<string, object?>[] OriginTags(OriginServer origin)
        {
            KeyValuePair<string, object?> originTag = new KeyValuePair<string, object?>("origin", origin.Identifier ?? "unknown");
            List<KeyValuePair<string, string>> labels = ValidLabels(origin);
            if (labels.Count == 0) return new[] { originTag };

            KeyValuePair<string, object?>[] tags = new KeyValuePair<string, object?>[labels.Count + 1];
            tags[0] = originTag;
            for (int i = 0; i < labels.Count; i++)
                tags[i + 1] = new KeyValuePair<string, object?>(labels[i].Key, labels[i].Value);
            return tags;
        }

        // Add the labels of the origin with this identifier to a metric's tags. Best-effort: an unknown origin, a
        // label replaced while it is read, or settings not yet set add nothing.
        /// <summary>
        /// Add the valid labels of an origin (or of an expanded instance's parent) to a tag list. Does nothing for an
        /// unknown origin. Used by the other instrument classes (for example <see cref="TcpTelemetry"/>).
        /// </summary>
        /// <param name="tags">Tags to add to.</param>
        /// <param name="origin">Origin identifier; may be null.</param>
        internal static void AddOriginLabels(ref TagList tags, string? origin)
        {
            OriginServer? server = FindOrigin(origin);
            if (server == null) return;
            foreach (KeyValuePair<string, string> label in ValidLabels(server))
                tags.Add(label.Key, label.Value);
        }

        // The labels that may be emitted: valid, non-reserved keys only, at most OriginValidator.MaxLabels, in key
        // order. A settings-file origin can carry labels the management API would reject; those are skipped
        // here (and reported by validation) so they never shadow a built-in attribute.
        private static List<KeyValuePair<string, string>> ValidLabels(OriginServer origin)
        {
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            Dictionary<string, string>? labels = origin.Labels;
            if (labels == null || labels.Count == 0) return result;
            try
            {
                foreach (KeyValuePair<string, string> label in labels)
                {
                    if (!Switchboard.Core.Policies.OriginValidator.IsValidLabelKey(label.Key)) continue;
                    if (label.Value == null) continue;
                    result.Add(label);
                }
            }
            catch (InvalidOperationException)
            {
                return new List<KeyValuePair<string, string>>();
            }

            result.Sort((a, b) => String.CompareOrdinal(a.Key, b.Key));
            if (result.Count > Switchboard.Core.Policies.OriginValidator.MaxLabels)
                result.RemoveRange(Switchboard.Core.Policies.OriginValidator.MaxLabels, result.Count - Switchboard.Core.Policies.OriginValidator.MaxLabels);
            return result;
        }

        private static OriginServer? FindOrigin(string? identifier)
        {
            if (String.IsNullOrEmpty(identifier)) return null;
            SwitchboardSettings? settings = _Settings;
            if (settings == null) return null;
            List<OriginServer>? origins = settings.Origins;
            if (origins == null) return null;

            OriginLabelIndex? index = Volatile.Read(ref _OriginIndex);
            if (index == null || !ReferenceEquals(index.Source, origins) || index.Count != origins.Count)
            {
                index = new OriginLabelIndex(origins);
                Volatile.Write(ref _OriginIndex, index);
            }

            if (index.ById.TryGetValue(identifier, out OriginServer? found)) return found;

            // An instance expanded from DNS (origin@address) carries its parent's labels.
            int at = identifier.LastIndexOf('@');
            if (at > 0 && index.ById.TryGetValue(identifier.Substring(0, at), out OriginServer? parent)) return parent;
            return null;
        }

        #endregion
    }
}
