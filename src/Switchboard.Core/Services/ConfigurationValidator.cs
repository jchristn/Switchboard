#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using UrlMatcher;

    /// <summary>
    /// The whole-configuration check behind <c>POST /config/validate</c>, shared with
    /// <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/> (7.1.0) so both report the same codes for the same
    /// problems. Stateless; thread safe.
    /// </summary>
    internal static class ConfigurationValidator
    {
        #region Internal-Members

        /// <summary>
        /// Warning code for an origin whose <c>HealthCheckRules.TimeoutMs</c> is greater than its
        /// <c>HealthCheckIntervalMs</c>. 7.2.0.
        /// </summary>
        internal const string HealthCheckTimeoutExceedsIntervalCode = "HealthCheckTimeoutExceedsInterval";

        /// <summary>
        /// Warning code for an endpoint with <c>PreservePathDotSegments</c> whose routes include a prefix (catch-all)
        /// route and span both authentication groups. 7.2.0.
        /// </summary>
        internal const string PreservePathDotSegmentsWithPrefixPolicyCode = "PreservePathDotSegmentsWithPrefixPolicy";

        /// <summary>
        /// Warning code for an endpoint whose <c>Hooks.DecisionBodyLimitBytes</c> (with a decision handler) or
        /// <c>Hooks.WebSocketMaxMessageBytes</c> (with a WebSocket interceptor) is above
        /// <see cref="LargeHookBufferThresholdBytes"/> while <c>HookBuffers.MaxTotalBytes</c> is 0 (no budget). 7.2.0.
        /// </summary>
        internal const string LargeHookBufferCode = "LargeHookBuffer";

        /// <summary>
        /// A response rule forwards to an origin that does not exist or is not an HTTP origin (error, 7.4.0).
        /// </summary>
        internal const string ResponseRuleOriginNotFoundCode = "ResponseRuleOriginNotFound";

        /// <summary>
        /// A non-proxy endpoint sets origin-only policies that it never uses (warning, 7.4.0).
        /// </summary>
        internal const string StaticEndpointIgnoredPolicyCode = "StaticEndpointIgnoredPolicy";

        /// <summary>
        /// An endpoint action or response rule template names a route parameter no route of the endpoint captures
        /// (warning, 7.4.0).
        /// </summary>
        internal const string TemplateRouteParameterUnknownCode = "TemplateRouteParameterUnknown";

        /// <summary>
        /// Endpoint hook limit above which <see cref="LargeHookBufferCode"/> is reported without a budget: 64 MiB, the
        /// largest limit before 7.2.0.
        /// </summary>
        internal const long LargeHookBufferThresholdBytes = 64L * 1024 * 1024;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Check a configuration in stored form. Issues come back in the order <c>POST /config/validate</c> has always
        /// listed them; each carries the item that route returns (<see cref="ConfigurationIssue.Detail"/>).
        /// </summary>
        /// <param name="endpoints">HTTP endpoints. Cannot be null.</param>
        /// <param name="origins">Origins. Cannot be null.</param>
        /// <param name="routes">Routes. Cannot be null.</param>
        /// <param name="mappings">Endpoint-origin mappings. Cannot be null.</param>
        /// <param name="tcpEndpoints">TCP endpoints. Cannot be null.</param>
        /// <param name="settings">The running settings (listeners, management, shared state store); null skips the
        /// listener checks and treats the shared state store as Memory.</param>
        /// <param name="callbacks">The callbacks the running process has assigned, against which hook keys are resolved
        /// (<c>HookHandlerNotRegistered</c>); null reports every named hook key as unresolved.</param>
        /// <param name="storeIsShared">Whether the effective shared state store (rate limits) is shared with other
        /// instances (7.2.0: a host store's <c>IsShared</c>); null derives it from <c>SharedState.Store</c>.</param>
        /// <param name="affinityStoreIsShared">Whether the effective learned affinity store is shared with other
        /// instances; null uses <paramref name="storeIsShared"/>.</param>
        /// <param name="hostOnDemandGate">Whether the host assigned <c>SwitchboardHostOptions.OnDemandTlsAllowed</c>.</param>
        /// <returns>Errors and warnings. Never null.</returns>
        internal static List<ConfigurationIssue> Validate(
            List<ApiEndpointConfig> endpoints,
            List<OriginServerConfig> origins,
            List<EndpointRoute> routes,
            List<EndpointOriginMapping> mappings,
            List<TcpEndpointConfig> tcpEndpoints,
            SwitchboardSettings? settings,
            SwitchboardCallbacks? callbacks,
            bool? storeIsShared = null,
            bool? affinityStoreIsShared = null,
            bool hostOnDemandGate = false)
        {
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();

            HashSet<string> originIds = new HashSet<string>(
                origins.Select(o => o.Identifier), StringComparer.OrdinalIgnoreCase);

            // Every mapping's origin must reference an existing origin.
            foreach (EndpointOriginMapping mapping in mappings)
            {
                if (!originIds.Contains(mapping.OriginIdentifier))
                {
                    string message = "Endpoint '" + mapping.EndpointIdentifier + "' references origin '"
                        + mapping.OriginIdentifier + "' which does not exist.";
                    issues.Add(new ConfigurationIssue("OriginNotFound", message, false, mapping.EndpointIdentifier, mapping.OriginIdentifier, null, new
                    {
                        code = "OriginNotFound",
                        message,
                        endpoint = mapping.EndpointIdentifier,
                        origin = mapping.OriginIdentifier
                    }));
                }
            }

            // Every route pattern must parse; an invalid pattern (for example a catch-all that is
            // not the last segment) never matches a request.
            foreach (EndpointRoute route in routes)
            {
                if (!RouteMatcher.TryParsePattern(route.UrlPattern, out _, out string patternError))
                {
                    string message = "Endpoint '" + route.EndpointIdentifier + "' route " + route.HttpMethod + " '"
                        + route.UrlPattern + "' is invalid: " + patternError;
                    issues.Add(new ConfigurationIssue("InvalidRoutePattern", message, false, route.EndpointIdentifier, null, null, new
                    {
                        code = "InvalidRoutePattern",
                        message,
                        endpoint = route.EndpointIdentifier,
                        pattern = route.UrlPattern
                    }));
                }
            }

            // Every endpoint must have at least one route.
            HashSet<string> endpointsWithRoutes = new HashSet<string>(
                routes.Select(r => r.EndpointIdentifier), StringComparer.OrdinalIgnoreCase);

            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                if (!endpointsWithRoutes.Contains(endpoint.Identifier))
                {
                    string message = "Endpoint '" + endpoint.Identifier + "' has no routes defined.";
                    issues.Add(new ConfigurationIssue("NoRoutes", message, false, endpoint.Identifier, null, null, new
                    {
                        code = "NoRoutes",
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }
            }

            // Endpoint and origin policies must be valid (CIDRs, regexes, templates, JWT and API key settings).
            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                List<string> bound = mappings
                    .Where(m => String.Equals(m.EndpointIdentifier, endpoint.Identifier, StringComparison.OrdinalIgnoreCase))
                    .Select(m => m.OriginIdentifier)
                    .ToList();
                foreach (string problem in PolicyValidator.ValidateEndpoint(endpoint, bound))
                {
                    string message = "Endpoint '" + endpoint.Identifier + "': " + problem;
                    // SB-2: a Hooks.ResponseModeRules problem has its own code; so does a Match expression problem (7.4.0).
                    // 7.4.0: endpoint actions and response rules have their own codes too.
                    string code = problem.StartsWith(PolicyValidator.ResponseModeRulesField, StringComparison.Ordinal)
                        ? PolicyValidator.InvalidResponseModeRuleCode
                        : IsMatchExpressionProblem(problem)
                            ? PolicyValidator.InvalidMatchExpressionCode
                            : IsEndpointActionProblem(problem)
                                ? PolicyValidator.InvalidEndpointActionCode
                                : problem.StartsWith(PolicyValidator.ResponseRulesField, StringComparison.Ordinal)
                                    ? PolicyValidator.InvalidResponseRuleCode
                                    : "InvalidEndpointPolicy";
                    issues.Add(new ConfigurationIssue(code, message, false, endpoint.Identifier, null, null, new
                    {
                        code,
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }

                foreach (string problem in PolicyValidator.ValidateLearnedRefreshInterval(endpoint.Affinity))
                {
                    string message = "Endpoint '" + endpoint.Identifier + "': " + problem;
                    issues.Add(new ConfigurationIssue(PolicyValidator.InvalidLearnedRefreshIntervalCode, message, false, endpoint.Identifier, null, null, new
                    {
                        code = PolicyValidator.InvalidLearnedRefreshIntervalCode,
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }
            }

            issues.AddRange(ValidateEndpointActions(endpoints, origins, routes));

            // OpenAPI documentation (7.4.1): entries that match no route, and references to schemas that are not there.
            ILookup<string, string> routeKeys = routes.ToLookup(
                r => r.EndpointIdentifier, r => OpenApiDocumentationValidator.RouteKey(r.HttpMethod, r.UrlPattern), StringComparer.OrdinalIgnoreCase);
            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                if (endpoint.OpenApiDocumentation.Routes.Count == 0) continue;
                issues.AddRange(OpenApiDocumentationValidator.ValidateEndpoint(
                    endpoint.Identifier,
                    endpoint.OpenApiDocumentation,
                    new HashSet<string>(routeKeys[endpoint.Identifier], StringComparer.Ordinal),
                    settings?.OpenApi.Schemas));
            }
            issues.AddRange(OpenApiDocumentationValidator.ValidateSchemas(settings?.OpenApi.Schemas));

            foreach (OriginServerConfig origin in origins)
            {
                foreach (string problem in PolicyValidator.ValidateOrigin(origin, origin.Ssl, origin.Type))
                {
                    string message = "Origin '" + origin.Identifier + "': " + problem;
                    issues.Add(new ConfigurationIssue("InvalidOriginPolicy", message, false, null, origin.Identifier, null, new
                    {
                        code = "InvalidOriginPolicy",
                        message,
                        origin = origin.Identifier
                    }));
                }
            }

            // A health check timeout longer than the interval (7.2.0): checks never overlap, so the next check waits for
            // the slow one and the origin is checked less often than configured.
            foreach (OriginServerConfig origin in origins)
            {
                int timeoutMs = origin.HealthCheckRules?.TimeoutMs ?? 1000;
                if (timeoutMs <= origin.HealthCheckIntervalMs) continue;
                string message = "Origin '" + origin.Identifier + "': HealthCheckRules.TimeoutMs (" + timeoutMs
                    + ") is greater than HealthCheckIntervalMs (" + origin.HealthCheckIntervalMs + "). Checks do not overlap, "
                    + "so a check that runs to the timeout delays the next one and the origin is checked less often than configured.";
                issues.Add(new ConfigurationIssue(HealthCheckTimeoutExceedsIntervalCode, message, true, null, origin.Identifier, null, new
                {
                    code = HealthCheckTimeoutExceedsIntervalCode,
                    message,
                    origin = origin.Identifier,
                    timeoutMs,
                    intervalMs = origin.HealthCheckIntervalMs
                }));
            }

            // Origin Type against the HTTP endpoints that map it, HealthFrom, and Labels.
            Dictionary<string, OriginServerConfig> originsById = new Dictionary<string, OriginServerConfig>(StringComparer.Ordinal);
            Dictionary<string, string?> healthFromById = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (OriginServerConfig origin in origins)
            {
                originsById[origin.Identifier] = origin;
                healthFromById[origin.Identifier] = origin.HealthFrom;
            }

            foreach (EndpointOriginMapping mapping in mappings)
            {
                if (!originsById.TryGetValue(mapping.OriginIdentifier, out OriginServerConfig? mapped)) continue;
                if (!OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Http, mapping.EndpointIdentifier, mapped.Identifier, mapped.Type, out string? typeCode, out string? typeMessage))
                {
                    issues.Add(new ConfigurationIssue(typeCode ?? "", typeMessage ?? "", false, mapping.EndpointIdentifier, mapped.Identifier, null, new
                    {
                        code = typeCode,
                        message = typeMessage,
                        endpoint = mapping.EndpointIdentifier,
                        origin = mapped.Identifier
                    }));
                }
            }

            foreach (OriginServerConfig origin in origins)
            {
                foreach (string problem in OriginValidator.ValidateHealthFrom(origin.Identifier, origin.HealthFrom, healthFromById))
                {
                    string message = "Origin '" + origin.Identifier + "': " + problem;
                    issues.Add(new ConfigurationIssue(OriginValidator.InvalidHealthFromCode, message, false, null, origin.Identifier, null, new
                    {
                        code = OriginValidator.InvalidHealthFromCode,
                        message,
                        origin = origin.Identifier
                    }));
                }

                foreach (string problem in OriginValidator.ValidateLabels(origin.Labels))
                {
                    string message = "Origin '" + origin.Identifier + "': " + problem;
                    issues.Add(new ConfigurationIssue(OriginValidator.InvalidOriginLabelsCode, message, false, null, origin.Identifier, null, new
                    {
                        code = OriginValidator.InvalidOriginLabelsCode,
                        message,
                        origin = origin.Identifier
                    }));
                }
            }

            // SB-6 (7.2.0): with dot segments preserved, a path such as /public/../admin matches a /public/ prefix route but
            // reaches an origin that resolves dot segments as /admin, past the authentication the other group requires.
            foreach (ApiEndpointConfig endpoint in endpoints.Where(e => e.PreservePathDotSegments))
            {
                List<EndpointRoute> own = routes
                    .Where(r => String.Equals(r.EndpointIdentifier, endpoint.Identifier, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                bool prefix = own.Any(r => RouteMatcher.TryParsePattern(r.UrlPattern, out UrlPattern? parsed, out _) && parsed != null && parsed.IsCatchAll);
                bool bothGroups = own.Any(r => r.RequiresAuthentication) && own.Any(r => !r.RequiresAuthentication);
                if (!prefix || !bothGroups) continue;
                string message = "Endpoint '" + endpoint.Identifier + "' preserves dot segments (PreservePathDotSegments) and has "
                    + "prefix routes with authenticated and unauthenticated routes: a path such as /public/../admin matches the "
                    + "unauthenticated route, and an origin that resolves dot segments serves the other one. Use it only for "
                    + "origins that treat the path literally, or keep the two groups on separate endpoints.";
                issues.Add(new ConfigurationIssue(PreservePathDotSegmentsWithPrefixPolicyCode, message, true, endpoint.Identifier, null, null, new
                {
                    code = PreservePathDotSegmentsWithPrefixPolicyCode,
                    message,
                    endpoint = endpoint.Identifier
                }));
            }

            // SB-5 (7.2.0): an endpoint limit above the old maxima makes each request able to hold that much memory; without
            // a budget nothing bounds their sum. Decision limits (ResponseBufferLimitBytes, StreamItemLimitBytes) are set in
            // code per request and cannot be checked here.
            long hookBudget = settings?.HookBuffers.MaxTotalBytes ?? 0;
            if (hookBudget <= 0)
            {
                foreach (ApiEndpointConfig endpoint in endpoints)
                {
                    EndpointHooksPolicy? hooks = endpoint.Hooks;
                    if (hooks == null) continue;
                    List<string> fields = new List<string>();
                    if (hooks.DecisionHandler != null && hooks.DecisionBodyLimitBytes > LargeHookBufferThresholdBytes) fields.Add("Hooks.DecisionBodyLimitBytes (" + hooks.DecisionBodyLimitBytes + ")");
                    if (hooks.WebSocketInterceptor != null && hooks.WebSocketMaxMessageBytes > LargeHookBufferThresholdBytes) fields.Add("Hooks.WebSocketMaxMessageBytes (" + hooks.WebSocketMaxMessageBytes + ")");
                    if (fields.Count == 0) continue;
                    string message = "Endpoint '" + endpoint.Identifier + "' sets " + String.Join(" and ", fields) + ", above 64 MiB, while "
                        + "HookBuffers.MaxTotalBytes is 0: every concurrent request or message may hold that much memory and nothing "
                        + "bounds the total. Set HookBuffers.MaxTotalBytes to cap the memory held for hooks.";
                    issues.Add(new ConfigurationIssue(LargeHookBufferCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = LargeHookBufferCode,
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }
            }

            // Learned affinity and shared rate limits share nothing between instances with the Memory store (D22), or with
            // a host store (7.2.0) whose IsShared is false.
            SharedStateStoreEnum sharedStore = settings?.SharedState.Store ?? SharedStateStoreEnum.Memory;
            bool rateLimitShared = storeIsShared ?? (sharedStore != SharedStateStoreEnum.Memory);
            bool affinityShared = affinityStoreIsShared ?? rateLimitShared;
            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                foreach (string warning in Switchboard.Core.SharedState.SharedStateValidator.Warnings(rateLimitShared, affinityShared, endpoint))
                {
                    string message = "Endpoint '" + endpoint.Identifier + "': " + warning;
                    issues.Add(new ConfigurationIssue(Switchboard.Core.SharedState.SharedStateValidator.WarningCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = Switchboard.Core.SharedState.SharedStateValidator.WarningCode,
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }
            }

            // Hook keys the running process cannot resolve fail closed (D2): an unresolved decision handler answers
            // requests with 503, an unresolved WebSocket interceptor answers upgrades with 503.
            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                string? unresolved = HookHandlerValidator.UnresolvedDecisionHandler(callbacks, endpoint);
                if (unresolved != null)
                {
                    string message = HookHandlerValidator.DecisionMessage(endpoint.Identifier, unresolved);
                    issues.Add(new ConfigurationIssue(HookHandlerValidator.WarningCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = HookHandlerValidator.WarningCode,
                        message,
                        endpoint = endpoint.Identifier,
                        handler = unresolved,
                        hook = HookHandlerValidator.DecisionHook
                    }));
                }

                string? bodyFilter = HookHandlerValidator.UnresolvedRequestBodyFilter(callbacks, endpoint);
                if (bodyFilter != null)
                {
                    string message = HookHandlerValidator.RequestBodyFilterMessage(endpoint.Identifier, bodyFilter);
                    issues.Add(new ConfigurationIssue(HookHandlerValidator.WarningCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = HookHandlerValidator.WarningCode,
                        message,
                        endpoint = endpoint.Identifier,
                        handler = bodyFilter,
                        hook = HookHandlerValidator.RequestBodyFilterHook
                    }));
                }

                string? interceptor = HookHandlerValidator.UnresolvedWebSocketInterceptor(callbacks, endpoint);
                if (interceptor != null)
                {
                    string message = HookHandlerValidator.WebSocketMessage(endpoint.Identifier, interceptor);
                    issues.Add(new ConfigurationIssue(HookHandlerValidator.WarningCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = HookHandlerValidator.WarningCode,
                        message,
                        endpoint = endpoint.Identifier,
                        handler = interceptor,
                        hook = HookHandlerValidator.WebSocketHook
                    }));
                }
            }

            // A hook timeout that is not longer than the script's own limit ends the request with 504 first (7.5.0).
            if (settings != null)
            {
                foreach (ApiEndpointConfig endpoint in endpoints)
                {
                    int? hookTimeoutMs = endpoint.Hooks?.DecisionTimeoutMs;
                    string? key = endpoint.Hooks?.DecisionHandler;
                    if (hookTimeoutMs == null || String.IsNullOrEmpty(key)) continue;
                    ScriptSettings? script = settings.Scripting.Scripts.Find(s => s != null && String.Equals(s.Name, key, StringComparison.Ordinal));
                    if (script == null || !Enum.IsDefined(script.Language)) continue;
                    int scriptTimeoutMs = settings.Scripting.ForLanguage(script.Language).TimeoutMs;
                    if (hookTimeoutMs > scriptTimeoutMs) continue;
                    issues.Add(new ConfigurationIssue(
                        ScriptingSettingsValidator.ScriptSettingIgnoredCode,
                        "Endpoint '" + endpoint.Identifier + "': Hooks.DecisionTimeoutMs (" + hookTimeoutMs + ") is not longer than Scripting." + script.Language + ".TimeoutMs ("
                            + scriptTimeoutMs + "), so a slow script '" + key + "' is answered with 504 whatever its OnFailure is.",
                        true,
                        endpoint.Identifier));
                }
            }

            // D2: a TCP session handler key the running process cannot resolve closes every connection at accept.
            foreach (TcpEndpointConfig tcpEndpoint in tcpEndpoints.Where(t => t != null))
            {
                string? unresolved = HookHandlerValidator.UnresolvedTcpSessionHandler(callbacks, tcpEndpoint);
                if (unresolved == null) continue;
                string message = HookHandlerValidator.TcpSessionMessage(tcpEndpoint.Identifier, unresolved);
                issues.Add(new ConfigurationIssue(HookHandlerValidator.WarningCode, message, true, tcpEndpoint.Identifier, null, null, new
                {
                    code = HookHandlerValidator.WarningCode,
                    message,
                    endpoint = tcpEndpoint.Identifier,
                    field = "Handler",
                    handler = unresolved,
                    hook = HookHandlerValidator.TcpSessionHook
                }));
            }

            // No two origins may share hostname+port with different identifiers.
            foreach (IGrouping<string, OriginServerConfig> group in origins.GroupBy(
                o => o.Hostname.ToLowerInvariant() + ":" + o.Port))
            {
                List<string> distinctIds = group.Select(o => o.Identifier).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinctIds.Count > 1)
                {
                    List<string> listed = distinctIds.Take(ManagementService.MaxValidationIssueOrigins).ToList();
                    string more = distinctIds.Count > listed.Count ? " and " + (distinctIds.Count - listed.Count) + " more" : "";
                    string message = "Origins " + String.Join(", ", listed) + more + " share the same address '"
                        + group.Key + "'.";
                    issues.Add(new ConfigurationIssue("DuplicateOriginAddress", message, true, null, null, null, new
                    {
                        code = "DuplicateOriginAddress",
                        message,
                        address = group.Key,
                        originCount = distinctIds.Count,
                        origins = listed
                    }));
                }
            }

            // Endpoint listener lists must be well formed.
            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                foreach (string problem in PolicyValidator.ValidateEndpointListeners(endpoint.Listeners))
                {
                    string message = "Endpoint '" + endpoint.Identifier + "': " + problem;
                    issues.Add(new ConfigurationIssue("InvalidEndpointListeners", message, false, endpoint.Identifier, null, null, new
                    {
                        code = "InvalidEndpointListeners",
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }
            }

            // TCP endpoints (v7): listener, one endpoint per listener, Tcp origins, modes, IP filter. A listener this
            // instance does not have is a warning (D15: instances sharing a database can run different listeners).
            Dictionary<string, OriginTypeEnum> tcpOriginTypes = new Dictionary<string, OriginTypeEnum>(StringComparer.Ordinal);
            foreach (OriginServerConfig origin in origins) tcpOriginTypes[origin.Identifier] = origin.Type;
            foreach (TcpEndpointConfig tcpEndpoint in tcpEndpoints.Where(t => t != null))
            {
                foreach (ListenerValidationIssue issue in TcpEndpointValidator.Validate(tcpEndpoint, settings?.Listeners, tcpOriginTypes, tcpEndpoints, true))
                    issues.Add(FromListenerIssue(issue));
            }

            // The listeners this instance runs (from its settings file) and the management listener.
            if (settings != null)
            {
                List<ListenerValidationIssue> listenerIssues = ListenerValidator.Validate(settings.Listeners, settings.Management);
                ListenerValidationIssue? noListeners = ListenerValidator.CheckHttpListenersPresent(settings.Listeners, endpoints.Count);
                if (noListeners != null) listenerIssues.Add(noListeners);
                listenerIssues.AddRange(ListenerValidator.ValidateHistoryRedaction(settings.Listeners, settings.RequestHistory));
                listenerIssues.AddRange(ListenerValidator.EndpointWarnings(
                    settings.Listeners,
                    endpoints.Select(e => new KeyValuePair<string, List<string>>(e.Identifier, e.Listeners))));
                // The Prometheus scrape endpoint (v7.4.0) on the management listener.
                listenerIssues.AddRange(PrometheusSettingsValidator.Validate(settings.Telemetry, settings.Management, settings.OpenApi));
                // Per-name certificates (v7.4.0).
                listenerIssues.AddRange(CertificatesSettingsValidator.Validate(settings.Certificates, settings.Acme, hostOnDemandGate));
                foreach (ListenerValidationIssue issue in listenerIssues)
                    issues.Add(FromListenerIssue(issue));
            }

            return issues;
        }

        #endregion

        #region Private-Methods

        private static ConfigurationIssue FromListenerIssue(ListenerValidationIssue issue)
        {
            return new ConfigurationIssue(issue.Code, issue.Message, issue.IsWarning, issue.EndpointId, null, issue.ListenerId, new
            {
                code = issue.Code,
                message = issue.Message,
                listener = issue.ListenerId,
                field = issue.Field,
                endpoint = issue.EndpointId
            });
        }

        private static bool IsEndpointActionProblem(string problem)
        {
            return problem.StartsWith("Action", StringComparison.Ordinal)
                || problem.StartsWith("Respond", StringComparison.Ordinal)
                || problem.StartsWith("Redirect", StringComparison.Ordinal);
        }

        // 7.4.0: what PolicyValidator cannot see from one endpoint's policies: a Forward rule's origin must exist and be an
        // HTTP origin (error ResponseRuleOriginNotFound); a non-proxy endpoint's origin-only settings are ignored
        // (warning StaticEndpointIgnoredPolicy); a bare template variable that no route of the endpoint captures expands
        // to nothing useful (warning TemplateRouteParameterUnknown).
        private static List<ConfigurationIssue> ValidateEndpointActions(List<ApiEndpointConfig> endpoints, List<OriginServerConfig> origins, List<EndpointRoute> routes)
        {
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();
            Dictionary<string, OriginServerConfig> byId = new Dictionary<string, OriginServerConfig>(StringComparer.Ordinal);
            foreach (OriginServerConfig origin in origins) byId[origin.Identifier] = origin;

            foreach (ApiEndpointConfig endpoint in endpoints)
            {
                for (int i = 0; i < endpoint.ResponseRules.Count; i++)
                {
                    ResponseRule? rule = endpoint.ResponseRules[i];
                    if (rule == null || rule.Action != ResponseRuleActionEnum.Forward || String.IsNullOrEmpty(rule.Forward?.Origin)) continue;
                    string target = rule.Forward!.Origin;
                    string? problem = null;
                    if (!byId.TryGetValue(target, out OriginServerConfig? found))
                        problem = "forwards to origin '" + target + "', which does not exist.";
                    else if (found.Type != OriginTypeEnum.Http)
                        problem = "forwards to origin '" + target + "', which is not an HTTP origin.";
                    if (problem == null) continue;
                    string message = "Endpoint '" + endpoint.Identifier + "': ResponseRules[" + i + "] (" + rule.LabelAt(i) + ") " + problem;
                    issues.Add(new ConfigurationIssue(ResponseRuleOriginNotFoundCode, message, false, endpoint.Identifier, target, null, new
                    {
                        code = ResponseRuleOriginNotFoundCode,
                        message,
                        endpoint = endpoint.Identifier,
                        origin = target
                    }));
                }

                List<string> ignored = PolicyValidator.FindIgnoredForAction(endpoint);
                if (ignored.Count > 0)
                {
                    string message = "Endpoint '" + endpoint.Identifier + "' answers with Action " + endpoint.Action
                        + " and never contacts an origin, so these settings have no effect: " + String.Join(", ", ignored) + ".";
                    issues.Add(new ConfigurationIssue(StaticEndpointIgnoredPolicyCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = StaticEndpointIgnoredPolicyCode,
                        message,
                        endpoint = endpoint.Identifier,
                        fields = ignored
                    }));
                }

                HashSet<string> captured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (EndpointRoute route in routes.Where(r => String.Equals(r.EndpointIdentifier, endpoint.Identifier, StringComparison.OrdinalIgnoreCase)))
                    foreach (string name in RouteParameterNames(route.UrlPattern)) captured.Add(name);
                HashSet<string> missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string template in ActionTemplates(endpoint))
                    foreach (string name in StaticResponseRenderer.RouteParameterNames(template))
                        if (!captured.Contains(name)) missing.Add(name);
                if (missing.Count > 0)
                {
                    string message = "Endpoint '" + endpoint.Identifier + "' templates use {" + String.Join("}, {", missing.OrderBy(n => n, StringComparer.Ordinal))
                        + "}, which no route of the endpoint captures; such a variable is sent as written.";
                    issues.Add(new ConfigurationIssue(TemplateRouteParameterUnknownCode, message, true, endpoint.Identifier, null, null, new
                    {
                        code = TemplateRouteParameterUnknownCode,
                        message,
                        endpoint = endpoint.Identifier
                    }));
                }
            }
            return issues;
        }

        // Every template of an endpoint's action and response rules.
        private static IEnumerable<string> ActionTemplates(ApiEndpointConfig endpoint)
        {
            List<StaticResponse> responds = new List<StaticResponse>();
            List<RedirectResponse> redirects = new List<RedirectResponse>();
            if (endpoint.Action == EndpointActionEnum.Respond && endpoint.Respond != null) responds.Add(endpoint.Respond);
            if (endpoint.Action == EndpointActionEnum.Redirect && endpoint.Redirect != null) redirects.Add(endpoint.Redirect);
            foreach (ResponseRule? rule in endpoint.ResponseRules)
            {
                if (rule == null) continue;
                if (rule.Action == ResponseRuleActionEnum.Respond && rule.Respond != null) responds.Add(rule.Respond);
                if (rule.Action == ResponseRuleActionEnum.Redirect && rule.Redirect != null) redirects.Add(rule.Redirect);
                if (rule.Action == ResponseRuleActionEnum.Forward && rule.Forward?.Path != null) yield return rule.Forward.Path;
            }
            foreach (StaticResponse r in responds)
            {
                if (r.Body != null) yield return r.Body;
                foreach (string value in r.Headers.Values) yield return value;
            }
            foreach (RedirectResponse r in redirects) yield return r.Location;
        }

        // The parameter names of a route pattern: {name} and {*name}.
        private static IEnumerable<string> RouteParameterNames(string? pattern)
        {
            if (String.IsNullOrEmpty(pattern)) yield break;
            int i = 0;
            while (i < pattern.Length)
            {
                int open = pattern.IndexOf('{', i);
                if (open < 0) yield break;
                int close = pattern.IndexOf('}', open + 1);
                if (close < 0) yield break;
                string name = pattern.Substring(open + 1, close - open - 1).TrimStart('*');
                if (name.Length > 0) yield return name;
                i = close + 1;
            }
        }

        private static bool IsMatchExpressionProblem(string problem)
        {
            string field = PolicyValidator.MatchExpressionField;
            return problem.Length > field.Length
                && problem.StartsWith(field, StringComparison.Ordinal)
                && (problem[field.Length] == '.' || problem[field.Length] == ':');
        }

        #endregion
    }
}
