namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the response cache routes.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Cache

        private void AddCacheSchemas(Dictionary<string, object> schemas)
        {
            schemas["CachePurgeRequest"] = Obj(new Dictionary<string, object>
            {
                ["EndpointIdentifier"] = Prop("string", "Endpoint whose entries are deleted; omit for every endpoint.", nullable: true),
                ["Path"] = Prop("string", "Exact path and query whose entries are deleted, for example /api/users?page=2. Not with Prefix.", nullable: true),
                ["Prefix"] = Prop("string", "Path prefix whose entries are deleted, for example /api/users. Not with Path.", nullable: true)
            });

            schemas["CacheStats"] = Obj(new Dictionary<string, object>
            {
                ["store"] = Prop("string", "memory, pepperx, or redis."),
                ["entries"] = Prop("integer", "Keys held (entries and their vary records). Absent for PepperX, whose counts include expired objects, and for Redis, whose key count is the whole database's.", nullable: true),
                ["bytes"] = Prop("integer", "Bytes held. Absent for PepperX and Redis.", nullable: true),
                ["hits"] = Prop("integer", "Requests answered from a fresh entry since startup."),
                ["misses"] = Prop("integer", "Requests that found no usable entry since startup."),
                ["revalidations"] = Prop("integer", "Stale entries the origin confirmed with 304 since startup."),
                ["stale"] = Prop("integer", "Requests answered from an expired entry (stale-while-revalidate or stale-if-error) since startup."),
                ["bypasses"] = Prop("integer", "Requests on caching endpoints that did not use the cache (no-store, authenticated, gRPC) since startup."),
                ["stores"] = Prop("integer", "Entries written since startup."),
                ["endpointCount"] = Prop("integer", "Number of endpoints with caching enabled."),
                ["endpoints"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["maxItems"] = ManagementService.MaxCacheEndpointsListed,
                    ["description"] = "Identifiers of the endpoints with caching enabled, in configuration order, at most 100; endpointCount is the full count."
                }
            });
        }

        private void AddCachePaths(Dictionary<string, object> paths, string basePath)
        {
            paths[basePath + "/cache"] = new Dictionary<string, object>
            {
                ["get"] = Operation(
                    "Cache",
                    "Response cache statistics",
                    "The store in use, its size (memory store only), and hit, miss, revalidation, bypass, and store counts since startup.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Statistics",
                    successSchema: "CacheStats",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized",
                        ["404"] = "The response cache is not available"
                    })
            };

            paths[basePath + "/cache/purge"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "Cache",
                    "Purge cached responses",
                    "Deletes cached responses: for one path, for every path under a prefix, for one endpoint, or (with an empty body) everything. "
                        + "Returns the number of keys deleted (entries and their vary records).",
                    secured: true,
                    requestSchema: "CachePurgeRequest",
                    successCode: "200",
                    successDescription: "Purged; the body is { \"deletedKeys\": n }",
                    successSchema: null,
                    errors: new Dictionary<string, string>
                    {
                        ["400"] = "Path and Prefix given together, or an invalid body",
                        ["401"] = "Unauthorized",
                        ["403"] = "Read-only credential",
                        ["404"] = "Endpoint not found, or the response cache is not available",
                        ["503"] = "The cache store could not be reached; nothing (or only part) was purged"
                    })
            };
        }

        #endregion
    }
}
