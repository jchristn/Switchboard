namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;

    /// <summary>
    /// OpenAPI descriptions of the request history time series, settings, and restart routes.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-System

        private void AddSystemSchemas(Dictionary<string, object> schemas)
        {
            Dictionary<string, object> bucket = Obj(new Dictionary<string, object>
            {
                ["bucketStartUtc"] = Prop("string", "Bucket start (UTC).", format: "date-time"),
                ["total"] = Prop("integer", "Requests in the bucket.", format: "int64"),
                ["success"] = Prop("integer", "Requests with a status below 400.", format: "int64"),
                ["failure"] = Prop("integer", "Requests with a status of 400 or more.", format: "int64"),
                ["avgDurationMs"] = Prop("number", "Mean duration in milliseconds; 0 when the bucket is empty.", format: "double")
            });

            schemas["HistoryTimeSeries"] = Obj(new Dictionary<string, object>
            {
                ["startUtc"] = Prop("string", "Window start (UTC).", format: "date-time"),
                ["endUtc"] = Prop("string", "Window end (UTC).", format: "date-time"),
                ["intervalMinutes"] = Prop("integer", "Bucket width in minutes.", format: "int32"),
                ["buckets"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = bucket, ["maxItems"] = 1000 }
            });

            Dictionary<string, object> section = new Dictionary<string, object> { ["type"] = "object" };
            Dictionary<string, object> settingsProps = new Dictionary<string, object>();
            foreach (string name in SettingsSections)
                settingsProps[name] = new Dictionary<string, object>(section) { ["description"] = "The " + name + " section of the settings file (PascalCase)." };
            settingsProps["Webserver"] = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["nullable"] = true,
                ["description"] = "Deprecated: read as the management listener's bind settings. Null unless the settings file has one."
            };
            settingsProps["ErrorResponses"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ErrorResponseTemplate" },
                ["maxItems"] = 200,
                ["description"] = "Templated bodies for errors Switchboard generates, at most one per status code."
            };
            settingsProps["RequestHistory"] = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["description"] = "The RequestHistory section of the settings file (PascalCase). Redaction (7.4.0) is replaced only when the body's RequestHistory includes it.",
                ["properties"] = new Dictionary<string, object>
                {
                    ["Redaction"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/RequestHistoryRedactionSettings" }
                },
                ["additionalProperties"] = true
            };
            schemas["RequestHistoryRedactionSettings"] = Obj(new Dictionary<string, object>
            {
                ["Rules"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/RedactionRule" },
                    ["maxItems"] = HistoryRedactor.MaxRules,
                    ["description"] = "Rules applied in order to every request history record, the slow request list, gateway log lines, and web server spans; an endpoint's or listener's History.Redaction adds rules after these or replaces them."
                },
                ["HashKey"] = Prop("string", "HMAC-SHA256 key for Hash rules, at least 16 characters; masked as ******** in responses, and a masked value keeps the stored key. Null derives a key from Management.SecretEncryptionKey.", nullable: true)
            });
            settingsProps["AffinityCookieSecret"] = Prop("string", "Secret for signed affinity cookies; masked as ******** in responses.", nullable: true);
            settingsProps["restartRequiredSettings"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                ["readOnly"] = true,
                ["description"] = "Dotted setting paths that only take effect after a restart (camelCase name)."
            };
            settingsProps["runtimeEditableSettings"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                ["readOnly"] = true,
                ["description"] = "Dotted setting paths that apply immediately (camelCase name)."
            };

            settingsProps["ListenerRenames"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["writeOnly"] = true,
                ["items"] = Obj(new Dictionary<string, object>
                {
                    ["From"] = Prop("string", "The listener's current Id."),
                    ["To"] = Prop("string", "Its new Id, as listed in the body's Listeners (same type).")
                }),
                ["description"] = "PUT only, with Listeners: which listeners in the body are renamed ones. Every stored reference to From (HTTP endpoints' Listeners, "
                    + "TCP endpoints' Listener) is changed to To in one transaction with the settings change."
            };
            settingsProps["listenerRenames"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["readOnly"] = true,
                ["items"] = Obj(new Dictionary<string, object>
                {
                    ["From"] = Prop("string", "The listener's previous Id."),
                    ["To"] = Prop("string", "Its new Id."),
                    ["EndpointsUpdated"] = Prop("integer", "HTTP endpoints whose Listeners list was updated.", format: "int32"),
                    ["TcpEndpointsUpdated"] = Prop("integer", "TCP endpoints whose Listener was updated.", format: "int32"),
                    ["Endpoints"] = IdentifierList("Identifiers of the HTTP endpoints updated."),
                    ["TcpEndpoints"] = IdentifierList("Identifiers of the TCP endpoints updated.")
                }),
                ["description"] = "PUT response only, when the body had ListenerRenames: what each rename updated."
            };

            Dictionary<string, object> settings = Obj(settingsProps);
            settings["description"] = "The server configuration with secrets masked as ********. Endpoints, Origins, BlockedHeaders, and TcpEndpoints are left out; "
                + "read them from /endpoints, /origins, /headers, and /tcp-endpoints. Each section's fields are listed in REST_API.md (Get Settings) and README.md (Configuration).";
            settings["additionalProperties"] = true;
            schemas["SettingsResponse"] = settings;

            schemas["RestartResponse"] = Obj(new Dictionary<string, object>
            {
                ["status"] = Prop("string", "Always restarting."),
                ["message"] = Prop("string", "What happens next.")
            });
        }

        private void AddSystemPaths(Dictionary<string, object> paths, string basePath)
        {
            paths[basePath + "/history/timeseries"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation("History", "Get request activity over time",
                    "Request history in fixed-width, zero-filled buckets (camelCase), used by the dashboard's activity chart. "
                        + "The window defaults to the 24 hours before now and the interval to 60 minutes; a window and interval that would produce more than 1000 buckets is 400.",
                    "HistoryTimeSeries",
                    new List<object>
                    {
                        QueryParameter("start", StringSchema("date-time"), "Window start (inclusive). Default: end minus 24 hours."),
                        QueryParameter("end", StringSchema("date-time"), "Window end (exclusive). Default: now."),
                        QueryParameter("intervalMinutes", new Dictionary<string, object> { ["type"] = "integer", ["default"] = 60, ["minimum"] = 1 }, "Bucket width in minutes.")
                    })
            };

            Dictionary<string, object> get = Operation(
                "Settings",
                "Get settings",
                "The full server configuration with secrets masked, plus the restartRequiredSettings and runtimeEditableSettings metadata arrays. "
                    + "Endpoints, Origins, BlockedHeaders, and TcpEndpoints are not included; enumerate them through their own routes.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "The settings",
                successSchema: "SettingsResponse",
                errors: new Dictionary<string, string>
                {
                    ["400"] = "Global settings are not available in this deployment",
                    ["401"] = "Unauthorized"
                });

            Dictionary<string, object> put = Operation(
                "Settings",
                "Update settings",
                "Replace the configuration sections in the body and save the settings file. Runtime-editable fields apply at once; the rest (for example Listeners and the "
                    + "Management bind settings) take effect at the next restart. A masked secret (********) keeps its stored value. BlockedHeaders, Listeners, Webserver, Shutdown, "
                    + "ManagementHistory, and Analytics are replaced only when the body includes them. Invalid listener settings are 400 with one Context entry per issue "
                    + "({ code, message, listener, field }). A listener rename is sent as ListenerRenames ({ From, To } per renamed listener); the stored endpoint and TCP "
                    + "endpoint references follow in one transaction, the references in the settings file's own endpoints and TCP endpoints in the same write, "
                    + "and the response lists them in listenerRenames. The settings file's Origins, Endpoints, TcpEndpoints, and BlockedHeaders are written back as the "
                    + "file has them (resources created through the API stay in the database). The running listener answers to its "
                    + "new Id at once (and binds under it at the next restart), so the renamed endpoints keep being served. Needs write access.",
                secured: true,
                requestSchema: "SettingsResponse",
                successCode: "200",
                successDescription: "The settings after the update",
                successSchema: "SettingsResponse",
                errors: new Dictionary<string, string>
                {
                    ["400"] = "Invalid request body or invalid settings",
                    ["401"] = "Unauthorized",
                    ["403"] = "Read-only credential",
                    ["409"] = "Conflict: a listener rename onto an Id another TCP endpoint already names (ListenerRenameTcpEndpointConflict), or one that "
                        + "settings-file endpoints depend on when the instance has no settings file to rename them in (ListenerRenameSettingsFileReference); "
                        + "or SettingsFileDisabled: the instance runs embedded with no settings file, so nothing is changed"
                });

            paths[basePath + "/settings"] = new Dictionary<string, object>
            {
                ["get"] = get,
                ["put"] = put
            };

            Dictionary<string, object> restart = Operation(
                "System",
                "Restart the server",
                "Answer 202, then shut down gracefully and exit so a supervisor (for example Docker's restart: unless-stopped) starts the process again. Needs write access.",
                secured: true,
                requestSchema: null,
                successCode: "202",
                successDescription: "The restart has started",
                successSchema: "RestartResponse",
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["403"] = "Read-only credential"
                });
            paths[basePath + "/system/restart"] = new Dictionary<string, object> { ["post"] = restart };
        }

        private static readonly string[] SettingsSections = new string[]
        {
            "Logging", "Listeners", "Shutdown", "OpenApi", "Database", "Management", "RequestHistory", "TcpSessionHistory", "Analytics",
            "ManagementHistory", "Telemetry", "Forwarding", "Cors", "ResponseCache", "Acme", "SharedState"
        };

        #endregion
    }
}
