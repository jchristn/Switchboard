#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;

    /// <summary>
    /// Turns a <see cref="SwitchboardConfiguration"/> into the rows <see cref="IDatabaseDriver.ReplaceConfigurationAsync"/>
    /// stores, the same way <see cref="SettingsImportService"/> stores settings-file resources, and checks what only a
    /// whole configuration in code can get wrong (7.1.0). Stateless; thread safe.
    /// </summary>
    internal static class ConfigurationProjection
    {
        #region Internal-Members

        /// <summary>
        /// Code for an origin, endpoint, or TCP endpoint without an identifier.
        /// </summary>
        internal const string CodeIdentifierRequired = "IdentifierRequired";

        /// <summary>
        /// Code for two resources of one kind with the same identifier.
        /// </summary>
        internal const string CodeDuplicateIdentifier = "DuplicateIdentifier";

        /// <summary>
        /// Code for a URL rewrite whose source pattern cannot be parsed.
        /// </summary>
        internal const string CodeInvalidRewritePattern = "InvalidRewritePattern";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Identifiers present and unique per kind, and rewrite source patterns that parse. The management API refuses
        /// the same things one resource at a time (400 or 409); a configuration in code is checked here as a whole.
        /// </summary>
        /// <param name="configuration">Configuration. Cannot be null.</param>
        /// <returns>Errors. Never null.</returns>
        internal static List<ConfigurationIssue> CheckIdentifiers(SwitchboardConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();
            CheckKind(issues, "Origin", configuration.Origins.Where(o => o != null).Select(o => o.Identifier), false);
            CheckKind(issues, "Endpoint", configuration.Endpoints.Where(e => e != null).Select(e => e.Identifier), true);
            CheckKind(issues, "TCP endpoint", configuration.TcpEndpoints.Where(t => t != null).Select(t => t.Identifier), true);

            foreach (ApiEndpoint endpoint in configuration.Endpoints.Where(e => e != null && e.RewriteUrls != null))
            {
                foreach (KeyValuePair<string, Dictionary<string, string>> method in endpoint.RewriteUrls)
                {
                    if (method.Value == null) continue;
                    foreach (KeyValuePair<string, string> rewrite in method.Value)
                    {
                        if (RouteMatcher.TryParsePattern(rewrite.Key, out _, out string error)) continue;
                        issues.Add(new ConfigurationIssue(CodeInvalidRewritePattern,
                            "Endpoint '" + endpoint.Identifier + "' rewrite " + method.Key + " source '" + rewrite.Key + "' is invalid: " + error,
                            false, endpoint.Identifier));
                    }
                }
            }

            return issues;
        }

        /// <summary>
        /// The configuration in stored form. Null entries are skipped; nothing is validated here (an unknown origin in a
        /// mapping is kept, so validation reports it).
        /// </summary>
        /// <param name="configuration">Configuration. Cannot be null.</param>
        /// <param name="nowUtc">Created and modified time of the rows (a stored row keeps its created time).</param>
        /// <returns>Rows. Never null.</returns>
        internal static ConfigurationReplacement ToRows(SwitchboardConfiguration configuration, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            ConfigurationReplacement rows = new ConfigurationReplacement();

            foreach (OriginServer origin in configuration.Origins.Where(o => o != null))
            {
                OriginServerConfig config = SettingsImportService.MapOriginToConfig(origin);
                config.CreatedUtc = nowUtc;
                config.ModifiedUtc = nowUtc;
                rows.Origins.Add(config);
            }

            foreach (ApiEndpoint endpoint in configuration.Endpoints.Where(e => e != null))
            {
                ApiEndpointConfig config = SettingsImportService.MapEndpointToConfig(endpoint);
                config.CreatedUtc = nowUtc;
                config.ModifiedUtc = nowUtc;
                rows.Endpoints.Add(config);

                AddRoutes(rows.Routes, endpoint, endpoint.Unauthenticated?.ParameterizedUrls, false, config.GUID);
                AddRoutes(rows.Routes, endpoint, endpoint.Authenticated?.ParameterizedUrls, true, config.GUID);

                int rewriteOrder = 0;
                if (endpoint.RewriteUrls != null)
                {
                    foreach (KeyValuePair<string, Dictionary<string, string>> method in endpoint.RewriteUrls)
                    {
                        if (method.Value == null) continue;
                        foreach (KeyValuePair<string, string> rewrite in method.Value)
                        {
                            rows.Rewrites.Add(new UrlRewrite(endpoint.Identifier, method.Key, rewrite.Key, rewrite.Value)
                            {
                                EndpointGUID = config.GUID,
                                SortOrder = rewriteOrder++
                            });
                        }
                    }
                }

                int mappingOrder = 0;
                if (endpoint.OriginServers != null)
                {
                    foreach (OriginBinding binding in endpoint.OriginServerEntries)
                    {
                        if (binding == null || String.IsNullOrEmpty(binding.Identifier)) continue;
                        rows.Mappings.Add(new EndpointOriginMapping(endpoint.Identifier, binding.Identifier, mappingOrder++)
                        {
                            EndpointGUID = config.GUID,
                            OriginGUID = DeterministicGuid.FromString(binding.Identifier),
                            Weight = binding.Weight,
                            Priority = binding.Priority,
                            CanaryHeader = binding.CanaryHeader,
                            CanaryValue = binding.CanaryValue
                        });
                    }
                }
            }

            foreach (TcpEndpoint endpoint in configuration.TcpEndpoints.Where(t => t != null))
            {
                // Stored lists drop repeated origins and blank entries (as the settings import does).
                TcpEndpointConfig config = TcpEndpointConfig.FromEndpoint(endpoint);
                config.OriginServers = config.OriginServers.Where(o => !String.IsNullOrEmpty(o)).Distinct(StringComparer.Ordinal).ToList();
                config.IpFilter.Cidrs = config.IpFilter.Cidrs.Where(c => !String.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();
                config.CreatedUtc = nowUtc;
                config.ModifiedUtc = nowUtc;
                rows.TcpEndpoints.Add(config);
            }

            HashSet<string> headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string header in configuration.BlockedHeaders)
            {
                if (String.IsNullOrEmpty(header) || !headers.Add(header)) continue;
                rows.BlockedHeaders.Add(header);
            }

            return rows;
        }

        #endregion

        #region Private-Methods

        private static void CheckKind(List<ConfigurationIssue> issues, string kind, IEnumerable<string> identifiers, bool endpoint)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (string identifier in identifiers)
            {
                if (String.IsNullOrWhiteSpace(identifier))
                {
                    issues.Add(new ConfigurationIssue(CodeIdentifierRequired, kind + " without an Identifier; every " + kind.ToLowerInvariant() + " needs one.", false));
                    continue;
                }

                if (!seen.Add(identifier) && reported.Add(identifier))
                {
                    issues.Add(new ConfigurationIssue(CodeDuplicateIdentifier, kind + " '" + identifier + "' is defined more than once.", false,
                        endpoint ? identifier : null, endpoint ? null : identifier));
                }
            }
        }

        private static void AddRoutes(List<EndpointRoute> routes, ApiEndpoint endpoint, Dictionary<string, List<string>>? parameterizedUrls, bool requiresAuthentication, Guid endpointGuid)
        {
            if (parameterizedUrls == null) return;
            foreach (KeyValuePair<string, List<string>> method in parameterizedUrls)
            {
                if (method.Value == null) continue;
                foreach (string pattern in method.Value)
                {
                    routes.Add(new EndpointRoute(endpoint.Identifier, method.Key, pattern, requiresAuthentication)
                    {
                        EndpointGUID = endpointGuid
                    });
                }
            }
        }

        #endregion
    }
}
