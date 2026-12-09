namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the TCP session history routes (v7, F11).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-TcpSessions

        private static readonly List<string> _TcpCloseReasons = new List<string>
        {
            "ClientFin", "OriginFin", "ClientRst", "OriginRst", "IdleTimeout", "LifetimeExceeded", "ConnectRefused", "ConnectTimeout",
            "DnsError", "NoHealthyOrigin", "RejectedLimit", "RejectedFilter", "NoEndpoint", "Drained", "ShutDown", "ProxyProtocolRejected",
            "HandlerClosed", "HandlerError"
        };

        private static readonly List<string> _TcpOutcomes = new List<string> { "Clean", "DialFailure", "ResetOrTimeout", "Rejected", "Drained" };

        private void AddTcpSessionSchemas(Dictionary<string, object> schemas)
        {
            schemas["TcpSessionRecord"] = Obj(new Dictionary<string, object>
            {
                ["Id"] = Prop("integer", "Primary key.", format: "int64"),
                ["ConnectionGUID"] = Prop("string", "Correlation id, also on the connection's open and close log lines.", format: "uuid"),
                ["InstanceId"] = Prop("string", "Instance that relayed the connection.", nullable: true),
                ["ListenerId"] = Prop("string", "TCP listener."),
                ["TcpEndpointIdentifier"] = Prop("string", "TCP endpoint; null for NoEndpoint.", nullable: true),
                ["OriginIdentifier"] = Prop("string", "The origin that served the connection; null when none was reached.", nullable: true),
                ["ClientAddress"] = Prop("string", "Client address; on a listener with AcceptProxyProtocol, the source the load balancer's PROXY header named.", nullable: true),
                ["ClientPort"] = Prop("integer", "Client port.", format: "int32"),
                ["PeerAddress"] = Prop("string", "Address of the load balancer that sent the inbound PROXY header; null when none was read.", nullable: true),
                ["ProxyProtocolReceived"] = Prop("boolean", "A valid inbound PROXY header was read from a trusted peer (AcceptProxyProtocol)."),
                ["OriginAddress"] = Prop("string", "Upstream address; null when no origin was reached.", nullable: true),
                ["OriginPort"] = Prop("integer", "Upstream port; null when no origin was reached.", format: "int32", nullable: true),
                ["ConnectedUtc"] = Prop("string", "Accepted (UTC).", format: "date-time"),
                ["OriginConnectedUtc"] = Prop("string", "Origin connected and PROXY v2 header sent (UTC).", format: "date-time", nullable: true),
                ["ClosedUtc"] = Prop("string", "Both directions closed (UTC).", format: "date-time"),
                ["ConnectLatencyMs"] = Prop("number", "OriginConnectedUtc minus ConnectedUtc, including failed attempts.", format: "double", nullable: true),
                ["DnsMs"] = Prop("number", "Host name lookup of the origin that connected; null without a lookup.", format: "double", nullable: true),
                ["TcpConnectMs"] = Prop("number", "TCP handshake with the origin that connected.", format: "double", nullable: true),
                ["ProxyHeaderMs"] = Prop("number", "Writing the PROXY v2 header; null when none was sent.", format: "double", nullable: true),
                ["ConnectAttempts"] = Prop("integer", "Origins dialed, failed attempts included.", format: "int32"),
                ["DurationMs"] = Prop("number", "ClosedUtc minus ConnectedUtc.", format: "double"),
                ["BytesFromClient"] = Prop("integer", "Bytes relayed from the client to the origin (PROXY header not included).", format: "int64"),
                ["BytesToClient"] = Prop("integer", "Bytes relayed from the origin to the client.", format: "int64"),
                ["CloseReason"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = _TcpCloseReasons, ["description"] = "Why the connection closed." },
                ["Outcome"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = _TcpOutcomes, ["description"] = "Outcome group of the close reason." },
                ["ProxyProtocol"] = Prop("boolean", "A PROXY v2 header was sent to the origin."),
                ["SniHostname"] = Prop("string", "TLS server name when CaptureSni is on and one was read.", nullable: true)
            });

            schemas["TcpActiveSession"] = Obj(new Dictionary<string, object>
            {
                ["ConnectionGUID"] = Prop("string", "Correlation id.", format: "uuid"),
                ["InstanceId"] = Prop("string", "This instance.", nullable: true),
                ["ListenerId"] = Prop("string", "TCP listener."),
                ["TcpEndpointIdentifier"] = Prop("string", "TCP endpoint.", nullable: true),
                ["OriginIdentifier"] = Prop("string", "Origin; null while connecting.", nullable: true),
                ["ClientAddress"] = Prop("string", "Client address; on a listener with AcceptProxyProtocol, the source the load balancer's PROXY header named.", nullable: true),
                ["ClientPort"] = Prop("integer", "Client port.", format: "int32"),
                ["PeerAddress"] = Prop("string", "Address of the load balancer that sent the inbound PROXY header; null when none was read.", nullable: true),
                ["ProxyProtocolReceived"] = Prop("boolean", "A valid inbound PROXY header was read from a trusted peer (AcceptProxyProtocol)."),
                ["OriginAddress"] = Prop("string", "Upstream address; null while connecting.", nullable: true),
                ["OriginPort"] = Prop("integer", "Upstream port; null while connecting.", format: "int32", nullable: true),
                ["ConnectedUtc"] = Prop("string", "Accepted (UTC).", format: "date-time"),
                ["OriginConnectedUtc"] = Prop("string", "Origin connected (UTC).", format: "date-time", nullable: true),
                ["AgeMs"] = Prop("number", "Now minus ConnectedUtc.", format: "double"),
                ["BytesFromClient"] = Prop("integer", "Bytes relayed from the client so far.", format: "int64"),
                ["BytesToClient"] = Prop("integer", "Bytes relayed to the client so far.", format: "int64"),
                ["ProxyProtocol"] = Prop("boolean", "A PROXY v2 header was sent."),
                ["SniHostname"] = Prop("string", "TLS server name, when read.", nullable: true),
                ["Draining"] = Prop("boolean", "The connection is in a drain and closes at its deadline.")
            });

            schemas["TcpSessionStats"] = Obj(new Dictionary<string, object>
            {
                ["totalSessions"] = Prop("integer", "Stored sessions.", format: "int64"),
                ["failedSessions"] = Prop("integer", "Stored sessions whose outcome is DialFailure, ResetOrTimeout, or Rejected.", format: "int64"),
                ["successRate"] = Prop("number", "Percentage (0 to 100, two decimals) of stored sessions that did not fail; 0 without rows.", format: "double"),
                ["activeSessions"] = Prop("integer", "Connections open on this instance.", format: "int32")
            });

            Dictionary<string, object> bucket = Obj(new Dictionary<string, object>
            {
                ["bucketStartUtc"] = Prop("string", "Bucket start (UTC).", format: "date-time"),
                ["total"] = Prop("integer", "Sessions that closed in the bucket.", format: "int64"),
                ["success"] = Prop("integer", "Sessions that did not fail.", format: "int64"),
                ["failure"] = Prop("integer", "Sessions that failed (DialFailure, ResetOrTimeout, Rejected).", format: "int64"),
                ["avgDurationMs"] = Prop("number", "Mean DurationMs; 0 when empty.", format: "double"),
                ["peakActiveConnections"] = Prop("integer", "Most stored sessions open at one instant within the bucket.", format: "int64"),
                ["avgActiveConnections"] = Prop("number", "Session time overlapping the bucket divided by its length.", format: "double"),
                ["bytesIn"] = Prop("integer", "BytesFromClient of sessions that closed in the bucket.", format: "int64"),
                ["bytesOut"] = Prop("integer", "BytesToClient of sessions that closed in the bucket.", format: "int64"),
                ["avgConnectLatencyMs"] = Prop("number", "Mean ConnectLatencyMs of those that reached an origin; 0 when none.", format: "double"),
                ["clean"] = Prop("integer", "Sessions with outcome Clean.", format: "int64"),
                ["dialFailure"] = Prop("integer", "Sessions with outcome DialFailure.", format: "int64"),
                ["resetOrTimeout"] = Prop("integer", "Sessions with outcome ResetOrTimeout.", format: "int64"),
                ["rejected"] = Prop("integer", "Sessions with outcome Rejected.", format: "int64"),
                ["drained"] = Prop("integer", "Sessions with outcome Drained.", format: "int64")
            });

            schemas["TcpSessionTimeSeries"] = Obj(new Dictionary<string, object>
            {
                ["startUtc"] = Prop("string", "Window start (UTC).", format: "date-time"),
                ["endUtc"] = Prop("string", "Window end (UTC).", format: "date-time"),
                ["intervalMinutes"] = Prop("integer", "Bucket width in minutes.", format: "int32"),
                ["buckets"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = bucket }
            });
        }

        private void AddTcpSessionPaths(Dictionary<string, object> paths, string basePath)
        {
            const string tag = "TCP sessions";
            paths[basePath + "/tcp-sessions"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation(tag, "TcpSessionRecord", "List TCP sessions", "TcpSessionEnumerationQuery",
                    "Enumerate closed TCP sessions kept by the TCP history policy. createdAfterUtc/createdBeforeUtc and the Created orderings apply to ClosedUtc; the Name orderings sort by ClientAddress; search matches ClientAddress and SniHostname.")
            };
            paths[basePath + "/tcp-sessions/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation(tag, "TcpSessionRecord", "Enumerate TCP sessions", "TcpSessionEnumerationQuery")
            };
            paths[basePath + "/tcp-sessions/active"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation(tag, "TcpActiveSession", "List open TCP connections", "TcpActiveSessionEnumerationQuery",
                    "Enumerate the TCP connections open on this instance, from memory. createdAfterUtc/createdBeforeUtc and the Created orderings apply to ConnectedUtc; the Name orderings sort by ClientAddress; search matches ClientAddress and SniHostname. A continuation token naming a connection that has closed is 400.")
            };
            paths[basePath + "/tcp-sessions/active/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation(tag, "TcpActiveSession", "Enumerate open TCP connections", "TcpActiveSessionEnumerationQuery")
            };
            paths[basePath + "/tcp-sessions/stats"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get TCP session statistics", "All-time counts of stored sessions (camelCase), plus this instance's open connections.", "TcpSessionStats", null)
            };
            paths[basePath + "/tcp-sessions/timeseries"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get TCP session activity", "Stored sessions bucketed by close time (camelCase, zero-filled, at most 1000 buckets).", "TcpSessionTimeSeries", new List<object>
                {
                    QueryParameter("start", StringSchema("date-time"), "Window start; default 24 hours before end."),
                    QueryParameter("end", StringSchema("date-time"), "Window end; default now."),
                    QueryParameter("intervalMinutes", new Dictionary<string, object> { ["type"] = "integer", ["default"] = 60, ["minimum"] = 1 }, "Bucket width in minutes.")
                })
            };
            paths[basePath + "/tcp-sessions/cleanup"] = new Dictionary<string, object>
            {
                ["post"] = BuildSimpleOperation(tag, "Run TCP session cleanup", "Delete sessions that closed more than days ago (days missing or 0 deletes nothing). Write access. Responds { deletedRecords } (camelCase).", null, new List<object>
                {
                    QueryParameter("days", new Dictionary<string, object> { ["type"] = "integer" }, "Delete sessions older than this many days.")
                })
            };
            paths[basePath + "/tcp-sessions/{id}"] = new Dictionary<string, object>
            {
                ["get"] = BuildGetOperation(tag, "TcpSessionRecord", "Get a TCP session by ConnectionGUID or numeric Id", "id")
            };
        }

        private static Dictionary<string, object> BuildSimpleOperation(string tag, string summary, string description, string responseSchema, List<object> parameters)
        {
            Dictionary<string, object> ok = new Dictionary<string, object> { ["description"] = "Successful response" };
            if (responseSchema != null)
            {
                ok["content"] = new Dictionary<string, object>
                {
                    ["application/json"] = new Dictionary<string, object>
                    {
                        ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + responseSchema }
                    }
                };
            }

            Dictionary<string, object> operation = new Dictionary<string, object>
            {
                ["tags"] = new List<string> { tag },
                ["summary"] = summary,
                ["description"] = description,
                ["security"] = new List<object> { new Dictionary<string, List<string>> { ["bearerAuth"] = new List<string>() } },
                ["responses"] = new Dictionary<string, object>
                {
                    ["200"] = ok,
                    ["400"] = new Dictionary<string, object> { ["description"] = "Bad request", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } },
                    ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized", ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiErrorResponse" } } } }
                }
            };
            if (parameters != null) operation["parameters"] = parameters;
            return operation;
        }

        #endregion
    }
}
