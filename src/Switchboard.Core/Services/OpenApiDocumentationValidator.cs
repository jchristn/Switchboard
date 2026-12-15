#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using Switchboard.Core.Models;

    /// <summary>
    /// Checks the OpenAPI documentation of endpoints against their routes and the document's reusable schemas (7.4.1).
    /// Every problem is a warning: documentation never changes how a request is handled. Stateless; thread safe.
    /// </summary>
    internal static class OpenApiDocumentationValidator
    {
        #region Internal-Members

        /// <summary>
        /// Warning code for a documented method and pattern that is no route of the endpoint, so the documentation is left
        /// out of the OpenAPI document.
        /// </summary>
        internal const string RouteNotFoundCode = "OpenApiRouteNotFound";

        /// <summary>
        /// Warning code for a <c>$ref</c> to a schema that is not in <c>OpenApi.Schemas</c>.
        /// </summary>
        internal const string SchemaNotFoundCode = "OpenApiSchemaNotFound";

        #endregion

        #region Private-Members

        private const string _SchemaRefPrefix = "#/components/schemas/";
        private static readonly string[] _SchemaMapKeywords = new string[] { "properties", "patternProperties", "dependentSchemas", "$defs", "definitions" };
        private static readonly string[] _SchemaKeywords = new string[] { "items", "additionalProperties", "not", "allOf", "anyOf", "oneOf", "prefixItems", "if", "then", "else", "contains", "propertyNames", "unevaluatedItems", "unevaluatedProperties" };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Check one endpoint's documentation. An endpoint without routes draws no route warning: it is reported with
        /// <c>NoRoutes</c> already, and one created through the management API has no routes until they are added.
        /// </summary>
        /// <param name="identifier">Endpoint identifier.</param>
        /// <param name="documentation">Documentation; null has nothing to check.</param>
        /// <param name="routes">The endpoint's routes as <see cref="RouteKey"/> values. Cannot be null.</param>
        /// <param name="schemas">The reusable schemas (<c>OpenApi.Schemas</c>); null skips the reference check.</param>
        /// <returns>Warnings. Never null.</returns>
        internal static List<ConfigurationIssue> ValidateEndpoint(
            string identifier,
            OpenApiEndpointMetadata? documentation,
            ICollection<string> routes,
            Dictionary<string, JsonObject>? schemas)
        {
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();
            if (documentation == null) return issues;
            HashSet<string> reportedSchemas = new HashSet<string>(StringComparer.Ordinal);

            foreach (KeyValuePair<string, Dictionary<string, OpenApiRouteDocumentation>> method in documentation.Routes)
            {
                if (method.Value == null) continue;
                foreach (KeyValuePair<string, OpenApiRouteDocumentation> documented in method.Value)
                {
                    if (routes.Count > 0 && !routes.Contains(RouteKey(method.Key, documented.Key)))
                    {
                        string message = "Endpoint '" + identifier + "' documents " + method.Key + " '" + documented.Key
                            + "' in OpenApiDocumentation, but it has no route with that method and pattern, so the entry is left out of the OpenAPI document.";
                        issues.Add(new ConfigurationIssue(RouteNotFoundCode, message, true, identifier, null, null, new
                        {
                            code = RouteNotFoundCode,
                            message,
                            endpoint = identifier,
                            method = method.Key,
                            pattern = documented.Key
                        }));
                    }

                    if (schemas == null || documented.Value == null) continue;
                    foreach (KeyValuePair<string, JsonObject> schema in RouteSchemas(documented.Value))
                    {
                        string field = "OpenApiDocumentation.Routes[" + method.Key + "][" + documented.Key + "]." + schema.Key;
                        foreach (string reference in References(schema.Value))
                        {
                            if (Resolves(reference, schemas) || !reportedSchemas.Add(reference)) continue;
                            issues.Add(SchemaNotFound("Endpoint '" + identifier + "': " + field, reference, identifier, field));
                        }
                    }
                }
            }

            return issues;
        }

        /// <summary>
        /// Check the references between the reusable schemas themselves.
        /// </summary>
        /// <param name="schemas">The reusable schemas (<c>OpenApi.Schemas</c>); null has nothing to check.</param>
        /// <returns>Warnings. Never null.</returns>
        internal static List<ConfigurationIssue> ValidateSchemas(Dictionary<string, JsonObject>? schemas)
        {
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();
            if (schemas == null) return issues;
            foreach (KeyValuePair<string, JsonObject> schema in schemas)
            {
                if (schema.Value == null) continue;
                string field = "OpenApi.Schemas." + schema.Key;
                foreach (string reference in References(schema.Value))
                    if (!Resolves(reference, schemas)) issues.Add(SchemaNotFound(field, reference, null, field));
            }
            return issues;
        }

        /// <summary>
        /// Check the endpoints of the running configuration, for the startup and reload log.
        /// </summary>
        /// <param name="endpoints">Endpoints; may be null.</param>
        /// <param name="schemas">The reusable schemas (<c>OpenApi.Schemas</c>); null skips the reference check.</param>
        /// <returns>Warnings. Never null.</returns>
        internal static List<ConfigurationIssue> ValidateRunning(IEnumerable<ApiEndpoint>? endpoints, Dictionary<string, JsonObject>? schemas)
        {
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();
            if (endpoints != null)
            {
                foreach (ApiEndpoint endpoint in endpoints)
                {
                    if (endpoint == null) continue;
                    HashSet<string> routes = new HashSet<string>(StringComparer.Ordinal);
                    AddRoutes(routes, endpoint.Unauthenticated);
                    AddRoutes(routes, endpoint.Authenticated);
                    issues.AddRange(ValidateEndpoint(endpoint.Identifier, endpoint.OpenApiDocumentation, routes, schemas));
                }
            }
            issues.AddRange(ValidateSchemas(schemas));
            return issues;
        }

        /// <summary>
        /// The key a route is compared by: the method without regard to case, the pattern exactly.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="pattern">URL pattern.</param>
        /// <returns>Key. Never null.</returns>
        internal static string RouteKey(string? method, string? pattern)
        {
            return (method ?? "").ToUpperInvariant() + " " + pattern;
        }

        #endregion

        #region Private-Methods

        private static ConfigurationIssue SchemaNotFound(string subject, string reference, string? endpoint, string field)
        {
            string message = subject + " refers to '" + reference + "', which is not in OpenApi.Schemas.";
            return new ConfigurationIssue(SchemaNotFoundCode, message, true, endpoint, null, null, new
            {
                code = SchemaNotFoundCode,
                message,
                endpoint,
                field,
                reference
            });
        }

        private static void AddRoutes(HashSet<string> routes, ApiEndpointGroup? group)
        {
            if (group?.ParameterizedUrls == null) return;
            foreach (KeyValuePair<string, List<string>> method in group.ParameterizedUrls)
            {
                if (method.Value == null) continue;
                foreach (string pattern in method.Value) routes.Add(RouteKey(method.Key, pattern));
            }
        }

        // Every full schema of a documented route, by the path of the setting that holds it.
        private static IEnumerable<KeyValuePair<string, JsonObject>> RouteSchemas(OpenApiRouteDocumentation documentation)
        {
            for (int i = 0; i < documentation.Parameters.Count; i++)
            {
                JsonObject? schema = documentation.Parameters[i]?.Schema;
                if (schema != null) yield return new KeyValuePair<string, JsonObject>("Parameters[" + i + "].Schema", schema);
            }

            if (documentation.RequestBody != null)
            {
                foreach (KeyValuePair<string, OpenApiMediaTypeDocumentation> content in documentation.RequestBody.Content)
                    if (content.Value?.Schema != null)
                        yield return new KeyValuePair<string, JsonObject>("RequestBody.Content[" + content.Key + "].Schema", content.Value.Schema);
            }

            foreach (KeyValuePair<string, OpenApiResponseDocumentation> response in documentation.Responses)
            {
                if (response.Value == null) continue;
                foreach (KeyValuePair<string, OpenApiMediaTypeDocumentation> content in response.Value.Content)
                    if (content.Value?.Schema != null)
                        yield return new KeyValuePair<string, JsonObject>("Responses[" + response.Key + "].Content[" + content.Key + "].Schema", content.Value.Schema);
            }
        }

        // The distinct $ref values of a schema. Only places that hold schemas are read, so a "$ref" inside an example or a
        // default, and a property that happens to be named "$ref", are not references.
        private static List<string> References(JsonObject schema)
        {
            List<string> references = new List<string>();
            CollectReferences(schema, references);
            return references.Distinct(StringComparer.Ordinal).ToList();
        }

        private static void CollectReferences(JsonNode? node, List<string> references)
        {
            if (node is JsonArray list)
            {
                foreach (JsonNode? item in list) CollectReferences(item, references);
                return;
            }

            if (node is not JsonObject schema) return;

            if (schema.TryGetPropertyValue("$ref", out JsonNode? reference)
                && reference is JsonValue value
                && value.GetValueKind() == JsonValueKind.String)
                references.Add(value.GetValue<string>());

            foreach (string keyword in _SchemaKeywords)
                if (schema.TryGetPropertyValue(keyword, out JsonNode? child)) CollectReferences(child, references);

            foreach (string keyword in _SchemaMapKeywords)
            {
                if (!schema.TryGetPropertyValue(keyword, out JsonNode? map) || map is not JsonObject children) continue;
                foreach (KeyValuePair<string, JsonNode?> child in children) CollectReferences(child.Value, references);
            }
        }

        // A reference to another document is not checked. A local one resolves only to a reusable schema, or to part of one:
        // the document has no other component kind a schema can refer to.
        private static bool Resolves(string reference, Dictionary<string, JsonObject> schemas)
        {
            if (!reference.StartsWith('#') || reference.StartsWith("#/paths/", StringComparison.Ordinal)) return true;
            if (!reference.StartsWith(_SchemaRefPrefix, StringComparison.Ordinal)) return false;
            string name = reference.Substring(_SchemaRefPrefix.Length);
            int slash = name.IndexOf('/');
            if (slash >= 0) name = name.Substring(0, slash);
            name = Uri.UnescapeDataString(name).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            return schemas.TryGetValue(name, out JsonObject? schema) && schema != null;
        }

        #endregion
    }
}
