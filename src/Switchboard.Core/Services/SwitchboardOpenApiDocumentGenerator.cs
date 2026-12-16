namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.Json.Serialization;
    using System.Text.RegularExpressions;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Generates OpenAPI 3.0.3 specification documents from Switchboard settings.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Public-Members

        /// <summary>
        /// JSON serializer options used for generating the OpenAPI document.
        /// </summary>
        public JsonSerializerOptions SerializerOptions { get; set; } = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        #endregion

        #region Private-Members

        private static readonly Regex _ParameterRegex = new Regex(@"\{([^}]+)\}", RegexOptions.Compiled);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SwitchboardOpenApiDocumentGenerator()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Generate an OpenAPI JSON document from the Switchboard settings.
        /// </summary>
        /// <param name="settings">Switchboard settings.</param>
        /// <returns>OpenAPI JSON string.</returns>
        public string Generate(SwitchboardSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            return Generate(
                settings,
                settings.OpenApi.DocumentPath ?? "/openapi.json",
                settings.OpenApi.EnableSwaggerUi ? settings.OpenApi.SwaggerUiPath ?? "/swagger" : null);
        }

        /// <summary>
        /// Generate the gateway document with the paths the document and Swagger UI are actually served on, which stay as
        /// they were at startup when the settings change. Reads each settings list once, so a configuration reload during
        /// the call yields the old or the new configuration, never a mix of endpoint lists.
        /// </summary>
        /// <param name="settings">Switchboard settings. Cannot be null.</param>
        /// <param name="documentPath">Path of the OpenAPI document. Cannot be null.</param>
        /// <param name="swaggerUiPath">Path of Swagger UI; null when it is not served.</param>
        /// <returns>OpenAPI JSON string.</returns>
        internal string Generate(SwitchboardSettings settings, string documentPath, string swaggerUiPath)
        {
            OpenApiDocumentSettings openApi = settings.OpenApi;
            Dictionary<string, object> paths = BuildPaths(settings.Endpoints, openApi);
            AddDocumentationPaths(paths, documentPath, swaggerUiPath);

            Dictionary<string, object> document = new Dictionary<string, object>
            {
                ["openapi"] = "3.0.3",
                ["info"] = BuildInfo(openApi),
                ["paths"] = paths
            };

            if (openApi.Servers != null && openApi.Servers.Count > 0)
            {
                document["servers"] = BuildServers(openApi);
            }

            List<object> tags = BuildTags(openApi);
            if (tags.Count > 0)
            {
                document["tags"] = tags;
            }

            Dictionary<string, object> components = BuildComponents(openApi);
            if (components.Count > 0)
            {
                document["components"] = components;
            }

            return JsonSerializer.Serialize(document, SerializerOptions);
        }

        /// <summary>
        /// Generate an OpenAPI JSON document for the Switchboard Management API.
        /// </summary>
        /// <param name="basePath">Base path for the management API (e.g., "/_sb/v1.0").</param>
        /// <param name="serverUrl">Server URL (e.g., "http://localhost:8000").</param>
        /// <returns>OpenAPI JSON string.</returns>
        public string GenerateManagementApiDocument(string basePath = "/_sb/v1.0", string serverUrl = "")
        {
            if (String.IsNullOrEmpty(basePath)) basePath = "/_sb/v1.0";
            basePath = basePath.TrimEnd('/');

            Dictionary<string, object> document = new Dictionary<string, object>
            {
                ["openapi"] = "3.0.3",
                ["info"] = new Dictionary<string, object>
                {
                    ["title"] = "Switchboard Management API",
                    ["version"] = Constants.SoftwareVersion,
                    ["description"] = "REST API for managing Switchboard configuration including origin servers, API endpoints, routes, mappings, URL rewrites, blocked headers, users, credentials, and request history."
                },
                ["paths"] = BuildManagementPaths(basePath),
                ["tags"] = BuildManagementTags(),
                ["components"] = BuildManagementComponents()
            };

            if (!String.IsNullOrEmpty(serverUrl))
            {
                document["servers"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["url"] = serverUrl,
                        ["description"] = "Switchboard Server"
                    }
                };
            }

            return JsonSerializer.Serialize(document, SerializerOptions);
        }

        #endregion

        #region Private-Methods

        private Dictionary<string, object> BuildInfo(OpenApiDocumentSettings settings)
        {
            Dictionary<string, object> info = new Dictionary<string, object>
            {
                ["title"] = settings.Title ?? "Switchboard API",
                ["version"] = settings.Version ?? "1.0.0"
            };

            if (!String.IsNullOrEmpty(settings.Description))
                info["description"] = settings.Description;

            if (!String.IsNullOrEmpty(settings.TermsOfService))
                info["termsOfService"] = settings.TermsOfService;

            if (settings.Contact != null)
            {
                Dictionary<string, object> contact = new Dictionary<string, object>();
                if (!String.IsNullOrEmpty(settings.Contact.Name))
                    contact["name"] = settings.Contact.Name;
                if (!String.IsNullOrEmpty(settings.Contact.Email))
                    contact["email"] = settings.Contact.Email;
                if (!String.IsNullOrEmpty(settings.Contact.Url))
                    contact["url"] = settings.Contact.Url;
                if (contact.Count > 0)
                    info["contact"] = contact;
            }

            if (settings.License != null)
            {
                Dictionary<string, object> license = new Dictionary<string, object>();
                if (!String.IsNullOrEmpty(settings.License.Name))
                    license["name"] = settings.License.Name;
                if (!String.IsNullOrEmpty(settings.License.Url))
                    license["url"] = settings.License.Url;
                if (license.Count > 0)
                    info["license"] = license;
            }

            return info;
        }

        private List<object> BuildServers(OpenApiDocumentSettings settings)
        {
            List<object> servers = new List<object>();
            foreach (OpenApiServerSettings server in settings.Servers)
            {
                Dictionary<string, object> serverObj = new Dictionary<string, object>
                {
                    ["url"] = server.Url
                };
                if (!String.IsNullOrEmpty(server.Description))
                    serverObj["description"] = server.Description;
                servers.Add(serverObj);
            }
            return servers;
        }

        private List<object> BuildTags(OpenApiDocumentSettings settings)
        {
            List<object> tags = new List<object>();
            if (settings.Tags != null)
            {
                foreach (OpenApiTagSettings tag in settings.Tags)
                {
                    Dictionary<string, object> tagObj = new Dictionary<string, object>
                    {
                        ["name"] = tag.Name
                    };
                    if (!String.IsNullOrEmpty(tag.Description))
                        tagObj["description"] = tag.Description;
                    tags.Add(tagObj);
                }
            }

            AddTagIfMissing(tags, "Documentation", "OpenAPI, Swagger UI, and CORS preflight discovery surfaces");
            return tags;
        }

        private Dictionary<string, object> BuildComponents(OpenApiDocumentSettings settings)
        {
            Dictionary<string, object> components = new Dictionary<string, object>();

            if (settings.SecuritySchemes != null && settings.SecuritySchemes.Count > 0)
            {
                Dictionary<string, object> schemes = new Dictionary<string, object>();
                foreach (KeyValuePair<string, OpenApiSecuritySchemeSettings> kvp in settings.SecuritySchemes)
                {
                    Dictionary<string, object> scheme = new Dictionary<string, object>
                    {
                        ["type"] = kvp.Value.Type ?? "http"
                    };

                    if (!String.IsNullOrEmpty(kvp.Value.Description))
                        scheme["description"] = kvp.Value.Description;

                    if (kvp.Value.Type == "apiKey")
                    {
                        if (!String.IsNullOrEmpty(kvp.Value.Name))
                            scheme["name"] = kvp.Value.Name;
                        if (!String.IsNullOrEmpty(kvp.Value.In))
                            scheme["in"] = kvp.Value.In;
                    }
                    else if (kvp.Value.Type == "http")
                    {
                        if (!String.IsNullOrEmpty(kvp.Value.Scheme))
                            scheme["scheme"] = kvp.Value.Scheme;
                        if (!String.IsNullOrEmpty(kvp.Value.BearerFormat))
                            scheme["bearerFormat"] = kvp.Value.BearerFormat;
                    }

                    schemes[kvp.Key] = scheme;
                }
                components["securitySchemes"] = schemes;
            }

            if (settings.Schemas != null && settings.Schemas.Count > 0)
            {
                Dictionary<string, object> schemas = new Dictionary<string, object>();
                foreach (KeyValuePair<string, JsonObject> kvp in settings.Schemas)
                {
                    if (kvp.Value != null) schemas[kvp.Key] = kvp.Value;
                }
                if (schemas.Count > 0) components["schemas"] = schemas;
            }

            return components;
        }

        private Dictionary<string, object> BuildPaths(List<ApiEndpoint> endpoints, OpenApiDocumentSettings openApi)
        {
            Dictionary<string, Dictionary<string, object>> paths = new Dictionary<string, Dictionary<string, object>>();

            foreach (ApiEndpoint endpoint in endpoints)
            {
                if (endpoint == null) continue;

                // Process unauthenticated routes
                if (endpoint.Unauthenticated?.ParameterizedUrls != null)
                {
                    foreach (KeyValuePair<string, List<string>> methodUrls in endpoint.Unauthenticated.ParameterizedUrls)
                    {
                        string httpMethod = methodUrls.Key.ToLowerInvariant();
                        foreach (string urlPattern in methodUrls.Value)
                        {
                            // invalid patterns never match a request, so they are not documented
                            if (!RouteMatcher.TryParsePattern(urlPattern, out _, out _)) continue;

                            string path = NormalizePath(urlPattern);
                            List<string> pathParams = ExtractPathParameters(urlPattern);

                            if (!paths.ContainsKey(path))
                                paths[path] = new Dictionary<string, object>();

                            OpenApiRouteDocumentation doc = endpoint.OpenApiDocumentation?.GetDocumentation(methodUrls.Key, urlPattern);
                            paths[path][httpMethod] = BuildOperation(endpoint, doc, httpMethod, path, pathParams, requiresAuth: false, openApi);
                        }
                    }
                }

                // Process authenticated routes
                if (endpoint.Authenticated?.ParameterizedUrls != null)
                {
                    foreach (KeyValuePair<string, List<string>> methodUrls in endpoint.Authenticated.ParameterizedUrls)
                    {
                        string httpMethod = methodUrls.Key.ToLowerInvariant();
                        foreach (string urlPattern in methodUrls.Value)
                        {
                            // invalid patterns never match a request, so they are not documented
                            if (!RouteMatcher.TryParsePattern(urlPattern, out _, out _)) continue;

                            string path = NormalizePath(urlPattern);
                            List<string> pathParams = ExtractPathParameters(urlPattern);

                            if (!paths.ContainsKey(path))
                                paths[path] = new Dictionary<string, object>();

                            OpenApiRouteDocumentation doc = endpoint.OpenApiDocumentation?.GetDocumentation(methodUrls.Key, urlPattern);
                            paths[path][httpMethod] = BuildOperation(endpoint, doc, httpMethod, path, pathParams, requiresAuth: true, openApi);
                        }
                    }
                }
            }

            // Convert to Dictionary<string, object> for JSON serialization
            Dictionary<string, object> result = new Dictionary<string, object>();
            foreach (KeyValuePair<string, Dictionary<string, object>> kvp in paths)
            {
                result[kvp.Key] = kvp.Value;
            }
            return result;
        }

        private Dictionary<string, object> BuildOperation(
            ApiEndpoint endpoint,
            OpenApiRouteDocumentation doc,
            string method,
            string path,
            List<string> pathParams,
            bool requiresAuth,
            OpenApiDocumentSettings openApiSettings)
        {
            Dictionary<string, object> operation = new Dictionary<string, object>();

            if (doc != null)
            {
                // Use provided documentation
                if (!String.IsNullOrEmpty(doc.OperationId))
                    operation["operationId"] = doc.OperationId;

                if (!String.IsNullOrEmpty(doc.Summary))
                    operation["summary"] = doc.Summary;

                if (!String.IsNullOrEmpty(doc.Description))
                    operation["description"] = doc.Description;

                if (doc.Tags != null && doc.Tags.Count > 0)
                    operation["tags"] = doc.Tags;
                else if (!String.IsNullOrEmpty(endpoint.Name))
                    operation["tags"] = new List<string> { endpoint.Name };

                if (doc.Deprecated)
                    operation["deprecated"] = true;

                // Build parameters
                List<object> parameters = new List<object>();
                HashSet<string> definedParams = new HashSet<string>();

                if (doc.Parameters != null)
                {
                    foreach (OpenApiParameterDocumentation param in doc.Parameters)
                    {
                        if (param == null || String.IsNullOrEmpty(param.Name)) continue;
                        parameters.Add(BuildParameter(param));
                        definedParams.Add(param.Name);
                    }
                }

                // Auto-add missing path parameters
                foreach (string paramName in pathParams)
                {
                    if (!definedParams.Contains(paramName))
                    {
                        parameters.Add(new Dictionary<string, object>
                        {
                            ["name"] = paramName,
                            ["in"] = "path",
                            ["required"] = true,
                            ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                        });
                    }
                }

                if (parameters.Count > 0)
                    operation["parameters"] = parameters;

                // Build request body
                if (doc.RequestBody != null)
                {
                    operation["requestBody"] = BuildRequestBody(doc.RequestBody);
                }

                // Build responses
                if (doc.Responses != null && doc.Responses.Count > 0)
                {
                    Dictionary<string, object> responses = new Dictionary<string, object>();
                    foreach (KeyValuePair<string, OpenApiResponseDocumentation> kvp in doc.Responses)
                    {
                        responses[kvp.Key] = BuildResponse(kvp.Value ?? new OpenApiResponseDocumentation());
                    }
                    operation["responses"] = responses;
                }
                else
                {
                    operation["responses"] = new Dictionary<string, object>
                    {
                        ["200"] = new Dictionary<string, object> { ["description"] = "Successful response" }
                    };
                }

                // Handle security - use doc.Security if provided, otherwise auto-add for authenticated routes
                if (doc.Security != null && doc.Security.Count > 0)
                {
                    operation["security"] = BuildSecurityRequirement(doc.Security);
                }
                else if (requiresAuth)
                {
                    operation["security"] = BuildDefaultSecurityRequirement(openApiSettings);
                }
            }
            else
            {
                // Auto-generate minimal documentation
                operation["summary"] = $"{method.ToUpper()} {path}";

                if (!String.IsNullOrEmpty(endpoint.Name))
                    operation["tags"] = new List<string> { endpoint.Name };
                else if (!String.IsNullOrEmpty(endpoint.Identifier))
                    operation["tags"] = new List<string> { endpoint.Identifier };

                operation["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object> { ["description"] = "Successful response" }
                };

                // Auto-add path parameters
                if (pathParams.Count > 0)
                {
                    List<object> parameters = new List<object>();
                    foreach (string paramName in pathParams)
                    {
                        parameters.Add(new Dictionary<string, object>
                        {
                            ["name"] = paramName,
                            ["in"] = "path",
                            ["required"] = true,
                            ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                        });
                    }
                    operation["parameters"] = parameters;
                }

                // Auto-add security for authenticated routes
                if (requiresAuth)
                {
                    operation["security"] = BuildDefaultSecurityRequirement(openApiSettings);
                }
            }

            return operation;
        }

        private List<object> BuildSecurityRequirement(List<string> schemeNames)
        {
            List<object> security = new List<object>();
            foreach (string scheme in schemeNames)
            {
                security.Add(new Dictionary<string, List<string>> { [scheme] = new List<string>() });
            }
            return security;
        }

        private List<object> BuildDefaultSecurityRequirement(OpenApiDocumentSettings settings)
        {
            List<object> security = new List<object>();

            if (settings.SecuritySchemes != null && settings.SecuritySchemes.Count > 0)
            {
                // Use the first defined security scheme
                foreach (string schemeName in settings.SecuritySchemes.Keys)
                {
                    security.Add(new Dictionary<string, List<string>> { [schemeName] = new List<string>() });
                    break;
                }
            }
            else
            {
                // Default to bearerAuth
                security.Add(new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() });
            }

            return security;
        }

        private Dictionary<string, object> BuildParameter(OpenApiParameterDocumentation param)
        {
            Dictionary<string, object> parameter = new Dictionary<string, object>
            {
                ["name"] = param.Name,
                ["in"] = param.In ?? "query"
            };

            if (!String.IsNullOrEmpty(param.Description))
                parameter["description"] = param.Description;

            if (param.Required || (param.In != null && param.In.Equals("path", StringComparison.OrdinalIgnoreCase)))
                parameter["required"] = true;

            if (param.Deprecated)
                parameter["deprecated"] = true;

            parameter["schema"] = BuildSchema(param.Schema, param.SchemaType ?? "string", param.SchemaFormat);

            if (param.Example != null)
                parameter["example"] = param.Example;

            return parameter;
        }

        // A full schema is written as given; otherwise the schema is the type and format.
        private static object BuildSchema(JsonObject full, string type, string format)
        {
            if (full != null) return full;
            Dictionary<string, object> schema = new Dictionary<string, object>
            {
                ["type"] = type
            };
            if (!String.IsNullOrEmpty(format))
                schema["format"] = format;
            return schema;
        }

        private static Dictionary<string, object> BuildMediaType(OpenApiMediaTypeDocumentation documentation)
        {
            Dictionary<string, object> mediaType = new Dictionary<string, object>
            {
                ["schema"] = BuildSchema(documentation.Schema, documentation.SchemaType ?? "object", documentation.SchemaFormat)
            };
            if (documentation.Example != null)
                mediaType["example"] = documentation.Example;
            return mediaType;
        }

        private Dictionary<string, object> BuildRequestBody(OpenApiRequestBodyDocumentation requestBody)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();

            if (!String.IsNullOrEmpty(requestBody.Description))
                body["description"] = requestBody.Description;

            if (requestBody.Required)
                body["required"] = true;

            if (requestBody.Content != null && requestBody.Content.Count > 0)
            {
                Dictionary<string, object> content = new Dictionary<string, object>();
                foreach (KeyValuePair<string, OpenApiMediaTypeDocumentation> kvp in requestBody.Content)
                {
                    if (kvp.Value != null) content[kvp.Key] = BuildMediaType(kvp.Value);
                }
                body["content"] = content;
            }

            return body;
        }

        private Dictionary<string, object> BuildResponse(OpenApiResponseDocumentation response)
        {
            Dictionary<string, object> resp = new Dictionary<string, object>
            {
                ["description"] = response.Description ?? "Response"
            };

            if (response.Content != null && response.Content.Count > 0)
            {
                Dictionary<string, object> content = new Dictionary<string, object>();
                foreach (KeyValuePair<string, OpenApiMediaTypeDocumentation> kvp in response.Content)
                {
                    if (kvp.Value != null) content[kvp.Key] = BuildMediaType(kvp.Value);
                }
                resp["content"] = content;
            }

            return resp;
        }

        private string NormalizePath(string path)
        {
            if (String.IsNullOrEmpty(path)) return "/";

            // Remove trailing slash for OpenAPI (except root)
            if (path.Length > 1 && path.EndsWith("/"))
                path = path.TrimEnd('/');

            // Ensure leading slash
            if (!path.StartsWith("/"))
                path = "/" + path;

            // OpenAPI has no multi-segment parameter syntax, so a catch-all {*name} is documented as an
            // ordinary path parameter {name}.
            path = path.Replace("{*", "{");

            return path;
        }

        private List<string> ExtractPathParameters(string path)
        {
            List<string> parameters = new List<string>();
            MatchCollection matches = _ParameterRegex.Matches(path);
            foreach (Match match in matches)
            {
                if (match.Groups.Count > 1)
                    parameters.Add(match.Groups[1].Value.TrimStart('*'));
            }
            return parameters;
        }

        private List<object> BuildManagementTags()
        {
            return new List<object>
            {
                new Dictionary<string, object> { ["name"] = "Origins", ["description"] = "Origin server management" },
                new Dictionary<string, object> { ["name"] = "Endpoints", ["description"] = "API endpoint management" },
                new Dictionary<string, object> { ["name"] = "Routes", ["description"] = "Endpoint route management" },
                new Dictionary<string, object> { ["name"] = "Mappings", ["description"] = "Endpoint-origin mapping management" },
                new Dictionary<string, object> { ["name"] = "Rewrites", ["description"] = "URL rewrite rule management" },
                new Dictionary<string, object> { ["name"] = "Headers", ["description"] = "Blocked header management" },
                new Dictionary<string, object> { ["name"] = "Users", ["description"] = "User management" },
                new Dictionary<string, object> { ["name"] = "Credentials", ["description"] = "Credential and bearer token management" },
                new Dictionary<string, object> { ["name"] = "Session", ["description"] = "Password sign-in, sign-out, and changing your own password" },
                new Dictionary<string, object> { ["name"] = "History", ["description"] = "Request history and statistics" },
                new Dictionary<string, object> { ["name"] = "Management History", ["description"] = "Requests received on the management listener: caller, route, status, and duration (administrators only)" },
                new Dictionary<string, object> { ["name"] = "Analytics", ["description"] = "Traffic analytics: time series, breakdowns, histograms, gauges, the catalog, and the live view" },
                new Dictionary<string, object> { ["name"] = "Cache", ["description"] = "Response cache statistics and purging" },
                new Dictionary<string, object> { ["name"] = "Scripts", ["description"] = "Python, JavaScript, and C# scripts" },
                new Dictionary<string, object> { ["name"] = "TLS", ["description"] = "Automatic TLS certificates (ACME)" },
                new Dictionary<string, object> { ["name"] = "Listeners", ["description"] = "Configured HTTP and TCP listeners (read only; defined in the settings file)" },
                new Dictionary<string, object> { ["name"] = "Instance", ["description"] = "This instance's readiness: drain and undrain" },
                new Dictionary<string, object> { ["name"] = "Settings", ["description"] = "Server configuration: read, and update with restart-required metadata" },
                new Dictionary<string, object> { ["name"] = "System", ["description"] = "Health check and system information" },
                new Dictionary<string, object> { ["name"] = "Documentation", ["description"] = "OpenAPI, Swagger UI, and CORS preflight discovery surfaces" },
                new Dictionary<string, object> { ["name"] = "Metrics", ["description"] = "Native Prometheus scrape endpoint (Telemetry.Metrics.Prometheus), at the root of the management listener" }
            };
        }

        private Dictionary<string, object> BuildManagementComponents()
        {
            return new Dictionary<string, object>
            {
                ["securitySchemes"] = new Dictionary<string, object>
                {
                    ["bearerAuth"] = new Dictionary<string, object>
                    {
                        ["type"] = "http",
                        ["scheme"] = "bearer",
                        ["bearerFormat"] = "token",
                        ["description"] = "Bearer token authentication. Use the AdminToken from configuration or a user's bearer token from credentials."
                    }
                },
                ["schemas"] = BuildManagementSchemas()
            };
        }

        private Dictionary<string, object> BuildManagementSchemas()
        {
            Dictionary<string, object> schemas = BuildBaseManagementSchemas();

            // v6 policy schemas, generated from the policy models, plus the policy properties on
            // endpoints, origins, and credentials.
            PolicySchemaBuilder.AddPolicySchemas(schemas);
            AddPolicyProperties(schemas, "ApiEndpointConfig", typeof(IEndpointPolicies));
            AddPolicyProperties(schemas, "OriginServerConfig", typeof(IOriginPolicies));
            AddEnumerationSchemas(schemas);
            if (schemas.TryGetValue("Credential", out object credential)
                && credential is Dictionary<string, object> credentialSchema
                && credentialSchema["properties"] is Dictionary<string, object> credentialProps)
            {
                credentialProps["ApiKeyEndpoints"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["maxItems"] = PolicyValidator.MaxApiKeyEndpoints,
                    ["description"] = "Endpoint identifiers (or \"*\") where this credential's token is accepted as an API key by built-in API key authentication. At most 256 entries."
                };
            }
            AddAuthenticationSchemas(schemas);
            AddCacheSchemas(schemas);
            AddAcmeSchemas(schemas);
            AddCertificateSchemas(schemas);
            AddScriptSchemas(schemas);
            AddDrainSchemas(schemas);
            AddManagementHistorySchemas(schemas);
            AddListenerSchemas(schemas);
            AddTcpEndpointSchemas(schemas);
            AddTcpSessionSchemas(schemas);
            AddSlowRequestSchemas(schemas);
            AddAnalyticsSchemas(schemas);
            AddConfigValidationSchemas(schemas);
            AddSystemSchemas(schemas);
            AddSourceProperty(schemas, "OriginServerConfig", "origin", "PUT and DELETE return 409 SettingsFileOrigin; drain and undrain still work.");
            AddSourceProperty(schemas, "EndpointRoute", "route", "the route belongs to a settings-file endpoint: POST, PUT, and DELETE return 409 SettingsFileRoute.");
            AddSourceProperty(schemas, "EndpointOriginMapping", "mapping", "the mapping belongs to a settings-file endpoint: POST and DELETE return 409 SettingsFileMapping.");
            AddSourceProperty(schemas, "UrlRewrite", "rewrite", "the rewrite belongs to a settings-file endpoint: POST, PUT, and DELETE return 409 SettingsFileRewrite.");
            AddSourceProperty(schemas, "BlockedHeader", "blocked header", "DELETE returns 409 SettingsFileBlockedHeader.");
            AddSourceProperty(schemas, "TcpEndpointConfig", "TCP endpoint", "PUT and DELETE return 409 SettingsFileTcpEndpoint.");
            return schemas;
        }

        // L3.7: the read-only, unstored Source of a resource that can come from the configuration file.
        private static void AddSourceProperty(Dictionary<string, object> schemas, string schemaName, string resource, string refusal)
        {
            if (schemas.TryGetValue(schemaName, out object schema)
                && schema is Dictionary<string, object> dict
                && dict["properties"] is Dictionary<string, object> props)
            {
                props["Source"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = new List<string> { "Database", "SettingsFile" },
                    ["readOnly"] = true,
                    ["description"] = "Where the " + resource + " is defined on the instance that answered. SettingsFile: the configuration file stays the source of truth, and " + refusal + " Not stored; ignored on create and update."
                };
            }
        }

        private static void AddPolicyProperties(Dictionary<string, object> schemas, string schemaName, Type policyInterface)
        {
            if (schemas.TryGetValue(schemaName, out object schema)
                && schema is Dictionary<string, object> dict
                && dict["properties"] is Dictionary<string, object> props)
            {
                PolicySchemaBuilder.AddInterfaceProperties(props, policyInterface);
            }
        }

        private Dictionary<string, object> BuildBaseManagementSchemas()
        {
            return new Dictionary<string, object>
            {
                ["OriginServerConfig"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["GUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["Identifier"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Name"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Hostname"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Port"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["Ssl"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["HealthCheckIntervalMs"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = OriginServer.MinHealthCheckIntervalMs, ["default"] = 10000, ["description"] = "Health check interval in ms. Minimum 250 (7.2.0; 1000 before); a smaller value is refused." },
                        ["HealthCheckUrl"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["HealthCheckMethod"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["UnhealthyThreshold"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["HealthyThreshold"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["MaxParallelRequests"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["RateLimitRequestsThreshold"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["SlowStartMs"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Slow-start ramp window in ms (0 disables)." },
                        ["MaxFailures"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Consecutive proxied failures before passive ejection (0 disables)." },
                        ["EjectionDurationMs"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "How long an ejected origin stays out of rotation, in ms." },
                        ["MaxEjectionDurationMs"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Longest ejection backoff can reach, in ms (default 300000)." },
                        ["EjectionBackoffWindowMs"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "An origin ejected again within this many ms of returning has its ejection time doubled (0 disables; default 60000)." },
                        ["Type"] = new Dictionary<string, object>
                        {
                            ["type"] = "string",
                            ["enum"] = new List<object> { "Http", "Tcp" },
                            ["default"] = "Http",
                            ["description"] = "Kind of origin. HTTP endpoints take only Http origins (error HttpEndpointRequiresHttpOrigin). The default health check is an HTTP request for Http and a TCP connect for Tcp; HealthCheckRules apply to HTTP checks only."
                        },
                        ["HealthFrom"] = new Dictionary<string, object>
                        {
                            ["type"] = "string",
                            ["nullable"] = true,
                            ["description"] = "Identifier of another origin whose health, passive ejection, and drain state this origin uses. Such an origin runs no health check of its own. The source must exist, must not be this origin, and must not have a HealthFrom of its own (error InvalidHealthFrom)."
                        },
                        ["Labels"] = new Dictionary<string, object>
                        {
                            ["type"] = "object",
                            ["maxProperties"] = 4,
                            ["additionalProperties"] = new Dictionary<string, object> { ["type"] = "string", ["maxLength"] = 64 },
                            ["description"] = "Telemetry labels added as attributes to this origin's metrics and spans. At most 4. Keys match ^[a-z][a-z0-9_]{0,31}$ and may not shadow an existing metric attribute (error InvalidOriginLabels)."
                        },
                        ["LogRequest"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log requests sent to this origin." },
                        ["LogRequestBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log request bodies sent to this origin." },
                        ["LogResponse"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log responses from this origin." },
                        ["LogResponseBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log response bodies from this origin." },
                        ["CaptureRequestBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Capture request bodies in request history." },
                        ["CaptureResponseBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Capture response bodies in request history." },
                        ["CaptureRequestHeaders"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Capture request headers in request history." },
                        ["CaptureResponseHeaders"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Capture response headers in request history." },
                        ["MaxCaptureRequestBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["default"] = 65536, ["description"] = "Largest request body captured, in bytes. A negative value is refused." },
                        ["MaxCaptureResponseBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["default"] = 65536, ["description"] = "Largest response body captured, in bytes. A negative value is refused." },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true },
                        ["ModifiedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true, ["readOnly"] = true }
                    }
                },
                ["HealthCheckRecord"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["TimestampUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time" },
                        ["Success"] = new Dictionary<string, object> { ["type"] = "boolean" }
                    }
                },
                ["OriginServerHealthStatus"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Identifier"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["GUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["Name"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Hostname"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Port"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["Type"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<object> { "Http", "Tcp" } },
                        ["HealthFrom"] = new Dictionary<string, object>
                        {
                            ["type"] = "string",
                            ["nullable"] = true,
                            ["description"] = "Set when this origin takes its health from another origin; every health field is then the source's."
                        },
                        ["LatencyEwmaMs"] = new Dictionary<string, object>
                        {
                            ["type"] = "number",
                            ["format"] = "double",
                            ["nullable"] = true,
                            ["description"] = "This instance's moving average of the origin's response time, the value latency-based load balancing compares; for an expanded origin, the average over its instances. Null before the first sampled response."
                        },
                        ["EjectedUntilUtc"] = new Dictionary<string, object>
                        {
                            ["type"] = "string",
                            ["format"] = "date-time",
                            ["nullable"] = true,
                            ["description"] = "When passive ejection ends, while the origin (or the origin it takes its health from) is ejected; null otherwise."
                        },
                        ["IsHealthy"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["FirstCheckUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                        ["LastCheckUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                        ["LastHealthyUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                        ["LastUnhealthyUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                        ["LastStateChangeUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                        ["TotalUptimeMs"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["TotalDowntimeMs"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["UptimePercentage"] = new Dictionary<string, object> { ["type"] = "number", ["format"] = "double" },
                        ["ConsecutiveSuccesses"] = new Dictionary<string, object> { ["type"] = "integer", ["nullable"] = true, ["description"] = "Consecutive passing checks. Omitted for an origin expanded from DNS, which runs no check of its own; read each instance's." },
                        ["ConsecutiveFailures"] = new Dictionary<string, object> { ["type"] = "integer", ["nullable"] = true, ["description"] = "Consecutive failed checks. Omitted for an origin expanded from DNS, which runs no check of its own; read each instance's." },
                        ["LastError"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["History"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/HealthCheckRecord" }
                        }
                    }
                },
                ["ApiEndpointConfig"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["GUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["Identifier"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Name"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["LoadBalancingMode"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "RoundRobin", "Random", "LeastConnections", "PowerOfTwoChoices", "Weighted", "LatencyBased", "Hash", "FirstAvailable" }, ["description"] = "Load-balancing mode. Hash (7.4.0) hashes the key named by LoadBalancingKey (weighted rendezvous); FirstAvailable (7.4.0) takes the first available origin in list order." },
                        ["TimeoutMs"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["BlockHttp10"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["PreserveHost"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Send the client's Host (or :authority) to the origin unchanged. A request HeaderRules rule that sets Host wins. TLS origins keep their own server name for SNI and certificate validation." },
                        ["PreservePathDotSegments"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Send the path to the origin as received or rewritten, with '.' and '..' segments and percent-encoding preserved, and allow them in a decision's RewritePath (7.2.0). Only for origins that treat the path as an opaque key: routes and policies still match the path as received." },
                        ["MaxRequestBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["StickySessionEnabled"] = new Dictionary<string, object> { ["type"] = "boolean", ["description"] = "Enable session affinity via consistent hashing." },
                        ["StickySessionHeader"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Header whose value is the affinity key; null uses client IP." },
                        ["MaxRetries"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Additional origins to try on failure (idempotent methods only)." },
                        ["RetryOn5xx"] = new Dictionary<string, object> { ["type"] = "boolean", ["description"] = "Treat upstream 5xx as retryable." },
                        ["IncludeAuthContextHeader"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Add the authentication context header to authenticated requests sent to the origin." },
                        ["AuthContextHeader"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["default"] = "x-sb-auth-context", ["description"] = "Name of the authentication context header." },
                        ["UseGlobalBlockedHeaders"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Remove the global blocked headers from requests to this endpoint." },
                        ["LogRequestFull"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log the full request." },
                        ["LogRequestBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log request bodies." },
                        ["LogResponseBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Log response bodies." },
                        ["CaptureRequestBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Capture request bodies in request history." },
                        ["CaptureResponseBody"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Capture response bodies in request history." },
                        ["CaptureRequestHeaders"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Capture request headers in request history." },
                        ["CaptureResponseHeaders"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Capture response headers in request history." },
                        ["MaxCaptureRequestBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["default"] = 65536, ["description"] = "Largest request body captured, in bytes. A negative value is refused." },
                        ["MaxCaptureResponseBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["default"] = 65536, ["description"] = "Largest response body captured, in bytes. A negative value is refused." },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true },
                        ["ModifiedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true, ["readOnly"] = true },
                        ["Listeners"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["maxItems"] = Switchboard.Core.Policies.PolicyValidator.MaxListeners,
                            ["items"] = new Dictionary<string, object> { ["type"] = "string", ["pattern"] = "^[A-Za-z0-9_-]{1,64}$" },
                            ["description"] = "Identifiers of the HTTP listeners (Listeners.Http[].Id) this endpoint serves. Empty serves every HTTP listener. A listener this instance does not have makes the endpoint inactive here, not invalid. At most 64 entries."
                        },
                        ["Source"] = new Dictionary<string, object>
                        {
                            ["type"] = "string",
                            ["enum"] = new List<string> { "Database", "SettingsFile" },
                            ["readOnly"] = true,
                            ["description"] = "Where the endpoint is defined on the instance that answered. SettingsFile endpoints come from the configuration file, which stays the source of truth: PUT and DELETE return 409 SettingsFileEndpoint. Not stored; ignored on create and update."
                        }
                    }
                },
                ["EndpointRoute"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Id"] = new Dictionary<string, object> { ["type"] = "integer", ["readOnly"] = true },
                        ["EndpointIdentifier"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Identifier of the endpoint the route belongs to. Required: an endpoint that does not exist is refused with 400." },
                        ["EndpointGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid", ["readOnly"] = true, ["description"] = "GUID of the endpoint, derived from EndpointIdentifier. Ignored on create and update." },
                        ["HttpMethod"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["UrlPattern"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "URL pattern. {name} matches one segment; {*name} as the entire last segment is a catch-all matching zero or more remaining segments. Routes without a catch-all take precedence over catch-all routes." },
                        ["RequiresAuthentication"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false },
                        ["SortOrder"] = new Dictionary<string, object> { ["type"] = "integer", ["default"] = 0, ["description"] = "Matching priority; lower values are matched first." },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true }
                    }
                },
                ["EndpointOriginMapping"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Id"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["EndpointIdentifier"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["OriginIdentifier"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["EndpointGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["OriginGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["SortOrder"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["Weight"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Relative routing weight (0 drains the origin)." },
                        ["Priority"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Priority tier; lower is preferred, higher tiers are backups." },
                        ["CanaryHeader"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Header name that pins matching requests to this origin." },
                        ["CanaryValue"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Required value of the canary header." },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true }
                    }
                },
                ["UrlRewrite"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Id"] = new Dictionary<string, object> { ["type"] = "integer", ["readOnly"] = true },
                        ["EndpointIdentifier"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Identifier of the endpoint the rewrite belongs to. Required: an endpoint that does not exist is refused with 400." },
                        ["EndpointGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid", ["readOnly"] = true, ["description"] = "GUID of the endpoint, derived from EndpointIdentifier. Ignored on create and update." },
                        ["HttpMethod"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "HTTP method the rewrite applies to; empty applies it to every method." },
                        ["SourcePattern"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Pattern matched against the request path. Supports {name} parameters and a final {*name} catch-all." },
                        ["TargetPattern"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Path sent to the origin. {name} or {*name} placeholders are replaced with values captured by the source pattern." },
                        ["SortOrder"] = new Dictionary<string, object> { ["type"] = "integer", ["default"] = 0, ["description"] = "Order in which rewrites are tried; lower values first." },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true }
                    }
                },
                ["BlockedHeader"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Id"] = new Dictionary<string, object> { ["type"] = "integer", ["readOnly"] = true },
                        ["HeaderName"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true }
                    }
                },
                ["UserMaster"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["GUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["Username"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Email"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["FirstName"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["LastName"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["IsAdmin"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["Active"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["ModifiedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true, ["readOnly"] = true }
                    }
                },
                ["Credential"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["GUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["UserGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid", ["description"] = "GUID of the user the credential belongs to." },
                        ["Name"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["Description"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["BearerToken"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Active"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true },
                        ["IsReadOnly"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false },
                        ["ExpiresUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true, ["description"] = "When the credential expires; null never expires." },
                        ["LastUsedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true, ["readOnly"] = true },
                        ["CreatedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true },
                        ["ModifiedUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true, ["readOnly"] = true }
                    }
                },
                ["RequestHistory"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Id"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["GUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
                        ["RequestId"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid", ["description"] = "Request identifier (the x-sb-request-id header)." },
                        ["TimestampUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["description"] = "When the request was received." },
                        ["HttpMethod"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["RequestPath"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Request path, without the query string." },
                        ["QueryString"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Query string, without the leading '?'." },
                        ["EndpointIdentifier"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["EndpointGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid", ["nullable"] = true },
                        ["OriginIdentifier"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["OriginGUID"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid", ["nullable"] = true },
                        ["ClientIp"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["ListenerId"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "HTTP listener that received the request; null for records written before v7." },
                        ["RequestBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["RequestBody"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Request body, when captured." },
                        ["RequestHeaders"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Request headers as a JSON object in a string, when captured." },
                        ["StatusCode"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["ResponseBodySize"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["ResponseBody"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Response body, when captured." },
                        ["ResponseHeaders"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Response headers as a JSON object in a string, when captured." },
                        ["DurationMs"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["WasAuthenticated"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["ErrorMessage"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true },
                        ["Success"] = new Dictionary<string, object> { ["type"] = "boolean", ["description"] = "True for a 2xx or 3xx status." },
                        ["Tags"] = new Dictionary<string, object>
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = new Dictionary<string, object> { ["type"] = "string", ["maxLength"] = 128 },
                            ["maxProperties"] = 8,
                            ["description"] = "Tags the embedding application's decision hook attached to the request (GatewayDecision.HistoryTags); empty when none. Since 7.1.0."
                        },
                        ["Redactions"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["nullable"] = true,
                            ["maxItems"] = 512,
                            ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/HistoryRedactionMark" },
                            ["description"] = "Values that redaction rules (RequestHistory.Redaction, History.Redaction) changed or removed, one entry per target, name, and action; null when none, and for records stored before 7.4.0. The built-in credential redaction ([redacted]) is not listed. Since 7.4.0."
                        }
                    }
                },
                ["HistoryRedactionMark"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["description"] = "A value of a request history record that a redaction rule changed or removed (7.4.0).",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Target"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = PolicySchemaBuilder.EnumNames(typeof(RedactionTargetEnum)) },
                        ["Name"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Header or query parameter name; null for ClientIp, Path, and bodies." },
                        ["Action"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = PolicySchemaBuilder.EnumNames(typeof(RedactionActionEnum)) }
                    }
                },
                ["ApiErrorResponse"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["StatusCode"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["Error"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Description"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["Message"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Human-readable text for the Error code." },
                        ["Context"] = new Dictionary<string, object> { ["nullable"] = true, ["description"] = "Extra detail for some errors, or null: an object, or an array of issues (for example one { code, message, listener, field } entry per invalid listener setting)." }
                    }
                },
                ["HealthResponse"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["status"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["timestamp"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time" },
                        ["version"] = new Dictionary<string, object> { ["type"] = "string" }
                    }
                },
                ["HistoryStats"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["totalRequests"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["failedRequests"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        ["successRate"] = new Dictionary<string, object> { ["type"] = "number", ["format"] = "double" }
                    }
                }
            };
        }

        private Dictionary<string, object> BuildManagementPaths(string basePath)
        {
            Dictionary<string, object> paths = new Dictionary<string, object>();

            AddDocumentationPaths(paths, "/openapi.json", "/swagger");
            AddPrometheusPaths(paths);

            // Origins
            AddCrudPaths(paths, basePath, "/origins", "Origins", "OriginServerConfig", "Origin server", "guid");
            paths[basePath + "/origins/health"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation("Origins", "OriginServerHealthStatus", "List origin server health", "EnumerationQuery",
                    "Enumerate the current health status of origin servers (uptime, rolling check history, last error). Search matches Identifier and Name; the Created orderings sort by Identifier.")
            };
            paths[basePath + "/origins/health/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation("Origins", "OriginServerHealthStatus", "Enumerate origin server health", "EnumerationQuery")
            };
            paths[basePath + "/origins/{guid}/health"] = new Dictionary<string, object>
            {
                ["get"] = BuildOriginHealthGetOperation()
            };

            // Endpoints
            AddCrudPaths(paths, basePath, "/endpoints", "Endpoints", "ApiEndpointConfig", "API endpoint", "guid");
            Dictionary<string, object> endpointItem = (Dictionary<string, object>)paths[basePath + "/endpoints/{guid}"];
            AcceptIdentifier(endpointItem, "API endpoint", "The endpoint's GUID or identifier (URL-encoded).");
            AddErrorResponse(endpointItem["put"], "409", "SettingsFileEndpoint: the endpoint is defined in the configuration file and cannot be updated through the API");
            AddErrorResponse(endpointItem["delete"], "409", "SettingsFileEndpoint: the endpoint is defined in the configuration file and cannot be deleted through the API");

            // Origins from the configuration file (L3.7)
            Dictionary<string, object> originItem = (Dictionary<string, object>)paths[basePath + "/origins/{guid}"];
            AcceptIdentifier(originItem, "Origin server", "The origin's GUID or identifier (URL-encoded).");
            AddErrorResponse(originItem["put"], "409", "SettingsFileOrigin: the origin is defined in the configuration file and cannot be updated through the API");
            AddErrorResponse(originItem["delete"], "409", "SettingsFileOrigin: the origin is defined in the configuration file and cannot be deleted through the API");

            // Routes
            AddCrudPaths(paths, basePath, "/routes", "Routes", "EndpointRoute", "Endpoint route", "id");
            AddSettingsFileChildResponses(paths, basePath + "/routes", "SettingsFileRoute", "route", true);

            // Mappings
            paths[basePath + "/mappings"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation("Mappings", "EndpointOriginMapping", "List endpoint-origin mappings", "MappingEnumerationQuery"),
                ["post"] = BuildCreateOperation("Mappings", "EndpointOriginMapping", "Create a new endpoint-origin mapping")
            };
            paths[basePath + "/mappings/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation("Mappings", "EndpointOriginMapping", "Enumerate endpoint-origin mappings", "MappingEnumerationQuery")
            };
            paths[basePath + "/mappings/{id}"] = new Dictionary<string, object>
            {
                ["get"] = BuildGetOperation("Mappings", "EndpointOriginMapping", "Get endpoint-origin mapping by ID", "id"),
                ["delete"] = BuildDeleteOperation("Mappings", "Delete endpoint-origin mapping", "id")
            };
            AddSettingsFileChildResponses(paths, basePath + "/mappings", "SettingsFileMapping", "mapping", false);

            // Rewrites
            AddCrudPaths(paths, basePath, "/rewrites", "Rewrites", "UrlRewrite", "URL rewrite rule", "id");
            AddSettingsFileChildResponses(paths, basePath + "/rewrites", "SettingsFileRewrite", "rewrite", true);

            // Headers
            paths[basePath + "/headers"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation("Headers", "BlockedHeader", "List blocked headers", "EnumerationQuery"),
                ["post"] = BuildCreateOperation("Headers", "BlockedHeader", "Create a new blocked header")
            };
            paths[basePath + "/headers/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation("Headers", "BlockedHeader", "Enumerate blocked headers", "EnumerationQuery")
            };
            paths[basePath + "/headers/{id}"] = new Dictionary<string, object>
            {
                ["get"] = BuildGetOperation("Headers", "BlockedHeader", "Get blocked header by ID", "id"),
                ["delete"] = BuildDeleteOperation("Headers", "Delete blocked header", "id")
            };
            AddErrorResponse(((Dictionary<string, object>)paths[basePath + "/headers/{id}"])["delete"], "409", "SettingsFileBlockedHeader: the header is blocked by the configuration file and cannot be deleted through the API");

            // Users
            AddCrudPaths(paths, basePath, "/users", "Users", "UserMaster", "User", "guid");

            // Credentials
            AddCrudPaths(paths, basePath, "/credentials", "Credentials", "Credential", "Credential", "guid");
            paths[basePath + "/credentials/{guid}/regenerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildRegenerateOperation()
            };

            // Request History
            paths[basePath + "/history"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation("History", "RequestHistory", "List request history", "RequestHistoryEnumerationQuery",
                    "Enumerate request history. createdAfterUtc/createdBeforeUtc and the Created orderings apply to TimestampUtc; search matches the request path. Use success=false for failed requests and ordering=CreatedDescending (the default) for the most recent.")
            };
            paths[basePath + "/history/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation("History", "RequestHistory", "Enumerate request history", "RequestHistoryEnumerationQuery")
            };
            paths[basePath + "/history/stats"] = new Dictionary<string, object>
            {
                ["get"] = BuildHistoryStatsOperation()
            };
            paths[basePath + "/history/cleanup"] = new Dictionary<string, object>
            {
                ["post"] = BuildHistoryCleanupOperation()
            };
            paths[basePath + "/history/{id}"] = new Dictionary<string, object>
            {
                ["get"] = BuildGetOperation("History", "RequestHistory", "Get request history by ID or GUID", "id"),
                ["delete"] = BuildDeleteOperation("History", "Delete request history record", "id")
            };

            // Health
            paths[basePath + "/health"] = new Dictionary<string, object>
            {
                ["get"] = BuildHealthOperation()
            };

            // Current user
            paths[basePath + "/me"] = new Dictionary<string, object>
            {
                ["get"] = BuildMeOperation()
            };

            // Sign-in, sessions, passwords, and credential token reveal
            AddAuthenticationPaths(paths, basePath);

            // Response cache
            AddCachePaths(paths, basePath);
            AddAcmePaths(paths, basePath);
            AddCertificatePaths(paths, basePath);
            AddScriptPaths(paths, basePath);
            AddDrainPaths(paths, basePath);
            AddManagementHistoryPaths(paths, basePath);
            AddListenerPaths(paths, basePath);
            AddTcpEndpointPaths(paths, basePath);
            AddTcpSessionPaths(paths, basePath);
            AddSlowRequestPaths(paths, basePath);
            AddAnalyticsPaths(paths, basePath);
            AddConfigValidationPaths(paths, basePath);
            AddSystemPaths(paths, basePath);

            return paths;
        }

        private void AddDocumentationPaths(Dictionary<string, object> paths, string documentPath, string swaggerPath)
        {
            if (String.IsNullOrEmpty(documentPath))
                documentPath = "/openapi.json";

            paths[documentPath] = new Dictionary<string, object>
            {
                ["get"] = BuildOpenApiDocumentOperation(),
                ["options"] = BuildDocumentationPreflightOperation("OpenAPI document")
            };

            if (!String.IsNullOrEmpty(swaggerPath))
            {
                paths[swaggerPath] = new Dictionary<string, object>
                {
                    ["get"] = BuildSwaggerUiOperation(),
                    ["options"] = BuildDocumentationPreflightOperation("Swagger UI")
                };
            }
        }

        private void AddTagIfMissing(List<object> tags, string name, string description)
        {
            foreach (object tagObj in tags)
            {
                if (tagObj is Dictionary<string, object> tagDict
                    && tagDict.TryGetValue("name", out object existingNameObj)
                    && existingNameObj is string existingName
                    && String.Equals(existingName, name, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            tags.Add(new Dictionary<string, object>
            {
                ["name"] = name,
                ["description"] = description
            });
        }

        private void AddCrudPaths(Dictionary<string, object> paths, string basePath, string resource, string tag, string schema, string displayName, string paramName)
        {
            paths[basePath + resource] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation(tag, schema, $"List {displayName.ToLower()}s", QuerySchemaFor(schema)),
                ["post"] = BuildCreateOperation(tag, schema, $"Create a new {displayName.ToLower()}")
            };
            paths[basePath + resource + "/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation(tag, schema, $"Enumerate {displayName.ToLower()}s", QuerySchemaFor(schema))
            };
            paths[basePath + resource + "/{" + paramName + "}"] = new Dictionary<string, object>
            {
                ["get"] = BuildGetOperation(tag, schema, $"Get {displayName.ToLower()} by {paramName.ToUpper()}", paramName),
                ["put"] = BuildUpdateOperation(tag, schema, $"Update {displayName.ToLower()}", paramName),
                ["delete"] = BuildDeleteOperation(tag, $"Delete {displayName.ToLower()}", paramName)
            };
        }

        private Dictionary<string, object> BuildOpenApiDocumentOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "Documentation" },
                ["summary"] = "Get OpenAPI document",
                ["description"] = "Returns the generated OpenAPI 3.0 JSON document for the current Switchboard API surface.",
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "OpenAPI document.",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object>
                                {
                                    ["type"] = "object"
                                }
                            }
                        }
                    }
                }
            };
        }

        private Dictionary<string, object> BuildSwaggerUiOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "Documentation" },
                ["summary"] = "Get Swagger UI",
                ["description"] = "Returns the built-in Swagger UI for the current Switchboard API surface.",
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Swagger UI HTML.",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["text/html"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object>
                                {
                                    ["type"] = "string"
                                }
                            }
                        }
                    }
                }
            };
        }

        private Dictionary<string, object> BuildDocumentationPreflightOperation(string surfaceName)
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "Documentation" },
                ["summary"] = "CORS preflight for " + surfaceName,
                ["description"] = "Returns the CORS headers required for browser preflight access to the " + surfaceName + ".",
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "CORS preflight accepted."
                    }
                }
            };
        }

        private static string QuerySchemaFor(string schema)
        {
            switch (schema)
            {
                case "OriginServerConfig": return "OriginEnumerationQuery";
                case "EndpointRoute": return "RouteEnumerationQuery";
                case "EndpointOriginMapping": return "MappingEnumerationQuery";
                case "UrlRewrite": return "RewriteEnumerationQuery";
                case "UserMaster": return "UserEnumerationQuery";
                case "Credential": return "CredentialEnumerationQuery";
                case "RequestHistory": return "RequestHistoryEnumerationQuery";
                case "TcpSessionRecord": return "TcpSessionEnumerationQuery";
                case "TcpActiveSession": return "TcpActiveSessionEnumerationQuery";
                case "SlowRequest": return "SlowRequestEnumerationQuery";
                case "TlsCertificateRecord": return "TlsCertificateEnumerationQuery";
                default: return "EnumerationQuery";
            }
        }

        private static Dictionary<string, object> QueryParameter(string name, Dictionary<string, object> schema, string description)
        {
            return new Dictionary<string, object> { ["name"] = name, ["in"] = "query", ["required"] = false, ["schema"] = schema, ["description"] = description };
        }

        private static Dictionary<string, object> StringSchema(string format = null)
        {
            Dictionary<string, object> schema = new Dictionary<string, object> { ["type"] = "string" };
            if (format != null) schema["format"] = format;
            return schema;
        }

        // Query-string parameters accepted by every collection route, plus the typed filters of the query class.
        private static List<object> BuildEnumerationParameters(string querySchema)
        {
            List<object> parameters = new List<object>
            {
                QueryParameter("maxResults", new Dictionary<string, object> { ["type"] = "integer", ["default"] = EnumerationQuery.DefaultMaxResults, ["minimum"] = EnumerationQuery.MinimumMaxResults, ["maximum"] = EnumerationQuery.MaximumMaxResults }, "Page size; values outside 1-1000 are clamped. Default 100."),
                QueryParameter("skip", new Dictionary<string, object> { ["type"] = "integer", ["default"] = 0, ["minimum"] = 0 }, "Records to skip (offset paging). Ignored when continuationToken is supplied."),
                QueryParameter("continuationToken", StringSchema(), "Opaque token from the previous page's ContinuationToken; continues after that page's last record (keyset paging)."),
                QueryParameter("ordering", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "CreatedAscending", "CreatedDescending", "NameAscending", "NameDescending" }, ["default"] = "CreatedDescending" }, "Sort order (case-insensitive). Ties break on the primary key."),
                QueryParameter("createdAfterUtc", StringSchema("date-time"), "Only records created at or after this ISO 8601 time. Ignored for collections without a creation time (routes, mappings, rewrites, headers)."),
                QueryParameter("createdBeforeUtc", StringSchema("date-time"), "Only records created before this ISO 8601 time."),
                QueryParameter("search", StringSchema(), "Case-insensitive substring match on the collection's searchable fields.")
            };

            switch (querySchema)
            {
                case "OriginEnumerationQuery":
                    parameters.Add(QueryParameter("type", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Http", "Tcp" } }, "Only origins of this type (case-insensitive). Omit for every type."));
                    break;
                case "RouteEnumerationQuery":
                case "RewriteEnumerationQuery":
                    parameters.Add(QueryParameter("endpoint", StringSchema(), "Exact endpoint identifier."));
                    parameters.Add(QueryParameter("method", StringSchema(), "HTTP method (case-insensitive)."));
                    break;
                case "MappingEnumerationQuery":
                    parameters.Add(QueryParameter("endpoint", StringSchema(), "Exact endpoint identifier."));
                    parameters.Add(QueryParameter("origin", StringSchema(), "Exact origin identifier."));
                    break;
                case "UserEnumerationQuery":
                    parameters.Add(QueryParameter("active", new Dictionary<string, object> { ["type"] = "boolean" }, "Only active (true) or inactive (false) users."));
                    break;
                case "CredentialEnumerationQuery":
                    parameters.Add(QueryParameter("user", StringSchema("uuid"), "Owning user GUID."));
                    parameters.Add(QueryParameter("active", new Dictionary<string, object> { ["type"] = "boolean" }, "Only active (true) or inactive (false) credentials."));
                    break;
                case "RequestHistoryEnumerationQuery":
                    parameters.Add(QueryParameter("endpoint", StringSchema(), "Exact endpoint identifier."));
                    parameters.Add(QueryParameter("origin", StringSchema(), "Exact origin identifier."));
                    parameters.Add(QueryParameter("endpointGuid", StringSchema("uuid"), "Endpoint GUID (resolved to its identifier)."));
                    parameters.Add(QueryParameter("originGuid", StringSchema("uuid"), "Origin GUID (resolved to its identifier)."));
                    parameters.Add(QueryParameter("listener", StringSchema(), "Exact identifier of the HTTP listener that received the request."));
                    parameters.Add(QueryParameter("method", StringSchema(), "HTTP method (case-insensitive)."));
                    parameters.Add(QueryParameter("status", StringSchema(), "Status filter: exact codes (200), ranges (403-429), classes (4xx), comparisons (>=200,<300, ANDed into one range), exclusions (!2xx, !404); comma-separated."));
                    parameters.Add(QueryParameter("success", new Dictionary<string, object> { ["type"] = "boolean" }, "false for failed requests, true for successful ones."));
                    parameters.Add(QueryParameter("tags", StringSchema(), "Tag filter: comma-separated key:value terms, all of which must match (tenant:acme,plan:pro); a term without a colon matches the key with any value. At most 8 terms. Values containing a comma need the Tags field of POST /history/enumerate."));
                    break;
                case "ManagementHistoryEnumerationQuery":
                    parameters.Add(QueryParameter("user", StringSchema(), "Exact user name or credential name (case-insensitive), or AdminToken."));
                    parameters.Add(QueryParameter("route", StringSchema(), "Exact route template (/_sb/v1.0/origins/{guid})."));
                    parameters.Add(QueryParameter("method", StringSchema(), "HTTP method (case-insensitive)."));
                    parameters.Add(QueryParameter("status", StringSchema(), "Status filter: exact codes (200), ranges (403-429), classes (4xx), comparisons (>=200,<300, ANDed into one range), exclusions (!2xx, !404); comma-separated."));
                    parameters.Add(QueryParameter("success", new Dictionary<string, object> { ["type"] = "boolean" }, "false for failed requests, true for successful ones."));
                    break;
                case "TcpSessionEnumerationQuery":
                    parameters.Add(QueryParameter("listener", StringSchema(), "Exact TCP listener id (case-insensitive)."));
                    parameters.Add(QueryParameter("tcpEndpoint", StringSchema(), "Exact TCP endpoint identifier."));
                    parameters.Add(QueryParameter("origin", StringSchema(), "Exact origin identifier."));
                    parameters.Add(QueryParameter("clientIp", StringSchema(), "Exact client address."));
                    parameters.Add(QueryParameter("closeReason", StringSchema(), "Comma-separated close reasons (ClientFin, OriginFin, ClientRst, OriginRst, IdleTimeout, LifetimeExceeded, ConnectRefused, ConnectTimeout, DnsError, NoHealthyOrigin, RejectedLimit, RejectedFilter, NoEndpoint, Drained, ShutDown, ProxyProtocolRejected, HandlerClosed, HandlerError)."));
                    parameters.Add(QueryParameter("outcome", StringSchema(), "Comma-separated outcomes (Clean, DialFailure, ResetOrTimeout, Rejected, Drained)."));
                    parameters.Add(QueryParameter("minDurationMs", new Dictionary<string, object> { ["type"] = "number", ["minimum"] = 0 }, "DurationMs at least this."));
                    parameters.Add(QueryParameter("minBytes", new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64", ["minimum"] = 0 }, "BytesFromClient + BytesToClient at least this."));
                    break;
                case "SlowRequestEnumerationQuery":
                    parameters.Add(QueryParameter("instance", StringSchema(), "Exact instance id."));
                    parameters.Add(QueryParameter("listener", StringSchema(), "Exact listener id (case-insensitive)."));
                    parameters.Add(QueryParameter("protocol", StringSchema(), "Comma-separated protocols (Http11, Http2, Http3, WebSocket, Sse, Grpc, Tcp, TcpProxyV2)."));
                    parameters.Add(QueryParameter("endpoint", StringSchema(), "Exact endpoint identifier."));
                    parameters.Add(QueryParameter("tcpEndpoint", StringSchema(), "Exact TCP endpoint identifier."));
                    parameters.Add(QueryParameter("origin", StringSchema(), "Exact origin identifier."));
                    parameters.Add(QueryParameter("statusClass", StringSchema(), "Comma-separated status classes (Success, ClientError, ServerError)."));
                    parameters.Add(QueryParameter("source", StringSchema(), "Comma-separated response sources; HTTP records only."));
                    parameters.Add(QueryParameter("excludeStatus", StringSchema(), "Comma-separated status codes from 400 to 599 to leave out."));
                    break;
                case "TlsCertificateEnumerationQuery":
                    parameters.Add(QueryParameter("issuer", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Acme", "Internal" } }, "Only certificates from this issuer (case-insensitive)."));
                    parameters.Add(QueryParameter("source", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Configured", "OnDemand" } }, "Only configured or only on-demand certificates (case-insensitive)."));
                    break;
                case "TcpActiveSessionEnumerationQuery":
                    parameters.Add(QueryParameter("listener", StringSchema(), "Exact TCP listener id (case-insensitive)."));
                    parameters.Add(QueryParameter("tcpEndpoint", StringSchema(), "Exact TCP endpoint identifier."));
                    parameters.Add(QueryParameter("origin", StringSchema(), "Exact origin identifier."));
                    parameters.Add(QueryParameter("clientIp", StringSchema(), "Exact client address."));
                    break;
            }

            return parameters;
        }

        private static Dictionary<string, object> BuildEnumerationResponses(string schema)
        {
            return new Dictionary<string, object>
            {
                ["200"] = new Dictionary<string, object>
                {
                    ["description"] = "One page of results",
                    ["content"] = new Dictionary<string, object>
                    {
                        ["application/json"] = new Dictionary<string, object>
                        {
                            ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema + "EnumerationResult" }
                        }
                    }
                },
                ["400"] = new Dictionary<string, object> { ["description"] = "A malformed enumeration parameter, body, status filter, or continuation token; the message names the parameter", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
            };
        }

        private Dictionary<string, object> BuildListOperation(string tag, string schema, string summary, string querySchema, string description = null)
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["description"] = description ?? "Enumerate one page. The response is an EnumerationResult envelope; the same query can be sent as a JSON body to POST .../enumerate.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = BuildEnumerationParameters(querySchema),
                ["responses"] = BuildEnumerationResponses(schema)
            };
        }

        private Dictionary<string, object> BuildEnumerateOperation(string tag, string schema, string summary, string querySchema)
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["description"] = "Enumerate one page using a JSON query body (PascalCase, the same members as the GET query string). An empty body uses the defaults.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["requestBody"] = new Dictionary<string, object>
                {
                    ["required"] = false,
                    ["content"] = new Dictionary<string, object>
                    {
                        ["application/json"] = new Dictionary<string, object>
                        {
                            ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + querySchema }
                        }
                    }
                },
                ["responses"] = BuildEnumerationResponses(schema)
            };
        }

        // Schemas for the enumeration query classes and one EnumerationResult envelope per collection type.
        private static void AddEnumerationSchemas(Dictionary<string, object> schemas)
        {
            Dictionary<string, object> baseProps = new Dictionary<string, object>
            {
                ["MaxResults"] = new Dictionary<string, object> { ["type"] = "integer", ["default"] = EnumerationQuery.DefaultMaxResults, ["minimum"] = EnumerationQuery.MinimumMaxResults, ["maximum"] = EnumerationQuery.MaximumMaxResults, ["description"] = "Page size, clamped to 1-1000." },
                ["Skip"] = new Dictionary<string, object> { ["type"] = "integer", ["default"] = 0, ["minimum"] = 0, ["description"] = "Records to skip (offset paging)." },
                ["ContinuationToken"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Opaque token from a previous page (keyset paging)." },
                ["Ordering"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "CreatedAscending", "CreatedDescending", "NameAscending", "NameDescending" }, ["default"] = "CreatedDescending" },
                ["CreatedAfterUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                ["CreatedBeforeUtc"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "date-time", ["nullable"] = true },
                ["Search"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true }
            };

            Dictionary<string, Dictionary<string, object>> typed = new Dictionary<string, Dictionary<string, object>>
            {
                ["EnumerationQuery"] = new Dictionary<string, object>(),
                ["OriginEnumerationQuery"] = new Dictionary<string, object> { ["Type"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Http", "Tcp" }, ["nullable"] = true, ["description"] = "Only origins of this type. Null for every type." } },
                ["RouteEnumerationQuery"] = new Dictionary<string, object> { ["EndpointIdentifier"] = StringSchema(), ["HttpMethod"] = StringSchema() },
                ["MappingEnumerationQuery"] = new Dictionary<string, object> { ["EndpointIdentifier"] = StringSchema(), ["OriginIdentifier"] = StringSchema() },
                ["RewriteEnumerationQuery"] = new Dictionary<string, object> { ["EndpointIdentifier"] = StringSchema(), ["HttpMethod"] = StringSchema() },
                ["UserEnumerationQuery"] = new Dictionary<string, object> { ["Active"] = new Dictionary<string, object> { ["type"] = "boolean", ["nullable"] = true } },
                ["CredentialEnumerationQuery"] = new Dictionary<string, object> { ["UserGUID"] = StringSchema("uuid"), ["Active"] = new Dictionary<string, object> { ["type"] = "boolean", ["nullable"] = true } },
                ["RequestHistoryEnumerationQuery"] = new Dictionary<string, object>
                {
                    ["EndpointIdentifier"] = StringSchema(),
                    ["OriginIdentifier"] = StringSchema(),
                    ["EndpointGUID"] = StringSchema("uuid"),
                    ["OriginGUID"] = StringSchema("uuid"),
                    ["ListenerId"] = StringSchema(),
                    ["HttpMethod"] = StringSchema(),
                    ["StatusFilter"] = StringSchema(),
                    ["Success"] = new Dictionary<string, object> { ["type"] = "boolean", ["nullable"] = true },
                    ["Tags"] = new Dictionary<string, object>
                    {
                        ["type"] = "object",
                        ["nullable"] = true,
                        ["maxProperties"] = 8,
                        ["additionalProperties"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["maxLength"] = 128 },
                        ["description"] = "Only records carrying every tag; a null value matches the key with any value."
                    }
                },
                ["ManagementHistoryEnumerationQuery"] = new Dictionary<string, object>
                {
                    ["Principal"] = StringSchema(),
                    ["RouteTemplate"] = StringSchema(),
                    ["HttpMethod"] = StringSchema(),
                    ["StatusFilter"] = StringSchema(),
                    ["Success"] = new Dictionary<string, object> { ["type"] = "boolean", ["nullable"] = true }
                },
                ["TcpSessionEnumerationQuery"] = new Dictionary<string, object>
                {
                    ["ListenerId"] = StringSchema(),
                    ["TcpEndpointIdentifier"] = StringSchema(),
                    ["OriginIdentifier"] = StringSchema(),
                    ["ClientIp"] = StringSchema(),
                    ["CloseReason"] = StringSchema(),
                    ["Outcome"] = StringSchema(),
                    ["MinDurationMs"] = new Dictionary<string, object> { ["type"] = "number", ["nullable"] = true },
                    ["MinBytes"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64", ["nullable"] = true }
                },
                ["SlowRequestEnumerationQuery"] = new Dictionary<string, object>
                {
                    ["InstanceId"] = StringSchema(),
                    ["ListenerId"] = StringSchema(),
                    ["Protocol"] = StringSchema(),
                    ["EndpointIdentifier"] = StringSchema(),
                    ["TcpEndpointIdentifier"] = StringSchema(),
                    ["OriginIdentifier"] = StringSchema(),
                    ["StatusClass"] = StringSchema(),
                    ["Source"] = StringSchema(),
                    ["ExcludeStatus"] = StringSchema()
                },
                ["TlsCertificateEnumerationQuery"] = new Dictionary<string, object>
                {
                    ["Issuer"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Acme", "Internal" }, ["nullable"] = true, ["description"] = "Only certificates from this issuer. Null for every issuer." },
                    ["Source"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Configured", "OnDemand" }, ["nullable"] = true, ["description"] = "Only configured or only on-demand certificates. Null for both." }
                },
                ["TcpActiveSessionEnumerationQuery"] = new Dictionary<string, object>
                {
                    ["ListenerId"] = StringSchema(),
                    ["TcpEndpointIdentifier"] = StringSchema(),
                    ["OriginIdentifier"] = StringSchema(),
                    ["ClientIp"] = StringSchema()
                }
            };

            foreach (KeyValuePair<string, Dictionary<string, object>> entry in typed)
            {
                Dictionary<string, object> props = new Dictionary<string, object>(baseProps);
                foreach (KeyValuePair<string, object> extra in entry.Value) props[extra.Key] = extra.Value;
                schemas[entry.Key] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = props };
            }

            string[] resultTypes = new string[]
            {
                "OriginServerConfig", "OriginServerHealthStatus", "ApiEndpointConfig", "EndpointRoute", "EndpointOriginMapping",
                "UrlRewrite", "BlockedHeader", "UserMaster", "Credential", "RequestHistory", "ManagementHistoryRecord", "ListenerInfo",
                "TcpEndpointConfig", "TcpEndpointStatus", "TcpSessionRecord", "TcpActiveSession", "SlowRequest", "TlsCertificateRecord"
            };
            foreach (string type in resultTypes)
            {
                schemas[type + "EnumerationResult"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["description"] = "One page of " + type + " records (EnumerationResult).",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Success"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["MaxResults"] = new Dictionary<string, object> { ["type"] = "integer", ["description"] = "Effective page size." },
                        ["Skip"] = new Dictionary<string, object> { ["type"] = "integer" },
                        ["ContinuationToken"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Pass as continuationToken for the next page; null at the end." },
                        ["EndOfResults"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["TotalRecords"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64", ["description"] = "Records matching the filters." },
                        ["RecordsRemaining"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64", ["description"] = "Matching records after this page." },
                        ["TotalMs"] = new Dictionary<string, object> { ["type"] = "number", ["format"] = "double" },
                        ["Objects"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + type } }
                    }
                };
            }
        }

        private Dictionary<string, object> BuildCreateOperation(string tag, string schema, string summary)
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["requestBody"] = new Dictionary<string, object>
                {
                    ["required"] = true,
                    ["content"] = new Dictionary<string, object>
                    {
                        ["application/json"] = new Dictionary<string, object>
                        {
                            ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema }
                        }
                    }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["201"] = new Dictionary<string, object>
                    {
                        ["description"] = "Created successfully",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema }
                            }
                        }
                    },
                    ["400"] = new Dictionary<string, object> { ["description"] = "Bad request", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildGetOperation(string tag, string schema, string summary, string paramName)
        {
            string paramType = paramName == "guid" ? "uuid" : "integer";
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = paramName,
                        ["in"] = "path",
                        ["required"] = true,
                        ["schema"] = paramType == "uuid"
                            ? new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" }
                            : new Dictionary<string, object> { ["type"] = "integer" }
                    }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Successful response",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema }
                            }
                        }
                    },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["404"] = new Dictionary<string, object> { ["description"] = "Not found", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildUpdateOperation(string tag, string schema, string summary, string paramName)
        {
            string paramType = paramName == "guid" ? "uuid" : "integer";
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = paramName,
                        ["in"] = "path",
                        ["required"] = true,
                        ["schema"] = paramType == "uuid"
                            ? new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" }
                            : new Dictionary<string, object> { ["type"] = "integer" }
                    }
                },
                ["requestBody"] = new Dictionary<string, object>
                {
                    ["required"] = true,
                    ["content"] = new Dictionary<string, object>
                    {
                        ["application/json"] = new Dictionary<string, object>
                        {
                            ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema }
                        }
                    }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Updated successfully",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema }
                            }
                        }
                    },
                    ["400"] = new Dictionary<string, object> { ["description"] = "Bad request", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["404"] = new Dictionary<string, object> { ["description"] = "Not found", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildDeleteOperation(string tag, string summary, string paramName)
        {
            string paramType = paramName == "guid" ? "uuid" : "integer";
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = paramName,
                        ["in"] = "path",
                        ["required"] = true,
                        ["schema"] = paramType == "uuid"
                            ? new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" }
                            : new Dictionary<string, object> { ["type"] = "integer" }
                    }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["204"] = new Dictionary<string, object> { ["description"] = "Deleted successfully" },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["404"] = new Dictionary<string, object> { ["description"] = "Not found", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        // Routes, mappings, and rewrites of an endpoint from the configuration file cannot be created, changed, or deleted.
        private static void AddSettingsFileChildResponses(Dictionary<string, object> paths, string collectionPath, string code, string resource, bool hasUpdate)
        {
            string description = code + ": the " + resource + " belongs to an endpoint defined in the configuration file and cannot be changed through the API";
            AddErrorResponse(((Dictionary<string, object>)paths[collectionPath])["post"], "409", description);
            Dictionary<string, object> item = (Dictionary<string, object>)paths[collectionPath + "/{id}"];
            if (hasUpdate) AddErrorResponse(item["put"], "409", description);
            AddErrorResponse(item["delete"], "409", description);
        }

        // The {guid} of a resource whose routes also take the identifier: a string parameter, named in the summaries.
        private static void AcceptIdentifier(Dictionary<string, object> item, string displayName, string description)
        {
            foreach (KeyValuePair<string, object> entry in item)
            {
                Dictionary<string, object> operation = (Dictionary<string, object>)entry.Value;
                operation["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "guid",
                        ["in"] = "path",
                        ["required"] = true,
                        ["description"] = description,
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                    }
                };
                if (entry.Key == "get") operation["summary"] = "Get " + displayName.ToLower() + " by GUID or identifier";
            }
        }

        private static void AddErrorResponse(object operation, string status, string description)
        {
            Dictionary<string, object> responses = (Dictionary<string, object>)((Dictionary<string, object>)operation)["responses"];
            responses[status] = new Dictionary<string, object> { ["description"] = description, ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } };
        }

        private Dictionary<string, object> BuildRegenerateOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "Credentials" },
                ["summary"] = "Regenerate bearer token for credential",
                ["description"] = "Generates a new bearer token for the specified credential. The old token will no longer be valid.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "guid",
                        ["in"] = "path",
                        ["required"] = true,
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" }
                    }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Token regenerated successfully",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/Credential" }
                            }
                        }
                    },
                    ["400"] = new Dictionary<string, object> { ["description"] = "Bad request (e.g., credential is read-only)", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["404"] = new Dictionary<string, object> { ["description"] = "Credential not found", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildHistoryStatsOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "History" },
                ["summary"] = "Get request history statistics",
                ["description"] = "Get aggregate statistics about request history including total requests, failed requests, and success rate.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Successful response",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/HistoryStats" }
                            }
                        }
                    },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildHistoryCleanupOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "History" },
                ["summary"] = "Run history cleanup",
                ["description"] = "Delete old request history records based on the specified number of days.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = new List<object>
                {
                    new Dictionary<string, object> { ["name"] = "days", ["in"] = "query", ["schema"] = new Dictionary<string, object> { ["type"] = "integer" }, ["description"] = "Delete records older than this many days" }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Cleanup completed",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object>
                                {
                                    ["type"] = "object",
                                    ["properties"] = new Dictionary<string, object>
                                    {
                                        ["deletedRecords"] = new Dictionary<string, object> { ["type"] = "integer" }
                                    }
                                }
                            }
                        }
                    },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildHealthOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "System" },
                ["summary"] = "Health check",
                ["description"] = "Get the health status of the Switchboard server.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Server is healthy",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/HealthResponse" }
                            }
                        }
                    },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildOriginHealthGetOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "Origins" },
                ["summary"] = "Get origin server health by GUID or identifier",
                ["description"] = "Get the current health status of a single origin server, including uptime, rolling check history, and last error.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["parameters"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "guid",
                        ["in"] = "path",
                        ["required"] = true,
                        ["description"] = "The origin's GUID or identifier, or an instance's identifier (origin@address, URL-encoded) or GUID.",
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                    }
                },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Successful response",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/OriginServerHealthStatus" }
                            }
                        }
                    },
                    ["400"] = new Dictionary<string, object> { ["description"] = "Bad request (invalid GUID)", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["404"] = new Dictionary<string, object> { ["description"] = "Origin server not found", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        private Dictionary<string, object> BuildMeOperation()
        {
            return new Dictionary<string, object>
            {
                ["tags"] = new List<string> { "System" },
                ["summary"] = "Get current user",
                ["description"] = "Get information about the currently authenticated user based on the bearer token.",
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = new Dictionary<string, object>
                    {
                        ["description"] = "Successful response",
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object>
                            {
                                ["schema"] = new Dictionary<string, object>
                                {
                                    ["type"] = "object",
                                    ["properties"] = new Dictionary<string, object>
                                    {
                                        ["guid"] = new Dictionary<string, object> { ["type"] = "string" },
                                        ["username"] = new Dictionary<string, object> { ["type"] = "string" },
                                        ["email"] = new Dictionary<string, object> { ["type"] = "string" },
                                        ["firstName"] = new Dictionary<string, object> { ["type"] = "string" },
                                        ["lastName"] = new Dictionary<string, object> { ["type"] = "string" },
                                        ["isAdmin"] = new Dictionary<string, object> { ["type"] = "boolean" },
                                        ["isReadOnly"] = new Dictionary<string, object> { ["type"] = "boolean" },
                                        ["active"] = new Dictionary<string, object> { ["type"] = "boolean" }
                                    }
                                }
                            }
                        }
                    },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
        }

        #endregion
    }
}
