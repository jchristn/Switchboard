#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Rules for <see cref="PrometheusSettings"/> (v7.4.0), one code per rule. Checked at startup (an error is logged and
    /// the endpoint is not served; startup continues), by <c>PUT /settings</c> (an error refuses the update with 400),
    /// and by <c>POST /config/validate</c>. Nothing is checked while <see cref="PrometheusSettings.Enable"/> is false.
    /// Stateless and thread-safe.
    /// </summary>
    public static class PrometheusSettingsValidator
    {
        #region Public-Members

        /// <summary>
        /// Error: <see cref="PrometheusSettings.Path"/> does not start with <c>/</c>, is longer than
        /// <see cref="PrometheusSettings.MaxPathLength"/>, or contains whitespace, a control character, <c>?</c>,
        /// <c>#</c>, <c>{</c>, <c>}</c>, or <c>*</c>.
        /// </summary>
        public const string CodePathInvalid = "PrometheusPathInvalid";

        /// <summary>
        /// Error: <see cref="PrometheusSettings.Path"/> is a path the management listener already serves: anything under
        /// <c>/_sb/</c> or <c>Management.BasePath</c>, <c>/openapi.json</c>, <c>/swagger</c>, or the gateway OpenAPI
        /// document or Swagger UI path.
        /// </summary>
        public const string CodePathConflict = "PrometheusPathConflict";

        /// <summary>
        /// Warning: the scrape endpoint is enabled but <c>Management.Enable</c> is false, so there is no management
        /// listener to serve it.
        /// </summary>
        public const string CodeManagementDisabled = "PrometheusManagementDisabled";

        /// <summary>
        /// Field reported for the path rules.
        /// </summary>
        public const string PathField = "Telemetry.Metrics.Prometheus.Path";

        /// <summary>
        /// Field reported for the enable rule.
        /// </summary>
        public const string EnableField = "Telemetry.Metrics.Prometheus.Enable";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate the Prometheus settings against the management listener they are served on.
        /// </summary>
        /// <param name="telemetry">Telemetry settings; null is the defaults (disabled, nothing reported).</param>
        /// <param name="management">Management settings; null is the defaults.</param>
        /// <param name="openApi">Gateway OpenAPI settings, whose document and Swagger UI paths are also served on the
        /// management listener; null skips those paths.</param>
        /// <returns>Errors and warnings, as listener issues of the management listener. Never null.</returns>
        public static List<ListenerValidationIssue> Validate(TelemetrySettings? telemetry, ManagementSettings? management, OpenApiDocumentSettings? openApi)
        {
            List<ListenerValidationIssue> issues = new List<ListenerValidationIssue>();
            PrometheusSettings? prometheus = telemetry?.Metrics?.Prometheus;
            if (prometheus == null || !prometheus.Enable) return issues;
            management ??= new ManagementSettings();

            string path = prometheus.Path;
            if (!IsValidPath(path))
            {
                issues.Add(new ListenerValidationIssue(
                    CodePathInvalid,
                    PathField + " '" + path + "' must start with '/', be at most " + PrometheusSettings.MaxPathLength
                        + " characters, and contain no spaces, control characters, '?', '#', '{', '}', or '*'.",
                    ListenerValidator.ManagementListenerId,
                    PathField));
            }
            else
            {
                string? conflict = FindConflict(path, management, openApi);
                if (conflict != null)
                {
                    issues.Add(new ListenerValidationIssue(
                        CodePathConflict,
                        PathField + " '" + path + "' collides with " + conflict + " on the management listener; choose another path such as '"
                            + PrometheusSettings.DefaultPath + "'.",
                        ListenerValidator.ManagementListenerId,
                        PathField));
                }
            }

            if (!management.Enable)
            {
                issues.Add(new ListenerValidationIssue(
                    CodeManagementDisabled,
                    "The Prometheus scrape endpoint is enabled but Management.Enable is false, so no management listener serves it.",
                    ListenerValidator.ManagementListenerId,
                    EnableField,
                    null,
                    true));
            }

            return issues;
        }

        #endregion

        #region Private-Methods

        private static bool IsValidPath(string? path)
        {
            if (String.IsNullOrEmpty(path) || path[0] != '/' || path.Length > PrometheusSettings.MaxPathLength) return false;
            foreach (char c in path)
            {
                if (Char.IsWhiteSpace(c) || Char.IsControl(c) || c == '?' || c == '#' || c == '{' || c == '}' || c == '*') return false;
            }
            return true;
        }

        private static string? FindConflict(string path, ManagementSettings management, OpenApiDocumentSettings? openApi)
        {
            string normalized = path.Length > 1 ? path.TrimEnd('/') : path;
            if (normalized.Length == 0) normalized = "/";
            if (UnderPrefix(normalized, "/_sb")) return "the reserved /_sb/ paths (liveness, readiness, management API)";

            string basePath = (management.BasePath ?? "").TrimEnd('/');
            if (basePath.Length > 0 && UnderPrefix(normalized, basePath)) return "Management.BasePath '" + management.BasePath + "'";
            if (basePath.Length == 0 && normalized == "/") return "Management.BasePath '/'";

            if (String.Equals(normalized, "/openapi.json", StringComparison.OrdinalIgnoreCase)) return "the OpenAPI document";
            if (UnderPrefix(normalized, "/swagger")) return "Swagger UI";

            if (openApi != null && openApi.Enable)
            {
                string? document = openApi.DocumentPath?.TrimEnd('/');
                if (!String.IsNullOrEmpty(document) && String.Equals(normalized, document, StringComparison.OrdinalIgnoreCase))
                    return "the gateway OpenAPI document (OpenApi.DocumentPath)";
                string? swagger = openApi.SwaggerUiPath?.TrimEnd('/');
                if (openApi.EnableSwaggerUi && !String.IsNullOrEmpty(swagger) && UnderPrefix(normalized, swagger))
                    return "the gateway Swagger UI (OpenApi.SwaggerUiPath)";
            }

            return null;
        }

        private static bool UnderPrefix(string path, string prefix)
        {
            if (String.Equals(path, prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}
