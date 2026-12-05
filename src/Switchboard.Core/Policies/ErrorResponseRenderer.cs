#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.Json;

    /// <summary>
    /// Renders responses Switchboard generates itself, applying a configured <see cref="ErrorResponseTemplate"/>
    /// for the status code when one exists, or the standard JSON error body otherwise. Stateless and thread-safe.
    /// </summary>
    public static class ErrorResponseRenderer
    {
        #region Public-Members

        /// <summary>
        /// Variable names available to error templates in addition to the request variables.
        /// </summary>
        public static IReadOnlyList<string> TemplateVariables
        {
            get => _TemplateVariables;
        }

        #endregion

        #region Private-Members

        private static readonly string[] _TemplateVariables = new[] { "status", "error", "message", "description" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Render an error.
        /// </summary>
        /// <param name="error">Error.</param>
        /// <param name="statusCode">Status code to send; when zero, the error's own status code.</param>
        /// <param name="templates">Configured templates; may be null.</param>
        /// <param name="facts">Request facts for template expansion; may be null.</param>
        /// <param name="defaultSerializer">Serializer for the standard body when no template applies; may be null
        /// to use the built-in JSON layout.</param>
        /// <returns>Rendered response; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when error is null.</exception>
        public static RenderedResponse Render(
            ApiErrorResponse error,
            int statusCode,
            IEnumerable<ErrorResponseTemplate>? templates,
            RequestFacts? facts,
            Func<ApiErrorResponse, string>? defaultSerializer = null)
        {
            ArgumentNullException.ThrowIfNull(error);
            int status = statusCode > 0 ? statusCode : error.StatusCode;

            ErrorResponseTemplate? template = templates?.LastOrDefault(t => t != null && t.StatusCode == status);
            if (template != null)
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["status"] = status.ToString(CultureInfo.InvariantCulture),
                    ["error"] = error.Error.ToString(),
                    ["message"] = error.Message,
                    ["description"] = error.Description
                };

                bool json = template.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase);
                if (json)
                {
                    // Escape values so they cannot break the JSON document they are inserted into.
                    foreach (string key in extra.Keys.ToList()) extra[key] = JsonEscape(extra[key]);
                    RequestFacts? escaped = facts == null ? null : EscapeFacts(facts);
                    return new RenderedResponse
                    {
                        StatusCode = status,
                        ContentType = template.ContentType,
                        Body = HeaderTemplate.Expand(template.Body, escaped, extra, false)
                    };
                }

                return new RenderedResponse
                {
                    StatusCode = status,
                    ContentType = template.ContentType,
                    Body = HeaderTemplate.Expand(template.Body, facts, extra, false)
                };
            }

            // The supplied serializer writes the error's own StatusCode, so use it only when no override changes it;
            // otherwise the body would disagree with the HTTP status (for example a maintenance StatusCode override).
            if (defaultSerializer != null && status == error.StatusCode)
            {
                return new RenderedResponse
                {
                    StatusCode = status,
                    ContentType = "application/json",
                    Body = defaultSerializer(error)
                };
            }

            return new RenderedResponse
            {
                StatusCode = status,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["Error"] = error.Error.ToString(),
                    ["Message"] = error.Message,
                    ["StatusCode"] = status,
                    ["Context"] = error.Context,
                    ["Description"] = error.Description
                }, new JsonSerializerOptions { WriteIndented = true })
            };
        }

        #endregion

        #region Private-Methods

        private static string? JsonEscape(string? value)
        {
            if (value == null) return null;
            string encoded = JsonSerializer.Serialize(value);
            return encoded.Substring(1, encoded.Length - 2);
        }

        private static RequestFacts EscapeFacts(RequestFacts facts)
        {
            return new RequestFacts
            {
                Method = facts.Method,
                Path = JsonEscape(facts.Path) ?? "/",
                Host = facts.Host,
                Scheme = facts.Scheme,
                ClientIp = facts.ClientIp,
                PeerIp = facts.PeerIp,
                RequestId = facts.RequestId,
                EndpointId = JsonEscape(facts.EndpointId),
                OriginId = JsonEscape(facts.OriginId),
                Identity = JsonEscape(facts.Identity),
                Headers = EscapeCollection(facts.Headers),
                Query = EscapeCollection(facts.Query),
                RouteParameters = EscapeCollection(facts.RouteParameters)
            };
        }

        private static System.Collections.Specialized.NameValueCollection EscapeCollection(System.Collections.Specialized.NameValueCollection source)
        {
            System.Collections.Specialized.NameValueCollection ret = new System.Collections.Specialized.NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (string? key in source.AllKeys)
            {
                if (key == null) continue;
                ret.Add(key, JsonEscape(source.Get(key)));
            }
            return ret;
        }

        #endregion
    }
}
