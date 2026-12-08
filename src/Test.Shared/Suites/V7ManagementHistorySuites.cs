#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Security;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 F10: management API history. Settings and exclusion globs, body masking, storage and filters on both
    /// providers, the capture service, and the admin-only routes with recording, exclusion, masking, retention, and
    /// settings hot-apply against a running daemon.
    /// </summary>
    public static class V7ManagementHistorySuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites (database through the test provider).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_ManagementHistory";
        private const string IntSuiteId = "V7Int_ManagementHistory";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "SettingsDefaults", "ManagementHistory defaults: Enable, 30 days, the four default exclusions, no bodies, 64 KiB; numbers clamped", () =>
                {
                    ManagementHistorySettings m = new ManagementHistorySettings();
                    Check.True(m.Enable, "enabled");
                    Check.Equal(30, m.RetentionDays, "retention");
                    Check.False(m.CaptureWriteRequestBodies, "no bodies");
                    Check.Equal(65536, m.MaxRequestBodySize, "max body");
                    Check.Equal("/_sb/v1.0/analytics*|/_sb/v1.0/management-history*|/_sb/health|/_sb/ready", String.Join("|", m.ExcludePaths), "exclusions");
                    m.RetentionDays = -5;
                    Check.Equal(0, m.RetentionDays, "retention floor");
                    m.RetentionDays = 99999;
                    Check.Equal(3650, m.RetentionDays, "retention ceiling");
                    m.MaxRequestBodySize = -1;
                    Check.Equal(0, m.MaxRequestBodySize, "body floor");
                    m.MaxRequestBodySize = Int32.MaxValue;
                    Check.Equal(1048576, m.MaxRequestBodySize, "body ceiling");
                    m.ExcludePaths = null!;
                    Check.Equal(0, m.ExcludePaths.Count, "null is empty");
                    m.ExcludePaths = Enumerable.Range(0, 100).Select(i => "/p" + i).ToList();
                    Check.Equal(64, m.ExcludePaths.Count, "at most 64");
                    Check.True(new SwitchboardSettings().ManagementHistory != null, "present in settings");
                }),
                PolicyTestKit.Case(s, "SettingsJson", "The ManagementHistory block uses the contract names and round-trips through JSON", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.ManagementHistory.Enable = false;
                    settings.ManagementHistory.CaptureWriteRequestBodies = true;
                    settings.ManagementHistory.ExcludePaths = new List<string> { "/x*" };
                    string json = JsonSerializer.Serialize(settings.ManagementHistory);
                    foreach (string name in new[] { "\"Enable\"", "\"RetentionDays\"", "\"ExcludePaths\"", "\"CaptureWriteRequestBodies\"", "\"MaxRequestBodySize\"" })
                        Check.Contains(json, name, name);
                    ManagementHistorySettings back = JsonSerializer.Deserialize<ManagementHistorySettings>(json)!;
                    Check.False(back.Enable, "enable");
                    Check.True(back.CaptureWriteRequestBodies, "bodies");
                    Check.Equal("/x*", String.Join("|", back.ExcludePaths), "exclusions");
                }),
                PolicyTestKit.Case(s, "ExcludeGlobs", "ExcludePaths: '*' globs, case-insensitive, exact without '*', defaults follow a changed base path", () =>
                {
                    ManagementHistorySettings m = new ManagementHistorySettings();
                    Check.True(m.IsExcluded("/_sb/v1.0/analytics"), "analytics");
                    Check.True(m.IsExcluded("/_sb/v1.0/analytics/series"), "analytics child");
                    Check.True(m.IsExcluded("/_SB/V1.0/Management-History/stats"), "case-insensitive");
                    Check.True(m.IsExcluded("/_sb/health"), "liveness");
                    Check.True(m.IsExcluded("/_sb/ready"), "readiness");
                    Check.False(m.IsExcluded("/_sb/healthz"), "exact without '*'");
                    Check.False(m.IsExcluded("/_sb/v1.0/origins"), "origins recorded");
                    Check.False(m.IsExcluded(null), "null");
                    Check.True(m.IsExcluded("/admin/api/analytics/live", "/admin/api"), "rebased default");
                    Check.True(m.IsExcluded("/admin/api/management-history", "/admin/api/"), "rebased, trailing slash");
                    Check.False(m.IsExcluded("/admin/api/origins", "/admin/api"), "rebased, origins recorded");
                    m.ExcludePaths = new List<string> { "/_sb/v1.0/*/stats", "/exact" };
                    Check.True(m.IsExcluded("/_sb/v1.0/history/stats"), "middle star");
                    Check.False(m.IsExcluded("/_sb/v1.0/history/stats/x"), "anchored end");
                    Check.True(m.IsExcluded("/EXACT"), "exact, case-insensitive");
                }),
                PolicyTestKit.Case(s, "MaskJson", "Bodies are masked the way GET /settings masks secrets; non-JSON bodies are not stored", () =>
                {
                    string body = "{\"Name\":\"web\",\"Password\":\"hunter2\",\"AdminToken\":\"tok\",\"Nested\":{\"SecretEncryptionKey\":\"k\",\"PfxCertificatePassword\":\"p\",\"Port\":8080},"
                        + "\"Items\":[{\"BearerToken\":\"b\",\"ApiKey\":\"a\",\"Key\":\"x\",\"Hostname\":\"h\"}],\"Headers\":\"Authorization: Bearer abc\",\"AffinityCookieSecret\":\"c\"}";
                    string masked = ManagementBodyMasker.MaskJson(body)!;
                    foreach (string secret in new[] { "hunter2", "\"tok\"", "\"k\"", "\"p\"", "\"b\"", "\"a\"", "\"x\"", "Bearer abc", "\"c\"" })
                        Check.False(masked.Contains(secret, StringComparison.Ordinal), "masked " + secret + ": " + masked);
                    Check.Contains(masked, "\"Name\":\"web\"", "names kept");
                    Check.Contains(masked, "\"Port\":8080", "numbers kept");
                    Check.Contains(masked, "\"Hostname\":\"h\"", "array members kept");
                    Check.Contains(masked, "\"Password\":\"********\"", "mask literal");
                    Check.True(ManagementBodyMasker.MaskJson("not json") == null, "invalid JSON");
                    Check.True(ManagementBodyMasker.MaskJson("\"a string\"") == null, "scalar JSON");
                    Check.True(ManagementBodyMasker.MaskJson(null) == null, "null");
                }),
                PolicyTestKit.Case(s, "RecordDefaults", "ManagementHistoryRecord: non-empty GUID, upper-case method, (unmatched) route, AuthMethod None", () =>
                {
                    ManagementHistoryRecord r = new ManagementHistoryRecord { HttpMethod = "put", RouteTemplate = null! };
                    Check.True(r.GUID != Guid.Empty, "guid");
                    Check.Equal("PUT", r.HttpMethod, "method");
                    Check.Equal(ManagementHistoryRecord.UnmatchedRoute, r.RouteTemplate, "unmatched");
                    Check.Equal("None", r.AuthMethod, "auth");
                    Check.Throws<ArgumentException>(() => r.GUID = Guid.Empty, "empty guid rejected");
                }),
                DbCase(s, "DriverRoundTrip", "Insert a batch, read it back by GUID and by Id, every field intact", async db =>
                {
                    DateTime ts = new DateTime(2026, 12, 7, 10, 30, 45, 123, DateTimeKind.Utc);
                    ManagementHistoryRecord r = new ManagementHistoryRecord
                    {
                        TimestampUtc = ts,
                        InstanceId = "sb-a:9000",
                        HttpMethod = "PUT",
                        RouteTemplate = "/_sb/v1.0/origins/{guid}",
                        RequestPath = "/_sb/v1.0/origins/backend-api-1",
                        StatusCode = 200,
                        Success = true,
                        DurationMs = 12.4,
                        Principal = "admin",
                        AuthMethod = "Session",
                        ClientIp = "192.0.2.100",
                        RequestBodySize = 512,
                        RequestBody = "{\"Name\":\"x\"}"
                    };
                    Check.Equal(1, await db.Client.ManagementHistory.CreateManyAsync(new List<ManagementHistoryRecord> { r }).ConfigureAwait(false), "inserted");
                    ManagementHistoryRecord? back = await db.Client.ManagementHistory.GetByGuidAsync(r.GUID).ConfigureAwait(false);
                    Check.True(back != null, "found");
                    Check.True(back!.Id > 0, "id assigned");
                    Check.Equal(ts, back.TimestampUtc, "timestamp");
                    Check.Equal(DateTimeKind.Utc, back.TimestampUtc.Kind, "utc");
                    Check.Equal("sb-a:9000", back.InstanceId, "instance");
                    Check.Equal("PUT", back.HttpMethod, "method");
                    Check.Equal("/_sb/v1.0/origins/{guid}", back.RouteTemplate, "route");
                    Check.Equal("/_sb/v1.0/origins/backend-api-1", back.RequestPath, "path");
                    Check.Equal(200, back.StatusCode, "status");
                    Check.True(back.Success, "success");
                    Check.True(Math.Abs(back.DurationMs - 12.4) < 0.0001, "duration");
                    Check.Equal("admin", back.Principal, "principal");
                    Check.Equal("Session", back.AuthMethod, "auth");
                    Check.Equal("192.0.2.100", back.ClientIp, "ip");
                    Check.Equal(512L, back.RequestBodySize, "size");
                    Check.Equal("{\"Name\":\"x\"}", back.RequestBody, "body");
                    ManagementHistoryRecord? byId = await db.Client.ManagementHistory.GetByIdAsync(back.Id).ConfigureAwait(false);
                    Check.True(byId != null && byId.GUID == r.GUID, "by id");
                    Check.True(await db.Client.ManagementHistory.GetByIdAsync(back.Id + 1000).ConfigureAwait(false) == null, "unknown id");
                }),
                DbCase(s, "DriverFilters", "Enumerate filters: principal (case-insensitive), route, method, status grammar, success, time window, search", async db =>
                {
                    DateTime now = DateTime.UtcNow;
                    await db.Client.ManagementHistory.CreateManyAsync(new List<ManagementHistoryRecord>
                    {
                        Rec(now.AddMinutes(-5), "GET", "/_sb/v1.0/origins", 200, "Alice", "Session"),
                        Rec(now.AddMinutes(-4), "PUT", "/_sb/v1.0/origins/{guid}", 400, "alice", "Session"),
                        Rec(now.AddMinutes(-3), "DELETE", "/_sb/v1.0/origins/{guid}", 404, "deploy-bot", "Credential"),
                        Rec(now.AddMinutes(-2), "GET", "/_sb/v1.0/endpoints", 500, ManagementHistoryRecord.AdminTokenPrincipal, "AdminToken"),
                        Rec(now.AddDays(-2), "GET", "/_sb/v1.0/origins", 401, null, "None")
                    }).ConfigureAwait(false);

                    Check.Equal(2, await CountWhere(db, q => q.Principal = "ALICE").ConfigureAwait(false), "principal");
                    Check.Equal(1, await CountWhere(db, q => q.Principal = "admintoken").ConfigureAwait(false), "admin token principal");
                    Check.Equal(2, await CountWhere(db, q => q.RouteTemplate = "/_sb/v1.0/origins/{guid}").ConfigureAwait(false), "route");
                    Check.Equal(3, await CountWhere(db, q => q.HttpMethod = "get").ConfigureAwait(false), "method");
                    Check.Equal(3, await CountWhere(db, q => q.StatusFilter = "4xx").ConfigureAwait(false), "status class");
                    Check.Equal(2, await CountWhere(db, q => q.StatusFilter = "!4xx").ConfigureAwait(false), "status exclusion");
                    Check.Equal(1, await CountWhere(db, q => q.Success = true).ConfigureAwait(false), "success");
                    Check.Equal(4, await CountWhere(db, q => q.Success = false).ConfigureAwait(false), "failed");
                    Check.Equal(4, await CountWhere(db, q => q.CreatedAfterUtc = now.AddHours(-1)).ConfigureAwait(false), "window");
                    Check.Equal(1, await CountWhere(db, q => q.Search = "endpoints").ConfigureAwait(false), "search path");
                    EnumerationResult<ManagementHistoryRecord> all = await db.Client.ManagementHistory.EnumerateAsync().ConfigureAwait(false);
                    Check.Equal("/_sb/v1.0/endpoints", all.Objects[0].RouteTemplate, "newest first");
                }),
                DbCase(s, "DriverStatsAndRetention", "Stats count failures and distinct non-null principals; DeleteOlderThan removes only older rows", async db =>
                {
                    DateTime now = DateTime.UtcNow;
                    await db.Client.ManagementHistory.CreateManyAsync(new List<ManagementHistoryRecord>
                    {
                        Rec(now.AddMinutes(-5), "GET", "/a", 200, "alice", "Session"),
                        Rec(now.AddMinutes(-4), "GET", "/a", 403, "alice", "Session"),
                        Rec(now.AddMinutes(-3), "GET", "/a", 200, "AdminToken", "AdminToken"),
                        Rec(now.AddMinutes(-2), "GET", "/a", 401, null, "None"),
                        Rec(now.AddDays(-40), "GET", "/a", 200, "old", "Session")
                    }).ConfigureAwait(false);
                    ManagementHistoryStats all = await db.Client.ManagementHistory.GetStatsAsync().ConfigureAwait(false);
                    Check.Equal(5L, all.TotalRequests, "total");
                    Check.Equal(2L, all.FailedRequests, "failed");
                    Check.Equal(3L, all.DistinctPrincipals, "distinct principals (null not counted)");
                    ManagementHistoryStats window = await db.Client.ManagementHistory.GetStatsAsync(now.AddHours(-1), now.AddMinutes(1)).ConfigureAwait(false);
                    Check.Equal(4L, window.TotalRequests, "window total");
                    Check.Equal(2L, window.DistinctPrincipals, "window principals");
                    Check.Equal(1, await db.Client.ManagementHistory.DeleteOlderThanAsync(now.AddDays(-30)).ConfigureAwait(false), "deleted");
                    Check.Equal(4L, await db.Client.ManagementHistory.CountAsync().ConfigureAwait(false), "left");
                }),
                DbCase(s, "ServiceExclusionAndRetention", "Capture service: excluded paths and Enable false are not written; InstanceId is stamped; RunCleanup applies RetentionDays", async db =>
                {
                    ManagementHistorySettings settings = new ManagementHistorySettings();
                    using (ManagementHistoryCaptureService svc = new ManagementHistoryCaptureService(settings, db.Client, QuietLogging(), "unit:9000", "/_sb/v1.0"))
                    {
                        Check.True(svc.Submit(Rec(DateTime.UtcNow, "GET", "/_sb/v1.0/origins", 200, "a", "Session", "/_sb/v1.0/origins")), "accepted");
                        Check.False(svc.Submit(Rec(DateTime.UtcNow, "GET", "/_sb/v1.0/analytics/series", 200, "a", "Session", "/_sb/v1.0/analytics/series")), "excluded");
                        Check.False(svc.Accepts("/_sb/v1.0/management-history"), "history routes excluded");
                        settings.Enable = false;
                        Check.False(svc.Submit(Rec(DateTime.UtcNow, "GET", "/_sb/v1.0/origins", 200, "a", "Session", "/_sb/v1.0/origins")), "disabled");
                        settings.Enable = true;
                        Check.True(svc.Submit(Rec(DateTime.UtcNow.AddDays(-31), "GET", "/_sb/v1.0/origins", 200, "a", "Session", "/_sb/v1.0/origins")), "old accepted");
                        Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        Check.Equal(2L, svc.Written, "written");
                        Check.True(svc.Excluded >= 2, "excluded counted");
                        EnumerationResult<ManagementHistoryRecord> rows = await db.Client.ManagementHistory.EnumerateAsync().ConfigureAwait(false);
                        Check.True(rows.Objects.All(r => r.InstanceId == "unit:9000"), "instance stamped");
                        Check.Equal(1, await svc.RunCleanupAsync().ConfigureAwait(false), "retention cleanup");
                        settings.RetentionDays = 0;
                        await db.Client.ManagementHistory.CreateManyAsync(new List<ManagementHistoryRecord> { Rec(DateTime.UtcNow.AddDays(-400), "GET", "/x", 200, null, "None") }).ConfigureAwait(false);
                        Check.Equal(0, await svc.RunCleanupAsync().ConfigureAwait(false), "0 keeps rows");
                    }
                }),
                PolicyTestKit.Case(s, "BreakdownRouteGroups", "Route groups are the first segment after the base path; (unmatched) and the base path itself have their own keys", () =>
                {
                    Check.Equal("origins", ManagementHistoryBreakdownAggregator.RouteGroupOf("/_sb/v1.0/origins/{guid}", "/_sb/v1.0"), "parameter route");
                    Check.Equal("login", ManagementHistoryBreakdownAggregator.RouteGroupOf("/_sb/v1.0/login", "/_sb/v1.0/"), "static route, trailing slash on the base");
                    Check.Equal("(unmatched)", ManagementHistoryBreakdownAggregator.RouteGroupOf("(unmatched)", "/_sb/v1.0"), "unmatched");
                    Check.Equal("(none)", ManagementHistoryBreakdownAggregator.RouteGroupOf("/_sb/v1.0", "/_sb/v1.0"), "the base path");
                    Check.Equal("openapi.json", ManagementHistoryBreakdownAggregator.RouteGroupOf("/openapi.json", "/_sb/v1.0"), "outside the base path");
                    Check.Equal("principal", ManagementHistoryBreakdownAggregator.FindGroupBy("PRINCIPAL"), "groupBy case-insensitive");
                    Check.True(ManagementHistoryBreakdownAggregator.FindGroupBy("user") == null, "unknown groupBy");
                }),
                PolicyTestKit.Case(s, "BreakdownTopAndOther", "Rows are ordered by calls, failures and average duration kept, and rows past top fold into (other)", () =>
                {
                    DateTime now = DateTime.UtcNow;
                    ManagementHistoryBreakdownAggregator agg = new ManagementHistoryBreakdownAggregator("principal", "/_sb/v1.0");
                    for (int i = 0; i < 3; i++) agg.Add(Rec(now.AddSeconds(i), "GET", "/_sb/v1.0/origins", 200, "alice", "Session"));
                    agg.Add(Rec(now, "GET", "/_sb/v1.0/origins", 403, "bob", "Credential"));
                    agg.Add(Rec(now, "GET", "/_sb/v1.0/origins", 200, "bob", "Credential"));
                    agg.Add(Rec(now, "GET", "/_sb/v1.0/origins", 401, null, "None"));
                    agg.Add(null);
                    Check.Equal(6L, agg.Total, "total");
                    Check.Equal(2L, agg.Failure, "failures");
                    List<ManagementHistoryBreakdownRow> all = agg.Build(10);
                    Check.Equal(3, all.Count, "three principals");
                    Check.Equal("alice", all[0].Key, "most calls first");
                    Check.Equal(now.AddSeconds(2), all[0].LastUtc, "latest call");
                    Check.Equal(1L, all[1].Failure, "bob's failure");
                    Check.Equal(3.5, all[1].AvgDurationMs, "average duration");
                    Check.Equal("(none)", all[2].Key, "unauthenticated");
                    List<ManagementHistoryBreakdownRow> top = agg.Build(1);
                    Check.Equal(2, top.Count, "one row plus (other)");
                    Check.Equal("(other)", top[1].Key, "other row");
                    Check.Equal(3L, top[1].Total, "other total");
                    Check.Equal(2L, top[1].Failure, "other failures");
                }),
                DbCase(s, "ServiceCountsAnalytics", "The capture service counts HistoryWritten and HistoryDisabled (excluded paths) under the management listener", async db =>
                {
                    ManagementHistorySettings settings = new ManagementHistorySettings();
                    Switchboard.Core.Analytics.AnalyticsRecorder recorder = new Switchboard.Core.Analytics.AnalyticsRecorder(new AnalyticsSettings());
                    using (ManagementHistoryCaptureService svc = new ManagementHistoryCaptureService(settings, db.Client, QuietLogging(), "unit:9000", "/_sb/v1.0"))
                    {
                        svc.Analytics = recorder;
                        Check.True(svc.Submit(Rec(DateTime.UtcNow, "GET", "/_sb/v1.0/origins", 200, "a", "Session", "/_sb/v1.0/origins")), "accepted");
                        Check.True(svc.Submit(Rec(DateTime.UtcNow, "GET", "/_sb/v1.0/endpoints", 200, "a", "Session", "/_sb/v1.0/endpoints")), "accepted");
                        Check.False(svc.Accepts("/_sb/v1.0/analytics/series"), "excluded");
                        Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    }

                    Switchboard.Core.Analytics.AnalyticsRollupSet set = recorder.Drain();
                    Check.Equal(2L, ManagementCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten), "written");
                    Check.Equal(1L, ManagementCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDisabled), "excluded");
                    Check.Equal(0L, ManagementCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped), "nothing dropped");
                }),
                DbCase(s, "ServiceMasksBodies", "The writer masks a stored body and drops a non-JSON or oversized one", async db =>
                {
                    ManagementHistorySettings settings = new ManagementHistorySettings { CaptureWriteRequestBodies = true, MaxRequestBodySize = 200 };
                    using (ManagementHistoryCaptureService svc = new ManagementHistoryCaptureService(settings, db.Client, QuietLogging()))
                    {
                        ManagementHistoryRecord masked = Rec(DateTime.UtcNow, "POST", "/_sb/v1.0/users", 201, "AdminToken", "AdminToken", "/_sb/v1.0/users");
                        masked.RequestBody = "{\"Username\":\"u\",\"Password\":\"hunter2\"}";
                        ManagementHistoryRecord text = Rec(DateTime.UtcNow, "POST", "/_sb/v1.0/x", 200, null, "None", "/_sb/v1.0/x");
                        text.RequestBody = "password=hunter2";
                        ManagementHistoryRecord big = Rec(DateTime.UtcNow, "POST", "/_sb/v1.0/y", 200, null, "None", "/_sb/v1.0/y");
                        big.RequestBody = "{\"Name\":\"" + new string('a', 400) + "\"}";
                        svc.Submit(masked);
                        svc.Submit(text);
                        svc.Submit(big);
                        Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        ManagementHistoryRecord? m = await db.Client.ManagementHistory.GetByGuidAsync(masked.GUID).ConfigureAwait(false);
                        Check.True(m != null && m.RequestBody != null, "stored");
                        Check.False(m!.RequestBody!.Contains("hunter2"), "masked: " + m.RequestBody);
                        Check.Contains(m.RequestBody, "\"Username\":\"u\"", "kept");
                        Check.True((await db.Client.ManagementHistory.GetByGuidAsync(text.GUID).ConfigureAwait(false))!.RequestBody == null, "non-JSON dropped");
                        Check.True((await db.Client.ManagementHistory.GetByGuidAsync(big.GUID).ConfigureAwait(false))!.RequestBody == null, "oversized dropped");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7 unit: management API history", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int(s, "UsageBreakdown", "GET /management-history/breakdown groups calls by principal and route group for two credentials; bad groupBy and top are 400", null, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    string userGuid = await CreateUser(h, "mhusage", true).ConfigureAwait(false);
                    string deploy = await CreateCredential(h, userGuid, "deploy-bot", false).ConfigureAwait(false);
                    string audit = await CreateCredential(h, userGuid, "audit-bot", false).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) Check.Equal(200, (await Bearer(h, "GET", "/origins", deploy).ConfigureAwait(false)).Status, "deploy origins");
                    Check.Equal(200, (await Bearer(h, "GET", "/endpoints", audit).ConfigureAwait(false)).Status, "audit endpoints");
                    Check.Equal(404, (await Bearer(h, "GET", "/origins/" + Guid.NewGuid(), audit).ConfigureAwait(false)).Status, "audit missing origin");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");

                    // A call is recorded after its response is sent, so the last one can reach the queue after the
                    // flush above: wait until all five calls are stored before reading the breakdown.
                    Resp byPrincipal = await Mgmt(h, "GET", "/management-history/breakdown?groupBy=principal").ConfigureAwait(false);
                    for (int attempt = 0; attempt < 100; attempt++)
                    {
                        JsonArray seen = JsonNode.Parse(byPrincipal.Body)?["rows"]?.AsArray() ?? new JsonArray();
                        long stored = seen.Where(r => (string?)r?["key"] == "deploy-bot" || (string?)r?["key"] == "audit-bot").Sum(r => (long)r!["total"]!);
                        if (byPrincipal.Status != 200 || stored >= 5) break;
                        await Task.Delay(100).ConfigureAwait(false);
                        await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                        byPrincipal = await Mgmt(h, "GET", "/management-history/breakdown?groupBy=principal").ConfigureAwait(false);
                    }
                    Check.Equal(200, byPrincipal.Status, byPrincipal.Body);
                    JsonNode p = JsonNode.Parse(byPrincipal.Body)!;
                    Check.Equal("principal", (string)p["groupBy"]!, "groupBy");
                    JsonArray rows = p["rows"]!.AsArray();
                    JsonNode deployRow = rows.First(r => (string)r!["key"]! == "deploy-bot")!;
                    JsonNode auditRow = rows.First(r => (string)r!["key"]! == "audit-bot")!;
                    Check.Equal(3L, (long)deployRow["total"]!, "deploy calls");
                    Check.Equal(2L, (long)auditRow["total"]!, "audit calls");
                    Check.Equal(1L, (long)auditRow["failure"]!, "audit failure");
                    Check.True((long)p["distinctPrincipals"]! >= 2, "distinct principals");

                    Resp byGroup = await Mgmt(h, "GET", "/management-history/breakdown?groupBy=routeGroup&top=50").ConfigureAwait(false);
                    Check.Equal(200, byGroup.Status, byGroup.Body);
                    JsonArray groups = JsonNode.Parse(byGroup.Body)!["rows"]!.AsArray();
                    Check.True((long)groups.First(r => (string)r!["key"]! == "origins")!["total"]! >= 4, "origins group");
                    Check.True(groups.Any(r => (string)r!["key"]! == "credentials"), "credentials group");

                    Resp top = await Mgmt(h, "GET", "/management-history/breakdown?groupBy=routeGroup&top=1").ConfigureAwait(false);
                    JsonArray topRows = JsonNode.Parse(top.Body)!["rows"]!.AsArray();
                    Check.Equal(2, topRows.Count, "one row plus (other)");
                    Check.Equal("(other)", (string)topRows[1]!["key"]!, "other");

                    Check.Equal(400, (await Mgmt(h, "GET", "/management-history/breakdown?groupBy=user").ConfigureAwait(false)).Status, "bad groupBy");
                    Check.Equal(400, (await Mgmt(h, "GET", "/management-history/breakdown?top=0").ConfigureAwait(false)).Status, "top 0");
                    Check.Equal(400, (await Mgmt(h, "GET", "/management-history/breakdown?top=51").ConfigureAwait(false)).Status, "top 51");
                    Check.Equal(403, (await Bearer(h, "GET", "/management-history/breakdown", await CreateCredential(h, userGuid, "ro-bot", true).ConfigureAwait(false)).ConfigureAwait(false)).Status, "read-only refused");
                }),
                Int(s, "RecordsCallers", "Records method, route template, path, status, principal, and auth method for admin token, credential, session, and anonymous calls", null, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    Check.Equal(200, (await Mgmt(h, "GET", "/origins").ConfigureAwait(false)).Status, "admin token");
                    Check.Equal(404, (await Mgmt(h, "GET", "/origins/" + Guid.NewGuid()).ConfigureAwait(false)).Status, "parameter route");
                    Check.Equal(401, (await Send(h, "GET", Base + "/endpoints", null).ConfigureAwait(false)).Status, "anonymous");
                    Check.Equal(404, (await Mgmt(h, "GET", "/no-such-route").ConfigureAwait(false)).Status, "unmatched");

                    string userGuid = await CreateUser(h, "mhadmin", true).ConfigureAwait(false);
                    string credToken = await CreateCredential(h, userGuid, "deploy-bot", false).ConfigureAwait(false);
                    Check.Equal(200, (await Bearer(h, "GET", "/origins", credToken).ConfigureAwait(false)).Status, "credential");
                    Check.Equal(204, (await Mgmt(h, "PUT", "/users/" + userGuid + "/password", new { Password = "mh-password-1" }).ConfigureAwait(false)).Status, "password set");
                    Resp login = await Send(h, "POST", Base + "/login", "{\"Username\":\"mhadmin\",\"Password\":\"mh-password-1\"}").ConfigureAwait(false);
                    Check.Equal(200, login.Status, "login");
                    string session = (string)JsonNode.Parse(login.Body)!["Token"]!;
                    Check.Equal(200, (await Bearer(h, "GET", "/endpoints", session).ConfigureAwait(false)).Status, "session");

                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    List<ManagementHistoryRecord> rows = await All(h).ConfigureAwait(false);

                    ManagementHistoryRecord admin = rows.First(r => r.RequestPath == Base + "/origins" && r.AuthMethod == "AdminToken");
                    Check.Equal("GET", admin.HttpMethod, "method");
                    Check.Equal(Base + "/origins", admin.RouteTemplate, "static route");
                    Check.Equal("AdminToken", admin.Principal, "admin principal");
                    Check.Equal(200, admin.StatusCode, "status");
                    Check.True(admin.Success, "success");
                    Check.True(admin.Id > 0 && admin.InstanceId != null && admin.ClientIp != null, "id, instance, client");

                    ManagementHistoryRecord param = rows.First(r => r.StatusCode == 404 && r.RequestPath.StartsWith(Base + "/origins/", StringComparison.Ordinal));
                    Check.True(param.RouteTemplate.StartsWith(Base + "/origins/{", StringComparison.Ordinal), "template: " + param.RouteTemplate);
                    Check.False(param.Success, "404 failed");

                    ManagementHistoryRecord anon = rows.First(r => r.StatusCode == 401 && r.RequestPath == Base + "/endpoints");
                    Check.True(anon.Principal == null, "anonymous principal");
                    Check.Equal("None", anon.AuthMethod, "anonymous auth");

                    ManagementHistoryRecord cred = rows.First(r => r.AuthMethod == "Credential");
                    Check.Equal("deploy-bot", cred.Principal, "credential name");
                    ManagementHistoryRecord sess = rows.First(r => r.AuthMethod == "Session" && r.RequestPath == Base + "/endpoints");
                    Check.Equal("mhadmin", sess.Principal, "session user");
                    ManagementHistoryRecord loginRow = rows.First(r => r.RequestPath == Base + "/login");
                    Check.Equal(Base + "/login", loginRow.RouteTemplate, "login route");
                    ManagementHistoryRecord unmatched = rows.First(r => r.RequestPath == Base + "/no-such-route");
                    Check.Equal(ManagementHistoryRecord.UnmatchedRoute, unmatched.RouteTemplate, "unmatched route");
                    Check.Equal(404, unmatched.StatusCode, "unmatched status");

                    foreach (ManagementHistoryRecord r in rows)
                    {
                        Check.False((r.RequestBody ?? "").Contains("mh-password-1"), "no password in " + r.RequestPath);
                        Check.False((r.Principal ?? "").Contains(credToken), "no token");
                    }

                    // Filters over the API (query string and enumerate body), and get by Id and GUID.
                    Resp byUser = await Mgmt(h, "GET", "/management-history?user=DEPLOY-BOT").ConfigureAwait(false);
                    Check.Equal(1, JsonNode.Parse(byUser.Body)!["Objects"]!.AsArray().Count, "user filter");
                    Resp byRoute = await Mgmt(h, "POST", "/management-history/enumerate", new { RouteTemplate = Base + "/origins", HttpMethod = "GET", StatusFilter = "2xx" }).ConfigureAwait(false);
                    Check.Equal(200, byRoute.Status, "enumerate: " + byRoute.Body);
                    Check.Equal(2, JsonNode.Parse(byRoute.Body)!["Objects"]!.AsArray().Count, "route filter");
                    Check.Equal(400, (await Mgmt(h, "GET", "/management-history?status=abc").ConfigureAwait(false)).Status, "bad status filter");
                    Resp byId = await Mgmt(h, "GET", "/management-history/" + admin.Id).ConfigureAwait(false);
                    Check.Equal(200, byId.Status, "by id");
                    Check.Equal(admin.GUID.ToString(), (string)JsonNode.Parse(byId.Body)!["GUID"]!, "same record");
                    Check.Equal(200, (await Mgmt(h, "GET", "/management-history/" + admin.GUID).ConfigureAwait(false)).Status, "by guid");
                    Check.Equal(404, (await Mgmt(h, "GET", "/management-history/" + Guid.NewGuid()).ConfigureAwait(false)).Status, "unknown guid");
                    Check.Equal(404, (await Mgmt(h, "GET", "/management-history/999999").ConfigureAwait(false)).Status, "unknown id");
                    Check.Equal(400, (await Mgmt(h, "GET", "/management-history/nope").ConfigureAwait(false)).Status, "bad id");
                    JsonNode record = JsonNode.Parse(byId.Body)!;
                    foreach (string field in new[] { "Id", "GUID", "TimestampUtc", "InstanceId", "HttpMethod", "RouteTemplate", "RequestPath", "StatusCode", "Success", "DurationMs", "Principal", "AuthMethod", "ClientIp", "RequestBodySize" })
                        Check.True(record.AsObject().ContainsKey(field), "field " + field);
                }),
                Int(s, "Exclusions", "History routes, analytics paths, health, readiness, and OPTIONS are not recorded; custom ExcludePaths apply", settings =>
                {
                    settings.ManagementHistory.ExcludePaths.Add(Base + "/endpoints*");
                }, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    await Mgmt(h, "GET", "/management-history").ConfigureAwait(false);
                    await Mgmt(h, "GET", "/management-history/stats").ConfigureAwait(false);
                    await Send(h, "GET", "/_sb/health", null).ConfigureAwait(false);
                    await Send(h, "GET", "/_sb/ready", null).ConfigureAwait(false);
                    await Mgmt(h, "GET", "/analytics/series").ConfigureAwait(false);
                    await Mgmt(h, "GET", "/endpoints").ConfigureAwait(false);
                    await Send(h, "OPTIONS", Base + "/origins", null).ConfigureAwait(false);
                    await Mgmt(h, "GET", "/origins").ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    List<ManagementHistoryRecord> rows = await All(h).ConfigureAwait(false);
                    Check.Equal(1, rows.Count, "only GET /origins: " + String.Join(", ", rows.Select(r => r.HttpMethod + " " + r.RequestPath)));
                    Check.Equal(Base + "/origins", rows[0].RequestPath, "origins");
                    Check.True(svc.Excluded >= 5, "excluded counted: " + svc.Excluded);
                }),
                Int(s, "AdminOnly", "Every management-history route: 401 without credentials, 403 for a non-admin and for an admin's read-only credential, 200 for an admin credential", null, async h =>
                {
                    string plainUser = await CreateUser(h, "mhplain", false).ConfigureAwait(false);
                    string writer = await CreateCredential(h, plainUser, "plain-writer", false).ConfigureAwait(false);
                    string adminUser = await CreateUser(h, "mhboss", true).ConfigureAwait(false);
                    string adminReader = await CreateCredential(h, adminUser, "boss-reader", true).ConfigureAwait(false);
                    string adminWriter = await CreateCredential(h, adminUser, "boss-writer", false).ConfigureAwait(false);
                    string id = Guid.NewGuid().ToString();
                    string[][] routes = new[]
                    {
                        new[] { "GET", "/management-history" },
                        new[] { "POST", "/management-history/enumerate" },
                        new[] { "GET", "/management-history/" + id },
                        new[] { "GET", "/management-history/stats" },
                        new[] { "GET", "/management-history/timeseries" },
                        new[] { "POST", "/management-history/cleanup?days=30" }
                    };
                    foreach (string[] route in routes)
                    {
                        string body = route[0] == "POST" ? "{}" : null!;
                        string label = route[0] + " " + route[1];
                        Check.Equal(401, (await Send(h, route[0], Base + route[1], body).ConfigureAwait(false)).Status, label + " anonymous");
                        Check.Equal(403, (await Send(h, route[0], Base + route[1], body, "Authorization", "Bearer " + writer).ConfigureAwait(false)).Status, label + " non-admin");
                        Check.Equal(403, (await Send(h, route[0], Base + route[1], body, "Authorization", "Bearer " + adminReader).ConfigureAwait(false)).Status, label + " read-only admin");
                        int expected = route[1].EndsWith(id, StringComparison.Ordinal) ? 404 : 200;
                        Check.Equal(expected, (await Send(h, route[0], Base + route[1], body, "Authorization", "Bearer " + adminWriter).ConfigureAwait(false)).Status, label + " admin");
                    }
                }),
                Int(s, "MaskedBodies", "CaptureWriteRequestBodies: write bodies stored masked; credential, password, and GET bodies never stored", settings =>
                {
                    settings.ManagementHistory.CaptureWriteRequestBodies = true;
                }, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    Resp user = await Mgmt(h, "POST", "/users", new { Username = "maskme", Email = "mask@example.com", FirstName = "M", LastName = "K", Active = true, IsAdmin = false, Password = "user-secret-1", Notes = "visible" }).ConfigureAwait(false);
                    string userGuid = (string)JsonNode.Parse(user.Body)!["GUID"]!;
                    await CreateCredential(h, userGuid, "masked-cred", false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + userGuid + "/password", new { Password = "user-secret-2" }).ConfigureAwait(false);
                    Check.Equal(200, (await Send(h, "POST", Base + "/login", "{\"Username\":\"maskme\",\"Password\":\"user-secret-2\"}").ConfigureAwait(false)).Status, "login");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    List<ManagementHistoryRecord> rows = await All(h).ConfigureAwait(false);

                    ManagementHistoryRecord create = rows.First(r => r.HttpMethod == "POST" && r.RequestPath == Base + "/users");
                    Check.True(create.RequestBody != null, "user body stored");
                    Check.Contains(create.RequestBody!, "maskme", "kept fields");
                    Check.Contains(create.RequestBody!, "\"Password\":\"********\"", "masked");
                    ManagementHistoryRecord cred = rows.First(r => r.HttpMethod == "POST" && r.RequestPath == Base + "/credentials");
                    Check.True(cred.RequestBody == null && cred.RequestBodySize > 0, "credential body never stored, size kept");
                    ManagementHistoryRecord pwd = rows.First(r => r.HttpMethod == "PUT" && r.RequestPath.EndsWith("/password", StringComparison.Ordinal));
                    Check.True(pwd.RequestBody == null, "password body never stored");
                    ManagementHistoryRecord login = rows.First(r => r.RequestPath == Base + "/login");
                    Check.True(login.RequestBody == null && login.RequestBodySize > 0, "login body never stored");
                    foreach (ManagementHistoryRecord r in rows)
                    {
                        Check.False((r.RequestBody ?? "").Contains("user-secret"), "no secret in " + r.RequestPath);
                        if (r.HttpMethod == "GET") Check.True(r.RequestBody == null, "no GET bodies");
                    }
                }),
                Int(s, "NoBodiesByDefault", "With the default settings no request body is stored", null, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    await Mgmt(h, "POST", "/users", new { Username = "nobody1", Email = "n1@example.com", FirstName = "N", LastName = "B", Active = true }).ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    List<ManagementHistoryRecord> rows = await All(h).ConfigureAwait(false);
                    ManagementHistoryRecord create = rows.First(r => r.HttpMethod == "POST" && r.RequestPath == Base + "/users");
                    Check.True(create.RequestBody == null, "not stored");
                    Check.True(create.RequestBodySize > 0, "size recorded");
                }),
                Int(s, "StatsTimeseriesCleanup", "stats, timeseries (with distinctPrincipals), and cleanup answer in the contract's camelCase shapes", null, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    for (int i = 0; i < 3; i++) await Mgmt(h, "GET", "/origins").ConfigureAwait(false);
                    await Send(h, "GET", Base + "/origins", null).ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    await h.Daemon!.Client.ManagementHistory.CreateManyAsync(new List<ManagementHistoryRecord> { Rec(DateTime.UtcNow.AddDays(-10), "GET", "/old", 200, "old", "Session") }).ConfigureAwait(false);

                    JsonNode stats = JsonNode.Parse((await Mgmt(h, "GET", "/management-history/stats").ConfigureAwait(false)).Body)!;
                    Check.Equal(5L, (long)stats["totalRequests"]!, "total");
                    Check.Equal(1L, (long)stats["failedRequests"]!, "failed");
                    Check.Equal(80.0, (double)stats["successRate"]!, "rate");
                    Check.Equal(3, stats.AsObject().Count, "three fields");

                    Resp tsResp = await Mgmt(h, "GET", "/management-history/timeseries?intervalMinutes=60").ConfigureAwait(false);
                    Check.Equal(200, tsResp.Status, "timeseries");
                    JsonNode ts = JsonNode.Parse(tsResp.Body)!;
                    foreach (string field in new[] { "startUtc", "endUtc", "intervalMinutes", "distinctPrincipals", "buckets" })
                        Check.True(ts.AsObject().ContainsKey(field), "field " + field);
                    Check.Equal(1L, (long)ts["distinctPrincipals"]!, "admin token only in the window");
                    JsonArray buckets = ts["buckets"]!.AsArray();
                    Check.Equal(24, buckets.Count, "24 hourly buckets");
                    Check.Equal(4L, buckets.Sum(b => (long)b!["total"]!), "4 calls in the window");
                    Check.True(buckets[0]!.AsObject().ContainsKey("avgDurationMs") && buckets[0]!.AsObject().ContainsKey("bucketStartUtc"), "bucket shape");
                    Check.Equal(400, (await Mgmt(h, "GET", "/management-history/timeseries?intervalMinutes=1&start=2026-01-01T00:00:00Z&end=2026-12-01T00:00:00Z").ConfigureAwait(false)).Status, "too many buckets");

                    JsonNode none = JsonNode.Parse((await Mgmt(h, "POST", "/management-history/cleanup").ConfigureAwait(false)).Body)!;
                    Check.Equal(0L, (long)none["deletedRecords"]!, "no days");
                    JsonNode cleaned = JsonNode.Parse((await Mgmt(h, "POST", "/management-history/cleanup?days=7").ConfigureAwait(false)).Body)!;
                    Check.Equal(1L, (long)cleaned["deletedRecords"]!, "old record deleted");
                }),
                Int(s, "SettingsHotApply", "GET /settings shows ManagementHistory; PUT applies Enable and CaptureWriteRequestBodies at once", null, async h =>
                {
                    ManagementHistoryCaptureService svc = Service(h);
                    JsonNode settings = JsonNode.Parse((await Mgmt(h, "GET", "/settings").ConfigureAwait(false)).Body)!;
                    Check.True(settings["ManagementHistory"]!["Enable"]!.GetValue<bool>(), "enabled");
                    Check.True(settings["runtimeEditableSettings"]!.AsArray().Any(x => (string?)x == "ManagementHistory.Enable"), "runtime editable");
                    Check.True(settings["runtimeEditableSettings"]!.AsArray().Any(x => (string?)x == "ManagementHistory.CaptureWriteRequestBodies"), "bodies runtime editable");

                    settings["ManagementHistory"]!["Enable"] = false;
                    settings["ManagementHistory"]!["RetentionDays"] = 7;
                    Resp put = await Mgmt(h, "PUT", "/settings", settings.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    Check.False(h.Settings.ManagementHistory.Enable, "applied");
                    Check.Equal(7, svc.Settings.RetentionDays, "live object updated");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    long before = svc.Written;
                    for (int i = 0; i < 3; i++) await Mgmt(h, "GET", "/origins").ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(before, svc.Written, "nothing recorded while off");

                    settings["ManagementHistory"]!["Enable"] = true;
                    Check.Equal(200, (await Mgmt(h, "PUT", "/settings", settings.ToJsonString()).ConfigureAwait(false)).Status, "re-enable");
                    await Mgmt(h, "GET", "/origins").ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.True(svc.Written > before, "recording again");
                }),
                Int(s, "OpenApi", "The OpenAPI document describes the management-history routes and ManagementHistoryRecord", null, async h =>
                {
                    Resp doc = await Send(h, "GET", Base + "/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, doc.Status, "document");
                    foreach (string needle in new[] { "/management-history/enumerate", "/management-history/{id}", "/management-history/stats", "/management-history/timeseries", "/management-history/cleanup", "ManagementHistoryRecord", "ManagementHistoryStats" })
                        Check.Contains(doc.Body, needle, needle);
                })
            };

            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v7 integration: management API history", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor DbCase(string suiteId, string caseId, string name, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await body(db).ConfigureAwait(false);
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                });
        }

        private static TestCaseDescriptor Int(string suiteId, string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: configure);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        await body(h).ConfigureAwait(false);
                    }
                    finally
                    {
                        h.Dispose();
                    }
                });
        }

        private static ManagementHistoryRecord Rec(DateTime ts, string method, string route, int status, string? principal, string auth, string? path = null)
        {
            return new ManagementHistoryRecord
            {
                TimestampUtc = ts,
                HttpMethod = method,
                RouteTemplate = route,
                RequestPath = path ?? route.Replace("{guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal),
                StatusCode = status,
                Success = status < 400,
                DurationMs = 3.5,
                Principal = principal,
                AuthMethod = auth
            };
        }

        private static async Task<int> CountWhere(TempDatabase db, Action<ManagementHistoryEnumerationQuery> configure)
        {
            ManagementHistoryEnumerationQuery q = new ManagementHistoryEnumerationQuery();
            configure(q);
            EnumerationResult<ManagementHistoryRecord> page = await db.Client.ManagementHistory.EnumerateAsync(q).ConfigureAwait(false);
            return page.Objects.Count;
        }

        private static long ManagementCounter(Switchboard.Core.Analytics.AnalyticsRollupSet set, string name)
        {
            return set.Counters.Where(kvp => kvp.Key.Name == name && kvp.Key.Listener == ListenerValidator.ManagementListenerId && kvp.Key.Endpoint == null && kvp.Key.TcpEndpoint == null).Sum(kvp => kvp.Value);
        }

        private static ManagementHistoryCaptureService Service(ProxyHarness h)
        {
            ManagementHistoryCaptureService? svc = h.Daemon?.ManagementHistoryService;
            if (svc == null) throw new InvalidOperationException("Management history service not running.");
            return svc;
        }

        private static async Task<List<ManagementHistoryRecord>> All(ProxyHarness h)
        {
            Resp r = await Mgmt(h, "GET", "/management-history?maxResults=1000").ConfigureAwait(false);
            Check.Equal(200, r.Status, "list: " + r.Body);
            EnumerationResult<ManagementHistoryRecord> page = JsonSerializer.Deserialize<EnumerationResult<ManagementHistoryRecord>>(r.Body, _Json)!;
            return page.Objects;
        }

        private static async Task<string> CreateUser(ProxyHarness h, string name, bool isAdmin)
        {
            Resp user = await Mgmt(h, "POST", "/users", new { Username = name, Email = name + "@example.com", FirstName = "F", LastName = "L", Active = true, IsAdmin = isAdmin }).ConfigureAwait(false);
            Check.Equal(201, user.Status, "user: " + user.Body);
            return (string)JsonNode.Parse(user.Body)!["GUID"]!;
        }

        private static async Task<string> CreateCredential(ProxyHarness h, string userGuid, string name, bool readOnly)
        {
            Resp cred = await Mgmt(h, "POST", "/credentials", new { UserGUID = userGuid, Name = name, Active = true, IsReadOnly = readOnly }).ConfigureAwait(false);
            Check.True(cred.Status == 200 || cred.Status == 201, "credential: " + cred.Body);
            return JsonSerializer.Deserialize<Credential>(cred.Body, _Json)!.BearerToken;
        }

        private static Task<Resp> Bearer(ProxyHarness h, string method, string path, string token)
        {
            return Send(h, method, Base + path, null, "Authorization", "Bearer " + token);
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body = null)
        {
            string? payload = body == null ? null : (body is string text ? text : JsonSerializer.Serialize(body, body.GetType()));
            return Send(h, method, Base + path, payload, "Authorization", "Bearer " + AdminToken);
        }

        private static async Task<Resp> Send(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Resp ret = new Resp();
                    ret.Status = (int)resp.StatusCode;
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ret;
                }
            }
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        #endregion
    }
}
