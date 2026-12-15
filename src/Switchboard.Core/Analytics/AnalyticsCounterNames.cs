#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The named counters of the catalog (ANALYTICS.md, Counters), with the dimensions each is kept by. Names match
    /// case-insensitively in queries (<see cref="Find"/>) and are stored as written here.
    /// </summary>
    public static class AnalyticsCounterNames
    {
        #region Public-Members

        /// <summary>
        /// Retry attempts (origin is the one retried against). Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string Retries = "Retries";

        /// <summary>
        /// Requests that moved to a lower priority tier. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string Failovers = "Failovers";

        /// <summary>
        /// Retries delayed by an origin's Retry-After. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string RetryAfterHonored = "RetryAfterHonored";

        /// <summary>
        /// Retries refused by the retry budget. Dimensions: listener, endpoint.
        /// </summary>
        public const string RetryBudgetExhausted = "RetryBudgetExhausted";

        /// <summary>
        /// Requests refused by the endpoint rate limit. Dimensions: listener, endpoint.
        /// </summary>
        public const string RateLimited = "RateLimited";

        /// <summary>
        /// Shared rate limit decisions taken without the shared store. Dimensions: listener, endpoint.
        /// </summary>
        public const string RateLimitStoreFallbacks = "RateLimitStoreFallbacks";

        /// <summary>
        /// Response cache events. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheHits = "CacheHits";

        /// <summary>
        /// Response cache events. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheMisses = "CacheMisses";

        /// <summary>
        /// Response cache events. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheStaleHits = "CacheStaleHits";

        /// <summary>
        /// Response cache events. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheRevalidations = "CacheRevalidations";

        /// <summary>
        /// Response cache events. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheStores = "CacheStores";

        /// <summary>
        /// Response cache events. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheNotStored = "CacheNotStored";

        /// <summary>
        /// Response bytes served from the cache. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheBytesServed = "CacheBytesServed";

        /// <summary>
        /// Cache keys (entries and vary records) deleted by a purge (<c>POST /cache/purge</c>; listener none, endpoint
        /// none for a purge of everything) or by the invalidation after an unsafe request. Dimensions: listener, endpoint.
        /// </summary>
        public const string CacheKeysPurged = "CacheKeysPurged";

        /// <summary>
        /// Preflights answered by Switchboard. Dimensions: listener, endpoint.
        /// </summary>
        public const string CorsPreflights = "CorsPreflights";

        /// <summary>
        /// Timeouts by kind. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string TimeoutsConnect = "TimeoutsConnect";

        /// <summary>
        /// Timeouts by kind. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string TimeoutsFirstByte = "TimeoutsFirstByte";

        /// <summary>
        /// Timeouts by kind. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string TimeoutsIdle = "TimeoutsIdle";

        /// <summary>
        /// Timeouts by kind. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string TimeoutsTotal = "TimeoutsTotal";

        /// <summary>
        /// Authentication failures by scheme. Dimensions: listener, endpoint.
        /// </summary>
        public const string AuthFailuresApiKey = "AuthFailuresApiKey";

        /// <summary>
        /// Authentication failures by scheme. Dimensions: listener, endpoint.
        /// </summary>
        public const string AuthFailuresJwt = "AuthFailuresJwt";

        /// <summary>
        /// Authentication failures by scheme. Dimensions: listener, endpoint.
        /// </summary>
        public const string AuthFailuresCallback = "AuthFailuresCallback";

        /// <summary>
        /// Authentication failures by scheme (HTTP Basic, 7.4.0). Dimensions: listener, endpoint.
        /// </summary>
        public const string AuthFailuresBasic = "AuthFailuresBasic";

        /// <summary>
        /// Authentication failures by scheme (forward authentication: denials relayed from the service, and the service
        /// unreachable or timed out; 7.4.0). Dimensions: listener, endpoint.
        /// </summary>
        public const string AuthFailuresForwardAuth = "AuthFailuresForwardAuth";

        /// <summary>
        /// Forward authentication subrequests sent (cached results excluded; 7.4.0). Dimensions: listener, endpoint.
        /// </summary>
        public const string ForwardAuthSubrequests = "ForwardAuthSubrequests";

        /// <summary>
        /// Management login results. Dimensions: none.
        /// </summary>
        public const string ManagementLogins = "ManagementLogins";

        /// <summary>
        /// Management login results. Dimensions: none.
        /// </summary>
        public const string ManagementLoginFailures = "ManagementLoginFailures";

        /// <summary>
        /// Passive ejection events. Dimensions: origin.
        /// </summary>
        public const string Ejections = "Ejections";

        /// <summary>
        /// Passive ejection events. Dimensions: origin.
        /// </summary>
        public const string EarlyReturns = "EarlyReturns";

        /// <summary>
        /// Passive ejection events. Dimensions: origin.
        /// </summary>
        public const string BackoffDoublings = "BackoffDoublings";

        /// <summary>
        /// Active health checks. Dimensions: origin.
        /// </summary>
        public const string HealthChecks = "HealthChecks";

        /// <summary>
        /// Active health checks. Dimensions: origin.
        /// </summary>
        public const string HealthCheckFailures = "HealthCheckFailures";

        /// <summary>
        /// Affinity events. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string AffinityHits = "AffinityHits";

        /// <summary>
        /// Affinity events. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string AffinityMisses = "AffinityMisses";

        /// <summary>
        /// Affinity events. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string AffinityCookiePins = "AffinityCookiePins";

        /// <summary>
        /// Affinity events. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string AffinityPinsMovedByDrain = "AffinityPinsMovedByDrain";

        /// <summary>
        /// Requests that opened a new origin connection, or reused one. Dimensions: origin.
        /// </summary>
        public const string OriginConnectionsNew = "OriginConnectionsNew";

        /// <summary>
        /// Requests that opened a new origin connection, or reused one. Dimensions: origin.
        /// </summary>
        public const string OriginConnectionsReused = "OriginConnectionsReused";

        /// <summary>
        /// Origin protocol downgrades and fallbacks. Dimensions: origin.
        /// </summary>
        public const string Http3Downgrades = "Http3Downgrades";

        /// <summary>
        /// Origin protocol downgrades and fallbacks. Dimensions: origin.
        /// </summary>
        public const string ProtocolFallbacks = "ProtocolFallbacks";

        /// <summary>
        /// Shared state store calls. Dimensions: none.
        /// </summary>
        public const string SharedStoreOperations = "SharedStoreOperations";

        /// <summary>
        /// Shared state store calls that failed (the store could not be reached, timed out, or refused the command). Dimensions: none.
        /// </summary>
        public const string SharedStoreFailures = "SharedStoreFailures";

        /// <summary>
        /// Total time of shared state store calls in microseconds; divided by <see cref="SharedStoreOperations"/> it is the
        /// average call latency. Dimensions: none.
        /// </summary>
        public const string SharedStoreMicroseconds = "SharedStoreMicroseconds";

        /// <summary>
        /// Compression. Dimensions: listener, endpoint.
        /// </summary>
        public const string ResponsesCompressed = "ResponsesCompressed";

        /// <summary>
        /// Compression. Dimensions: listener, endpoint.
        /// </summary>
        public const string CompressionBytesSaved = "CompressionBytesSaved";

        /// <summary>
        /// Compression. Dimensions: listener, endpoint.
        /// </summary>
        public const string RequestsDecompressed = "RequestsDecompressed";

        /// <summary>
        /// Request history and TCP session history rows by outcome. Dimensions: listener, endpoint, tcpEndpoint.
        /// </summary>
        public const string HistoryWritten = "HistoryWritten";

        /// <summary>
        /// Request history and TCP session history rows by outcome. Dimensions: listener, endpoint, tcpEndpoint.
        /// </summary>
        public const string HistorySampledOut = "HistorySampledOut";

        /// <summary>
        /// Request history and TCP session history rows by outcome. Dimensions: listener, endpoint, tcpEndpoint.
        /// </summary>
        public const string HistoryDisabled = "HistoryDisabled";

        /// <summary>
        /// Request history and TCP session history rows by outcome. Dimensions: listener, endpoint, tcpEndpoint.
        /// </summary>
        public const string HistoryDropped = "HistoryDropped";

        /// <summary>
        /// Bytes of PROXY v2 headers sent. Dimensions: listener, tcpEndpoint, origin.
        /// </summary>
        public const string ProxyV2HeaderBytes = "ProxyV2HeaderBytes";

        /// <summary>
        /// TCP connections that moved to another origin after a dial failure (origin is the one that failed). Dimensions: listener, tcpEndpoint, origin.
        /// </summary>
        public const string TcpFailovers = "TcpFailovers";

        /// <summary>
        /// Client TLS handshakes. Dimensions: listener.
        /// </summary>
        public const string TlsHandshakes = "TlsHandshakes";

        /// <summary>
        /// Client TLS handshakes. Dimensions: listener.
        /// </summary>
        public const string TlsHandshakeFailures = "TlsHandshakeFailures";

        /// <summary>
        /// Client TLS handshakes. Dimensions: listener.
        /// </summary>
        public const string MutualTlsFailures = "MutualTlsFailures";

        /// <summary>
        /// DNS expansion changes. Dimensions: origin.
        /// </summary>
        public const string DnsAddressesAdded = "DnsAddressesAdded";

        /// <summary>
        /// DNS expansion changes. Dimensions: origin.
        /// </summary>
        public const string DnsAddressesRemoved = "DnsAddressesRemoved";

        /// <summary>
        /// DNS expansion changes. Dimensions: origin.
        /// </summary>
        public const string DnsResolutionFailures = "DnsResolutionFailures";

        /// <summary>
        /// Bodies of at least Analytics.LargeBodyThresholdBytes. Dimensions: listener, endpoint.
        /// </summary>
        public const string LargeRequestBodies = "LargeRequestBodies";

        /// <summary>
        /// Bodies of at least Analytics.LargeBodyThresholdBytes. Dimensions: listener, endpoint.
        /// </summary>
        public const string LargeResponseBodies = "LargeResponseBodies";

        /// <summary>
        /// SSE events relayed. Dimensions: listener, endpoint.
        /// </summary>
        public const string SseEventsRelayed = "SseEventsRelayed";

        /// <summary>
        /// Certificate orders. Dimensions: none.
        /// </summary>
        public const string AcmeRenewals = "AcmeRenewals";

        /// <summary>
        /// Certificate orders. Dimensions: none.
        /// </summary>
        public const string AcmeRenewalFailures = "AcmeRenewalFailures";

        /// <summary>
        /// Requests held because no origin was available (<c>RetryPolicy.WaitForOriginMs</c>, 7.4.0). Dimensions: listener,
        /// endpoint.
        /// </summary>
        public const string OriginWaits = "OriginWaits";

        /// <summary>
        /// Held requests for which no origin became available in time (7.4.0). Dimensions: listener, endpoint.
        /// </summary>
        public const string OriginWaitTimeouts = "OriginWaitTimeouts";

        /// <summary>
        /// Requests an endpoint answered itself with its <c>Action</c> <c>Respond</c> or <c>Redirect</c> (7.4.0). Dimensions:
        /// listener, endpoint.
        /// </summary>
        public const string StaticResponses = "StaticResponses";

        /// <summary>
        /// Origin responses replaced by a response rule (<c>ResponseRules</c>, 7.4.0), counted against the origin whose
        /// response was replaced. Dimensions: listener, endpoint, origin.
        /// </summary>
        public const string ResponseRuleMatches = "ResponseRuleMatches";

        /// <summary>
        /// Every counter name, in catalog order.
        /// </summary>
        public static IReadOnlyList<string> All { get; } = new string[]
        {
            Retries,
            Failovers,
            RetryAfterHonored,
            RetryBudgetExhausted,
            RateLimited,
            RateLimitStoreFallbacks,
            CacheHits,
            CacheMisses,
            CacheStaleHits,
            CacheRevalidations,
            CacheStores,
            CacheNotStored,
            CacheBytesServed,
            CacheKeysPurged,
            CorsPreflights,
            TimeoutsConnect,
            TimeoutsFirstByte,
            TimeoutsIdle,
            TimeoutsTotal,
            AuthFailuresApiKey,
            AuthFailuresJwt,
            AuthFailuresCallback,
            AuthFailuresBasic,
            AuthFailuresForwardAuth,
            ForwardAuthSubrequests,
            ManagementLogins,
            ManagementLoginFailures,
            Ejections,
            EarlyReturns,
            BackoffDoublings,
            HealthChecks,
            HealthCheckFailures,
            AffinityHits,
            AffinityMisses,
            AffinityCookiePins,
            AffinityPinsMovedByDrain,
            OriginConnectionsNew,
            OriginConnectionsReused,
            Http3Downgrades,
            ProtocolFallbacks,
            SharedStoreOperations,
            SharedStoreFailures,
            SharedStoreMicroseconds,
            ResponsesCompressed,
            CompressionBytesSaved,
            RequestsDecompressed,
            HistoryWritten,
            HistorySampledOut,
            HistoryDisabled,
            HistoryDropped,
            ProxyV2HeaderBytes,
            TcpFailovers,
            TlsHandshakes,
            TlsHandshakeFailures,
            MutualTlsFailures,
            DnsAddressesAdded,
            DnsAddressesRemoved,
            DnsResolutionFailures,
            LargeRequestBodies,
            LargeResponseBodies,
            SseEventsRelayed,
            AcmeRenewals,
            AcmeRenewalFailures,
            OriginWaits,
            OriginWaitTimeouts,
            StaticResponses,
            ResponseRuleMatches
        };

        /// <summary>
        /// Every counter definition, in catalog order: the name and the dimensions it is kept by (instance always).
        /// </summary>
        public static IReadOnlyList<AnalyticsCounterDefinition> Definitions { get; } = new List<AnalyticsCounterDefinition>
        {
            Define(Retries, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(Failovers, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(RetryAfterHonored, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(RetryBudgetExhausted, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(RateLimited, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(RateLimitStoreFallbacks, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheHits, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheMisses, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheStaleHits, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheRevalidations, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheStores, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheNotStored, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheBytesServed, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CacheKeysPurged, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CorsPreflights, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(TimeoutsConnect, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(TimeoutsFirstByte, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(TimeoutsIdle, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(TimeoutsTotal, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(AuthFailuresApiKey, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(AuthFailuresJwt, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(AuthFailuresCallback, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(AuthFailuresBasic, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(AuthFailuresForwardAuth, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(ForwardAuthSubrequests, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(ManagementLogins),
            Define(ManagementLoginFailures),
            Define(Ejections, AnalyticsDimensionEnum.Origin),
            Define(EarlyReturns, AnalyticsDimensionEnum.Origin),
            Define(BackoffDoublings, AnalyticsDimensionEnum.Origin),
            Define(HealthChecks, AnalyticsDimensionEnum.Origin),
            Define(HealthCheckFailures, AnalyticsDimensionEnum.Origin),
            Define(AffinityHits, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(AffinityMisses, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(AffinityCookiePins, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(AffinityPinsMovedByDrain, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin),
            Define(OriginConnectionsNew, AnalyticsDimensionEnum.Origin),
            Define(OriginConnectionsReused, AnalyticsDimensionEnum.Origin),
            Define(Http3Downgrades, AnalyticsDimensionEnum.Origin),
            Define(ProtocolFallbacks, AnalyticsDimensionEnum.Origin),
            Define(SharedStoreOperations),
            Define(SharedStoreFailures),
            Define(SharedStoreMicroseconds),
            Define(ResponsesCompressed, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(CompressionBytesSaved, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(RequestsDecompressed, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(HistoryWritten, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.TcpEndpoint),
            Define(HistorySampledOut, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.TcpEndpoint),
            Define(HistoryDisabled, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.TcpEndpoint),
            Define(HistoryDropped, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.TcpEndpoint),
            Define(ProxyV2HeaderBytes, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.TcpEndpoint, AnalyticsDimensionEnum.Origin),
            Define(TcpFailovers, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.TcpEndpoint, AnalyticsDimensionEnum.Origin),
            Define(TlsHandshakes, AnalyticsDimensionEnum.Listener),
            Define(TlsHandshakeFailures, AnalyticsDimensionEnum.Listener),
            Define(MutualTlsFailures, AnalyticsDimensionEnum.Listener),
            Define(DnsAddressesAdded, AnalyticsDimensionEnum.Origin),
            Define(DnsAddressesRemoved, AnalyticsDimensionEnum.Origin),
            Define(DnsResolutionFailures, AnalyticsDimensionEnum.Origin),
            Define(LargeRequestBodies, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(LargeResponseBodies, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(SseEventsRelayed, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(AcmeRenewals),
            Define(AcmeRenewalFailures),
            Define(OriginWaits, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(OriginWaitTimeouts, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(StaticResponses, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(ResponseRuleMatches, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The catalog spelling of a counter name, matched case-insensitively.
        /// </summary>
        /// <param name="name">Name to look up.</param>
        /// <returns>Catalog name, or null when unknown.</returns>
        public static string? Find(string? name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            foreach (string candidate in All)
            {
                if (String.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            return null;
        }

        /// <summary>
        /// The definition of a counter, matched case-insensitively.
        /// </summary>
        /// <param name="name">Name to look up.</param>
        /// <returns>Definition, or null when unknown.</returns>
        public static AnalyticsCounterDefinition? FindDefinition(string? name)
        {
            string? found = Find(name);
            if (found == null) return null;
            foreach (AnalyticsCounterDefinition definition in Definitions)
            {
                if (String.Equals(definition.Name, found, StringComparison.Ordinal)) return definition;
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static AnalyticsCounterDefinition Define(string name, params AnalyticsDimensionEnum[] dimensions)
        {
            return new AnalyticsCounterDefinition { Name = name, Dimensions = new List<AnalyticsDimensionEnum>(dimensions) };
        }

        #endregion
    }
}
