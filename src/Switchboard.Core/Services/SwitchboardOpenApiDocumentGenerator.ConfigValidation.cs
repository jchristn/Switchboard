namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI description of the configuration validation route.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-ConfigValidation

        private void AddConfigValidationSchemas(Dictionary<string, object> schemas)
        {
            schemas["ConfigValidationIssue"] = Obj(new Dictionary<string, object>
            {
                ["code"] = Prop("string", "Error or warning code, for example OriginNotFound or EndpointListenersNotFound."),
                ["message"] = Prop("string", "What is wrong."),
                ["endpoint"] = Prop("string", "Endpoint or TCP endpoint the issue is about, when there is one.", nullable: true),
                ["origin"] = Prop("string", "Origin the issue is about, when there is one.", nullable: true),
                ["listener"] = Prop("string", "Listener the issue is about, when there is one.", nullable: true),
                ["field"] = Prop("string", "Setting the issue is about, when there is one.", nullable: true),
                ["pattern"] = Prop("string", "Route pattern (InvalidRoutePattern), or the documented pattern (OpenApiRouteNotFound, 7.4.1).", nullable: true),
                ["method"] = Prop("string", "Documented HTTP method (OpenApiRouteNotFound, 7.4.1).", nullable: true),
                ["reference"] = Prop("string", "The $ref that names no schema (OpenApiSchemaNotFound, 7.4.1).", nullable: true),
                ["address"] = Prop("string", "Shared hostname:port (DuplicateOriginAddress).", nullable: true),
                ["originCount"] = Prop("integer", "Number of origins sharing the address (DuplicateOriginAddress).", nullable: true),
                ["timeoutMs"] = Prop("integer", "The origin's HealthCheckRules.TimeoutMs (HealthCheckTimeoutExceedsInterval, 7.2.0).", nullable: true),
                ["intervalMs"] = Prop("integer", "The origin's HealthCheckIntervalMs (HealthCheckTimeoutExceedsInterval, 7.2.0).", nullable: true),
                ["origins"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["maxItems"] = ManagementService.MaxValidationIssueOrigins,
                    ["description"] = "Origins sharing the address (DuplicateOriginAddress), at most 100; originCount is the full count."
                }
            });

            Dictionary<string, object> issueList(string description) => new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ConfigValidationIssue" },
                ["maxItems"] = ManagementService.MaxValidationIssues,
                ["description"] = description
            };

            Dictionary<string, object> listOf(string schema, string description) => new Dictionary<string, object>
            {
                ["type"] = "array",
                ["nullable"] = true,
                ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema },
                ["description"] = description
            };

            schemas["ConfigValidationRequest"] = Obj(new Dictionary<string, object>
            {
                ["Endpoints"] = listOf("ApiEndpointConfig", "Proposed endpoints."),
                ["Origins"] = listOf("OriginServerConfig", "Proposed origins."),
                ["Routes"] = listOf("EndpointRoute", "Proposed routes."),
                ["Mappings"] = listOf("EndpointOriginMapping", "Proposed endpoint-to-origin mappings."),
                ["TcpEndpoints"] = listOf("TcpEndpointConfig", "Proposed TCP endpoints.")
            });
            ((Dictionary<string, object>)schemas["ConfigValidationRequest"])["description"] =
                "A proposed configuration (PascalCase, like the resource routes). When no list is present, the stored configuration is validated; "
                    + "a list left out is validated as empty.";

            schemas["ConfigValidationResult"] = Obj(new Dictionary<string, object>
            {
                ["valid"] = Prop("boolean", "True when there are no errors (warnings do not count)."),
                ["errorCount"] = Prop("integer", "Number of errors found, including any left out of errors."),
                ["warningCount"] = Prop("integer", "Number of warnings found, including any left out of warnings."),
                ["truncated"] = Prop("boolean", "True when errors or warnings holds fewer entries than were found."),
                ["errors"] = issueList("Errors, at most 1000; errorCount is the full count."),
                ["warnings"] = issueList("Warnings, at most 1000; warningCount is the full count.")
            });
        }

        private void AddConfigValidationPaths(Dictionary<string, object> paths, string basePath)
        {
            Dictionary<string, object> validate = Operation(
                    "System",
                    "Validate the configuration",
                    "Validates the stored configuration, or a proposed one in the body "
                        + "({ \"Endpoints\": [...], \"Origins\": [...], \"Routes\": [...], \"Mappings\": [...], \"TcpEndpoints\": [...] }, PascalCase: "
                        + "other spellings are ignored and the stored configuration is validated instead). "
                        + "The response is camelCase. errors and warnings each hold at most 1000 entries; errorCount and warningCount are the full counts and "
                        + "truncated is true when either list was cut.",
                    secured: true,
                    requestSchema: "ConfigValidationRequest",
                    successCode: "200",
                    successDescription: "Validation result",
                    successSchema: "ConfigValidationResult",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized"
                    });

            // The body is optional: an empty body validates the stored configuration.
            if (validate["requestBody"] is Dictionary<string, object> requestBody) requestBody["required"] = false;
            paths[basePath + "/config/validate"] = new Dictionary<string, object> { ["post"] = validate };
        }

        #endregion
    }
}
