namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// OpenAPI descriptions of the analytics routes (v7, F4 and F5; ANALYTICS.md is the contract).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Analytics

        private void AddAnalyticsSchemas(Dictionary<string, object> schemas)
        {
            schemas["LatencySummary"] = Obj(new Dictionary<string, object>
            {
                ["Count"] = Prop("integer", "Values summarized.", format: "int64"),
                ["P50"] = Prop("number", "Median in milliseconds (3 decimals); null when not asked for or no values.", format: "double", nullable: true),
                ["P95"] = Prop("number", "95th percentile in milliseconds.", format: "double", nullable: true),
                ["P99"] = Prop("number", "99th percentile in milliseconds.", format: "double", nullable: true),
                ["P999"] = Prop("number", "99.9th percentile in milliseconds.", format: "double", nullable: true),
                ["Avg"] = Prop("number", "Mean in milliseconds (exact).", format: "double", nullable: true),
                ["Max"] = Prop("number", "Largest value in milliseconds (exact).", format: "double", nullable: true)
            });

            schemas["AnalyticsInstanceStatus"] = Obj(new Dictionary<string, object>
            {
                ["InstanceId"] = Prop("string", "Instance id."),
                ["LastFlushUtc"] = Prop("string", "Last flush (UTC).", format: "date-time", nullable: true),
                ["IsAlive"] = Prop("boolean", "Flushed within the last two flush intervals."),
                ["Version"] = Prop("string", "Switchboard version of the instance.", nullable: true)
            });

            schemas["AnalyticsSeriesPoint"] = Obj(new Dictionary<string, object>
            {
                ["BucketStartUtc"] = Prop("string", "Bucket start (UTC).", format: "date-time"),
                ["Open"] = Prop("boolean", "The bucket is still filling; per-second rates divide by the seconds elapsed."),
                ["Count"] = Prop("integer", "Requests and TCP connections.", format: "int64"),
                ["SuccessCount"] = Prop("integer", "Status class Success.", format: "int64"),
                ["ClientErrorCount"] = Prop("integer", "Status class ClientError.", format: "int64"),
                ["ServerErrorCount"] = Prop("integer", "Status class ServerError.", format: "int64"),
                ["ErrorRate"] = Prop("number", "Errors over Count (4 decimals).", format: "double"),
                ["RequestsPerSecond"] = Prop("number", "Count per second.", format: "double"),
                ["BytesIn"] = Prop("integer", "Bytes from clients.", format: "int64"),
                ["BytesOut"] = Prop("integer", "Bytes to clients.", format: "int64"),
                ["BytesInPerSecond"] = Prop("number", "BytesIn per second.", format: "double"),
                ["BytesOutPerSecond"] = Prop("number", "BytesOut per second.", format: "double"),
                ["Latency"] = NullableSchema(SchemaRef("LatencySummary"), "With metric=latency; null otherwise or without values."),
                ["PeakConcurrent"] = Prop("integer", "Exact peak concurrency; null (not recorded).", format: "int64", nullable: true),
                ["AverageConcurrent"] = Prop("number", "With metric=concurrency: request time over the bucket's seconds.", format: "double", nullable: true),
                ["CounterValue"] = Prop("integer", "With metric=counter.", format: "int64", nullable: true),
                ["CounterPerSecond"] = Prop("number", "With metric=counter.", format: "double", nullable: true)
            });

            schemas["AnalyticsSeries"] = Obj(new Dictionary<string, object>
            {
                ["Name"] = Prop("string", "The group value, (other), or All when ungrouped."),
                ["Dimension"] = EnumSchema<AnalyticsDimensionEnum>("The groupBy dimension; null when ungrouped.", true),
                ["Value"] = Prop("string", "The group value; null for (other) and when ungrouped.", nullable: true),
                ["Other"] = Prop("boolean", "Groups past top merged."),
                ["SetupMeasured"] = Prop("boolean", "False when HTTP/3 origin connections were left out of originDns, originConnect, or originTls."),
                ["Points"] = ArrayOf(SchemaRef("AnalyticsSeriesPoint"), AnalyticsReader.MaxPoints, "Every bucket of the window, oldest first.")
            });

            schemas["AnalyticsSeriesTotals"] = Obj(new Dictionary<string, object>
            {
                ["Count"] = Prop("integer", "Over the window, every group.", format: "int64"),
                ["SuccessCount"] = Prop("integer", "Status class Success.", format: "int64"),
                ["ClientErrorCount"] = Prop("integer", "Status class ClientError.", format: "int64"),
                ["ServerErrorCount"] = Prop("integer", "Status class ServerError.", format: "int64"),
                ["ErrorRate"] = Prop("number", "Errors over Count.", format: "double"),
                ["PeakRequestsPerSecond"] = Prop("number", "Highest bucket rate; null without traffic.", format: "double", nullable: true),
                ["PeakBucketStartUtc"] = Prop("string", "Bucket of the peak.", format: "date-time", nullable: true),
                ["BytesIn"] = Prop("integer", "Bytes from clients.", format: "int64"),
                ["BytesOut"] = Prop("integer", "Bytes to clients.", format: "int64"),
                ["Latency"] = NullableSchema(SchemaRef("LatencySummary"), "Merged over the window, with metric=latency."),
                ["PeakConcurrent"] = Prop("integer", "Null (not recorded).", format: "int64", nullable: true),
                ["AverageConcurrent"] = Prop("number", "With metric=concurrency.", format: "double", nullable: true),
                ["CounterValue"] = Prop("integer", "With metric=counter.", format: "int64", nullable: true)
            });

            schemas["AnalyticsSeriesResponse"] = AnalyticsWindow(new Dictionary<string, object>
            {
                ["Metric"] = EnumSchema<AnalyticsMetricEnum>("Metric.", false),
                ["Latency"] = EnumSchema<LatencyKindEnum>("Latency kind with metric=latency; null otherwise.", true),
                ["Percentiles"] = NullableSchema(ArrayOf(EnumSchema<PercentileEnum>("Percentile.", false), 6, "Fields filled in each LatencySummary, with metric=latency."), "Null unless metric=latency."),
                ["Counter"] = Prop("string", "Counter name with metric=counter.", nullable: true),
                ["GroupBy"] = EnumSchema<AnalyticsDimensionEnum>("Dimension.", false),
                ["Top"] = Prop("integer", "Groups shown before (other).", format: "int32"),
                ["GroupCount"] = Prop("integer", "Distinct groups in the window.", format: "int32"),
                ["Totals"] = SchemaRef("AnalyticsSeriesTotals"),
                ["Series"] = ArrayOf(SchemaRef("AnalyticsSeries"), AnalyticsQuery.MaxTop + 1, "Top groups by the metric's total, then (other).")
            });

            schemas["AnalyticsBreakdownRow"] = Obj(new Dictionary<string, object>
            {
                ["Value"] = Prop("string", "Group value; null for (other).", nullable: true),
                ["Other"] = Prop("boolean", "Rows past top merged."),
                ["Count"] = Prop("integer", "Requests, connections, setups, or counted values.", format: "int64"),
                ["SharePercent"] = Prop("number", "Count over TotalCount (2 decimals).", format: "double"),
                ["SuccessCount"] = Prop("integer", "Status class Success.", format: "int64"),
                ["ClientErrorCount"] = Prop("integer", "Status class ClientError.", format: "int64"),
                ["ServerErrorCount"] = Prop("integer", "Status class ServerError.", format: "int64"),
                ["ErrorRate"] = Prop("number", "Errors over Count.", format: "double"),
                ["BytesIn"] = Prop("integer", "Bytes from clients.", format: "int64"),
                ["BytesOut"] = Prop("integer", "Bytes to clients.", format: "int64"),
                ["RequestBytesAvg"] = Prop("number", "Mean request body size.", format: "double"),
                ["RequestBytesP95"] = Prop("integer", "Upper bound of the size bucket holding the 95th percentile.", format: "int64", nullable: true),
                ["ResponseBytesAvg"] = Prop("number", "Mean response body size.", format: "double"),
                ["ResponseBytesP95"] = Prop("integer", "Upper bound of the size bucket holding the 95th percentile.", format: "int64", nullable: true),
                ["Total"] = NullableSchema(SchemaRef("LatencySummary"), "Total time."),
                ["Ttfb"] = NullableSchema(SchemaRef("LatencySummary"), "Time to first byte."),
                ["Origin"] = NullableSchema(SchemaRef("LatencySummary"), "Origin time."),
                ["Latency"] = NullableSchema(SchemaRef("LatencySummary"), "The latency parameter's kind."),
                ["SetupMeasured"] = Prop("boolean", "As in series.")
            });

            schemas["AnalyticsBreakdownResponse"] = AnalyticsWindow(new Dictionary<string, object>
            {
                ["GroupBy"] = EnumSchema<AnalyticsDimensionEnum>("Dimension.", false),
                ["OrderBy"] = EnumSchema<AnalyticsOrderByEnum>("Ordering.", false),
                ["Latency"] = EnumSchema<LatencyKindEnum>("Latency kind of each row's Latency.", false),
                ["Top"] = Prop("integer", "Rows shown before (other).", format: "int32"),
                ["Applicable"] = Prop("boolean", "False for the client breakdowns when CaptureClients is off (no rows)."),
                ["Estimated"] = Prop("boolean", "Counts come from the bounded sketch (host and client breakdowns)."),
                ["TotalCount"] = Prop("integer", "Count over every group.", format: "int64"),
                ["GroupCount"] = Prop("integer", "Distinct groups.", format: "int32"),
                ["Rows"] = ArrayOf(SchemaRef("AnalyticsBreakdownRow"), AnalyticsQuery.MaxTop + 1, "Top rows, then one (other) row.")
            });

            schemas["AnalyticsHistogramBin"] = Obj(new Dictionary<string, object>
            {
                ["LowerBound"] = Prop("number", "Inclusive lower bound (ms or bytes).", format: "double"),
                ["UpperBound"] = Prop("number", "Exclusive upper bound.", format: "double"),
                ["Count"] = Prop("integer", "Values in the bin; 0 for a merged run of empty buckets.", format: "int64")
            });

            schemas["AnalyticsHistogramResponse"] = AnalyticsWindow(new Dictionary<string, object>
            {
                ["Measure"] = EnumSchema<HistogramMeasureEnum>("Measure.", false),
                ["Unit"] = EnumSchema<AnalyticsUnitEnum>("Ms or Bytes.", false),
                ["Count"] = Prop("integer", "Values.", format: "int64"),
                ["Summary"] = NullableSchema(SchemaRef("LatencySummary"), "For latency measures; null for sizes."),
                ["SetupMeasured"] = Prop("boolean", "As in series."),
                ["Bins"] = ArrayOf(SchemaRef("AnalyticsHistogramBin"), AnalyticsQueryService.MaxBins, "Ascending.")
            });

            schemas["AnalyticsGaugePoint"] = Obj(new Dictionary<string, object>
            {
                ["BucketStartUtc"] = Prop("string", "Bucket start (UTC).", format: "date-time"),
                ["Open"] = Prop("boolean", "The bucket is still filling."),
                ["Last"] = Prop("number", "Last reading; null when SampleCount is 0.", format: "double", nullable: true),
                ["Min"] = Prop("number", "Smallest reading.", format: "double", nullable: true),
                ["Max"] = Prop("number", "Largest reading.", format: "double", nullable: true),
                ["Average"] = Prop("number", "Mean reading.", format: "double", nullable: true),
                ["Sum"] = Prop("number", "Sum of readings.", format: "double", nullable: true),
                ["SampleCount"] = Prop("integer", "Readings; 0 is a gap.", format: "int64")
            });

            schemas["AnalyticsGaugeSeries"] = Obj(new Dictionary<string, object>
            {
                ["Gauge"] = Prop("string", "Gauge name."),
                ["Dimension"] = EnumSchema<AnalyticsDimensionEnum>("Group dimension; null when ungrouped.", true),
                ["Value"] = Prop("string", "Group value; null when ungrouped.", nullable: true),
                ["Scope"] = EnumSchema<GaugeScopeEnum>("Instance or Shared.", false),
                ["Kind"] = EnumSchema<GaugeKindEnum>("Level or Delta.", false),
                ["Unit"] = EnumSchema<AnalyticsUnitEnum>("Unit.", false),
                ["Points"] = ArrayOf(SchemaRef("AnalyticsGaugePoint"), AnalyticsReader.MaxPoints, "Every bucket of the window.")
            });

            schemas["AnalyticsGaugesResponse"] = AnalyticsWindow(new Dictionary<string, object>
            {
                ["GroupBy"] = EnumSchema<AnalyticsDimensionEnum>("Dimension.", false),
                ["Top"] = Prop("integer", "Groups per gauge.", format: "int32"),
                ["GroupCount"] = Prop("integer", "Groups across all requested gauges.", format: "int32"),
                ["Series"] = ArrayOf(SchemaRef("AnalyticsGaugeSeries"), AnalyticsQuery.MaxGauges * AnalyticsQuery.MaxTop, "Per gauge, the top groups by highest Average.")
            });

            schemas["AnalyticsGaugeDefinition"] = Obj(new Dictionary<string, object>
            {
                ["Name"] = Prop("string", "Gauge name."),
                ["Dimensions"] = ArrayOf(EnumSchema<AnalyticsDimensionEnum>("Dimension.", false), 4, "Dimensions it keeps."),
                ["Scope"] = EnumSchema<GaugeScopeEnum>("Instance or Shared.", false),
                ["Kind"] = EnumSchema<GaugeKindEnum>("Level or Delta.", false),
                ["Unit"] = EnumSchema<AnalyticsUnitEnum>("Unit.", false)
            });

            schemas["AnalyticsCounterDefinition"] = Obj(new Dictionary<string, object>
            {
                ["Name"] = Prop("string", "Counter name."),
                ["Dimensions"] = ArrayOf(EnumSchema<AnalyticsDimensionEnum>("Dimension.", false), 8, "Dimensions it keeps.")
            });

            schemas["AnalyticsCatalogValue"] = Obj(new Dictionary<string, object>
            {
                ["Value"] = Prop("string", "Value."),
                ["Count"] = Prop("integer", "Records in the window.", format: "int64")
            });

            schemas["AnalyticsCatalogListener"] = Obj(new Dictionary<string, object>
            {
                ["Value"] = Prop("string", "Listener id."),
                ["Type"] = EnumSchema<ListenerTypeEnum>("Http or Tcp.", false),
                ["Count"] = Prop("integer", "Records in the window.", format: "int64"),
                ["MaxConnections"] = Prop("integer", "TCP listener limit; null for 0 and for HTTP.", format: "int32", nullable: true)
            });

            schemas["AnalyticsTierInfo"] = Obj(new Dictionary<string, object>
            {
                ["Resolution"] = EnumSchema<AnalyticsResolutionEnum>("Tier name.", false),
                ["BucketMinutes"] = Prop("integer", "1, 15, 60, or 360.", format: "int32"),
                ["BucketSeconds"] = Prop("integer", "BucketMinutes times 60.", format: "int32"),
                ["RetentionHours"] = Prop("integer", "Retention.", format: "int32"),
                ["OldestBucketUtc"] = Prop("string", "Oldest stored bucket; null when none.", format: "date-time", nullable: true)
            });

            schemas["AnalyticsSettings"] = Obj(new Dictionary<string, object>
            {
                ["Enable"] = Prop("boolean", "Record analytics."),
                ["InstanceId"] = Prop("string", "Instance id; null for the machine name and management port.", nullable: true),
                ["FlushIntervalSeconds"] = Prop("integer", "5 to 60.", format: "int32"),
                ["SampleIntervalSeconds"] = Prop("integer", "10 to 3600.", format: "int32"),
                ["MinuteRetentionHours"] = Prop("integer", "1 to 168.", format: "int32"),
                ["QuarterHourRetentionDays"] = Prop("integer", "1 to 90.", format: "int32"),
                ["HourRetentionDays"] = Prop("integer", "1 to 400.", format: "int32"),
                ["SixHourRetentionDays"] = Prop("integer", "1 to 3650.", format: "int32"),
                ["MaxSeries"] = Prop("integer", "100 to 100000.", format: "int32"),
                ["RecorderStripes"] = Prop("integer", "0 (one per core, at most 8), or 1 to 64.", format: "int32"),
                ["ExcludePaths"] = ArrayOf(Prop("string", "Glob.", null), 64, "Gateway paths not recorded."),
                ["SlowRequestThresholdMs"] = Prop("integer", "1 to 600000.", format: "int32"),
                ["SlowRequestMaxPerMinute"] = Prop("integer", "0 to 10000.", format: "int32"),
                ["SlowRequestRetentionDays"] = Prop("integer", "1 to 90.", format: "int32"),
                ["CaptureClients"] = Prop("boolean", "Store client identities for the client breakdowns."),
                ["LargeBodyThresholdBytes"] = Prop("integer", "1048576 to 1099511627776.", format: "int64")
            });

            schemas["AnalyticsCatalogResponse"] = AnalyticsWindow(new Dictionary<string, object>
            {
                ["Enable"] = Prop("boolean", "Analytics.Enable now."),
                ["CaptureClients"] = Prop("boolean", "Analytics.CaptureClients now."),
                ["InstanceId"] = Prop("string", "The answering instance."),
                ["GrafanaUrl"] = Prop("string", "Telemetry.GrafanaUrl when telemetry and metrics export are enabled; null when no Grafana URL is set or metrics are not exported.", nullable: true),
                ["Protocols"] = ArrayOf(EnumSchema<AnalyticsProtocolEnum>("Protocol.", false), 8, "Every protocol value, in order."),
                ["Listeners"] = ArrayOf(SchemaRef("AnalyticsCatalogListener"), AnalyticsQueryService.MaxCatalogValues, "By Count descending, then configured listeners without records."),
                ["ListenerCount"] = Prop("integer", "Full count.", format: "int32"),
                ["Endpoints"] = ArrayOf(SchemaRef("AnalyticsCatalogValue"), AnalyticsQueryService.MaxCatalogValues, "By Count descending."),
                ["EndpointCount"] = Prop("integer", "Full count.", format: "int32"),
                ["TcpEndpoints"] = ArrayOf(SchemaRef("AnalyticsCatalogValue"), AnalyticsQueryService.MaxCatalogValues, "By Count descending."),
                ["TcpEndpointCount"] = Prop("integer", "Full count.", format: "int32"),
                ["Origins"] = ArrayOf(SchemaRef("AnalyticsCatalogValue"), AnalyticsQueryService.MaxCatalogValues, "By Count descending."),
                ["OriginCount"] = Prop("integer", "Full count.", format: "int32"),
                ["Tiers"] = ArrayOf(SchemaRef("AnalyticsTierInfo"), 4, "Finest first."),
                ["StoredBytes"] = Prop("integer", "Approximate bytes of the analytics tables; null when the database cannot report it.", format: "int64", nullable: true),
                ["SeriesCount"] = Prop("integer", "Distinct series keys in the window.", format: "int32"),
                ["OverflowedSeries"] = Prop("integer", "Series folded into (other) by MaxSeries on this instance since it started.", format: "int64"),
                ["Gauges"] = ArrayOf(SchemaRef("AnalyticsGaugeDefinition"), AnalyticsGaugeNames.Definitions.Count, "Every gauge."),
                ["Counters"] = ArrayOf(SchemaRef("AnalyticsCounterDefinition"), AnalyticsCounterNames.Definitions.Count, "Every counter."),
                ["Settings"] = SchemaRef("AnalyticsSettings")
            });

            schemas["AnalyticsResetResponse"] = Obj(new Dictionary<string, object>
            {
                ["DeletedRows"] = Prop("integer", "Rows deleted.", format: "int64")
            });

            schemas["AnalyticsStorageTier"] = Obj(new Dictionary<string, object>
            {
                ["Resolution"] = EnumSchema<AnalyticsResolutionEnum>("Tier name.", false),
                ["BucketMinutes"] = Prop("integer", "1, 15, 60, or 360.", format: "int32"),
                ["RetentionHours"] = Prop("integer", "The tier's retention.", format: "int32"),
                ["Rows"] = Prop("integer", "Rows stored now, the bucketed groups together.", format: "int64"),
                ["Bytes"] = Prop("integer", "Bytes stored now.", format: "int64"),
                ["RowsPerBucket"] = Prop("number", "Rows one bucket holds at the current rate.", format: "double"),
                ["BytesPerBucket"] = Prop("integer", "Bytes one bucket holds at the current rate.", format: "int64"),
                ["ProjectedRows"] = Prop("integer", "RowsPerBucket times the buckets the tier keeps.", format: "int64"),
                ["ProjectedBytes"] = Prop("integer", "BytesPerBucket times the buckets the tier keeps.", format: "int64")
            });

            schemas["AnalyticsStorageGroup"] = Obj(new Dictionary<string, object>
            {
                ["Group"] = EnumSchema<StorageGroupEnum>("Table group.", false),
                ["Category"] = EnumSchema<StorageCategoryEnum>("Analytics, History, or Other.", false),
                ["Tables"] = ArrayOf(Prop("string", "Table name.", null), 64, "Tables in the group."),
                ["Rows"] = Prop("integer", "Rows stored.", format: "int64"),
                ["Bytes"] = Prop("integer", "Bytes stored, indexes included (estimated on SQLite).", format: "int64"),
                ["BytesPerRow"] = Prop("integer", "Bytes / Rows; the sizing figure when empty.", format: "int64"),
                ["RowsPerDay"] = Prop("integer", "Rows added per day at the current rate.", format: "int64"),
                ["GrowthBytesPerDay"] = Prop("integer", "Bytes added per day at the current rate.", format: "int64"),
                ["RetentionDays"] = Prop("integer", "History or slow request retention (0 keeps rows until deleted); null for bucketed groups and Other.", format: "int32", nullable: true),
                ["MaxRows"] = Prop("integer", "RequestHistory.MaxRecords when above 0; else null.", format: "int64", nullable: true),
                ["ProjectedRows"] = Prop("integer", "Rows at steady state.", format: "int64"),
                ["ProjectedBytes"] = Prop("integer", "Bytes at steady state.", format: "int64"),
                ["Unbounded"] = Prop("boolean", "Grows without a limit; the projection is the size after 365 more days.")
            });

            schemas["AnalyticsStorageTip"] = Obj(new Dictionary<string, object>
            {
                ["Tip"] = EnumSchema<StorageTipEnum>("The tip.", false),
                ["Setting"] = Prop("string", "Setting to change, as its sb.json path."),
                ["CurrentValue"] = Prop("string", "Value now as written in sb.json; null when set per policy.", nullable: true),
                ["SuggestedValue"] = Prop("string", "Suggested value as written in sb.json."),
                ["SavingsBytes"] = Prop("integer", "Estimated bytes saved at steady state.", format: "int64"),
                ["SavingsPercent"] = Prop("number", "Of ProjectedBytes, one decimal.", format: "double")
            });

            schemas["AnalyticsStorageResponse"] = Obj(new Dictionary<string, object>
            {
                ["MeasuredUtc"] = Prop("string", "When the row counts and sizes were measured (at most every five minutes).", format: "date-time"),
                ["MeasureMs"] = Prop("integer", "How long the measurement took.", format: "int64"),
                ["DatabaseType"] = Prop("string", "Sqlite or Postgres."),
                ["DatabaseBytes"] = Prop("integer", "Whole database: SQLite page_count times page_size, PostgreSQL pg_database_size.", format: "int64"),
                ["UnusedBytes"] = Prop("integer", "SQLite free pages inside the file; null on PostgreSQL.", format: "int64", nullable: true),
                ["FreeDiskBytes"] = Prop("integer", "Free space on the SQLite file's volume; null when unknown and on PostgreSQL.", format: "int64", nullable: true),
                ["DiskBytes"] = Prop("integer", "Size of the SQLite file's volume; null when unknown and on PostgreSQL.", format: "int64", nullable: true),
                ["Estimated"] = Prop("boolean", "Bytes per group are estimated (SQLite without dbstat)."),
                ["Rows"] = Prop("integer", "Rows in every table.", format: "int64"),
                ["GrowthBytesPerDay"] = Prop("integer", "Bytes added per day at the current rate, all groups.", format: "int64"),
                ["ProjectedBytes"] = Prop("integer", "Steady-state size at the configured retention.", format: "int64"),
                ["Unbounded"] = Prop("boolean", "Some group grows without a limit."),
                ["ActiveSeries"] = Prop("integer", "Series this instance holds in memory.", format: "int32"),
                ["MaxSeries"] = Prop("integer", "Analytics.MaxSeries.", format: "int32"),
                ["CaptureClients"] = Prop("boolean", "Analytics.CaptureClients."),
                ["Warnings"] = ArrayOf(EnumSchema<StorageWarningEnum>("Warning.", false), 4, "Conditions worth attention."),
                ["Tiers"] = ArrayOf(SchemaRef("AnalyticsStorageTier"), 4, "The bucketed groups together per tier, finest first."),
                ["Groups"] = ArrayOf(SchemaRef("AnalyticsStorageGroup"), 10, "Table groups in a fixed order."),
                ["Tips"] = ArrayOf(SchemaRef("AnalyticsStorageTip"), AnalyticsStorageProjection.MaxTips, "Ways to reduce storage, largest saving first.")
            });

            schemas["AnalyticsLiveListener"] = Obj(new Dictionary<string, object>
            {
                ["ListenerId"] = Prop("string", "Listener id."),
                ["Type"] = EnumSchema<ListenerTypeEnum>("Http or Tcp.", false),
                ["Bound"] = Prop("boolean", "Accepting connections now."),
                ["RequestsPerSecond"] = Prop("number", "Over the last 10 seconds.", format: "double"),
                ["ActiveRequests"] = Prop("integer", "HTTP requests in flight, or open TCP connections.", format: "int64"),
                ["OpenConnections"] = Prop("integer", "Open client connections.", format: "int64"),
                ["PeakConnectionsLastHour"] = Prop("integer", "Peak of OpenConnections over the last hour.", format: "int64"),
                ["MaxConnections"] = Prop("integer", "TCP listener limit; null when unlimited and for HTTP.", format: "int32", nullable: true)
            });

            schemas["AnalyticsLiveConnection"] = Obj(new Dictionary<string, object>
            {
                ["ListenerId"] = Prop("string", "Listener id."),
                ["Protocol"] = EnumSchema<AnalyticsProtocolEnum>("Protocol.", false),
                ["Open"] = Prop("integer", "Open now.", format: "int64"),
                ["PeakLastHour"] = Prop("integer", "Peak over the last hour.", format: "int64")
            });

            schemas["AnalyticsLiveDrainingOrigin"] = Obj(new Dictionary<string, object>
            {
                ["Identifier"] = Prop("string", "Origin."),
                ["DrainStartedUtc"] = Prop("string", "Drain start.", format: "date-time", nullable: true),
                ["InFlightRequests"] = Prop("integer", "HTTP requests in flight to it.", format: "int64"),
                ["TcpConnections"] = Prop("integer", "TCP connections open to it.", format: "int64"),
                ["WebSocketConnections"] = Prop("integer", "WebSockets open to it (also counted in InFlightRequests). 7.2.0.", format: "int64"),
                ["DeadlineUtc"] = Prop("string", "The drain's deadline; null when the drain gave none. 7.2.0.", format: "date-time", nullable: true),
                ["AffinityPinsUntilUtc"] = Prop("string", "Existing affinity pins are honored until then.", format: "date-time", nullable: true),
                ["Idle"] = Prop("boolean", "Nothing in flight and no pins left.")
            });

            schemas["AnalyticsLiveInstanceDrain"] = Obj(new Dictionary<string, object>
            {
                ["State"] = EnumSchema<InstanceStateEnum>("Readiness.", false),
                ["ChangedUtc"] = Prop("string", "Last state change.", format: "date-time"),
                ["InFlightRequests"] = Prop("integer", "HTTP requests in flight.", format: "int64"),
                ["TcpConnections"] = Prop("integer", "Open TCP connections.", format: "int64")
            });

            schemas["AnalyticsLiveInstance"] = Obj(new Dictionary<string, object>
            {
                ["InstanceId"] = Prop("string", "Instance id."),
                ["IsAlive"] = Prop("boolean", "Flushed within the last two flush intervals."),
                ["LastSampleUtc"] = Prop("string", "Its latest stored data.", format: "date-time", nullable: true),
                ["State"] = EnumSchema<InstanceStateEnum>("From the Instance* gauges; null when unknown.", true),
                ["RequestsPerSecond"] = Prop("number", "From its latest complete minute; null when not alive.", format: "double", nullable: true),
                ["OpenConnections"] = Prop("integer", "From the ConnectionsOpen gauge; null when unknown.", format: "int64", nullable: true)
            });

            schemas["AnalyticsLiveResponse"] = Obj(new Dictionary<string, object>
            {
                ["AsOfUtc"] = Prop("string", "When the values were read.", format: "date-time"),
                ["InstanceId"] = Prop("string", "This instance."),
                ["State"] = EnumSchema<InstanceStateEnum>("Readiness.", false),
                ["RequestsPerSecond"] = Prop("number", "HTTP requests and TCP connections ended per second over the last 10 seconds.", format: "double"),
                ["ActiveRequests"] = Prop("integer", "HTTP requests in flight plus open TCP connections.", format: "int64"),
                ["OpenConnections"] = Prop("integer", "Open client connections, all listeners.", format: "int64"),
                ["WebSocketTunnelsOpen"] = Prop("integer", "Open WebSocket tunnels.", format: "int64"),
                ["SseStreamsOpen"] = Prop("integer", "Server-sent event streams being relayed.", format: "int64"),
                ["Listeners"] = ArrayOf(SchemaRef("AnalyticsLiveListener"), AnalyticsQueryService.MaxLiveItems, "By id."),
                ["ListenerCount"] = Prop("integer", "Full count.", format: "int32"),
                ["Connections"] = ArrayOf(SchemaRef("AnalyticsLiveConnection"), AnalyticsQueryService.MaxLiveConnections, "One per listener and protocol."),
                ["ConnectionCount"] = Prop("integer", "Full count.", format: "int32"),
                ["DrainingOrigins"] = ArrayOf(SchemaRef("AnalyticsLiveDrainingOrigin"), AnalyticsQueryService.MaxLiveItems, "By identifier."),
                ["DrainingOriginCount"] = Prop("integer", "Full count.", format: "int32"),
                ["InstanceDrain"] = SchemaRef("AnalyticsLiveInstanceDrain"),
                ["OtherInstances"] = ArrayOf(SchemaRef("AnalyticsLiveInstance"), AnalyticsQueryService.MaxLiveItems, "By id; no call is made to them."),
                ["OtherInstanceCount"] = Prop("integer", "Full count.", format: "int32")
            });
        }

        private void AddAnalyticsPaths(Dictionary<string, object> paths, string basePath)
        {
            const string tag = "Analytics";

            List<object> series = WindowParameters(true);
            series.Add(QueryParameter("metric", EnumSchema<AnalyticsMetricEnum>(null, false, "requests"), "What to chart."));
            series.Add(QueryParameter("latency", EnumSchema<LatencyKindEnum>(null, false, "total"), "Latency kind with metric=latency; setup kinds accept only the dimensions they keep."));
            series.Add(QueryParameter("percentiles", StringSchema(), "Comma-separated p50, p95, p99, p999, avg, max; default p50,p95,p99,p999,avg."));
            series.Add(QueryParameter("counter", StringSchema(), "Counter name, required with metric=counter (see Counters in the catalog)."));
            series.Add(QueryParameter("groupBy", DimensionSchema(AnalyticsQuery.SeriesGroupBy, "none"), "Split into one series per value."));
            series.Add(QueryParameter("top", IntegerSchema(8, AnalyticsQuery.MinTop, AnalyticsQuery.MaxTop), "Groups shown before (other)."));
            paths[basePath + "/analytics/series"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get an analytics time series",
                    "A time series over the window: every bucket present, the open one marked, groups past top merged into (other). Read-only credentials may read.",
                    "AnalyticsSeriesResponse", series)
            };

            List<object> breakdown = WindowParameters(true);
            breakdown.Add(QueryParameter("groupBy", DimensionSchema(AnalyticsQuery.BreakdownGroupBy, "endpoint"), "Dimension of the rows."));
            breakdown.Add(QueryParameter("orderBy", EnumSchema<AnalyticsOrderByEnum>(null, false, "count"), "Descending, except value (ascending)."));
            breakdown.Add(QueryParameter("latency", EnumSchema<LatencyKindEnum>(null, false, "total"), "Kind of each row's Latency."));
            breakdown.Add(QueryParameter("top", IntegerSchema(20, AnalyticsQuery.MinTop, AnalyticsQuery.MaxTop), "Rows shown before (other)."));
            paths[basePath + "/analytics/breakdown"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get an analytics breakdown",
                    "Totals per group over the window, ordered, with one (other) row for the rest. Read-only credentials may read.",
                    "AnalyticsBreakdownResponse", breakdown)
            };

            List<object> histogram = WindowParameters(true);
            histogram.Add(QueryParameter("measure", EnumSchema<HistogramMeasureEnum>(null, false, "total"), "A latency kind, requestBytes, or responseBytes."));
            paths[basePath + "/analytics/histogram"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get an analytics histogram",
                    "The merged distribution for the filters, in at most 120 bins. groupBy and top are 400. Read-only credentials may read.",
                    "AnalyticsHistogramResponse", histogram)
            };

            List<object> gauges = WindowParameters(false);
            gauges.Add(QueryParameter("metric", StringSchema(), "Required: 1 to 10 gauge names, comma-separated, case-insensitive."));
            gauges.Add(QueryParameter("groupBy", DimensionSchema(AnalyticsQuery.GaugesGroupBy, "none"), "A dimension at least one requested gauge has."));
            gauges.Add(QueryParameter("top", IntegerSchema(10, AnalyticsQuery.MinTop, AnalyticsQuery.MaxTop), "Groups per gauge, by highest Average."));
            paths[basePath + "/analytics/gauges"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get analytics gauges",
                    "Sampled gauges over the window; a point with SampleCount 0 is a gap. The other common filters are 400 here. Read-only credentials may read.",
                    "AnalyticsGaugesResponse", gauges)
            };

            paths[basePath + "/analytics/catalog"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get the analytics catalog",
                    "Values seen in the window, instances, tiers, storage, the gauge and counter definitions, and the settings. Takes the window parameters only. Read-only credentials may read.",
                    "AnalyticsCatalogResponse", WindowOnlyParameters())
            };

            paths[basePath + "/analytics/live"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get live analytics",
                    "This instance read from memory now: the last 10 seconds, open connections, draining origins, and readiness; other instances from their stored data. No parameters. Read-only credentials may read.",
                    "AnalyticsLiveResponse", null)
            };

            paths[basePath + "/analytics/storage"] = new Dictionary<string, object>
            {
                ["get"] = BuildSimpleOperation(tag, "Get storage utilization",
                    "Database size by table group (analytics, request history, TCP session history, management history, other), growth per day, the steady-state projection at the configured retention, free disk where readable, and tips with estimated savings. Measured in the background at most every five minutes; the projection and tips follow the live settings. No parameters. Read-only credentials may read.",
                    "AnalyticsStorageResponse", null)
            };

            Dictionary<string, object> reset = BuildSimpleOperation(tag, "Clear analytics",
                "Deletes every rollup, counter, and dimension count of every instance and discards this instance's unflushed records. Without confirm=true the answer is 400 and nothing is deleted. Write access (a read-only credential gets 403).",
                "AnalyticsResetResponse", new List<object>
                {
                    new Dictionary<string, object> { ["name"] = "confirm", ["in"] = "query", ["required"] = true, ["schema"] = new Dictionary<string, object> { ["type"] = "boolean" }, ["description"] = "Must be true." }
                });
            ((Dictionary<string, object>)reset["responses"])["403"] = ErrorResponse("Read-only credential");
            paths[basePath + "/analytics"] = new Dictionary<string, object> { ["delete"] = reset };
        }

        private static List<object> WindowOnlyParameters()
        {
            return new List<object>
            {
                QueryParameter("range", EnumSchema<AnalyticsRangeEnum>(null, false, "day"), "Named window: hour (1-minute buckets), day (15), week (60), month (360). Not with fromUtc and toUtc."),
                QueryParameter("fromUtc", StringSchema("date-time"), "Custom window start; with toUtc."),
                QueryParameter("toUtc", StringSchema("date-time"), "Custom window end; at most one bucket past now."),
                QueryParameter("bucketMinutes", new Dictionary<string, object> { ["type"] = "integer", ["enum"] = new List<int> { 1, 15, 60, 360 } }, "Tier override; at most 1000 buckets and within the tier's retention.")
            };
        }

        private static List<object> WindowParameters(bool allFilters)
        {
            List<object> parameters = WindowOnlyParameters();
            IEnumerable<string> filters = allFilters ? AnalyticsQuery.FilterParameters : AnalyticsQuery.GaugeFilterParameters;
            foreach (string name in filters)
                parameters.Add(QueryParameter(name, StringSchema(), "Comma-separated values (ANALYTICS.md, Common parameters); (none) matches records the dimension does not apply to."));
            return parameters;
        }

        private static Dictionary<string, object> AnalyticsWindow(Dictionary<string, object> properties)
        {
            Dictionary<string, object> all = new Dictionary<string, object>
            {
                ["FromUtc"] = Prop("string", "Window start, aligned to the bucket (UTC).", format: "date-time"),
                ["ToUtc"] = Prop("string", "Window end, exclusive (UTC).", format: "date-time"),
                ["BucketSeconds"] = Prop("integer", "Bucket width in seconds.", format: "int32"),
                ["BucketMinutes"] = Prop("integer", "Tier: 1, 15, 60, or 360.", format: "int32"),
                ["Resolution"] = EnumSchema<AnalyticsResolutionEnum>("Tier name.", false),
                ["Partial"] = Prop("boolean", "The window starts before the tier's retention or a contributing instance is not alive."),
                ["Instances"] = ArrayOf(SchemaRef("AnalyticsInstanceStatus"), AnalyticsQueryService.MaxInstances, "Instances with rows in the window.")
            };
            foreach (KeyValuePair<string, object> kvp in properties) all[kvp.Key] = kvp.Value;
            return Obj(all);
        }

        private static Dictionary<string, object> SchemaRef(string schema)
        {
            return new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + schema };
        }

        private static Dictionary<string, object> NullableSchema(Dictionary<string, object> schema, string description)
        {
            return new Dictionary<string, object> { ["allOf"] = new List<object> { schema }, ["nullable"] = true, ["description"] = description };
        }

        private static Dictionary<string, object> ArrayOf(Dictionary<string, object> items, int maxItems, string description)
        {
            return new Dictionary<string, object> { ["type"] = "array", ["items"] = items, ["maxItems"] = maxItems, ["description"] = description };
        }

        private static Dictionary<string, object> IntegerSchema(int defaultValue, int minimum, int maximum)
        {
            return new Dictionary<string, object> { ["type"] = "integer", ["default"] = defaultValue, ["minimum"] = minimum, ["maximum"] = maximum };
        }

        private static Dictionary<string, object> EnumSchema<T>(string description, bool nullable, string defaultValue = null) where T : struct, Enum
        {
            Dictionary<string, object> schema = new Dictionary<string, object> { ["type"] = "string" };
            // Query parameters take camelCase values (case-insensitive); responses carry the PascalCase names.
            if (defaultValue != null) schema["enum"] = Enum.GetValues(typeof(T)).Cast<Enum>().Select(v => AnalyticsQuery.Camel(v)).ToList();
            else schema["enum"] = Enum.GetNames(typeof(T)).ToList();
            if (defaultValue != null) schema["default"] = defaultValue;
            if (!String.IsNullOrEmpty(description)) schema["description"] = description;
            if (nullable) schema["nullable"] = true;
            return schema;
        }

        private static Dictionary<string, object> DimensionSchema(IReadOnlyList<AnalyticsDimensionEnum> allowed, string defaultValue)
        {
            return new Dictionary<string, object>
            {
                ["type"] = "string",
                ["enum"] = allowed.Select(d => AnalyticsQuery.Camel(d)).ToList(),
                ["default"] = defaultValue
            };
        }

        #endregion
    }
}
