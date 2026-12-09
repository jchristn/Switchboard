namespace Test.Shared
{
    using System.Collections.Generic;
    using System.Linq;

    using Touchstone.Core;

    /// <summary>
    /// The complete set of Switchboard test suites. Every runner (console, xUnit, NUnit) consumes
    /// <see cref="All"/> so the four test projects share a single source of truth for coverage.
    /// </summary>
    public static class SwitchboardSuites
    {
        /// <summary>
        /// All suites: network-free unit suites first, then database and integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                List<TestSuiteDescriptor> suites = new List<TestSuiteDescriptor>();
                suites.AddRange(UnitSuites.All);
                suites.AddRange(RoutingUnitSuites.All);
                suites.AddRange(RouteMatcherSuites.All);
                suites.AddRange(SettingsImportSuites.All);
                suites.AddRange(ConfigurationReloadSuites.All);
                suites.AddRange(ClientCrudSuites.All);
                suites.AddRange(RequestHistoryCaptureSuites.All);
                suites.AddRange(ProxySuites.All);
                suites.AddRange(StreamingSuites.All);
                suites.AddRange(GatewaySuites.All);
                suites.AddRange(ManagementApiSuites.All);
                suites.AddRange(HealthSuites.All);
                suites.AddRange(ProxyRoutingSuites.All);
                suites.AddRange(CatchAllRoutingSuites.All);
                suites.AddRange(LoadBalancingSuites.All);
                suites.AddRange(TelemetryUnitSuites.All);
                suites.AddRange(TelemetrySuites.All);
                suites.AddRange(V6HeaderUnitSuites.All);
                suites.AddRange(V6CorsUnitSuites.All);
                suites.AddRange(V6RoutingPredicateUnitSuites.All);
                suites.AddRange(V6TrafficUnitSuites.All);
                suites.AddRange(V6AffinityUnitSuites.All);
                suites.AddRange(V6NetworkUnitSuites.All);
                suites.AddRange(V6AuthUnitSuites.All);
                suites.AddRange(V6ModelUnitSuites.All);
                suites.AddRange(V6PersistenceSuites.All);
                suites.AddRange(V6PersistenceFixSuites.Unit);
                suites.AddRange(V6EnumerationSuites.Unit);
                suites.AddRange(V6HeaderCorsIntegrationSuites.All);
                suites.AddRange(V6AccessIntegrationSuites.All);
                suites.AddRange(V6HostRoutingIntegrationSuites.All);
                suites.AddRange(V6WebSocketIntegrationSuites.All);
                suites.AddRange(V6TlsIntegrationSuites.All);
                suites.AddRange(V6RateLimitIntegrationSuites.All);
                suites.AddRange(V6AffinityIntegrationSuites.All);
                suites.AddRange(V6ResilienceIntegrationSuites.All);
                suites.AddRange(V6AuthIntegrationSuites.All);
                suites.AddRange(V6ManagementIntegrationSuites.All);
                suites.AddRange(V6HealthIntegrationSuites.All);
                suites.AddRange(V6PersistenceFixSuites.Integration);
                suites.AddRange(V6EnumerationSuites.Integration);
                suites.AddRange(V6TelemetryFixSuites.All);
                suites.AddRange(V6AuthFixSuites.Unit);
                suites.AddRange(V6AuthFixSuites.Integration);
                suites.AddRange(V6CompressionSuites.Unit);
                suites.AddRange(V6CompressionSuites.Integration);
                suites.AddRange(V6RequestDecompressionSuites.Unit);
                suites.AddRange(V6RequestDecompressionSuites.Integration);
                suites.AddRange(V6StreamingRelaySuites.Unit);
                suites.AddRange(V6StreamingRelaySuites.Integration);
                suites.AddRange(V6LargeBodySuites.Unit);
                suites.AddRange(V6LargeBodySuites.Integration);
                suites.AddRange(V6GrpcSuites.Unit);
                suites.AddRange(V6GrpcSuites.Integration);
                suites.AddRange(V6CacheSuites.Unit);
                suites.AddRange(V6CacheSuites.Integration);
                suites.AddRange(V6AcmeSuites.Unit);
                suites.AddRange(V6AcmeSuites.Integration);
                suites.AddRange(V6OriginTlsSuites.Unit);
                suites.AddRange(V6OriginTlsSuites.Integration);
                suites.AddRange(V7HostSuites.Unit);
                suites.AddRange(V7HostSuites.Integration);
                suites.AddRange(V7HistorySuites.Unit);
                suites.AddRange(V7HistorySuites.Integration);
                suites.AddRange(V7ManagementHistorySuites.Unit);
                suites.AddRange(V7ManagementHistorySuites.Integration);
                suites.AddRange(V7OriginSuites.Unit);
                suites.AddRange(V7OriginSuites.Integration);
                suites.AddRange(V7SharedStateSuites.Unit);
                suites.AddRange(V7SharedStateSuites.Integration);
                suites.AddRange(V7SharedStateSuites.Stores);
                suites.AddRange(V7ListenerUnitSuites.All);
                suites.AddRange(V7ListenerIntegrationSuites.All);
                suites.AddRange(V7DrainSuites.Unit);
                suites.AddRange(V7DrainSuites.Integration);
                suites.AddRange(V7DnsExpansionSuites.Unit);
                suites.AddRange(V7DnsExpansionSuites.Integration);
                suites.AddRange(V7ListenerApiSuites.Unit);
                suites.AddRange(V7ListenerApiSuites.Integration);
                suites.AddRange(V7EmbeddingSuites.Integration);
                suites.AddRange(V7ListenerRenameSuites.Unit);
                suites.AddRange(V7ListenerRenameSuites.Integration);
                suites.AddRange(V7ReadinessSuites.Unit);
                suites.AddRange(V7ReadinessSuites.Integration);
                suites.AddRange(V7KeepAliveSuites.Unit);
                suites.AddRange(V7KeepAliveSuites.Integration);
                suites.AddRange(V7TcpSuites.Unit);
                suites.AddRange(V7TcpSuites.Integration);
                suites.AddRange(V7SettingsFileEndpointSuites.Unit);
                suites.AddRange(V7SettingsFileEndpointSuites.Integration);
                suites.AddRange(V7SettingsFileResourceSuites.Unit);
                suites.AddRange(V7SettingsFileResourceSuites.Integration);
                suites.AddRange(V7SettingsSyncSuites.Integration);
                suites.AddRange(V7TcpHistorySuites.Unit);
                suites.AddRange(V7TcpHistorySuites.Integration);
                suites.AddRange(V7TcpSessionSuites.Unit);
                suites.AddRange(V7TcpSessionSuites.Integration);
                suites.AddRange(V7EjectionSuites.Unit);
                suites.AddRange(V7EjectionSuites.Integration);
                suites.AddRange(V7EnumerationCapSuites.Unit);
                suites.AddRange(V7EnumerationCapSuites.Integration);
                suites.AddRange(V7AnalyticsSuites.Unit);
                suites.AddRange(V7AnalyticsSuites.Integration);
                suites.AddRange(V7AnalyticsGaugeSuites.Unit);
                suites.AddRange(V7AnalyticsGaugeSuites.Integration);
                suites.AddRange(V7AnalyticsApiSuites.Unit);
                suites.AddRange(V7AnalyticsApiSuites.Integration);
                suites.AddRange(V7AnalyticsCounterSuites.Unit);
                suites.AddRange(V7AnalyticsCounterSuites.Integration);
                suites.AddRange(V7StorageSuites.Unit);
                suites.AddRange(V7StorageSuites.Integration);
                suites.AddRange(CompatSuites.All);
                suites.AddRange(V71EmbeddingSuites.Unit);
                suites.AddRange(V71EmbeddingSuites.Integration);
                suites.AddRange(V71ConfigurationSuites.Unit);
                suites.AddRange(V71ConfigurationSuites.Integration);
                suites.AddRange(V71OriginsSuites.Integration);
                suites.AddRange(V71DecisionHookSuites.Unit);
                suites.AddRange(V71DecisionHookSuites.Integration);
                suites.AddRange(V71ProxyProtocolSuites.Unit);
                suites.AddRange(V71ProxyProtocolSuites.Integration);
                suites.AddRange(V71TcpHandlerSuites.Unit);
                suites.AddRange(V71TcpHandlerSuites.Integration);
                suites.AddRange(V71WebSocketInterceptionSuites.Unit);
                suites.AddRange(V71WebSocketInterceptionSuites.Integration);
                suites.AddRange(V71CompletionSuites.Unit);
                suites.AddRange(V71CompletionSuites.Integration);
                suites.AddRange(V71DecisionBodySuites.Unit);
                suites.AddRange(V71DecisionBodySuites.Integration);
                suites.AddRange(V71ResponseTransformSuites.Unit);
                suites.AddRange(V71ResponseTransformSuites.Integration);
                suites.AddRange(V71EmbeddedHooksSuites.Integration);
                suites.AddRange(V71FixesSuites.Unit);
                suites.AddRange(V71FixesSuites.Integration);
                suites.AddRange(V71EmbeddingGuideSuites.Unit);
                suites.AddRange(V71EmbeddingGuideSuites.Integration);
                suites.AddRange(V71ReviewFixesSuites.Unit);
                suites.AddRange(V71ReviewFixesSuites.Integration);
                suites.AddRange(V72KeyedTransformsSuites.Unit);
                suites.AddRange(V72KeyedTransformsSuites.Integration);
                suites.AddRange(V72SharedStateHostSuites.Unit);
                suites.AddRange(V72SharedStateHostSuites.Integration);
                suites.AddRange(V72LearnedAffinityApiSuites.Integration);
                return suites;
            }
        }

        /// <summary>
        /// Only the network-free suites (unit + database). Useful for fast, isolated runs that do
        /// not bind TCP ports.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> UnitOnly
        {
            get
            {
                return UnitSuites.All
                    .Concat(RoutingUnitSuites.All)
                    .Concat(RouteMatcherSuites.All)
                    .Concat(TelemetryUnitSuites.All)
                    .Concat(SettingsImportSuites.All)
                    .Concat(ConfigurationReloadSuites.All)
                    .Concat(ClientCrudSuites.All)
                    .Concat(RequestHistoryCaptureSuites.All)
                    .Concat(V6HeaderUnitSuites.All)
                    .Concat(V6CorsUnitSuites.All)
                    .Concat(V6RoutingPredicateUnitSuites.All)
                    .Concat(V6TrafficUnitSuites.All)
                    .Concat(V6AffinityUnitSuites.All)
                    .Concat(V6NetworkUnitSuites.All)
                    .Concat(V6AuthUnitSuites.All)
                    .Concat(V6ModelUnitSuites.All)
                    .Concat(V6PersistenceSuites.All)
                    .Concat(V6PersistenceFixSuites.Unit)
                    .Concat(V6EnumerationSuites.Unit)
                    .Concat(V6TelemetryFixSuites.Unit)
                    .Concat(V6AuthFixSuites.Unit)
                    .Concat(V6CompressionSuites.Unit)
                    .Concat(V6RequestDecompressionSuites.Unit)
                    .Concat(V6StreamingRelaySuites.Unit)
                    .Concat(V6LargeBodySuites.Unit)
                    .Concat(V6GrpcSuites.Unit)
                    .Concat(V6CacheSuites.Unit)
                    .Concat(V6AcmeSuites.Unit)
                    .Concat(V6OriginTlsSuites.Unit)
                    .Concat(V7HostSuites.Unit)
                    .Concat(V7HistorySuites.Unit)
                    .Concat(V7ManagementHistorySuites.Unit)
                    .Concat(V7OriginSuites.Unit)
                    .Concat(V7SharedStateSuites.Unit)
                    .Concat(V7ListenerUnitSuites.All)
                    .Concat(V7DrainSuites.Unit)
                    .Concat(V7TcpSuites.Unit)
                    .Concat(V7TcpHistorySuites.Unit)
                    .Concat(V7TcpSessionSuites.Unit)
                    .Concat(V7EjectionSuites.Unit)
                    .Concat(V7DnsExpansionSuites.Unit)
                    .Concat(V7ListenerApiSuites.Unit)
                    .Concat(V7ListenerRenameSuites.Unit)
                    .Concat(V7ReadinessSuites.Unit)
                    .Concat(V7SettingsFileEndpointSuites.Unit)
                    .Concat(V7SettingsFileResourceSuites.Unit)
                    .Concat(V7KeepAliveSuites.Unit)
                    .Concat(V7EnumerationCapSuites.Unit)
                    .Concat(V7AnalyticsSuites.Unit)
                    .Concat(V7AnalyticsGaugeSuites.Unit)
                    .Concat(V7AnalyticsApiSuites.Unit)
                    .Concat(V7AnalyticsCounterSuites.Unit)
                    .Concat(V7StorageSuites.Unit)
                    .Concat(V71EmbeddingSuites.Unit)
                    .Concat(V71ConfigurationSuites.Unit)
                    .Concat(V71DecisionHookSuites.Unit)
                    .Concat(V71ProxyProtocolSuites.Unit)
                    .Concat(V71TcpHandlerSuites.Unit)
                    .Concat(V71WebSocketInterceptionSuites.Unit)
                    .Concat(V71CompletionSuites.Unit)
                    .Concat(V71DecisionBodySuites.Unit)
                    .Concat(V71ResponseTransformSuites.Unit)
                    .Concat(V71FixesSuites.Unit)
                    .Concat(V71EmbeddingGuideSuites.Unit)
                    .Concat(V71ReviewFixesSuites.Unit)
                    .Concat(V72KeyedTransformsSuites.Unit)
                    .Concat(V72SharedStateHostSuites.Unit)
                    .ToList();
            }
        }
    }
}
