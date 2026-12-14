namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the TCP endpoint routes (v7).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-TcpEndpoints

        private void AddTcpEndpointSchemas(Dictionary<string, object> schemas)
        {
            schemas["TcpEndpointConfig"] = Obj(new Dictionary<string, object>
            {
                ["Identifier"] = Prop("string", "Unique identifier (1 to 255 characters); the primary key."),
                ["GUID"] = Prop("string", "GUID derived from the identifier.", format: "uuid", readOnly: true),
                ["Name"] = Prop("string", "Display name.", nullable: true),
                ["Listener"] = Prop("string", "Id of the Listeners.Tcp entry the endpoint serves. A TCP listener has at most one TCP endpoint."),
                ["OriginServers"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["description"] = "Identifiers of origins of Type Tcp, in order (1 to 64). An origin expanded from DNS stands for its instances."
                },
                ["LoadBalancing"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = new List<string> { "RoundRobin", "Random", "LeastConnections", "FirstAvailable", "Hash" },
                    ["description"] = "How the origin of a new connection is chosen (once per connection). LeastConnections counts open TCP connections. FirstAvailable takes the first available origin in list order; Hash hashes the client address (weighted rendezvous), so a client keeps its origin while it is available (both 7.4.0). Default RoundRobin."
                },
                ["ConnectTimeoutMs"] = Prop("integer", "Time to connect to one origin before failing over to the next, in milliseconds. Default 5000, minimum 100, maximum 300000.", format: "int32"),
                ["IdleTimeoutMs"] = Prop("integer", "Close a connection with no bytes in either direction for this long, in milliseconds. 0 (default) disables. Maximum 86400000.", format: "int32"),
                ["MaxConnectionLifetimeMs"] = Prop("integer", "Close a connection this long after it opened, in milliseconds. 0 (default) disables. Maximum 604800000.", format: "int64"),
                ["DrainTimeoutMs"] = Prop("integer", "How long open connections may continue after the endpoint is deleted or changed, its origin drains, or its listener stops, in milliseconds. Default 30000, maximum 3600000.", format: "int32"),
                ["IpFilter"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/IpFilterPolicy" },
                ["ProxyProtocol"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = new List<string> { "None", "V2" },
                    ["description"] = "V2 sends the binary PROXY protocol v2 header (client and listener addresses, plus TLV 0xE0 with the listener Id) to the origin before the first relayed byte. Default None."
                },
                ["History"] = new Dictionary<string, object>
                {
                    ["allOf"] = new List<object> { new Dictionary<string, object> { ["$ref"] = "#/components/schemas/HistoryPolicy" } },
                    ["nullable"] = true,
                    ["description"] = "TCP history policy for TCP session history records and the open and close log lines: Enabled false records and logs nothing, SampleRate keeps that fraction of connections (one roll per connection, shared by the record and both lines), AlwaysRecordErrors keeps every connection whose outcome is not Clean. Null (default) inherits Listeners.Tcp[].History, else every connection is recorded and logged."
                },
                ["Handler"] = Prop("string", "Key of the TCP session handler that serves each connection instead of the byte relay (v7.1). Handlers are registered in code by the application that embeds Switchboard (SwitchboardCallbacks.TcpSessionHandlers); configuration only names the key. A key with no registered handler closes every connection at accept (close reason HandlerError) and is reported by /config/validate as the warning HookHandlerNotRegistered. 1 to 64 letters, digits, '_', '-', '.', or ':' (the same rule as the HTTP hook keys in Hooks). Null (default) relays bytes.", nullable: true),
                ["CreatedUtc"] = Prop("string", "Creation time (UTC).", format: "date-time", readOnly: true),
                ["ModifiedUtc"] = Prop("string", "Last change (UTC).", format: "date-time", nullable: true, readOnly: true)
            }, "Identifier", "Listener", "OriginServers");

            schemas["TcpEndpointStatus"] = Obj(new Dictionary<string, object>
            {
                ["Identifier"] = Prop("string", "Endpoint identifier."),
                ["GUID"] = Prop("string", "GUID derived from the identifier.", format: "uuid"),
                ["Name"] = Prop("string", "Display name.", nullable: true),
                ["Listener"] = Prop("string", "Listener the endpoint serves.", nullable: true),
                ["ListenerActive"] = Prop("boolean", "True when this Switchboard instance runs the endpoint's TCP listener."),
                ["ActiveConnections"] = Prop("integer", "Open connections on this instance.", format: "int32"),
                ["DrainingConnections"] = Prop("integer", "Open connections that are draining.", format: "int32")
            });

            if (schemas.TryGetValue("OriginServerHealthStatus", out object healthSchema)
                && healthSchema is Dictionary<string, object> health
                && health.TryGetValue("properties", out object healthProps)
                && healthProps is Dictionary<string, object> hprops)
            {
                hprops["TcpConnections"] = Prop("integer", "Open TCP connections relayed to this origin on this Switchboard instance (for an origin expanded from DNS, the sum over its instances).", format: "int64");
            }
        }

        private void AddTcpEndpointPaths(Dictionary<string, object> paths, string basePath)
        {
            AddCrudPaths(paths, basePath, "/tcp-endpoints", "TCP endpoints", "TcpEndpointConfig", "TCP endpoint", "guid");
            Dictionary<string, object> item = (Dictionary<string, object>)paths[basePath + "/tcp-endpoints/{guid}"];
            AcceptIdentifier(item, "TCP endpoint", "The TCP endpoint's GUID or identifier (URL-encoded).");
            AddErrorResponse(item["put"], "409", "SettingsFileTcpEndpoint: the TCP endpoint is defined in the configuration file and cannot be updated through the API");
            AddErrorResponse(item["delete"], "409", "SettingsFileTcpEndpoint: the TCP endpoint is defined in the configuration file and cannot be deleted through the API");
            paths[basePath + "/tcp-endpoints/status"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation("TCP endpoints", "TcpEndpointStatus", "List TCP endpoint state", "EnumerationQuery",
                    "Enumerate the live state of TCP endpoints on this instance (listener active, open and draining connections). Search matches Identifier, Name, and Listener; the Created orderings sort by Identifier. Administrators only.")
            };
            paths[basePath + "/tcp-endpoints/status/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation("TCP endpoints", "TcpEndpointStatus", "Enumerate TCP endpoint state", "EnumerationQuery")
            };
        }

        #endregion
    }
}
