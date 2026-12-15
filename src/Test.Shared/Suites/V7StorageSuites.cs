#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Storage utilization (../../../archive/V7_ANALYTICS_PLAN.md AN-70, decision AD20; ANALYTICS.md <c>GET /analytics/storage</c>): the
    /// projection, warnings, and tips from a measurement and the live settings; against the selected database provider
    /// the exact row counts in short chunks, the sizes, the rates, the client and error shares, the refusal of unknown
    /// tables, the cache; and over HTTP the route, its access rule, and the <c>DatabaseBytes</c> gauge.
    /// </summary>
    public static class V7StorageSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (no network, no database).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites (database on the selected provider, and real sockets).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Storage";
        private const string IntSuiteId = "V7Int_Storage";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "RowQueryKnown", "Only plain identifiers, tiers, and matching filters reach the SQL", () =>
                {
                    Check.True(new StorageRowQuery("request_history", "timestamp_utc", null).IsKnown(), "history");
                    Check.True(new StorageRowQuery("analytics_rollups", "bucket_start_utc", 60).IsKnown(), "tier");
                    Check.False(new StorageRowQuery("users; drop table x", null, null).IsKnown(), "injection");
                    Check.False(new StorageRowQuery("Request_History", null, null).IsKnown(), "uppercase");
                    Check.False(new StorageRowQuery("analytics_rollups", "bucket_start_utc", 5).IsKnown(), "not a tier");
                    Check.False(new StorageRowQuery("request_history", "timestamp_utc", null).WithFilter(StorageRowFilterEnum.ClientDimensions).IsKnown(), "client filter on history");
                    Check.False(new StorageRowQuery("analytics_dimension_counts", "bucket_start_utc", 1).WithFilter(StorageRowFilterEnum.HistoryErrors).IsKnown(), "error filter on dimensions");
                    Check.True(new StorageRowQuery("analytics_dimension_counts", "bucket_start_utc", 1).WithFilter(StorageRowFilterEnum.ClientDimensions).IsKnown(), "client filter");
                }),

                PolicyTestKit.Case(s, "BucketedProjection", "A bucketed group: rows per bucket times the buckets each tier keeps, growth per day, the tier totals", () =>
                {
                    AnalyticsStorageMeasurement m = Measurement();
                    m.Groups.Add(Bucketed(StorageGroupEnum.AnalyticsRollups, 10, 100, 0));
                    m.Groups.Add(Bucketed(StorageGroupEnum.Counters, 2, 50, 0));
                    AnalyticsStorageResponse r = AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0);
                    AnalyticsStorageGroup rollups = Group(r, StorageGroupEnum.AnalyticsRollups);
                    // Default retention: 1560 minute, 768 quarter-hour, 840 hour, 360 six-hour buckets (3528).
                    Check.Equal(35280L, rollups.ProjectedRows, "projected rows");
                    Check.Equal(3528000L, rollups.ProjectedBytes, "projected bytes");
                    Check.Equal(10L * (1440 + 96 + 24 + 4), rollups.RowsPerDay, "rows per day");
                    Check.Equal(100L * 10 * (1440 + 96 + 24 + 4), rollups.GrowthBytesPerDay, "bytes per day");
                    Check.True(rollups.RetentionDays == null, "no RetentionDays for a bucketed group");
                    Check.Equal(StorageCategoryEnum.Analytics, rollups.Category, "category");
                    Check.Equal(4, r.Tiers.Count, "four tiers");
                    AnalyticsStorageTier minute = r.Tiers[0];
                    Check.Equal(26, minute.RetentionHours, "minute retention");
                    Check.Equal(12.0, minute.RowsPerBucket, "rows per bucket, both groups");
                    Check.Equal(1100L, minute.BytesPerBucket, "bytes per bucket, both groups");
                    Check.Equal(1100L * 1560, minute.ProjectedBytes, "minute projection");
                    Check.Equal(r.Groups.Sum(g => g.ProjectedBytes), r.ProjectedBytes, "total projection");
                    Check.Equal(r.Groups.Sum(g => g.GrowthBytesPerDay), r.GrowthBytesPerDay, "total growth");
                }),

                PolicyTestKit.Case(s, "HistoryProjection", "History: rate times retention, capped by MaxRecords plus one cleanup interval; 0 days grows without a limit unless capped", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.RequestHistory.MaxRecords = 0;
                    settings.TcpSessionHistory.RetentionDays = 0;
                    settings.ManagementHistory.RetentionDays = 0;
                    AnalyticsStorageMeasurement m = Measurement();
                    m.Groups.Add(History(StorageGroupEnum.RequestHistory, 5000, 1000, 500));
                    m.Groups.Add(History(StorageGroupEnum.TcpSessionHistory, 300, 100, 200));
                    m.Groups.Add(History(StorageGroupEnum.ManagementHistory, 40, 0, 400));
                    AnalyticsStorageResponse r = AnalyticsStorageProjection.Build(m, settings, 0);
                    AnalyticsStorageGroup rh = Group(r, StorageGroupEnum.RequestHistory);
                    Check.Equal(7, rh.RetentionDays ?? -1, "retention");
                    Check.True(rh.MaxRows == null, "no cap");
                    Check.Equal(7000L, rh.ProjectedRows, "rate times retention");
                    Check.Equal(7000L * 500, rh.ProjectedBytes, "bytes");
                    Check.Equal(500000L, rh.GrowthBytesPerDay, "growth");
                    AnalyticsStorageGroup tcp = Group(r, StorageGroupEnum.TcpSessionHistory);
                    Check.True(tcp.Unbounded, "unbounded");
                    Check.Equal(300L + 100 * 365, tcp.ProjectedRows, "a year ahead");
                    AnalyticsStorageGroup mh = Group(r, StorageGroupEnum.ManagementHistory);
                    Check.False(mh.Unbounded, "no growth, no limit needed");
                    Check.Equal(40L, mh.ProjectedRows, "stays");
                    Check.True(r.Unbounded, "response unbounded");
                    Check.True(r.Warnings.Contains(StorageWarningEnum.UnboundedGrowth), "warning");

                    settings.RequestHistory.MaxRecords = 5000;
                    settings.TcpSessionHistory.RetentionDays = 7;
                    r = AnalyticsStorageProjection.Build(m, settings, 0);
                    // The cleanup enforces the cap every CleanupIntervalSeconds (3600), so the peak is the cap plus an hour of rows.
                    Check.Equal(5000L + 42, Group(r, StorageGroupEnum.RequestHistory).ProjectedRows, "capped by MaxRecords plus one cleanup interval");
                    settings.RequestHistory.CleanupIntervalSeconds = 86400;
                    r = AnalyticsStorageProjection.Build(m, settings, 0);
                    Check.Equal(6000L, Group(r, StorageGroupEnum.RequestHistory).ProjectedRows, "a daily cleanup: the cap plus a day of rows");
                    settings.RequestHistory.CleanupIntervalSeconds = 3600;
                    r = AnalyticsStorageProjection.Build(m, settings, 0);
                    Check.Equal(5000L, Group(r, StorageGroupEnum.RequestHistory).MaxRows ?? 0, "MaxRows");
                    Check.False(r.Unbounded, "bounded after the settings change");
                    Check.False(r.Warnings.Contains(StorageWarningEnum.UnboundedGrowth), "no warning");
                }),

                PolicyTestKit.Case(s, "FreeDiskWarnings", "The projected growth against the free disk: more than it, more than 80% of it, or fine", () =>
                {
                    AnalyticsStorageMeasurement m = Measurement();
                    m.Groups.Add(History(StorageGroupEnum.RequestHistory, 0, 1000, 1000));
                    m.DatabaseBytes = 1000000;
                    m.FreeDiskBytes = 5000000;
                    // Projection 7000 rows * 1000 bytes = 7,000,000; growth 6,000,000 > free.
                    Check.True(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Contains(StorageWarningEnum.ProjectedExceedsFreeDisk), "exceeds");
                    m.FreeDiskBytes = 7000000;
                    Check.True(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Contains(StorageWarningEnum.ProjectedNearFreeDisk), "near");
                    m.FreeDiskBytes = 100L * 1024 * 1024 * 1024;
                    Check.Equal(0, AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Count, "fine");
                    m.FreeDiskBytes = null;
                    Check.Equal(0, AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Count, "unknown free disk: no warning");
                }),

                PolicyTestKit.Case(s, "LowFreeDisk", "LowFreeDisk is measured, not projected: under 1 GiB free, or under 5% of the volume", () =>
                {
                    long gib = 1024L * 1024 * 1024;
                    // No rows and no growth, so no projected warning can fire; only the free disk decides.
                    AnalyticsStorageMeasurement m = Measurement();
                    m.DatabaseBytes = 1000000;
                    m.FreeDiskBytes = gib - 1;
                    AnalyticsStorageResponse r = AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0);
                    Check.True(r.Warnings.Contains(StorageWarningEnum.LowFreeDisk), "under 1 GiB");
                    Check.False(r.Warnings.Contains(StorageWarningEnum.ProjectedExceedsFreeDisk), "no projection warning");
                    Check.True(AnalyticsStorageService.Describe(r).Contains("the free disk is low", StringComparison.Ordinal), "startup line");
                    m.FreeDiskBytes = 4 * gib;
                    m.DiskBytes = 100 * gib;
                    Check.True(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Contains(StorageWarningEnum.LowFreeDisk), "under 5% of the volume");
                    m.FreeDiskBytes = 6 * gib;
                    Check.False(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Contains(StorageWarningEnum.LowFreeDisk), "6% of the volume");
                    m.DiskBytes = null;
                    Check.False(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Contains(StorageWarningEnum.LowFreeDisk), "volume size unknown, over 1 GiB");
                    m.FreeDiskBytes = null;
                    Check.False(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0).Warnings.Contains(StorageWarningEnum.LowFreeDisk), "unknown free disk");
                    Check.False(AnalyticsStorageProjection.IsLowFreeDisk(2 * gib, 0), "a volume size of 0 is unknown");
                }),

                PolicyTestKit.Case(s, "Tips", "Each tip's suggestion and saving from the tables; sorted by saving, percent of the projection", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Analytics.HourRetentionDays = 100;
                    settings.ManagementHistory.RetentionDays = 0;
                    settings.RequestHistory.MaxRecords = 0;
                    AnalyticsStorageMeasurement m = Measurement();
                    m.Groups.Add(Bucketed(StorageGroupEnum.DimensionCounts, 100, 150, 0.75));
                    m.Groups.Add(History(StorageGroupEnum.RequestHistory, 1000, 1000, 500, 0.5));
                    m.Groups.Add(History(StorageGroupEnum.ManagementHistory, 100, 10, 400));
                    AnalyticsStorageResponse r = AnalyticsStorageProjection.Build(m, settings, 1000);

                    AnalyticsStorageTip clients = Tip(r, StorageTipEnum.CaptureClients);
                    Check.Equal("true", clients.CurrentValue, "current");
                    Check.Equal("false", clients.SuggestedValue, "suggested");
                    long dims = Group(r, StorageGroupEnum.DimensionCounts).ProjectedBytes;
                    Check.True(Math.Abs(clients.SavingsBytes - dims * 0.75) <= 2, "client share of the dimension counts: " + clients.SavingsBytes + " of " + dims);

                    AnalyticsStorageTip minute = Tip(r, StorageTipEnum.MinuteRetentionHours);
                    Check.Equal("26", minute.CurrentValue, "minute current");
                    Check.Equal("13", minute.SuggestedValue, "half");
                    Check.Equal(13L * 60 * 15000, minute.SavingsBytes, "13 hours of minute buckets at 15000 bytes each");
                    AnalyticsStorageTip hour = Tip(r, StorageTipEnum.HourRetentionDays);
                    Check.Equal("35", hour.SuggestedValue, "the default when above it");
                    Check.Equal(65L * 24 * 15000, hour.SavingsBytes, "65 days of hour buckets");

                    AnalyticsStorageTip sampling = Tip(r, StorageTipEnum.RequestHistorySampleRate);
                    Check.True(sampling.CurrentValue == null, "set per policy");
                    Check.Equal("0.1", sampling.SuggestedValue, "suggested rate");
                    // Errors (half) stay; the other half drops to a tenth: 7000 rows -> 3500 + 350.
                    Check.Equal((7000L - 3850) * 500, sampling.SavingsBytes, "sampling saving");

                    AnalyticsStorageTip rhRetention = Tip(r, StorageTipEnum.RequestHistoryRetentionDays);
                    Check.Equal("3", rhRetention.SuggestedValue, "half of the default 7");
                    Check.Equal(4000L * 500, rhRetention.SavingsBytes, "four days fewer");
                    AnalyticsStorageTip mh = Tip(r, StorageTipEnum.ManagementHistoryRetentionDays);
                    Check.Equal("0", mh.CurrentValue, "unlimited now");
                    Check.Equal("30", mh.SuggestedValue, "the default for unlimited");

                    AnalyticsStorageTip series = Tip(r, StorageTipEnum.MaxSeries);
                    Check.Equal("500", series.SuggestedValue, "half the active series");
                    Check.True(Math.Abs(series.SavingsBytes - dims * 0.5) <= 2, "half of the series-proportional groups");

                    for (int i = 1; i < r.Tips.Count; i++) Check.True(r.Tips[i - 1].SavingsBytes >= r.Tips[i].SavingsBytes, "sorted by saving");
                    Check.True(r.Tips.Count <= AnalyticsStorageProjection.MaxTips, "at most 12");
                    Check.Equal(Math.Round(100.0 * clients.SavingsBytes / r.ProjectedBytes, 1), clients.SavingsPercent, "percent");
                    Check.False(r.Tips.Any(t => t.SavingsBytes <= 0), "only tips that save something");

                    settings.Analytics.CaptureClients = false;
                    AnalyticsStorageResponse off = AnalyticsStorageProjection.Build(m, settings, 150);
                    Check.False(off.Tips.Any(t => t.Tip == StorageTipEnum.CaptureClients), "no client tip when off");
                    Check.False(off.CaptureClients, "CaptureClients reported");
                    Check.False(off.Tips.Any(t => t.Tip == StorageTipEnum.MaxSeries), "no MaxSeries tip at 150 series");
                }),

                PolicyTestKit.Case(s, "LiveSettings", "The projection follows the live settings without a new measurement", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    AnalyticsStorageMeasurement m = Measurement();
                    m.Groups.Add(Bucketed(StorageGroupEnum.AnalyticsRollups, 10, 100, 0));
                    long before = AnalyticsStorageProjection.Build(m, settings, 0).ProjectedBytes;
                    settings.Analytics.MinuteRetentionHours = 52;
                    long after = AnalyticsStorageProjection.Build(m, settings, 0).ProjectedBytes;
                    // Contract: Tiers[0].BytesPerBucket * (newHours - RetentionHours) * 60 / BucketMinutes.
                    Check.Equal(1000L * 26 * 60, after - before, "26 more hours of minute buckets at 1000 bytes");
                }),

                PolicyTestKit.Case(s, "Describe", "The startup line names the size, free disk, and rows per history, with no forecast and no path", () =>
                {
                    AnalyticsStorageMeasurement m = Measurement();
                    m.DatabaseBytes = 50L * 1024 * 1024;
                    m.FreeDiskBytes = 2L * 1024 * 1024 * 1024;
                    m.Groups.Add(Bucketed(StorageGroupEnum.AnalyticsRollups, 10, 100, 0));
                    m.Groups.Add(History(StorageGroupEnum.RequestHistory, 10, 1000, 500));
                    string text = AnalyticsStorageService.Describe(AnalyticsStorageProjection.Build(m, new SwitchboardSettings(), 0));
                    Check.True(text.StartsWith("storage: database 50.0 MB on SQLite (2.0 GB free on its volume)", StringComparison.Ordinal), text);
                    Check.True(text.Contains("rows: request history 10,", StringComparison.Ordinal), text);
                    Check.False(text.Contains("projected", StringComparison.Ordinal), "no forecast: " + text);
                    Check.False(text.Contains("a day", StringComparison.Ordinal), "no growth rate: " + text);
                    Check.False(text.Contains("/", StringComparison.Ordinal), "no path: " + text);
                    Check.Equal("512 B", AnalyticsStorageService.FormatBytes(512), "bytes");
                    Check.Equal("1.5 KB", AnalyticsStorageService.FormatBytes(1536), "kilobytes");
                }),

                PolicyTestKit.Case(s, "Gauge", "DatabaseBytes is a Shared byte gauge, read from the last measurement", () =>
                {
                    AnalyticsGaugeDefinition? d = AnalyticsGaugeNames.Find("databasebytes");
                    Check.True(d != null, "defined");
                    Check.Equal(GaugeScopeEnum.Shared, d!.Scope, "shared");
                    Check.Equal(AnalyticsUnitEnum.Bytes, d.Unit, "bytes");
                    AnalyticsGaugeCollector collector = new AnalyticsGaugeCollector(new AnalyticsRecorder(new AnalyticsSettings()), new SwitchboardSettings(), DateTime.UtcNow);
                    long? bytes = null;
                    collector.DatabaseBytes = () => bytes;
                    Check.False(collector.Collect().Any(x => x.Gauge == AnalyticsGaugeNames.DatabaseBytes), "absent until measured");
                    bytes = 4096;
                    AnalyticsGaugeReading reading = collector.Collect().First(x => x.Gauge == AnalyticsGaugeNames.DatabaseBytes);
                    Check.Equal(4096.0, reading.Value, "value");
                })
            };
            return new TestSuiteDescriptor(s, "v7 storage utilization (AN-70): projection, warnings, tips", cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                DbCase(s, "CountsAndSizes", "Exact row counts in small chunks, sizes, and rates match the tables", async db =>
                {
                    DateTime now = DateTime.UtcNow;
                    List<RequestHistory> history = new List<RequestHistory>();
                    // 1200 rows over ten days, 120 of them in the last day, a quarter of those errors.
                    for (int i = 0; i < 1200; i++)
                    {
                        bool recent = i < 120;
                        DateTime ts = recent ? now.AddMinutes(-(i * 11 + 1)) : now.AddDays(-1).AddMinutes(-((i - 120) * 12 + 5));
                        int status = recent && i % 4 == 0 ? 503 : 200;
                        history.Add(new RequestHistory { HttpMethod = "GET", RequestPath = "/p/" + i, StatusCode = status, Success = status < 400, DurationMs = 3, TimestampUtc = ts });
                    }
                    await db.Driver.InsertRequestHistoryBatchAsync(history).ConfigureAwait(false);

                    List<ManagementHistoryRecord> calls = new List<ManagementHistoryRecord>();
                    for (int i = 0; i < 300; i++)
                        calls.Add(new ManagementHistoryRecord { TimestampUtc = now.AddHours(-i), HttpMethod = "GET", RouteTemplate = "/_sb/v1.0/origins", RequestPath = "/_sb/v1.0/origins", StatusCode = 200, Success = true });
                    await db.Driver.InsertManagementHistoryBatchAsync(calls).ConfigureAwait(false);

                    // Dimension counts: 30 recent minute buckets with 4 rows each (3 of them client kinds), plus older hour rows.
                    DateTime minute = AnalyticsTiers.Floor(now, 1);
                    for (int b = 0; b < 30; b++)
                    {
                        DateTime start = minute.AddMinutes(-b);
                        await InsertDimensionAsync(db, 1, start, AnalyticsDimensionKinds.ClientIp, "192.0.2." + b).ConfigureAwait(false);
                        await InsertDimensionAsync(db, 1, start, AnalyticsDimensionKinds.UserAgent, "curl").ConfigureAwait(false);
                        await InsertDimensionAsync(db, 1, start, AnalyticsDimensionKinds.Credential, "k").ConfigureAwait(false);
                        await InsertDimensionAsync(db, 1, start, AnalyticsDimensionKinds.StatusCode, "200").ConfigureAwait(false);
                    }
                    DateTime hour = AnalyticsTiers.Floor(now, 60);
                    for (int b = 0; b < 40; b++)
                        await InsertDimensionAsync(db, 60, hour.AddHours(-b), AnalyticsDimensionKinds.StatusCode, "200").ConfigureAwait(false);

                    AnalyticsStorageService service = new AnalyticsStorageService(db.Driver, new SwitchboardSettings(), null);
                    service.ChunkRows = 25;
                    AnalyticsStorageMeasurement m = await service.MeasureAsync().ConfigureAwait(false);
                    long tables = 0;
                    if (db.IsPostgres)
                    {
                        // Autovacuum can add a free space or visibility map page to a table at any time, so the sizes are
                        // compared with a measurement during which the tables did not change.
                        for (int attempt = 0; ; attempt++)
                        {
                            tables = await TableBytesAsync(db).ConfigureAwait(false);
                            m = await service.MeasureAsync().ConfigureAwait(false);
                            if (await TableBytesAsync(db).ConfigureAwait(false) == tables) break;
                            Check.True(attempt < 20, "the tables stopped growing");
                            await Task.Delay(250).ConfigureAwait(false);
                        }
                    }

                    AnalyticsStorageGroupMeasurement rh = M(m, StorageGroupEnum.RequestHistory);
                    Check.Equal(await db.ScalarRawAsync("SELECT COUNT(*) FROM request_history").ConfigureAwait(false), rh.Rows, "request history rows");
                    Check.Equal(1200L, rh.Rows, "1200 rows");
                    Check.True(Math.Abs(rh.RowsPerDay - 120) < 0.001, "rows of the last day: " + rh.RowsPerDay);
                    Check.True(Math.Abs(rh.ErrorShare - 0.25) < 0.001, "error share: " + rh.ErrorShare);
                    Check.Equal(300L, M(m, StorageGroupEnum.ManagementHistory).Rows, "management history rows");
                    Check.Equal(0L, M(m, StorageGroupEnum.TcpSessionHistory).Rows, "no TCP sessions");

                    AnalyticsStorageGroupMeasurement dims = M(m, StorageGroupEnum.DimensionCounts);
                    Check.Equal(160L, dims.Rows, "dimension rows");
                    AnalyticsStorageTierMeasurement minuteTier = dims.Tiers.First(t => t.BucketMinutes == 1);
                    Check.Equal(120L, minuteTier.Rows, "minute rows");
                    Check.True(minuteTier.RowsPerBucket > 3.5 && minuteTier.RowsPerBucket < 4.001, "about 4 rows per recent minute bucket: " + minuteTier.RowsPerBucket);
                    Check.True(Math.Abs(minuteTier.ClientShare - 0.75) < 0.001, "client share: " + minuteTier.ClientShare);
                    Check.Equal(40L, dims.Tiers.First(t => t.BucketMinutes == 60).Rows, "hour rows");
                    Check.True(dims.Tiers.All(t => t.Rows == 0 || t.BytesPerRow > 0), "row sizes measured");

                    AnalyticsStorageGroupMeasurement other = M(m, StorageGroupEnum.Other);
                    Check.True(other.Tables.Contains("origin_servers") && other.Tables.Contains("analytics_instances"), "other tables: " + String.Join(",", other.Tables));
                    Check.False(other.Tables.Contains("request_history"), "known tables are not other");

                    Check.True(m.DatabaseBytes > 0, "database size");
                    long groupBytes = m.Groups.Sum(g => g.Bytes);
                    if (db.IsPostgres)
                    {
                        Check.Equal("Postgres", m.DatabaseType, "type");
                        Check.False(m.Estimated, "measured per table");
                        Check.True(m.UnusedBytes == null && m.FreeDiskBytes == null && m.DiskBytes == null, "no file figures");
                        Check.Equal(tables, groupBytes, "groups are the tables' sizes");
                        Check.True(groupBytes <= m.DatabaseBytes, "tables within the database");
                    }
                    else
                    {
                        Check.Equal("Sqlite", m.DatabaseType, "type");
                        Check.True(m.Estimated, "estimated split");
                        Check.True(m.UnusedBytes != null, "free pages");
                        Check.True(m.FreeDiskBytes > 0 && m.DiskBytes >= m.FreeDiskBytes, "free disk read: " + m.FreeDiskBytes + " of " + m.DiskBytes);
                        long used = m.DatabaseBytes - m.UnusedBytes!.Value;
                        Check.True(Math.Abs(groupBytes - used) <= 64, "groups split the used pages: " + groupBytes + " vs " + used);
                        Check.True(rh.Bytes > M(m, StorageGroupEnum.ManagementHistory).Bytes, "more history rows take more bytes");
                    }

                    AnalyticsStorageResponse r = await service.GetAsync().ConfigureAwait(false);
                    Check.Equal(10, r.Groups.Count, "ten groups");
                    Check.Equal(r.Groups.Sum(g => g.Rows), r.Rows, "rows");
                    Check.True(r.Tips.Any(t => t.Tip == StorageTipEnum.CaptureClients), "client tip from the stored client rows");
                }),

                DbCase(s, "UnknownRefused", "A table, column, or filter outside the known set is refused before any SQL runs", async db =>
                {
                    await Check.ThrowsAsync<ArgumentException>(() => db.Driver.CountStorageRowsAsync(new StorageRowQuery("users; drop table x", null, null)), "table").ConfigureAwait(false);
                    await Check.ThrowsAsync<ArgumentException>(() => db.Driver.ReadStorageOldestAsync(new StorageRowQuery("request_history", "timestamp_utc)--", null)), "column").ConfigureAwait(false);
                    await Check.ThrowsAsync<ArgumentException>(() => db.Driver.CountStorageRowsAsync(new StorageRowQuery("request_history", "timestamp_utc", null).WithFilter(StorageRowFilterEnum.ClientDimensions)), "filter").ConfigureAwait(false);
                    Check.Equal(0L, await db.Driver.CountStorageRowsAsync(new StorageRowQuery("request_history", "timestamp_utc", null)).ConfigureAwait(false), "known table counts");
                    Check.True(await db.Driver.SampleStorageRowBytesAsync(new StorageRowQuery("request_history", "timestamp_utc", null)).ConfigureAwait(false) == null, "no rows, no sample");
                }),

                DbCase(s, "Cache", "Requests reuse the measurement; a stale one is replaced in the background, the request is not held", async db =>
                {
                    DateTime now = DateTime.UtcNow;
                    AnalyticsStorageService service = new AnalyticsStorageService(db.Driver, new SwitchboardSettings(), null, () => now);
                    try
                    {
                        AnalyticsStorageResponse first = await service.GetAsync().ConfigureAwait(false);
                        await db.Driver.InsertRequestHistoryBatchAsync(new List<RequestHistory> { new RequestHistory { HttpMethod = "GET", RequestPath = "/x", StatusCode = 200, Success = true, TimestampUtc = now } }).ConfigureAwait(false);
                        AnalyticsStorageResponse second = await service.GetAsync().ConfigureAwait(false);
                        Check.Equal(first.MeasuredUtc, second.MeasuredUtc, "same measurement");
                        Check.Equal(0L, Group(second, StorageGroupEnum.RequestHistory).Rows, "not measured again");

                        now = now.AddMinutes(6);
                        AnalyticsStorageResponse stale = await service.GetAsync().ConfigureAwait(false);
                        Check.Equal(first.MeasuredUtc, stale.MeasuredUtc, "the stale one is answered");
                        bool replaced = false;
                        for (int i = 0; i < 100 && !replaced; i++)
                        {
                            await Task.Delay(100).ConfigureAwait(false);
                            replaced = service.LastMeasurement != null && service.LastMeasurement.MeasuredUtc > first.MeasuredUtc;
                        }
                        Check.True(replaced, "measured again in the background");
                        Check.Equal(1L, Group(await service.GetAsync().ConfigureAwait(false), StorageGroupEnum.RequestHistory).Rows, "the new row");
                        Check.True(service.DatabaseBytes > 0, "database bytes for the gauge");
                    }
                    finally
                    {
                        service.Dispose();
                    }
                }),

                HttpCase(s, "Route", "GET /analytics/storage: any credential, read-only included; 401 without one; the contract's fields; DatabaseBytes in the catalog", async h =>
                {
                    for (int i = 0; i < 5; i++)
                    {
                        using (HttpResponseMessage r = await _Http.GetAsync(h.Url("/")).ConfigureAwait(false)) { }
                    }
                    Resp none = await Send(h, "/analytics/storage", null).ConfigureAwait(false);
                    Check.Equal(401, none.Status, "no credential");

                    Resp admin = await Send(h, "/users", AdminToken, "POST", "{\"Username\":\"ro\",\"Email\":\"ro@example.com\",\"FirstName\":\"R\",\"LastName\":\"O\",\"Active\":true,\"IsAdmin\":false}").ConfigureAwait(false);
                    Check.Equal(201, admin.Status, "user: " + admin.Body);
                    string userGuid = (string)JsonNode.Parse(admin.Body)!["GUID"]!;
                    Resp cred = await Send(h, "/credentials", AdminToken, "POST", "{\"UserGUID\":\"" + userGuid + "\",\"Name\":\"ro\",\"Active\":true,\"IsReadOnly\":true}").ConfigureAwait(false);
                    Check.True(cred.Status == 200 || cred.Status == 201, "credential: " + cred.Body);
                    string token = (string)JsonNode.Parse(cred.Body)!["BearerToken"]!;

                    Resp read = await Send(h, "/analytics/storage", token).ConfigureAwait(false);
                    Check.Equal(200, read.Status, "read-only: " + read.Body);
                    JsonNode body = JsonNode.Parse(read.Body)!;
                    foreach (string field in new string[] { "MeasuredUtc", "MeasureMs", "DatabaseType", "DatabaseBytes", "UnusedBytes", "FreeDiskBytes", "DiskBytes", "Estimated", "Rows", "GrowthBytesPerDay", "ProjectedBytes", "Unbounded", "ActiveSeries", "MaxSeries", "CaptureClients", "Warnings", "Tiers", "Groups", "Tips" })
                        Check.True(body.AsObject().ContainsKey(field), "field " + field);
                    Check.Equal(4, body["Tiers"]!.AsArray().Count, "tiers");
                    Check.Equal(10, body["Groups"]!.AsArray().Count, "groups");
                    Check.Equal("AnalyticsRollups", (string)body["Groups"]![0]!["Group"]!, "first group");
                    Check.Equal("Other", (string)body["Groups"]![9]!["Group"]!, "last group");
                    Check.True((long)body["DatabaseBytes"]! > 0, "size");
                    JsonNode rollups = body["Groups"]![0]!;
                    Check.True(rollups.AsObject().ContainsKey("RetentionDays") && rollups["RetentionDays"] == null, "null RetentionDays serialized");

                    Resp catalog = await Send(h, "/analytics/catalog?range=hour", token).ConfigureAwait(false);
                    Check.True(catalog.Body.Contains("\"DatabaseBytes\"", StringComparison.Ordinal), "gauge in the catalog");

                    Resp openApi = await Send(h, "/openapi.json", AdminToken).ConfigureAwait(false);
                    Check.Equal(200, openApi.Status, "OpenAPI document");
                    Check.True(openApi.Body.Contains(Base + "/analytics/storage", StringComparison.Ordinal), "documented");
                    Check.True(openApi.Body.Contains("AnalyticsStorageResponse", StringComparison.Ordinal), "schema");
                })
            };
            return new TestSuiteDescriptor(s, "v7 storage utilization (AN-70): measurement and route", cases);
        }

        #endregion

        #region Private-Methods

        private static AnalyticsStorageMeasurement Measurement()
        {
            return new AnalyticsStorageMeasurement { MeasuredUtc = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc), DatabaseType = "Sqlite", Estimated = true };
        }

        private static AnalyticsStorageGroupMeasurement Bucketed(StorageGroupEnum group, double rowsPerBucket, double bytesPerRow, double clientShare)
        {
            AnalyticsStorageGroupMeasurement g = new AnalyticsStorageGroupMeasurement { Group = group };
            foreach (int tier in AnalyticsTiers.Minutes)
                g.Tiers.Add(new AnalyticsStorageTierMeasurement { BucketMinutes = tier, RowsPerBucket = rowsPerBucket, BytesPerRow = bytesPerRow, ClientShare = clientShare });
            return g;
        }

        private static AnalyticsStorageGroupMeasurement History(StorageGroupEnum group, long rows, double rowsPerDay, long bytesPerRow, double errorShare = 0)
        {
            return new AnalyticsStorageGroupMeasurement { Group = group, Rows = rows, Bytes = rows * bytesPerRow, BytesPerRow = bytesPerRow, RowsPerDay = rowsPerDay, ErrorShare = errorShare };
        }

        private static AnalyticsStorageGroup Group(AnalyticsStorageResponse r, StorageGroupEnum group)
        {
            AnalyticsStorageGroup? g = r.Groups.FirstOrDefault(x => x.Group == group);
            Check.True(g != null, "group " + group);
            return g!;
        }

        private static Task<long> TableBytesAsync(TempDatabase db)
        {
            return db.ScalarRawAsync("SELECT SUM(pg_total_relation_size(c.oid))::bigint FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'r' AND n.nspname = current_schema()");
        }

        private static AnalyticsStorageGroupMeasurement M(AnalyticsStorageMeasurement m, StorageGroupEnum group)
        {
            AnalyticsStorageGroupMeasurement? g = m.Groups.FirstOrDefault(x => x.Group == group);
            Check.True(g != null, "group " + group);
            return g!;
        }

        private static AnalyticsStorageTip Tip(AnalyticsStorageResponse r, StorageTipEnum tip)
        {
            AnalyticsStorageTip? t = r.Tips.FirstOrDefault(x => x.Tip == tip);
            Check.True(t != null, "tip " + tip + " in " + String.Join(",", r.Tips.Select(x => x.Tip)));
            return t!;
        }

        private static Task<int> InsertDimensionAsync(TempDatabase db, int tier, DateTime start, string kind, string value)
        {
            string sql = "INSERT INTO analytics_dimension_counts (bucket_minutes, bucket_start_utc, instance_id, kind, listener_id, endpoint_identifier, dimension_value, request_count) VALUES ("
                + tier.ToString(CultureInfo.InvariantCulture) + ", '" + start.ToString("o", CultureInfo.InvariantCulture) + "', 'node-a', '" + kind + "', 'default', 'ep', '" + value + "', 1)";
            return db.ExecuteRawAsync(sql);
        }

        private static TestCaseDescriptor DbCase(string suiteId, string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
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

        private static TestCaseDescriptor HttpCase(string suiteId, string caseId, string name, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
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

        private static async Task<Resp> Send(ProxyHarness h, string path, string? token, string method = "GET", string? body = null)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(Base + path)))
            {
                if (token != null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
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

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; } = 0;

            public string Body { get; set; } = "";
        }

        #endregion
    }
}
