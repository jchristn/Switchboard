namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models;

    /// <summary>
    /// OpenAPI descriptions of the listener routes (read only) and the instance readiness routes (drain and undrain).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Listeners

        private void AddListenerSchemas(Dictionary<string, object> schemas)
        {
            schemas["ListenerInfo"] = Obj(new Dictionary<string, object>
            {
                ["Id"] = Prop("string", "Listener identifier, unique across HTTP and TCP listeners."),
                ["Type"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = new List<string> { "Http", "Tcp" },
                    ["description"] = "Listeners.Http or Listeners.Tcp."
                },
                ["Address"] = Prop("string", "Bind address as configured: host name of an HTTP listener (* for every address), IP address of a TCP listener."),
                ["Port"] = Prop("integer", "Port, 1 to 65535."),
                ["Tls"] = Prop("boolean", "True when the listener terminates TLS; always false for TCP listeners."),
                ["Bound"] = Prop("boolean", "True when the listener is bound and accepting right now. A TCP listener is bound only when a TCP listener host serves it. A listener renamed since startup reports the running listener it was renamed from."),
                ["RenamedFrom"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["nullable"] = true,
                    ["description"] = "The Id the running listener is bound under when the listener was renamed since startup (PUT /settings with ListenerRenames); null otherwise. "
                        + "The running listener already answers to Id; a restart binds it under Id everywhere (history, telemetry, and analytics report RenamedFrom until then). "
                        + "GET /listeners/{id} also finds the listener by this Id until the restart."
                },
                ["KeepAlive"] = Prop("boolean", "Keep-alive as configured: for an HTTP listener, whether client connections stay open between requests (IO.EnableKeepAlive); for a TCP listener, whether TCP keepalive probes are sent (KeepAlive)."),
                ["EndpointCount"] = Prop("integer", "Endpoints this listener serves. For an HTTP listener: endpoints whose Listeners list names it (or names RenamedFrom), plus endpoints with an empty list."),
                ["Endpoints"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["maxItems"] = ListenerInfo.MaxEndpoints,
                    ["description"] = "Identifiers of the endpoints this listener serves, in configuration order, at most 100; EndpointCount is the full count."
                },
                ["InFlight"] = Prop("integer", "HTTP requests in flight, or open TCP connections."),
                ["History"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["nullable"] = true,
                    ["description"] = "The listener's history default, used by endpoints that set no History policy: request history on an HTTP listener (Listeners.Http[].History), connection log lines on a TCP listener (Listeners.Tcp[].History). Null when not set.",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["Enabled"] = Prop("boolean", "Record requests (HTTP) or write connection log lines (TCP)."),
                        ["SampleRate"] = Prop("number", "Fraction of requests recorded, or of connections logged, 0.0 to 1.0.", format: "double"),
                        ["AlwaysRecordErrors"] = Prop("boolean", "Record 4xx and 5xx responses (HTTP), or log the close line of a connection that ended with a reset (TCP), whatever the sample rate.")
                    }
                },
                ["AcceptProxyProtocol"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["nullable"] = true,
                    ["enum"] = new List<string> { "None", "V2", "V2Optional" },
                    ["description"] = "TCP listener only (null for HTTP): whether it reads a PROXY protocol v2 header from a trusted load balancer in front of it "
                        + "(Listeners.Tcp[].AcceptProxyProtocol), as configured. A saved change applies at the next restart."
                },
                ["Source"] = Prop("string", "Where the listener is defined; always SettingsFile in v7.0 (restart required to change).")
            });

            schemas["ListenerReferences"] = Obj(new Dictionary<string, object>
            {
                ["ListenerId"] = Prop("string", "The listener identifier."),
                ["Endpoints"] = IdentifierList("Database HTTP endpoints whose Listeners list names the listener, in identifier order. A rename updates them. Endpoints with an empty Listeners list name no listener and are not listed."),
                ["TcpEndpoints"] = IdentifierList("Database TCP endpoints whose Listener is the listener, in identifier order. A rename updates them."),
                ["SettingsFileEndpoints"] = IdentifierList("Settings-file HTTP endpoints that name the listener. A rename updates them in the settings file (and their stored copies) in the same save."),
                ["SettingsFileTcpEndpoints"] = IdentifierList("Settings-file TCP endpoints that name the listener. A rename updates them in the settings file (and their stored copies) in the same save."),
                ["RenameConflicts"] = IdentifierList("Why a rename would be refused with 409, each as the code, a colon, and the message: ListenerRenameTcpEndpointConflict (checked when ?to= names the new Id), "
                    + "or ListenerRenameSettingsFileReference (settings-file endpoints name the listener and the instance has no settings file to rename them in). Empty when a rename can be saved.")
            });

            schemas["InstanceStatus"] = Obj(new Dictionary<string, object>
            {
                ["State"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = new List<string> { "Starting", "Ready", "Drained", "ShuttingDown" },
                    ["description"] = "Readiness state. Only Ready answers 200 on /_sb/ready."
                },
                ["Ready"] = Prop("boolean", "True when /_sb/ready answers 200."),
                ["Drained"] = Prop("boolean", "True when drained through POST /instance/drain. Traffic is still served."),
                ["ChangedUtc"] = Prop("string", "When the state last changed (UTC).", format: "date-time")
            });
        }

        private static Dictionary<string, object> IdentifierList(string description)
        {
            return new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                ["description"] = description
            };
        }

        private void AddListenerPaths(Dictionary<string, object> paths, string basePath)
        {
            paths[basePath + "/listeners"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation("Listeners", "ListenerInfo", "List listeners", "EnumerationQuery",
                    "Enumerate the configured HTTP and TCP listeners with their runtime state (bound, in flight) and the endpoints they serve. "
                        + "Listeners come from the settings file and are read only. They have no creation time or name: every ordering sorts by Id "
                        + "(ascending for CreatedAscending and NameAscending, descending otherwise), and createdAfterUtc and createdBeforeUtc are ignored. "
                        + "Search matches Id, Address, and Type.")
            };
            paths[basePath + "/listeners/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation("Listeners", "ListenerInfo", "Enumerate listeners", "EnumerationQuery")
            };

            Dictionary<string, object> getListener = Operation(
                "Listeners",
                "Get a listener by ID",
                "One configured listener with its runtime state. The identifier is compared without regard to case.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "The listener",
                successSchema: "ListenerInfo",
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["404"] = "Listener not found"
                });
            getListener["parameters"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["name"] = "id",
                    ["in"] = "path",
                    ["required"] = true,
                    ["schema"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["description"] = "Listener identifier (Listeners.Http[].Id or Listeners.Tcp[].Id)."
                }
            };
            paths[basePath + "/listeners/{id}"] = new Dictionary<string, object> { ["get"] = getListener };

            Dictionary<string, object> getReferences = Operation(
                "Listeners",
                "Stored references to a listener",
                "The endpoints and TCP endpoints that name the listener: what renaming it changes (database and settings-file ones alike), and in RenameConflicts "
                    + "why a rename would be refused. A rename is sent with PUT /settings: the new Listeners plus ListenerRenames, a list of { From, To }. The stored "
                    + "references change in one transaction with the settings change, the settings file's own endpoints in the same write, and the response lists "
                    + "them in listenerRenames.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "The references",
                successSchema: "ListenerReferences",
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["404"] = "Listener not found"
                });
            getReferences["parameters"] = new List<object>
            {
                ((List<object>)getListener["parameters"])[0],
                new Dictionary<string, object>
                {
                    ["name"] = "to",
                    ["in"] = "query",
                    ["required"] = false,
                    ["schema"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["description"] = "The new Id of a planned rename, so RenameConflicts also covers what depends on it (a TCP endpoint already naming it)."
                }
            };
            paths[basePath + "/listeners/{id}/references"] = new Dictionary<string, object> { ["get"] = getReferences };

            paths[basePath + "/instance"] = new Dictionary<string, object>
            {
                ["get"] = Operation(
                    "Instance",
                    "Instance readiness",
                    "This instance's readiness state, as reported on /_sb/ready on every listener.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Status",
                    successSchema: "InstanceStatus",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized",
                        ["409"] = "Readiness is not available (management API not hosted by a daemon)"
                    })
            };
            paths[basePath + "/instance/drain"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Instance",
                    "Drain this instance",
                    "Report not ready (503) on /_sb/ready so load balancers stop sending new traffic, while every listener keeps serving. "
                        + "Use it before maintenance or for an active and standby switchover. Not persisted: a restart is ready again.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Drained; the body is the new status",
                    successSchema: "InstanceStatus",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized",
                        ["403"] = "Read-only credential",
                        ["409"] = "The instance is shutting down, or readiness is not available"
                    })
            };
            paths[basePath + "/instance/undrain"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Instance",
                    "Undrain this instance",
                    "Undo POST /instance/drain: /_sb/ready answers 200 again.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Undrained; the body is the new status",
                    successSchema: "InstanceStatus",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized",
                        ["403"] = "Read-only credential",
                        ["409"] = "The instance is shutting down, or readiness is not available"
                    })
            };
        }

        #endregion
    }
}
