#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Client;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using SyslogLogging;

    /// <summary>
    /// Result of a settings import operation.
    /// </summary>
    public class ImportResult
    {
        /// <summary>
        /// Number of endpoints imported (not stored before).
        /// </summary>
        public int EndpointsImported { get; set; } = 0;

        /// <summary>
        /// Number of origins imported (not stored before).
        /// </summary>
        public int OriginsImported { get; set; } = 0;

        /// <summary>
        /// Number of routes written, for imported endpoints and for stored endpoints whose routes changed.
        /// </summary>
        public int RoutesImported { get; set; } = 0;

        /// <summary>
        /// Number of endpoint-origin mappings written, for imported endpoints and for stored endpoints whose mappings changed.
        /// </summary>
        public int MappingsImported { get; set; } = 0;

        /// <summary>
        /// Number of URL rewrites written, for imported endpoints and for stored endpoints whose rewrites changed.
        /// </summary>
        public int RewritesImported { get; set; } = 0;

        /// <summary>
        /// Number of blocked headers imported.
        /// </summary>
        public int BlockedHeadersImported { get; set; } = 0;

        /// <summary>
        /// Number of endpoints already stored exactly as the settings file defines them (nothing written).
        /// </summary>
        public int EndpointsSkipped { get; set; } = 0;

        /// <summary>
        /// Number of origins already stored exactly as the settings file defines them (nothing written).
        /// </summary>
        public int OriginsSkipped { get; set; } = 0;

        /// <summary>
        /// Number of stored endpoints refreshed from the settings file because their stored copy differed.
        /// </summary>
        public int EndpointsUpdated { get; set; } = 0;

        /// <summary>
        /// Number of stored origins refreshed from the settings file because their stored copy differed.
        /// </summary>
        public int OriginsUpdated { get; set; } = 0;

        /// <summary>
        /// Number of routes and URL rewrites skipped because their pattern is invalid, for example a
        /// catch-all ({*name}) that is not the last segment. Each skip is logged as a warning.
        /// </summary>
        public int InvalidPatternsSkipped { get; set; } = 0;

        /// <summary>
        /// Number of TCP endpoints imported (v7).
        /// </summary>
        public int TcpEndpointsImported { get; set; } = 0;

        /// <summary>
        /// Number of TCP endpoints already stored exactly as the settings file defines them (nothing written).
        /// </summary>
        public int TcpEndpointsSkipped { get; set; } = 0;

        /// <summary>
        /// Number of stored TCP endpoints refreshed from the settings file because their stored copy differed.
        /// </summary>
        public int TcpEndpointsUpdated { get; set; } = 0;

        /// <summary>
        /// Resources a settings file defined at an earlier import and this settings file no longer defines, as
        /// <c>kind 'identifier'</c> (for example <c>endpoint 'api'</c>). They are kept in the database as API-managed
        /// resources, and each is logged as a warning. Never null.
        /// </summary>
        public List<string> NoLongerInSettingsFile
        {
            get => _NoLongerInSettingsFile;
            set => _NoLongerInSettingsFile = value ?? new List<string>();
        }

        private List<string> _NoLongerInSettingsFile = new List<string>();
    }

    /// <summary>
    /// Service that keeps the database copy of the settings file's resources (origins, HTTP endpoints with their
    /// routes, origin mappings, and URL rewrites, TCP endpoints, and blocked headers) equal to the settings file.
    /// The settings file is the source of truth for every resource it defines: a missing resource is created, and a
    /// stored one whose copy differs is updated in place (same identifier, so the same GUID; created time and an
    /// origin's drain state are kept), with each difference logged as a warning that names the fields. A resource that
    /// an earlier settings file defined and this one does not is kept as an API-managed resource, with a warning.
    /// Not thread-safe; run once at startup.
    /// </summary>
    public class SettingsImportService
    {
        #region Public-Members

        #endregion

        #region Private-Members

        private static string _Header = "[SettingsImportService] ";
        private static readonly string[] _IgnoredFields = new string[]
        {
            "GUID", "CreatedUtc", "ModifiedUtc", "Source", "Draining", "DrainStartedUtc", "DrainOptions"
        };

        private readonly SwitchboardSettings _Settings;
        private readonly SwitchboardClient _Client;
        private readonly LoggingModule _Logging;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the settings import service.
        /// </summary>
        /// <param name="settings">Switchboard settings.</param>
        /// <param name="client">Switchboard client for database operations.</param>
        /// <param name="logging">Logging module.</param>
        public SettingsImportService(
            SwitchboardSettings settings,
            SwitchboardClient client,
            LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check if there are any items in the settings file to potentially import.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if there are endpoints, origins, or blocked headers in the settings file.</returns>
        public Task<bool> HasItemsToImportAsync(CancellationToken token = default)
        {
            bool hasItems = (_Settings.Endpoints?.Count > 0) || (_Settings.Origins?.Count > 0) || (_Settings.BlockedHeaders?.Count > 0)
                || (_Settings.TcpEndpoints?.Count > 0);
            return Task.FromResult(hasItems);
        }

        /// <summary>
        /// Bring the database copy of the settings file's resources up to date: create what is missing, update what
        /// differs (keeping identifiers, created times, and origin drain state), and release resources an earlier
        /// settings file defined and this one does not. Runs even when the settings file defines nothing, so removed
        /// resources are released.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Import result with counts of imported, updated, and unchanged items.</returns>
        public async Task<ImportResult> ImportAsync(CancellationToken token = default)
        {
            ImportResult result = new ImportResult();

            // Import origins first (endpoints reference them)
            if (_Settings.Origins != null)
            {
                foreach (OriginServer origin in _Settings.Origins)
                {
                    token.ThrowIfCancellationRequested();
                    if (origin == null) continue;
                    await ImportOriginAsync(origin, result, token).ConfigureAwait(false);
                }
            }

            // Then import endpoints
            if (_Settings.Endpoints != null)
            {
                foreach (ApiEndpoint endpoint in _Settings.Endpoints)
                {
                    token.ThrowIfCancellationRequested();
                    if (endpoint == null) continue;
                    await ImportEndpointAsync(endpoint, result, token).ConfigureAwait(false);
                }
            }

            // TCP endpoints reference origins too.
            if (_Settings.TcpEndpoints != null)
            {
                foreach (TcpEndpoint tcpEndpoint in _Settings.TcpEndpoints)
                {
                    token.ThrowIfCancellationRequested();
                    if (tcpEndpoint == null) continue;
                    await ImportTcpEndpointAsync(tcpEndpoint, result, token).ConfigureAwait(false);
                }
            }

            // Import global blocked headers
            if (_Settings.BlockedHeaders != null)
            {
                foreach (string header in _Settings.BlockedHeaders)
                {
                    token.ThrowIfCancellationRequested();
                    await ImportBlockedHeaderAsync(header, result, token).ConfigureAwait(false);
                }
            }

            await MarkSettingsFileRowsAsync(result, token).ConfigureAwait(false);
            return result;
        }

        #endregion

        #region Private-Methods

        private async Task ImportOriginAsync(OriginServer origin, ImportResult result, CancellationToken token)
        {
            if (String.IsNullOrEmpty(origin.Identifier))
            {
                _Logging.Warn(_Header + "skipping origin with null identifier");
                return;
            }

            OriginServerConfig config = MapOriginToConfig(origin);
            OriginServerConfig? existing = await _Client.OriginServers
                .GetByIdentifierAsync(origin.Identifier, token).ConfigureAwait(false);

            if (existing == null)
            {
                await _Client.OriginServers.CreateAsync(config, token).ConfigureAwait(false);
                result.OriginsImported++;
                _Logging.Debug(_Header + "imported origin '" + origin.Identifier + "'");
                return;
            }

            List<string> changed = ChangedFields(existing, config);
            if (changed.Count == 0)
            {
                result.OriginsSkipped++;
                return;
            }

            // Drain state and the created time are runtime state, not configuration.
            config.CreatedUtc = existing.CreatedUtc;
            config.Draining = existing.Draining;
            config.DrainStartedUtc = existing.DrainStartedUtc;
            config.DrainOptions = existing.DrainOptions;
            await _Client.OriginServers.UpdateAsync(config, token).ConfigureAwait(false);
            result.OriginsUpdated++;
            WarnUpdated("origin", origin.Identifier, changed);
        }

        private async Task ImportTcpEndpointAsync(TcpEndpoint endpoint, ImportResult result, CancellationToken token)
        {
            if (String.IsNullOrEmpty(endpoint.Identifier))
            {
                _Logging.Warn(_Header + "skipping TCP endpoint with null identifier");
                return;
            }

            // Stored lists drop duplicate origins and blank entries, so the comparison uses the same form.
            TcpEndpointConfig config = TcpEndpointConfig.FromEndpoint(endpoint);
            config.OriginServers = config.OriginServers.Where(o => !String.IsNullOrEmpty(o)).Distinct(StringComparer.Ordinal).ToList();
            config.IpFilter.Cidrs = config.IpFilter.Cidrs.Where(c => !String.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();

            TcpEndpointConfig? existing = await _Client.TcpEndpoints.GetByIdentifierAsync(endpoint.Identifier, token).ConfigureAwait(false);
            List<string> changed = existing != null ? ChangedFields(existing, config) : new List<string>();
            if (existing != null && changed.Count == 0)
            {
                result.TcpEndpointsSkipped++;
                return;
            }

            // The listener_id column is unique; a second settings-file endpoint on the same listener is reported by
            // validation and not stored.
            try
            {
                if (existing == null)
                {
                    await _Client.TcpEndpoints.CreateAsync(config, token).ConfigureAwait(false);
                }
                else
                {
                    await _Client.TcpEndpoints.UpdateAsync(config, token).ConfigureAwait(false);
                }
            }
            catch (System.Data.Common.DbException e)
            {
                _Logging.Warn(_Header + "TCP endpoint '" + endpoint.Identifier + "' was not " + (existing == null ? "imported" : "updated") + ": " + e.Message);
                return;
            }

            if (existing == null)
            {
                result.TcpEndpointsImported++;
                _Logging.Debug(_Header + "imported TCP endpoint '" + endpoint.Identifier + "'");
            }
            else
            {
                result.TcpEndpointsUpdated++;
                WarnUpdated("TCP endpoint", endpoint.Identifier, changed);
            }
        }

        private async Task ImportEndpointAsync(ApiEndpoint endpoint, ImportResult result, CancellationToken token)
        {
            if (String.IsNullOrEmpty(endpoint.Identifier))
            {
                _Logging.Warn(_Header + "skipping endpoint with null identifier");
                return;
            }

            ApiEndpointConfig config = MapEndpointToConfig(endpoint);
            List<EndpointRoute> routes = BuildRoutes(endpoint, config.GUID, result);
            List<UrlRewrite> rewrites = BuildRewrites(endpoint, config.GUID, result);
            List<EndpointOriginMapping> mappings = await BuildMappingsAsync(endpoint, config.GUID, token).ConfigureAwait(false);

            ApiEndpointConfig? existing = await _Client.ApiEndpoints
                .GetByIdentifierAsync(endpoint.Identifier, token).ConfigureAwait(false);

            if (existing == null)
            {
                await _Client.ApiEndpoints.CreateAsync(config, token).ConfigureAwait(false);
                result.EndpointsImported++;
                _Logging.Debug(_Header + "imported endpoint '" + endpoint.Identifier + "'");
                await WriteRoutesAsync(routes, result, token).ConfigureAwait(false);
                await WriteRewritesAsync(rewrites, result, token).ConfigureAwait(false);
                await WriteMappingsAsync(mappings, result, token).ConfigureAwait(false);
                return;
            }

            List<string> changed = ChangedFields(existing, config);
            bool configChanged = changed.Count > 0;

            RouteEnumerationQuery routeQuery = EnumerationPager.CreationOrder<RouteEnumerationQuery>();
            routeQuery.EndpointIdentifier = endpoint.Identifier;
            List<EndpointRoute> storedRoutes = await LoadAllAsync(_Client.EndpointRoutes.EnumerateAsync, routeQuery, token).ConfigureAwait(false);
            bool routesChanged = !RouteKeys(storedRoutes).SequenceEqual(RouteKeys(routes), StringComparer.Ordinal);
            if (routesChanged) changed.Add("Routes");

            RewriteEnumerationQuery rewriteQuery = EnumerationPager.CreationOrder<RewriteEnumerationQuery>();
            rewriteQuery.EndpointIdentifier = endpoint.Identifier;
            List<UrlRewrite> storedRewrites = await LoadAllAsync(_Client.UrlRewrites.EnumerateAsync, rewriteQuery, token).ConfigureAwait(false);
            bool rewritesChanged = !RewriteKeys(storedRewrites).SequenceEqual(RewriteKeys(rewrites), StringComparer.Ordinal);
            if (rewritesChanged) changed.Add("RewriteUrls");

            MappingEnumerationQuery mappingQuery = EnumerationPager.CreationOrder<MappingEnumerationQuery>();
            mappingQuery.EndpointIdentifier = endpoint.Identifier;
            List<EndpointOriginMapping> storedMappings = await LoadAllAsync(_Client.EndpointOriginMappings.EnumerateAsync, mappingQuery, token).ConfigureAwait(false);
            bool mappingsChanged = !MappingKeys(storedMappings).SequenceEqual(MappingKeys(mappings), StringComparer.Ordinal);
            if (mappingsChanged) changed.Add("OriginServers");

            if (changed.Count == 0)
            {
                result.EndpointsSkipped++;
                return;
            }

            if (configChanged)
            {
                config.CreatedUtc = existing.CreatedUtc;
                await _Client.ApiEndpoints.UpdateAsync(config, token).ConfigureAwait(false);
            }

            // Child rows are replaced as a whole, in settings-file order (the order the gateway evaluates them in).
            if (routesChanged)
            {
                await _Client.EndpointRoutes.DeleteByEndpointGuidAsync(config.GUID, token).ConfigureAwait(false);
                await WriteRoutesAsync(routes, result, token).ConfigureAwait(false);
            }

            if (rewritesChanged)
            {
                await _Client.UrlRewrites.DeleteByEndpointGuidAsync(config.GUID, token).ConfigureAwait(false);
                await WriteRewritesAsync(rewrites, result, token).ConfigureAwait(false);
            }

            if (mappingsChanged)
            {
                await _Client.EndpointOriginMappings.DeleteByEndpointGuidAsync(config.GUID, token).ConfigureAwait(false);
                await WriteMappingsAsync(mappings, result, token).ConfigureAwait(false);
            }

            result.EndpointsUpdated++;
            WarnUpdated("endpoint", endpoint.Identifier, changed);
        }

        private List<EndpointRoute> BuildRoutes(ApiEndpoint endpoint, Guid endpointGuid, ImportResult result)
        {
            List<EndpointRoute> routes = new List<EndpointRoute>();
            AddRoutes(endpoint, endpoint.Unauthenticated?.ParameterizedUrls, false, endpointGuid, routes, result);
            AddRoutes(endpoint, endpoint.Authenticated?.ParameterizedUrls, true, endpointGuid, routes, result);
            return routes;
        }

        private void AddRoutes(
            ApiEndpoint endpoint,
            Dictionary<string, List<string>>? parameterizedUrls,
            bool requiresAuthentication,
            Guid endpointGuid,
            List<EndpointRoute> routes,
            ImportResult result)
        {
            if (parameterizedUrls == null) return;
            foreach (KeyValuePair<string, List<string>> methodRoutes in parameterizedUrls)
            {
                string httpMethod = methodRoutes.Key;
                if (methodRoutes.Value == null) continue;
                foreach (string urlPattern in methodRoutes.Value)
                {
                    if (!RouteMatcher.TryParsePattern(urlPattern, out _, out string patternError))
                    {
                        _Logging.Warn(_Header + "endpoint '" + endpoint.Identifier + "' route " + httpMethod
                            + " '" + urlPattern + "' has an invalid pattern, skipping: " + patternError);
                        result.InvalidPatternsSkipped++;
                        continue;
                    }

                    routes.Add(new EndpointRoute(endpoint.Identifier, httpMethod, urlPattern, requiresAuthentication)
                    {
                        EndpointGUID = endpointGuid
                    });
                }
            }
        }

        private List<UrlRewrite> BuildRewrites(ApiEndpoint endpoint, Guid endpointGuid, ImportResult result)
        {
            // SortOrder records each rule's position in the settings file so the database copy is evaluated in the
            // same order as the file (lower SortOrder first).
            List<UrlRewrite> rewrites = new List<UrlRewrite>();
            if (endpoint.RewriteUrls == null) return rewrites;

            int rewriteSortOrder = 0;
            foreach (KeyValuePair<string, Dictionary<string, string>> methodRewrites in endpoint.RewriteUrls)
            {
                string httpMethod = methodRewrites.Key;
                if (methodRewrites.Value == null) continue;
                foreach (KeyValuePair<string, string> rewrite in methodRewrites.Value)
                {
                    if (!RouteMatcher.TryParsePattern(rewrite.Key, out _, out string rewriteError))
                    {
                        _Logging.Warn(_Header + "endpoint '" + endpoint.Identifier + "' rewrite source '"
                            + rewrite.Key + "' has an invalid pattern, skipping: " + rewriteError);
                        result.InvalidPatternsSkipped++;
                        continue;
                    }

                    rewrites.Add(new UrlRewrite(endpoint.Identifier, httpMethod, rewrite.Key, rewrite.Value)
                    {
                        EndpointGUID = endpointGuid,
                        SortOrder = rewriteSortOrder++
                    });
                }
            }

            return rewrites;
        }

        private async Task<List<EndpointOriginMapping>> BuildMappingsAsync(ApiEndpoint endpoint, Guid endpointGuid, CancellationToken token)
        {
            List<EndpointOriginMapping> mappings = new List<EndpointOriginMapping>();
            if (endpoint.OriginServers == null) return mappings;

            int sortOrder = 0;
            foreach (OriginBinding binding in endpoint.OriginServerEntries)
            {
                string originIdentifier = binding.Identifier;
                if (String.IsNullOrEmpty(originIdentifier))
                    continue;

                // Look up the origin to get its GUID
                OriginServerConfig? originConfig = await _Client.OriginServers
                    .GetByIdentifierAsync(originIdentifier, token).ConfigureAwait(false);

                if (originConfig == null)
                {
                    _Logging.Warn(_Header + "endpoint '" + endpoint.Identifier
                        + "' references unknown origin '" + originIdentifier + "', skipping mapping");
                    continue;
                }

                mappings.Add(new EndpointOriginMapping(endpoint.Identifier, originIdentifier, sortOrder)
                {
                    EndpointGUID = endpointGuid,
                    OriginGUID = originConfig.GUID,
                    Weight = binding.Weight,
                    Priority = binding.Priority,
                    CanaryHeader = binding.CanaryHeader,
                    CanaryValue = binding.CanaryValue
                });
                sortOrder++;
            }

            return mappings;
        }

        private async Task WriteRoutesAsync(List<EndpointRoute> routes, ImportResult result, CancellationToken token)
        {
            foreach (EndpointRoute route in routes)
            {
                await _Client.EndpointRoutes.CreateAsync(route, token).ConfigureAwait(false);
                result.RoutesImported++;
            }
        }

        private async Task WriteRewritesAsync(List<UrlRewrite> rewrites, ImportResult result, CancellationToken token)
        {
            foreach (UrlRewrite rewrite in rewrites)
            {
                await _Client.UrlRewrites.CreateAsync(rewrite, token).ConfigureAwait(false);
                result.RewritesImported++;
            }
        }

        private async Task WriteMappingsAsync(List<EndpointOriginMapping> mappings, ImportResult result, CancellationToken token)
        {
            foreach (EndpointOriginMapping mapping in mappings)
            {
                await _Client.EndpointOriginMappings.CreateAsync(mapping, token).ConfigureAwait(false);
                result.MappingsImported++;
            }
        }

        private async Task ImportBlockedHeaderAsync(string headerName, ImportResult result, CancellationToken token)
        {
            if (String.IsNullOrEmpty(headerName))
                return;

            // Check if already exists
            bool exists = await _Client.BlockedHeaders.IsBlockedAsync(headerName, token).ConfigureAwait(false);
            if (exists)
                return;

            BlockedHeader header = new BlockedHeader(headerName);
            await _Client.BlockedHeaders.CreateAsync(header, token).ConfigureAwait(false);
            result.BlockedHeadersImported++;
        }

        private async Task MarkSettingsFileRowsAsync(ImportResult result, CancellationToken token)
        {
            List<string> origins = (_Settings.Origins ?? new List<OriginServer>()).Where(o => o != null).Select(o => o.Identifier).ToList();
            List<string> endpoints = (_Settings.Endpoints ?? new List<ApiEndpoint>()).Where(e => e != null).Select(e => e.Identifier).ToList();
            List<string> tcpEndpoints = (_Settings.TcpEndpoints ?? new List<TcpEndpoint>()).Where(t => t != null).Select(t => t.Identifier).ToList();
            List<string> headers = _Settings.BlockedHeaders != null ? new List<string>(_Settings.BlockedHeaders) : new List<string>();

            WarnReleased("origin", await _Client.OriginServers.MarkSettingsFileAsync(origins, token).ConfigureAwait(false), result);
            WarnReleased("endpoint", await _Client.ApiEndpoints.MarkSettingsFileAsync(endpoints, token).ConfigureAwait(false), result);
            WarnReleased("TCP endpoint", await _Client.TcpEndpoints.MarkSettingsFileAsync(tcpEndpoints, token).ConfigureAwait(false), result);
            WarnReleased("blocked header", await _Client.BlockedHeaders.MarkSettingsFileAsync(headers, token).ConfigureAwait(false), result);
        }

        private void WarnReleased(string kind, List<string> identifiers, ImportResult result)
        {
            foreach (string identifier in identifiers)
            {
                result.NoLongerInSettingsFile.Add(kind + " '" + identifier + "'");
                _Logging.Warn(_Header + kind + " '" + identifier + "' is no longer in this instance's settings file; its stored copy "
                    + "is kept and can now be changed or deleted through the management API");
            }
        }

        private void WarnUpdated(string kind, string identifier, List<string> fields)
        {
            // Field names only: values can hold secrets.
            _Logging.Warn(_Header + "the stored copy of " + kind + " '" + identifier + "' differed from this instance's settings file ("
                + String.Join(", ", fields) + ") and was updated from it; when instances sharing this database define '"
                + identifier + "' differently, the last one to start sets the stored copy");
        }

        private static List<string> ChangedFields(object stored, object desired)
        {
            JsonObject storedJson = ToJsonObject(stored);
            JsonObject desiredJson = ToJsonObject(desired);

            SortedSet<string> names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonNode?> property in storedJson) names.Add(property.Key);
            foreach (KeyValuePair<string, JsonNode?> property in desiredJson) names.Add(property.Key);

            List<string> changed = new List<string>();
            foreach (string name in names)
            {
                if (_IgnoredFields.Contains(name, StringComparer.Ordinal)) continue;
                storedJson.TryGetPropertyValue(name, out JsonNode? a);
                desiredJson.TryGetPropertyValue(name, out JsonNode? b);
                if (!JsonNode.DeepEquals(a, b)) changed.Add(name);
            }

            return changed;
        }

        private static JsonObject ToJsonObject(object value)
        {
            JsonNode? node = System.Text.Json.JsonSerializer.SerializeToNode(value, value.GetType(), PolicyCloner.JsonOptions);
            return node as JsonObject ?? new JsonObject();
        }

        private static List<string> RouteKeys(List<EndpointRoute> routes)
        {
            return routes.Select(r => r.HttpMethod + "|" + r.UrlPattern + "|" + (r.RequiresAuthentication ? "1" : "0")).ToList();
        }

        private static List<string> RewriteKeys(List<UrlRewrite> rewrites)
        {
            return rewrites
                .OrderBy(r => r.SortOrder)
                .Select(r => r.SortOrder.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + r.HttpMethod + "|" + r.SourcePattern + "|" + r.TargetPattern)
                .ToList();
        }

        private static List<string> MappingKeys(List<EndpointOriginMapping> mappings)
        {
            return mappings
                .OrderBy(m => m.SortOrder)
                .Select(m => m.SortOrder.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + m.OriginIdentifier
                    + "|" + m.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "|" + m.Priority.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "|" + (m.CanaryHeader ?? "") + "|" + (m.CanaryValue ?? ""))
                .ToList();
        }

        private static async Task<List<T>> LoadAllAsync<TQuery, T>(
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch,
            TQuery query,
            CancellationToken token) where TQuery : EnumerationQuery
        {
            List<T> items = new List<T>();
            await foreach (T item in EnumerationPager.WalkAsync(fetch, query, token).ConfigureAwait(false))
                items.Add(item);
            return items;
        }

        internal static OriginServerConfig MapOriginToConfig(OriginServer origin)
        {
            OriginServerConfig config = new OriginServerConfig(origin.Identifier)
            {
                Name = origin.Name,
                Hostname = origin.Hostname,
                Port = origin.Port,
                Ssl = origin.Ssl,
                Type = origin.Type,
                HealthFrom = origin.HealthFrom,
                Labels = origin.Labels,
                HealthCheckIntervalMs = origin.HealthCheckIntervalMs,
                HealthCheckMethod = origin.HealthCheckMethod.ToString(),
                HealthCheckUrl = origin.HealthCheckUrl,
                UnhealthyThreshold = origin.UnhealthyThreshold,
                HealthyThreshold = origin.HealthyThreshold,
                MaxParallelRequests = origin.MaxParallelRequests,
                RateLimitRequestsThreshold = origin.RateLimitRequestsThreshold,
                SlowStartMs = origin.SlowStartMs,
                MaxFailures = origin.MaxFailures,
                EjectionDurationMs = origin.EjectionDurationMs,
                MaxEjectionDurationMs = origin.MaxEjectionDurationMs,
                EjectionBackoffWindowMs = origin.EjectionBackoffWindowMs,
                LogRequest = origin.LogRequest,
                LogRequestBody = origin.LogRequestBody,
                LogResponse = origin.LogResponse,
                LogResponseBody = origin.LogResponseBody,
                CaptureRequestBody = origin.CaptureRequestBody,
                CaptureResponseBody = origin.CaptureResponseBody,
                CaptureRequestHeaders = origin.CaptureRequestHeaders,
                CaptureResponseHeaders = origin.CaptureResponseHeaders,
                MaxCaptureRequestBodySize = origin.MaxCaptureRequestBodySize,
                MaxCaptureResponseBodySize = origin.MaxCaptureResponseBodySize
            };
            PolicyCloner.CopyOriginPolicies(origin, config);
            return config;
        }

        internal static ApiEndpointConfig MapEndpointToConfig(ApiEndpoint endpoint)
        {
            ApiEndpointConfig config = new ApiEndpointConfig(endpoint.Identifier)
            {
                Name = endpoint.Name,
                TimeoutMs = endpoint.TimeoutMs,
                LoadBalancingMode = endpoint.LoadBalancing.ToString(),
                BlockHttp10 = endpoint.BlockHttp10,
                MaxRequestBodySize = endpoint.MaxRequestBodySize,
                LogRequestFull = endpoint.LogRequestFull,
                LogRequestBody = endpoint.LogRequestBody,
                LogResponseBody = endpoint.LogResponseBody,
                IncludeAuthContextHeader = endpoint.IncludeAuthContextHeader,
                AuthContextHeader = endpoint.AuthContextHeader,
                UseGlobalBlockedHeaders = endpoint.UseGlobalBlockedHeaders,
                StickySessionEnabled = endpoint.StickySessionEnabled,
                StickySessionHeader = endpoint.StickySessionHeader,
                MaxRetries = endpoint.MaxRetries,
                RetryOn5xx = endpoint.RetryOn5xx,
                CaptureRequestBody = endpoint.CaptureRequestBody,
                CaptureResponseBody = endpoint.CaptureResponseBody,
                CaptureRequestHeaders = endpoint.CaptureRequestHeaders,
                CaptureResponseHeaders = endpoint.CaptureResponseHeaders,
                MaxCaptureRequestBodySize = endpoint.MaxCaptureRequestBodySize,
                MaxCaptureResponseBodySize = endpoint.MaxCaptureResponseBodySize
            };
            config.PreserveHost = endpoint.PreserveHost;
            config.PreservePathDotSegments = endpoint.PreservePathDotSegments;
            PolicyCloner.CopyEndpointPolicies(endpoint, config);
            config.Listeners = new List<string>(endpoint.Listeners);
            return config;
        }

        #endregion
    }
}
