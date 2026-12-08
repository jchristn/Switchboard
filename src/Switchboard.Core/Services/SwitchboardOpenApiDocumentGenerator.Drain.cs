namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the origin drain routes and of origins expanded from DNS.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Drain

        private void AddDrainSchemas(Dictionary<string, object> schemas)
        {
            Dictionary<string, object> drainStatus = Obj(new Dictionary<string, object>
            {
                ["Identifier"] = Prop("string", "Origin identifier, or origin@address for an instance expanded from DNS."),
                ["GUID"] = Prop("string", "GUID derived from the identifier.", format: "uuid"),
                ["Parent"] = Prop("string", "For an instance expanded from DNS, the configured origin it belongs to.", nullable: true),
                ["Address"] = Prop("string", "For an instance expanded from DNS, its address.", nullable: true),
                ["Draining"] = Prop("boolean", "True when the origin takes no new requests: it, its HealthFrom source, or its expanded parent is draining."),
                ["DrainedDirectly"] = Prop("boolean", "True when this origin itself was drained (through the API, or for an instance because its address left DNS)."),
                ["DrainSource"] = Prop("string", "The origin whose drain applies, when it is not this one.", nullable: true),
                ["DrainStartedUtc"] = Prop("string", "When the drain that applies started (UTC).", format: "date-time", nullable: true),
                ["AddressRemoved"] = Prop("boolean", "For an instance, true once its address left DNS; it is removed when idle."),
                ["InFlightRequests"] = Prop("integer", "HTTP requests and WebSocket tunnels in flight on this Switchboard instance to this origin, its instances, and the origins that drain with it.", format: "int64"),
                ["TcpConnections"] = Prop("integer", "Open TCP connections over the same origins. 0 until the TCP proxy reports connections.", format: "int64"),
                ["AffinityPinsUntilUtc"] = Prop("string", "Until when requests already pinned by learned or cookie affinity may still reach the draining origin: DrainStartedUtc plus the largest Affinity.DrainTimeoutMs of the endpoints using it with that affinity. Null when not draining or none.", format: "date-time", nullable: true),
                ["Idle"] = Prop("boolean", "True when InFlightRequests and TcpConnections are both 0 and AffinityPinsUntilUtc is null or has passed."),
                ["Followers"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["maxItems"] = Switchboard.Core.Models.OriginDrainStatus.MaxFollowers,
                    ["description"] = "Origins that drain with this one (HealthFrom followers), in ordinal order, at most 100; FollowerCount is the full count."
                },
                ["FollowerCount"] = Prop("integer", "Number of origins that drain with this one, including any left out of Followers."),
                ["Instances"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["nullable"] = true,
                    ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/OriginDrainStatus" },
                    ["maxItems"] = Switchboard.Core.Models.OriginDrainStatus.MaxInstances,
                    ["description"] = "For an origin expanded from DNS, each instance's state, ordered by identifier, at most 100; InstanceCount is the full count. Null for other origins."
                },
                ["InstanceCount"] = Prop("integer", "For an origin expanded from DNS, the number of instances (up to Connection.MaxAddresses plus instances still draining), including any left out of Instances; 0 for other origins.")
            });
            schemas["OriginDrainStatus"] = drainStatus;

            if (schemas.TryGetValue("OriginServerConfig", out object configSchema)
                && configSchema is Dictionary<string, object> config
                && config.TryGetValue("properties", out object configProps)
                && configProps is Dictionary<string, object> props)
            {
                props["Draining"] = Prop("boolean", "True while the origin is draining. Read-only here: change it with POST /origins/{id}/drain and /undrain; create stores false and update keeps the stored value.", readOnly: true);
                props["DrainStartedUtc"] = Prop("string", "When the current drain started (UTC). Read-only here.", format: "date-time", nullable: true, readOnly: true);
            }

            if (schemas.TryGetValue("OriginServerHealthStatus", out object healthSchema)
                && healthSchema is Dictionary<string, object> health
                && health.TryGetValue("properties", out object healthProps)
                && healthProps is Dictionary<string, object> hprops)
            {
                hprops["Draining"] = Prop("boolean", "True when the origin takes no new requests because a drain applies to it.");
                hprops["DrainStartedUtc"] = Prop("string", "When the drain that applies started (UTC).", format: "date-time", nullable: true);
                hprops["Parent"] = Prop("string", "For an instance expanded from DNS, the configured origin it belongs to.", nullable: true);
                hprops["Address"] = Prop("string", "For an instance expanded from DNS, the address it connects to.", nullable: true);
                hprops["Instances"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["nullable"] = true,
                    ["items"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/OriginServerHealthStatus" },
                    ["maxItems"] = Switchboard.Core.Models.OriginServerHealthStatus.MaxInstances,
                    ["description"] = "For an origin expanded from DNS (Connection.ExpandAddresses), the health of each instance (origin@address), ordered by identifier, at most 100; InstanceCount is the full count. Null for other origins."
                };
                hprops["InstanceCount"] = Prop("integer", "For an origin expanded from DNS, the number of instances, including any left out of Instances; 0 for other origins.");
                hprops["HealthyInstanceCount"] = Prop("integer", "For an origin expanded from DNS, the number of instances that are healthy and still in DNS; 0 for other origins. "
                    + "The origin's other health fields then summarize its instances: IsHealthy while any is healthy, the earliest FirstCheckUtc, the latest LastCheckUtc and transition times, "
                    + "uptime and downtime summed, History merged (most recent 200), and no ConsecutiveSuccesses, ConsecutiveFailures, or LastError.");
            }
        }

        private void AddDrainPaths(Dictionary<string, object> paths, string basePath)
        {
            Dictionary<string, object> idParameter = new Dictionary<string, object>
            {
                ["name"] = "guid",
                ["in"] = "path",
                ["required"] = true,
                ["description"] = "The origin's GUID or identifier, or an instance's identifier (origin@address, URL-encoded) or GUID.",
                ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
            };

            Dictionary<string, object> get = Operation(
                "Origins",
                "Origin drain status",
                "The origin's drain state and the work still in flight on this Switchboard instance (HTTP requests and WebSocket tunnels, and open TCP connections) "
                    + "to the origin, its instances, and the origins that drain with it. A restart script polls this until Idle is true.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Drain status",
                successSchema: "OriginDrainStatus",
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["404"] = "Origin server not found"
                });
            get["parameters"] = new List<object> { idParameter };

            Dictionary<string, object> drain = Operation(
                "Origins",
                "Drain an origin",
                "Stop sending new requests to the origin; requests in flight finish. HealthFrom followers and DNS instances drain with it, and requests pinned by "
                    + "affinity go elsewhere (a Reject pinning rule naming the origin answers 503). Stored, so instances sharing the database apply it on their next "
                    + "configuration reload; an instance expanded from DNS is drained on this Switchboard instance only. Draining a draining origin changes nothing. Admin only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Drain status after the change",
                successSchema: "OriginDrainStatus",
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["403"] = "Read-only credential or not an administrator",
                    ["404"] = "Origin server not found"
                });
            drain["parameters"] = new List<object> { idParameter };

            Dictionary<string, object> undrain = Operation(
                "Origins",
                "Undrain an origin",
                "End the origin's drain so it takes new requests again (subject to health and ejection). An instance whose address left DNS stays draining. Admin only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Drain status after the change",
                successSchema: "OriginDrainStatus",
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["403"] = "Read-only credential or not an administrator",
                    ["404"] = "Origin server not found"
                });
            undrain["parameters"] = new List<object> { idParameter };

            paths[basePath + "/origins/{guid}/drain"] = new Dictionary<string, object>
            {
                ["get"] = get,
                ["post"] = drain
            };
            paths[basePath + "/origins/{guid}/undrain"] = new Dictionary<string, object>
            {
                ["post"] = undrain
            };
        }

        #endregion
    }
}
