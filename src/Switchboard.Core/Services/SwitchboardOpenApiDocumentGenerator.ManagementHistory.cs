namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the management API history routes.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-ManagementHistory

        private void AddManagementHistorySchemas(Dictionary<string, object> schemas)
        {
            schemas["ManagementHistoryRecord"] = Obj(new Dictionary<string, object>
            {
                ["Id"] = Prop("integer", "Primary key.", format: "int64"),
                ["GUID"] = Prop("string", "Stable identifier; GET /management-history/{id} accepts either.", format: "uuid"),
                ["TimestampUtc"] = Prop("string", "When the request arrived (UTC).", format: "date-time"),
                ["InstanceId"] = Prop("string", "Instance that served the request.", nullable: true),
                ["HttpMethod"] = Prop("string", "HTTP method, upper case."),
                ["RouteTemplate"] = Prop("string", "The registered route with its parameters (for example /_sb/v1.0/origins/{guid}); (unmatched) when no route matched."),
                ["RequestPath"] = Prop("string", "Request path, without the query string."),
                ["StatusCode"] = Prop("integer", "HTTP status code returned."),
                ["Success"] = Prop("boolean", "True when the status code is below 400."),
                ["DurationMs"] = Prop("number", "Request received to response sent, in milliseconds.", format: "double"),
                ["Principal"] = Prop("string", "The user name of a session, the credential name of a credential, AdminToken for the static admin token, null when unauthenticated.", nullable: true),
                ["AuthMethod"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = new List<string> { "Session", "Credential", "AdminToken", "None" },
                    ["description"] = "How the caller authenticated."
                },
                ["ClientIp"] = Prop("string", "Client address.", nullable: true),
                ["RequestBodySize"] = Prop("integer", "Request body size in bytes.", format: "int64"),
                ["RequestBody"] = Prop("string", "Only with ManagementHistory.CaptureWriteRequestBodies: the JSON body of a POST, PUT, or DELETE request with secrets masked as ********. Never stored for sign-in, password, and credential routes.", nullable: true)
            });

            schemas["ManagementHistoryStats"] = Obj(new Dictionary<string, object>
            {
                ["totalRequests"] = Prop("integer", "Calls recorded.", format: "int64"),
                ["failedRequests"] = Prop("integer", "Calls with a status of 400 or more.", format: "int64"),
                ["successRate"] = Prop("number", "Successful calls as a percentage (0 to 100), rounded to two decimals; 0 when there are none.", format: "double")
            });

            schemas["ManagementHistoryTimeSeries"] = Obj(new Dictionary<string, object>
            {
                ["startUtc"] = Prop("string", "Window start (UTC).", format: "date-time"),
                ["endUtc"] = Prop("string", "Window end (UTC).", format: "date-time"),
                ["intervalMinutes"] = Prop("integer", "Bucket width in minutes.", format: "int32"),
                ["distinctPrincipals"] = Prop("integer", "Distinct non-null principals in the window.", format: "int64"),
                ["buckets"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["maxItems"] = 1000,
                    ["items"] = Obj(new Dictionary<string, object>
                    {
                        ["bucketStartUtc"] = Prop("string", "Bucket start (UTC).", format: "date-time"),
                        ["total"] = Prop("integer", "Calls in the bucket.", format: "int64"),
                        ["success"] = Prop("integer", "Calls with a status below 400.", format: "int64"),
                        ["failure"] = Prop("integer", "Calls with a status of 400 or more.", format: "int64"),
                        ["avgDurationMs"] = Prop("number", "Mean duration in milliseconds; 0 when the bucket is empty.", format: "double")
                    })
                }
            });

            schemas["ManagementHistoryBreakdown"] = Obj(new Dictionary<string, object>
            {
                ["startUtc"] = Prop("string", "Window start (UTC).", format: "date-time"),
                ["endUtc"] = Prop("string", "Window end (UTC).", format: "date-time"),
                ["groupBy"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "routeGroup", "route", "principal" } },
                ["totalRequests"] = Prop("integer", "Calls in the window.", format: "int64"),
                ["failedRequests"] = Prop("integer", "Calls in the window with a status of 400 or more.", format: "int64"),
                ["distinctPrincipals"] = Prop("integer", "Distinct non-null principals in the window.", format: "int64"),
                ["rows"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = Obj(new Dictionary<string, object>
                    {
                        ["key"] = Prop("string", "The route group, route template, or principal; (other) for the rows past top, (unmatched) and (none) as described for the route."),
                        ["total"] = Prop("integer", "Calls.", format: "int64"),
                        ["success"] = Prop("integer", "Calls with a status below 400.", format: "int64"),
                        ["failure"] = Prop("integer", "Calls with a status of 400 or more.", format: "int64"),
                        ["avgDurationMs"] = Prop("number", "Mean duration in milliseconds.", format: "double"),
                        ["lastUtc"] = Prop("string", "Most recent call.", format: "date-time", nullable: true)
                    })
                }
            });
        }

        private void AddManagementHistoryPaths(Dictionary<string, object> paths, string basePath)
        {
            Dictionary<string, string> readErrors = new Dictionary<string, string>
            {
                ["400"] = "A malformed parameter",
                ["401"] = "Unauthorized",
                ["403"] = "Read-only credential or not an administrator"
            };

            Dictionary<string, object> list = BuildListOperation("Management History", "ManagementHistoryRecord", "List management API history", "ManagementHistoryEnumerationQuery",
                "Enumerate calls received on the management listener. createdAfterUtc/createdBeforeUtc and the Created orderings apply to TimestampUtc, the Name orderings sort by RequestPath, and search matches RequestPath. Administrators only; read-only credentials are refused (403).");
            ((Dictionary<string, object>)list["responses"])["403"] = ErrorResponse("Read-only credential or not an administrator");
            paths[basePath + "/management-history"] = new Dictionary<string, object> { ["get"] = list };

            Dictionary<string, object> enumerate = BuildEnumerateOperation("Management History", "ManagementHistoryRecord", "Enumerate management API history", "ManagementHistoryEnumerationQuery");
            ((Dictionary<string, object>)enumerate["responses"])["403"] = ErrorResponse("Read-only credential or not an administrator");
            paths[basePath + "/management-history/enumerate"] = new Dictionary<string, object> { ["post"] = enumerate };

            Dictionary<string, object> stats = Operation(
                "Management History",
                "Management API history statistics",
                "All-time calls, failed calls, and success rate (camelCase). Administrators only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Statistics",
                successSchema: "ManagementHistoryStats",
                errors: readErrors);
            paths[basePath + "/management-history/stats"] = new Dictionary<string, object> { ["get"] = stats };

            Dictionary<string, object> timeseries = Operation(
                "Management History",
                "Management API activity over time",
                "Management requests in fixed-width, zero-filled buckets, in the shape of GET /history/timeseries plus distinctPrincipals (distinct non-null principals in the window): { startUtc, endUtc, intervalMinutes, distinctPrincipals, buckets: [ { bucketStartUtc, total, success, failure, avgDurationMs } ] }. "
                    + "The window defaults to the 24 hours before now and the interval to 60 minutes; at most 1000 buckets. Administrators only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Buckets",
                successSchema: "ManagementHistoryTimeSeries",
                errors: readErrors);
            timeseries["parameters"] = new List<object>
            {
                QueryParameter("start", StringSchema("date-time"), "Window start (inclusive). Default: end minus 24 hours."),
                QueryParameter("end", StringSchema("date-time"), "Window end (exclusive). Default: now."),
                QueryParameter("intervalMinutes", new Dictionary<string, object> { ["type"] = "integer", ["default"] = 60, ["minimum"] = 1 }, "Bucket width in minutes.")
            };
            paths[basePath + "/management-history/timeseries"] = new Dictionary<string, object> { ["get"] = timeseries };

            Dictionary<string, object> breakdown = Operation(
                "Management History",
                "Management API usage by route group, route, or principal",
                "Calls in a window grouped by one dimension, most calls first, at most top rows plus an (other) row for the rest (camelCase): { startUtc, endUtc, groupBy, totalRequests, failedRequests, distinctPrincipals, rows: [ { key, total, success, failure, avgDurationMs, lastUtc } ] }. "
                    + "A route group is the first segment of the route template after the base path (origins for /_sb/v1.0/origins/{guid}); (unmatched) for paths no route matched; (none) for unauthenticated calls when grouped by principal. "
                    + "The window defaults to the 24 hours before now. Administrators only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Rows",
                successSchema: "ManagementHistoryBreakdown",
                errors: readErrors);
            breakdown["parameters"] = new List<object>
            {
                QueryParameter("groupBy", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new List<string> { "routeGroup", "route", "principal" }, ["default"] = "routeGroup" }, "Dimension to group by."),
                QueryParameter("top", new Dictionary<string, object> { ["type"] = "integer", ["default"] = 10, ["minimum"] = 1, ["maximum"] = 50 }, "Rows to return before the (other) row."),
                QueryParameter("start", StringSchema("date-time"), "Window start (inclusive). Default: end minus 24 hours."),
                QueryParameter("end", StringSchema("date-time"), "Window end (exclusive). Default: now.")
            };
            paths[basePath + "/management-history/breakdown"] = new Dictionary<string, object> { ["get"] = breakdown };

            Dictionary<string, object> cleanup = Operation(
                "Management History",
                "Delete old management API history",
                "Delete records older than the given number of days. Returns { deletedRecords }; 0 when days is missing or not positive. The periodic cleanup applies ManagementHistory.RetentionDays on its own. Administrators only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "Number of records deleted",
                successSchema: null,
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["403"] = "Read-only credential or not an administrator"
                });
            cleanup["parameters"] = new List<object>
            {
                QueryParameter("days", new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1 }, "Delete records older than this many days.")
            };
            paths[basePath + "/management-history/cleanup"] = new Dictionary<string, object> { ["post"] = cleanup };

            Dictionary<string, object> get = Operation(
                "Management History",
                "Get a management API history record",
                "One record by GUID or numeric Id. Administrators only.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "The record",
                successSchema: "ManagementHistoryRecord",
                errors: new Dictionary<string, string>
                {
                    ["400"] = "Neither a GUID nor a numeric Id",
                    ["401"] = "Unauthorized",
                    ["403"] = "Read-only credential or not an administrator",
                    ["404"] = "Management history record not found"
                });
            get["parameters"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["name"] = "id",
                    ["in"] = "path",
                    ["required"] = true,
                    ["description"] = "Record GUID or numeric Id.",
                    ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                }
            };
            paths[basePath + "/management-history/{id}"] = new Dictionary<string, object> { ["get"] = get };
        }

        #endregion
    }
}
