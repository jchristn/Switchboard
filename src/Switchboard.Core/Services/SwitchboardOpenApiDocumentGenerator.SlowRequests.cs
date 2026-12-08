namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the slow request routes (v7, F8).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-SlowRequests

        private void AddSlowRequestSchemas(Dictionary<string, object> schemas)
        {
            List<string> versions = new List<string> { "Http11", "Http2", "Http3" };
            schemas["SlowRequest"] = Obj(new Dictionary<string, object>
            {
                ["Id"] = Prop("string", "Primary key.", format: "uuid"),
                ["InstanceId"] = Prop("string", "Instance that served it."),
                ["CreatedUtc"] = Prop("string", "Start: request headers parsed, or connection accepted (UTC).", format: "date-time"),
                ["ListenerId"] = Prop("string", "Listener."),
                ["Protocol"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Http11", "Http2", "Http3", "WebSocket", "Sse", "Grpc", "Tcp", "TcpProxyV2" }, ["description"] = "Protocol." },
                ["ClientHttpVersion"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = versions, ["nullable"] = true, ["description"] = "Client HTTP version; null for TCP." },
                ["EndpointIdentifier"] = Prop("string", "HTTP endpoint; null for TCP and when none matched.", nullable: true),
                ["TcpEndpointIdentifier"] = Prop("string", "TCP endpoint; null for HTTP.", nullable: true),
                ["OriginIdentifier"] = Prop("string", "Origin (a DNS instance rolls up to its origin); null when none was reached.", nullable: true),
                ["OriginProtocol"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = versions, ["nullable"] = true, ["description"] = "Origin protocol; null for TCP and when no origin was reached." },
                ["HttpMethod"] = Prop("string", "HTTP method; null for TCP.", nullable: true),
                ["Path"] = Prop("string", "Path without the query string; null for TCP.", nullable: true),
                ["StatusCode"] = Prop("integer", "Status sent to the client; null for TCP.", format: "int32", nullable: true),
                ["StatusClass"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "Success", "ClientError", "ServerError" }, ["description"] = "Status class." },
                ["Source"] = new Dictionary<string, object> { ["type"] = "string", ["nullable"] = true, ["description"] = "Response source; null for TCP." },
                ["GrpcStatus"] = Prop("string", "gRPC status name for gRPC calls.", nullable: true),
                ["CloseReason"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = _TcpCloseReasons, ["nullable"] = true, ["description"] = "TCP close reason; null for HTTP." },
                ["Outcome"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = _TcpOutcomes, ["nullable"] = true, ["description"] = "TCP outcome; null for HTTP." },
                ["TtfbMs"] = Prop("number", "Time to first byte (TCP: accept to origin connected).", format: "double", nullable: true),
                ["OriginMs"] = Prop("number", "Origin time; null when no origin was reached.", format: "double", nullable: true),
                ["TotalMs"] = Prop("number", "Total time (TCP: session duration).", format: "double", nullable: true),
                ["BytesIn"] = Prop("integer", "Request body bytes (TCP: client to origin).", format: "int64"),
                ["BytesOut"] = Prop("integer", "Response body bytes (TCP: origin to client).", format: "int64"),
                ["ClientIp"] = Prop("string", "Client address; null while Analytics.CaptureClients is off.", nullable: true),
                ["RequestId"] = Prop("string", "The request's x-sb-request-id; null for TCP.", format: "uuid", nullable: true),
                ["ConnectionGUID"] = Prop("string", "The TCP connection's id; null for HTTP.", format: "uuid", nullable: true)
            });
        }

        private void AddSlowRequestPaths(Dictionary<string, object> paths, string basePath)
        {
            const string tag = "Analytics";
            paths[basePath + "/analytics/slow-requests"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation(tag, "SlowRequest", "List slow requests", "SlowRequestEnumerationQuery",
                    "Enumerate slow HTTP requests (total time at least Analytics.SlowRequestThresholdMs) and slow TCP connections (time to origin connected at least the threshold), at most Analytics.SlowRequestMaxPerMinute per instance and minute, kept Analytics.SlowRequestRetentionDays. createdAfterUtc/createdBeforeUtc and the Created orderings apply to CreatedUtc (default newest first); the Name orderings sort by TotalMs (NameDescending is slowest first); search matches Path and EndpointIdentifier.")
            };
            paths[basePath + "/analytics/slow-requests/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation(tag, "SlowRequest", "Enumerate slow requests", "SlowRequestEnumerationQuery")
            };
        }

        #endregion
    }
}
