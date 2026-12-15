namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Scripting;
    using Switchboard.Core.Settings;

    /// <summary>
    /// OpenAPI description of the script status route (7.5.0, <c>Scripting</c>).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Scripts

        private void AddScriptSchemas(Dictionary<string, object> schemas)
        {
            Dictionary<string, object> enumProp(string description, params string[] values)
            {
                Dictionary<string, object> p = Prop("string", description);
                p["enum"] = new List<string>(values);
                return p;
            }

            Dictionary<string, object> listOf(string schema, string description) => new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema },
                ["description"] = description
            };

            schemas["ScriptLanguageStatus"] = Obj(new Dictionary<string, object>
            {
                ["Language"] = enumProp("Language.", Enum.GetNames<ScriptLanguageEnum>()),
                ["Version"] = Prop("string", "Version of the interpreter. Null until it has started.", nullable: true),
                ["WorkerCount"] = Prop("integer", "Interpreter processes, which is how many scripts of this language run at the same time.", format: "int32"),
                ["Error"] = Prop("string", "Why the interpreter could not be started.", nullable: true)
            });

            schemas["ScriptStatus"] = Obj(new Dictionary<string, object>
            {
                ["Name"] = Prop("string", "Name endpoints use in Hooks.DecisionHandler."),
                ["Language"] = enumProp("Language.", Enum.GetNames<ScriptLanguageEnum>()),
                ["File"] = Prop("string", "Script file, relative to the script directory of its language."),
                ["OnRequest"] = Prop("boolean", "True when the script runs for requests."),
                ["OnResponse"] = enumProp("What the script sees of responses.", "None", "HeadersOnly", "Buffered"),
                ["OnFailure"] = enumProp("What happens to a request when the script fails: Reject answers 500, Continue goes on without the script.", Enum.GetNames<ScriptFailureEnum>()),
                ["State"] = enumProp("NotLoaded, Ready (it loaded and its last call did not fail), or Failed.", Enum.GetNames<ScriptStateEnum>()),
                ["Invocations"] = Prop("integer", "Calls since the server started.", format: "int64"),
                ["Failures"] = Prop("integer", "Calls that failed since the server started.", format: "int64"),
                ["LastError"] = Prop("string", "Short description of the last failure. The server log has the details.", nullable: true),
                ["LastErrorUtc"] = Prop("string", "When the last failure happened (UTC).", nullable: true, format: "date-time")
            });

            schemas["ScriptingStatus"] = Obj(new Dictionary<string, object>
            {
                ["Available"] = Prop("boolean", "True when this instance runs scripts."),
                ["Languages"] = listOf("ScriptLanguageStatus", "The interpreters in use."),
                ["Scripts"] = listOf("ScriptStatus", "The configured scripts.")
            });
        }

        private void AddScriptPaths(Dictionary<string, object> paths, string basePath)
        {
            paths[basePath + "/scripts"] = new Dictionary<string, object>
            {
                ["get"] = Operation(
                    "Scripts",
                    "Script status",
                    "The interpreters and scripts of this instance, with their state, call and failure counts, and last failure. Scripts are configured in the settings file only (Scripting).",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Status",
                    successSchema: "ScriptingStatus",
                    errors: new Dictionary<string, string> { ["401"] = "Unauthorized" })
            };
        }

        #endregion
    }
}
