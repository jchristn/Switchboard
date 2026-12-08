#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 analytics API (../../../archive/V7_ANALYTICS_PLAN.md F4 and F5; ANALYTICS.md is the contract): query parsing and its 400s, the
    /// live request rate, and against the selected database provider the tier choice, <c>Partial</c>, the <c>(other)</c>
    /// merge, percentile accuracy against known traffic, the setup kinds and <c>SetupMeasured</c>, counters, the catalog,
    /// the reset, and over HTTP every route, the access rules, the live route, and the settings.
    /// </summary>
    public static class V7AnalyticsApiSuites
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

        private const string UnitSuiteId = "V7Unit_AnalyticsApi";
        private const string IntSuiteId = "V7Int_AnalyticsApi";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";

        // 13:47:20 UTC: 20 seconds into an open minute.
        private static readonly DateTime _Base = new DateTime(2026, 6, 1, 13, 47, 20, DateTimeKind.Utc);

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
                PolicyTestKit.Case(s, "Defaults", "Each route's defaults: range day, metric requests, percentiles, top 8, 20, and 10, breakdown by endpoint", () =>
                {
                    AnalyticsQuery series = Parse(AnalyticsViewEnum.Series, "");
                    Check.Equal((AnalyticsRangeEnum?)AnalyticsRangeEnum.Day, series.Range, "range");
                    Check.Equal(AnalyticsMetricEnum.Requests, series.Metric, "metric");
                    Check.Equal(LatencyKindEnum.Total, series.Latency, "latency");
                    Check.Equal("P50,P95,P99,P999,Avg", String.Join(",", series.Percentiles), "percentiles");
                    Check.Equal(8, series.Top, "series top");
                    Check.Equal(AnalyticsDimensionEnum.None, series.GroupBy, "series groupBy");
                    AnalyticsQuery breakdown = Parse(AnalyticsViewEnum.Breakdown, "");
                    Check.Equal(20, breakdown.Top, "breakdown top");
                    Check.Equal(AnalyticsDimensionEnum.Endpoint, breakdown.GroupBy, "breakdown groupBy");
                    Check.Equal(AnalyticsOrderByEnum.Count, breakdown.OrderBy, "orderBy");
                    AnalyticsQuery gauges = Parse(AnalyticsViewEnum.Gauges, "metric=connectionsopen,OriginHealthy");
                    Check.Equal(10, gauges.Top, "gauges top");
                    Check.Equal("ConnectionsOpen,OriginHealthy", String.Join(",", gauges.Gauges), "gauge names case-insensitive");
                }),

                PolicyTestKit.Case(s, "ValuesCaseInsensitive", "Enum values, lists, and listener filters parse case-insensitively and deduplicate", () =>
                {
                    AnalyticsQuery q = Parse(AnalyticsViewEnum.Series, "range=HOUR&metric=latency&latency=TTFB&percentiles=max,p50,P50&listener=Default,default&statusClass=serverError&excludeStatus=404,503&groupBy=origin&top=3");
                    Check.Equal((AnalyticsRangeEnum?)AnalyticsRangeEnum.Hour, q.Range, "range");
                    Check.Equal(LatencyKindEnum.Ttfb, q.Latency, "latency");
                    Check.Equal("P50,Max", String.Join(",", q.Percentiles), "canonical order, distinct");
                    Check.Equal(1, q.Listeners.Count, "listener distinct");
                    Check.True(q.StatusClasses.Contains(StatusClassEnum.ServerError), "status class");
                    Check.Equal(2, q.ExcludeStatus.Count, "excluded");
                    Check.Equal(AnalyticsDimensionEnum.Origin, q.GroupBy, "groupBy");
                    Check.Equal(3, q.Top, "top");
                }),

                PolicyTestKit.Case(s, "BadRequests", "Every invalid parameter is an AnalyticsQueryException naming it", () =>
                {
                    Bad(AnalyticsViewEnum.Series, "range=year", "range");
                    Bad(AnalyticsViewEnum.Series, "range=hour&fromUtc=2026-01-01T00:00:00Z&toUtc=2026-01-02T00:00:00Z", "range");
                    Bad(AnalyticsViewEnum.Series, "fromUtc=2026-01-01T00:00:00Z", "toUtc");
                    Bad(AnalyticsViewEnum.Series, "fromUtc=2026-01-02T00:00:00Z&toUtc=2026-01-01T00:00:00Z", "fromUtc");
                    Bad(AnalyticsViewEnum.Series, "fromUtc=yesterday&toUtc=2026-01-01T00:00:00Z", "fromUtc");
                    Bad(AnalyticsViewEnum.Series, "bucketMinutes=5", "bucketMinutes");
                    Bad(AnalyticsViewEnum.Series, "metric=bogus", "metric");
                    Bad(AnalyticsViewEnum.Series, "metric=latency&latency=bogus", "latency");
                    Bad(AnalyticsViewEnum.Series, "metric=latency&percentiles=p90", "percentiles");
                    Bad(AnalyticsViewEnum.Series, "metric=counter", "counter");
                    Bad(AnalyticsViewEnum.Series, "metric=counter&counter=NoSuchCounter", "counter");
                    Bad(AnalyticsViewEnum.Series, "counter=Retries", "counter");
                    Bad(AnalyticsViewEnum.Series, "top=0", "top");
                    Bad(AnalyticsViewEnum.Series, "top=51", "top");
                    Bad(AnalyticsViewEnum.Series, "groupBy=clientIp", "groupBy");
                    Bad(AnalyticsViewEnum.Series, "excludeStatus=200", "excludeStatus");
                    Bad(AnalyticsViewEnum.Series, "origin=o1@127.0.0.1", "origin");
                    Bad(AnalyticsViewEnum.Series, "protocol=Http9", "protocol");
                    Bad(AnalyticsViewEnum.Breakdown, "groupBy=none", "groupBy");
                    Bad(AnalyticsViewEnum.Breakdown, "orderBy=bogus", "orderBy");
                    Bad(AnalyticsViewEnum.Histogram, "groupBy=endpoint", "groupBy");
                    Bad(AnalyticsViewEnum.Histogram, "top=5", "top");
                    Bad(AnalyticsViewEnum.Histogram, "measure=bogus", "measure");
                    Bad(AnalyticsViewEnum.Gauges, "", "metric");
                    Bad(AnalyticsViewEnum.Gauges, "metric=NoSuchGauge", "metric");
                    Bad(AnalyticsViewEnum.Gauges, "metric=" + String.Join(",", AnalyticsGaugeNames.Definitions.Take(11).Select(d => d.Name)), "metric");
                    Bad(AnalyticsViewEnum.Gauges, "metric=ConnectionsOpen&statusClass=success", "statusClass");
                    Bad(AnalyticsViewEnum.Gauges, "metric=InstanceReady&groupBy=origin", "groupBy");
                }),

                PolicyTestKit.Case(s, "SetupKindDimensions", "Setup kinds accept only the dimensions they keep; tlsVersion and cipherSuite need latency=clientTls", () =>
                {
                    Parse(AnalyticsViewEnum.Series, "metric=latency&latency=originConnect&groupBy=origin");
                    Parse(AnalyticsViewEnum.Series, "metric=latency&latency=clientTls&groupBy=tlsVersion");
                    Parse(AnalyticsViewEnum.Breakdown, "latency=clientTls&groupBy=cipherSuite");
                    Bad(AnalyticsViewEnum.Series, "metric=latency&latency=originConnect&groupBy=endpoint", "groupBy");
                    Bad(AnalyticsViewEnum.Series, "metric=latency&latency=originConnect&endpoint=ep1", "endpoint");
                    Bad(AnalyticsViewEnum.Series, "metric=latency&latency=total&groupBy=tlsVersion", "groupBy");
                    Bad(AnalyticsViewEnum.Breakdown, "groupBy=cipherSuite", "groupBy");
                    Check.True(AnalyticsQuery.IsSetupKind(LatencyKindEnum.OriginDns), "originDns is a setup kind");
                    Check.False(AnalyticsQuery.IsSetupKind(LatencyKindEnum.Ttfb), "ttfb is not");
                }),

                PolicyTestKit.Case(s, "CounterDimensions", "A counter accepts only the dimensions it keeps", () =>
                {
                    Parse(AnalyticsViewEnum.Series, "metric=counter&counter=OriginConnectionsReused&groupBy=origin");
                    Bad(AnalyticsViewEnum.Series, "metric=counter&counter=OriginConnectionsReused&groupBy=statusClass", "groupBy");
                    Check.Equal(AnalyticsCounterNames.Definitions.Count, AnalyticsCounterNames.Definitions.Select(d => d.Name).Distinct().Count(), "distinct counter names");
                    Check.True(AnalyticsCounterNames.FindDefinition("retries") != null, "case-insensitive lookup");
                }),

                PolicyTestKit.Case(s, "LiveRate", "The live rate counts the last 10 seconds per listener and sums all listeners", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsSeriesKey a = new AnalyticsSeriesKey("a", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, "ep", null, "o1", ClientHttpVersionEnum.Http11, StatusClassEnum.Success, 200, ResponseSourceEnum.Origin, null);
                    AnalyticsSeriesKey b = new AnalyticsSeriesKey("b", AnalyticsProtocolEnum.Tcp, null, null, "t", "o1", null, StatusClassEnum.Success, 0, null, TcpCloseReasonEnum.ClientFin);
                    for (int i = 0; i < 30; i++) recorder.Record(a, 1000, 500, 400, 100, 1, 1);
                    for (int i = 0; i < 10; i++) recorder.Record(b, 1000, 0, 0, 0, 1, 1);
                    Check.Equal(3.0, recorder.LiveListenerRequestsPerSecond("A"), "listener a, case-insensitive");
                    Check.Equal(1.0, recorder.LiveListenerRequestsPerSecond("b"), "listener b");
                    Check.Equal(4.0, recorder.LiveRequestsPerSecond, "all listeners");
                    Check.Equal(0.0, recorder.LiveListenerRequestsPerSecond("none"), "unknown listener");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 analytics API query parsing and live rate (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                RigCase(s, "PercentilesKnownTraffic", "Percentiles of 1 to 1000 ms are within the histogram's 3.2% of the exact values; average and max are exact", async r =>
                {
                    for (int i = 1; i <= 1000; i++) r.Recorder.Record(Key("ep1", "o1", 200), i * 1000L, i * 500L, i * 400L, i * 100L, 10, 20);
                    await r.FlushAsync().ConfigureAwait(false);

                    AnalyticsSeriesResponse series = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&metric=latency&percentiles=p50,p95,p99,p999,avg,max")).ConfigureAwait(false);
                    LatencySummary t = series.Totals.Latency!;
                    Check.Equal(1000L, t.Count, "count");
                    Near(500, t.P50, 0.032, "p50");
                    Near(950, t.P95, 0.032, "p95");
                    Near(990, t.P99, 0.032, "p99");
                    Near(999, t.P999, 0.032, "p999");
                    Check.Equal((double?)500.5, t.Avg, "average exact");
                    Check.Equal((double?)1000.0, t.Max, "max exact");

                    AnalyticsSeriesPoint open = series.Series.Single().Points.Last();
                    Check.True(open.Open, "last point is the open minute");
                    Check.Equal(1000L, open.Count, "open point count");
                    Check.Equal(50.0, open.RequestsPerSecond, "open bucket divides by the 20 seconds elapsed");
                    Check.Equal(1000L * 10, series.Totals.BytesIn, "bytes in");

                    AnalyticsHistogramResponse histogram = await r.Query.HistogramAsync(Parse(AnalyticsViewEnum.Histogram, "range=hour&measure=ttfb")).ConfigureAwait(false);
                    Check.Equal(AnalyticsUnitEnum.Ms, histogram.Unit, "unit");
                    Check.Equal(1000L, histogram.Count, "histogram count");
                    Check.Equal(1000L, histogram.Bins.Sum(b => b.Count), "bins hold every value");
                    Check.True(histogram.Bins.Count <= AnalyticsQueryService.MaxBins, "at most 120 bins");
                    Near(250, histogram.Summary!.P50, 0.032, "ttfb p50");
                    for (int i = 1; i < histogram.Bins.Count; i++) Check.True(histogram.Bins[i].LowerBound >= histogram.Bins[i - 1].UpperBound - 0.001, "ascending bins");

                    AnalyticsHistogramResponse sizes = await r.Query.HistogramAsync(Parse(AnalyticsViewEnum.Histogram, "range=hour&measure=responseBytes")).ConfigureAwait(false);
                    Check.Equal(AnalyticsUnitEnum.Bytes, sizes.Unit, "bytes unit");
                    Check.True(sizes.Summary == null, "no latency summary for sizes");
                    Check.Equal(1000L, sizes.Bins.Sum(b => b.Count), "size bins");
                }),

                RigCase(s, "TierChoice", "Named ranges use their tier and point count; custom windows pick the finest tier within 360 points and retention", async r =>
                {
                    r.Recorder.Record(Key("ep1", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await r.FlushAsync().ConfigureAwait(false);
                    await Tier(r, "range=hour", 1, 60).ConfigureAwait(false);
                    await Tier(r, "range=day", 15, 96).ConfigureAwait(false);
                    await Tier(r, "range=week", 60, 168).ConfigureAwait(false);
                    await Tier(r, "range=month", 360, 120).ConfigureAwait(false);
                    await Tier(r, "range=day&bucketMinutes=60", 60, 24).ConfigureAwait(false);
                    await Tier(r, Window(_Base.AddHours(-3), _Base), 1, 181).ConfigureAwait(false);
                    await Tier(r, Window(_Base.AddDays(-3), _Base), 15, 289).ConfigureAwait(false);
                    await Tier(r, Window(_Base.AddDays(-10), _Base), 60, 241).ConfigureAwait(false);
                    await Tier(r, Window(_Base.AddDays(-20), _Base), 360, 81).ConfigureAwait(false);
                    // One hour, but older than the 26 hours minutes are kept: the quarter-hour tier answers.
                    await Tier(r, Window(_Base.AddHours(-30), _Base.AddHours(-29)), 15, 5).ConfigureAwait(false);

                    await BadAsync(r, AnalyticsViewEnum.Series, "range=week&bucketMinutes=1", "bucketMinutes").ConfigureAwait(false);
                    await BadAsync(r, AnalyticsViewEnum.Series, "range=day&bucketMinutes=1", "bucketMinutes").ConfigureAwait(false);
                    await BadAsync(r, AnalyticsViewEnum.Series, Window(_Base.AddHours(-1), _Base.AddHours(3)), "toUtc").ConfigureAwait(false);

                    AnalyticsSeriesResponse day = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=day")).ConfigureAwait(false);
                    Check.Equal(AnalyticsResolutionEnum.QuarterHour, day.Resolution, "resolution");
                    Check.Equal(900, day.BucketSeconds, "bucket seconds");
                    Check.Equal(AnalyticsTiers.Floor(_Base, 15).AddMinutes(15), day.ToUtc, "window ends after the open bucket");
                    Check.Equal(1L, day.Totals.Count, "count");
                }),

                RigCase(s, "PartialFlag", "Partial is set for a window older than the tier keeps and for a dead instance", async r =>
                {
                    r.Recorder.Record(Key("ep1", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await r.FlushAsync().ConfigureAwait(false);
                    AnalyticsSeriesResponse live = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour")).ConfigureAwait(false);
                    Check.False(live.Partial, "complete");
                    Check.Equal("node-a", live.Instances.Single().InstanceId, "instance listed");
                    Check.True(live.Instances.Single().IsAlive, "alive");
                    Check.Equal("test", live.Instances.Single().Version, "version");

                    AnalyticsSeriesResponse old = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, Window(_Base.AddDays(-100), _Base))).ConfigureAwait(false);
                    Check.Equal(360, old.BucketMinutes, "coarsest tier");
                    Check.True(old.Partial, "older than the six-hour retention");

                    // A second instance that last flushed ten minutes ago is not alive.
                    Clock otherClock = new Clock(_Base.AddMinutes(-10));
                    AnalyticsRecorder otherRecorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService other = new AnalyticsFlushService(new SwitchboardSettings(), otherRecorder, r.Db.Driver, "node-b", "test", null, otherClock.Func);
                    otherRecorder.Record(Key("ep1", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    Check.True(await other.FlushAsync().ConfigureAwait(false), "other flushed");
                    AnalyticsSeriesResponse both = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&groupBy=instance")).ConfigureAwait(false);
                    Check.True(both.Partial, "dead instance");
                    Check.Equal(2, both.Instances.Count, "two instances");
                    Check.False(both.Instances.Single(i => i.InstanceId == "node-b").IsAlive, "node-b dead");
                    Check.Equal(2, both.Series.Count, "one series per instance");
                    Check.Equal(2L, both.Totals.Count, "merged across instances");
                    AnalyticsSeriesResponse onlyA = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&instance=node-a")).ConfigureAwait(false);
                    Check.False(onlyA.Partial, "filtered to the live instance");
                    Check.Equal(1L, onlyA.Totals.Count, "instance filter");
                }),

                RigCase(s, "OtherMerge", "Groups past top merge into one (other) series or row, last; GroupCount counts every group", async r =>
                {
                    for (int e = 1; e <= 5; e++)
                        for (int i = 0; i < 6 - e; i++) r.Recorder.Record(Key("ep" + e, "o1", e == 5 ? 503 : 200), 1000L * e, 500, 400, 100, 1, 1);
                    await r.FlushAsync().ConfigureAwait(false);

                    AnalyticsSeriesResponse series = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&groupBy=endpoint&top=2")).ConfigureAwait(false);
                    Check.Equal(5, series.GroupCount, "group count");
                    Check.Equal("ep1,ep2,(other)", String.Join(",", series.Series.Select(x => x.Name)), "ranked by count, (other) last");
                    AnalyticsSeries otherSeries = series.Series.Last();
                    Check.True(otherSeries.Other, "other flag");
                    Check.True(otherSeries.Value == null, "other has no value");
                    Check.Equal((AnalyticsDimensionEnum?)AnalyticsDimensionEnum.Endpoint, otherSeries.Dimension, "dimension");
                    Check.Equal(6L, otherSeries.Points.Sum(p => p.Count), "3 + 2 + 1");
                    Check.Equal(15L, series.Totals.Count, "totals cover every group");
                    Check.Equal(1L, series.Totals.ServerErrorCount, "server errors");

                    AnalyticsSeriesResponse errors = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&metric=errors&groupBy=endpoint&top=1")).ConfigureAwait(false);
                    Check.Equal("ep5", errors.Series[0].Name, "ranked by errors");

                    AnalyticsBreakdownResponse breakdown = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&top=2")).ConfigureAwait(false);
                    Check.Equal(5, breakdown.GroupCount, "breakdown group count");
                    Check.Equal(15L, breakdown.TotalCount, "total");
                    Check.Equal("ep1,ep2,", String.Join(",", breakdown.Rows.Select(x => x.Value ?? "")), "rows then (other)");
                    Check.True(breakdown.Rows[2].Other, "other row");
                    Check.Equal(6L, breakdown.Rows[2].Count, "other count");
                    Check.Equal(40.0, breakdown.Rows[2].SharePercent, "other share");
                    Check.Equal(33.33, breakdown.Rows[0].SharePercent, "share rounded to 2 decimals");
                    Check.Equal(5L, breakdown.Rows[0].Total!.Count, "latency summary");

                    AnalyticsBreakdownResponse slowest = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&orderBy=p95")).ConfigureAwait(false);
                    Check.Equal("ep5", slowest.Rows[0].Value, "ordered by p95 descending");
                    AnalyticsBreakdownResponse byValue = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&orderBy=value")).ConfigureAwait(false);
                    Check.Equal("ep1,ep2,ep3,ep4,ep5", String.Join(",", byValue.Rows.Select(x => x.Value)), "ordered by value ascending");
                    AnalyticsBreakdownResponse excluded = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&excludeStatus=503")).ConfigureAwait(false);
                    Check.Equal(14L, excluded.TotalCount, "excludeStatus");
                    AnalyticsBreakdownResponse filtered = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&endpoint=ep2,ep3&listener=DEFAULT")).ConfigureAwait(false);
                    Check.Equal(7L, filtered.TotalCount, "endpoint and listener filters");
                }),

                RigCase(s, "SetupKinds", "Setup kinds read the setup rollups; HTTP/3 unmeasured connections clear SetupMeasured for the connect phases", async r =>
                {
                    r.Recorder.Record(Key("ep1", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    for (int i = 1; i <= 4; i++) r.Recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, "o1", "Http11", null, null), i * 1000L);
                    r.Recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, "o2", "Http3", null, null), 2000);
                    r.Recorder.RecordSetupUnmeasured(new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, "o2", "Http3", null, null));
                    r.Recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.ClientTls, "default", null, null, null, "Tls13", "TLS_AES_128_GCM_SHA256"), 3000);
                    await r.FlushAsync().ConfigureAwait(false);

                    AnalyticsSeriesResponse byOrigin = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&metric=latency&latency=originConnect&percentiles=p50,max&groupBy=origin")).ConfigureAwait(false);
                    Check.Equal("o1,o2", String.Join(",", byOrigin.Series.Select(x => x.Name)), "ranked by setups");
                    Check.True(byOrigin.Series[0].SetupMeasured, "o1 measured");
                    Check.False(byOrigin.Series[1].SetupMeasured, "o2 left out HTTP/3");
                    Check.Equal(5L, byOrigin.Totals.Latency!.Count, "setups counted");
                    Check.Equal(0L, byOrigin.Totals.Count, "no request counts for setup kinds");
                    Check.Equal((double?)4.0, byOrigin.Series[0].Points.Last().Latency!.Max, "o1 max");

                    AnalyticsSeriesResponse all = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&metric=latency&latency=originDns")).ConfigureAwait(false);
                    Check.False(all.Series.Single().SetupMeasured, "DNS phase also left out");
                    AnalyticsSeriesResponse pool = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&metric=latency&latency=originPoolWait")).ConfigureAwait(false);
                    Check.True(pool.Series.Single().SetupMeasured, "pool wait not affected");

                    AnalyticsBreakdownResponse tls = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&latency=clientTls&groupBy=tlsVersion")).ConfigureAwait(false);
                    Check.Equal("Tls13", tls.Rows.Single().Value, "TLS version");
                    Check.Equal(1L, tls.Rows.Single().Count, "one handshake");

                    AnalyticsHistogramResponse connect = await r.Query.HistogramAsync(Parse(AnalyticsViewEnum.Histogram, "range=hour&measure=originConnect")).ConfigureAwait(false);
                    Check.Equal(5L, connect.Count, "connect histogram");
                    Check.False(connect.SetupMeasured, "histogram SetupMeasured");
                }),

                RigCase(s, "CountersAndGrpc", "Counter series, gRPC status names, and client breakdowns without capture", async r =>
                {
                    r.Recorder.AddCounter(new AnalyticsCounterKey(AnalyticsCounterNames.OriginConnectionsReused, "default", "ep1", null, "o1"), 3);
                    r.Recorder.AddCounter(new AnalyticsCounterKey(AnalyticsCounterNames.OriginConnectionsReused, "default", "ep1", null, "o2"), 1);
                    r.Recorder.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.GrpcStatus, "default", "ep1", null, null, "14"), StatusClassEnum.ServerError, 2);
                    r.Recorder.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.GrpcStatus, "default", "ep1", null, null, "0"), StatusClassEnum.Success, 6);
                    await r.FlushAsync().ConfigureAwait(false);

                    AnalyticsSeriesResponse counter = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour&metric=counter&counter=originconnectionsreused&groupBy=origin")).ConfigureAwait(false);
                    Check.Equal("OriginConnectionsReused", counter.Counter, "canonical counter name");
                    Check.Equal((long?)4, counter.Totals.CounterValue, "counter total");
                    Check.Equal("o1,o2", String.Join(",", counter.Series.Select(x => x.Name)), "ranked by counter");
                    Check.Equal((long?)3, counter.Series[0].Points.Last().CounterValue, "o1 value");

                    AnalyticsBreakdownResponse grpc = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&groupBy=grpcStatus")).ConfigureAwait(false);
                    Check.Equal("OK,UNAVAILABLE", String.Join(",", grpc.Rows.Select(x => x.Value)), "status names");
                    Check.Equal(8L, grpc.TotalCount, "total");
                    Check.True(grpc.Applicable && !grpc.Estimated, "applicable, exact");

                    AnalyticsBreakdownResponse clients = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&groupBy=clientIp")).ConfigureAwait(false);
                    Check.True(clients.Applicable && clients.Estimated, "estimated");
                    r.Settings.Analytics.CaptureClients = false;
                    AnalyticsBreakdownResponse off = await r.Query.BreakdownAsync(Parse(AnalyticsViewEnum.Breakdown, "range=hour&groupBy=userAgent")).ConfigureAwait(false);
                    Check.False(off.Applicable, "not applicable without capture");
                    Check.Equal(0, off.Rows.Count, "no rows");
                }),

                RigCase(s, "CatalogGrafanaUrl", "The catalog carries Telemetry.GrafanaUrl only while telemetry and metrics export are on", async r =>
                {
                    AnalyticsCatalogResponse none = await r.Query.CatalogAsync(Parse(AnalyticsViewEnum.Catalog, "range=hour")).ConfigureAwait(false);
                    Check.True(none.GrafanaUrl == null, "not set");
                    r.Settings.Telemetry.GrafanaUrl = "http://grafana:3001/";
                    AnalyticsCatalogResponse off = await r.Query.CatalogAsync(Parse(AnalyticsViewEnum.Catalog, "range=hour")).ConfigureAwait(false);
                    Check.True(off.GrafanaUrl == null, "telemetry off");
                    r.Settings.Telemetry.Enable = true;
                    AnalyticsCatalogResponse on = await r.Query.CatalogAsync(Parse(AnalyticsViewEnum.Catalog, "range=hour")).ConfigureAwait(false);
                    Check.Equal("http://grafana:3001", on.GrafanaUrl, "set, trailing slash removed");
                    r.Settings.Telemetry.Metrics.Enable = false;
                    AnalyticsCatalogResponse noMetrics = await r.Query.CatalogAsync(Parse(AnalyticsViewEnum.Catalog, "range=hour")).ConfigureAwait(false);
                    Check.True(noMetrics.GrafanaUrl == null, "metrics export off");
                }),

                RigCase(s, "CatalogGaugesReset", "Catalog values, tiers, and definitions; gauges without the sampler are gaps and Partial; the reset clears everything", async r =>
                {
                    r.Recorder.Record(Key("ep1", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    r.Recorder.Record(Key("ep1", "o2", 200), 1000, 500, 400, 100, 1, 1);
                    r.Recorder.Record(Key("ep2", "o2", 200), 1000, 500, 400, 100, 1, 1);
                    await r.FlushAsync().ConfigureAwait(false);

                    AnalyticsCatalogResponse catalog = await r.Query.CatalogAsync(Parse(AnalyticsViewEnum.Catalog, "range=day")).ConfigureAwait(false);
                    Check.Equal("Http11,Http2,Http3,WebSocket,Sse,Grpc,Tcp,TcpProxyV2", String.Join(",", catalog.Protocols), "all eight protocols in order");
                    Check.Equal("o2,o1", String.Join(",", catalog.Origins.Select(v => v.Value)), "origins by count");
                    Check.Equal(2, catalog.OriginCount, "origin count");
                    Check.Equal(2, catalog.EndpointCount, "endpoint count");
                    Check.Equal("default", catalog.Listeners[0].Value, "listener");
                    Check.Equal(ListenerTypeEnum.Http, catalog.Listeners[0].Type, "listener type");
                    Check.Equal(3L, catalog.Listeners[0].Count, "listener count");
                    Check.Equal(3, catalog.SeriesCount, "series keys");
                    Check.Equal(4, catalog.Tiers.Count, "four tiers");
                    Check.Equal(26, catalog.Tiers[0].RetentionHours, "minute retention");
                    Check.Equal((DateTime?)AnalyticsTiers.Floor(_Base, 1), catalog.Tiers[0].OldestBucketUtc, "oldest minute");
                    Check.Equal("node-a", catalog.InstanceId, "instance");
                    Check.Equal(AnalyticsGaugeNames.Definitions.Count, catalog.Gauges.Count, "gauges");
                    Check.Equal(AnalyticsCounterNames.Definitions.Count, catalog.Counters.Count, "counters");
                    Check.True(r.Db.IsPostgres ? catalog.StoredBytes > 0 : catalog.StoredBytes == null || catalog.StoredBytes > 0, "stored bytes");

                    AnalyticsGaugesResponse gauges = await r.Query.GaugesAsync(Parse(AnalyticsViewEnum.Gauges, "range=hour&metric=ConnectionsOpen,OriginHealthy&groupBy=listener")).ConfigureAwait(false);
                    Check.True(gauges.Partial, "no sampler yet");
                    Check.Equal(2, gauges.Series.Count, "one series per gauge");
                    Check.Equal(60, gauges.Series[0].Points.Count, "every bucket");
                    Check.True(gauges.Series[0].Points.All(p => p.SampleCount == 0 && p.Last == null && p.Average == null), "gaps");
                    Check.Equal(GaugeScopeEnum.Shared, gauges.Series[1].Scope, "scope");
                    Check.Equal(AnalyticsUnitEnum.Boolean, gauges.Series[1].Unit, "unit");

                    // With the sampler seam wired, samples are summed per bucket and grouped.
                    r.Query.GaugeSamples = (q, names, ct) => Task.FromResult(new List<AnalyticsGaugeSample>
                    {
                        new AnalyticsGaugeSample { BucketMinutes = 1, BucketStartUtc = AnalyticsTiers.Floor(_Base, 1).AddMinutes(-1), InstanceId = "node-a", Gauge = "ConnectionsOpen", Listener = "default", Protocol = "Http11", Last = 4, Min = 2, Max = 6, Sum = 8, Count = 2 },
                        new AnalyticsGaugeSample { BucketMinutes = 1, BucketStartUtc = AnalyticsTiers.Floor(_Base, 1).AddMinutes(-1), InstanceId = "node-a", Gauge = "ConnectionsOpen", Listener = "default", Protocol = "Http2", Last = 1, Min = 1, Max = 1, Sum = 2, Count = 2 }
                    });
                    AnalyticsGaugesResponse sampled = await r.Query.GaugesAsync(Parse(AnalyticsViewEnum.Gauges, "range=hour&metric=ConnectionsOpen&groupBy=listener")).ConfigureAwait(false);
                    Check.False(sampled.Partial, "sampled");
                    AnalyticsGaugePoint point = sampled.Series.Single().Points[58];
                    Check.Equal("default", sampled.Series.Single().Value, "grouped by listener");
                    Check.Equal(2L, point.SampleCount, "samples");
                    Check.Equal((double?)5, point.Last, "protocols summed");
                    Check.Equal((double?)5, point.Average, "average");
                    r.Query.GaugeSamples = null;

                    AnalyticsResetResponse reset = await r.Query.ResetAsync().ConfigureAwait(false);
                    Check.True(reset.DeletedRows > 0, "rows deleted");
                    r.Recorder.Record(Key("ep1", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    AnalyticsResetResponse again = await r.Query.ResetAsync().ConfigureAwait(false);
                    AnalyticsSeriesResponse empty = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, "range=hour")).ConfigureAwait(false);
                    Check.Equal(0L, empty.Totals.Count, "nothing stored or unflushed");
                    Check.Equal(0, empty.Instances.Count, "no instances");
                }),

                HttpCase(s, "CorsRejectionSource", "A rejected CORS preflight and a simple request from a disallowed Origin are recorded with source Cors; an allowed preflight is not recorded", async h =>
                {
                    h.Settings.Endpoints[0].Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example.com" } };
                    V6IntKit.Status(204, await V6IntKit.SendAsync(h, HttpMethod.Options, "/api/users", null, null, "Origin", "https://app.example.com", "Access-Control-Request-Method", "GET").ConfigureAwait(false), "allowed preflight");
                    V6IntKit.Status(204, await V6IntKit.SendAsync(h, HttpMethod.Options, "/api/users", null, null, "Origin", "https://evil.example", "Access-Control-Request-Method", "GET").ConfigureAwait(false), "rejected preflight");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "Origin", "https://evil.example").ConfigureAwait(false), "simple request from a disallowed Origin");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "Origin", "https://app.example.com").ConfigureAwait(false), "allowed simple request");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "no Origin");
                    Check.True(await h.Daemon!.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "flushed");

                    JsonNode breakdown = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=source").ConfigureAwait(false);
                    JsonArray rows = breakdown["Rows"]!.AsArray();
                    Check.Equal(4L, rows.Sum(row => (long)row!["Count"]!), "the allowed preflight is not recorded");
                    Check.Equal(2L, (long)rows.Single(row => (string?)row!["Value"] == "Cors")!["Count"]!, "rejected preflight and disallowed simple request");
                    Check.Equal(2L, (long)rows.Single(row => (string?)row!["Value"] == "Origin")!["Count"]!, "allowed and no-Origin requests");
                    JsonNode cors = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=endpoint&source=Cors").ConfigureAwait(false);
                    Check.Equal("test-endpoint", (string?)cors["Rows"]![0]!["Value"], "recorded against the endpoint");
                }),

                HttpCase(s, "RoutesOverHttp", "Every route answers 200 with the contract's field names and enum strings", async h =>
                {
                    for (int i = 0; i < 4; i++) V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                    V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/no/such/route").ConfigureAwait(false), "no route");
                    Check.True(await h.Daemon!.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "flushed");

                    JsonNode series = await OkJson(h, "/analytics/series?range=hour&groupBy=source").ConfigureAwait(false);
                    Check.Equal("Minute", (string?)series["Resolution"], "resolution string");
                    Check.Equal("Requests", (string?)series["Metric"], "metric string");
                    Check.Equal("Source", (string?)series["GroupBy"], "groupBy string");
                    Check.Equal(5L, (long)series["Totals"]!["Count"]!, "totals");
                    Check.Equal(60, series["Series"]![0]!["Points"]!.AsArray().Count, "60 points");
                    Check.True(series.AsObject().ContainsKey("Partial") && series.AsObject().ContainsKey("Instances"), "window fields");
                    Check.True(series["Totals"]!.AsObject().ContainsKey("Latency"), "null fields are written");
                    Check.Equal("Origin", (string?)series["Series"]![0]!["Value"], "origin first");

                    // Browsers send commas and colons percent-encoded (URLSearchParams).
                    JsonNode encoded = await OkJson(h, "/analytics/series?range=hour&protocol=Http11%2CHttp2&groupBy=protocol").ConfigureAwait(false);
                    Check.Equal(5L, (long)encoded["Totals"]!["Count"]!, "percent-encoded list");
                    JsonNode encodedWindow = await OkJson(h, "/analytics/series?fromUtc=" + Uri.EscapeDataString(DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ")) + "&toUtc=" + Uri.EscapeDataString(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))).ConfigureAwait(false);
                    Check.Equal(1, (int)encodedWindow["BucketMinutes"]!, "percent-encoded times");

                    JsonNode latency = await OkJson(h, "/analytics/series?range=hour&metric=latency&percentiles=p50,max").ConfigureAwait(false);
                    JsonNode summary = latency["Totals"]!["Latency"]!;
                    Check.True(summary["P50"] != null && summary["Max"] != null, "asked percentiles");
                    Check.True(summary["P99"] == null, "other percentiles null");

                    JsonNode breakdown = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=endpoint").ConfigureAwait(false);
                    Check.Equal("test-endpoint", (string?)breakdown["Rows"]![0]!["Value"], "endpoint row");
                    Check.Equal("(none)", (string?)breakdown["Rows"]![1]!["Value"], "no-route row");
                    JsonNode histogram = await OkJson(h, "/analytics/histogram?range=hour").ConfigureAwait(false);
                    Check.Equal("Ms", (string?)histogram["Unit"], "unit string");
                    Check.Equal(5L, (long)histogram["Count"]!, "histogram count");
                    Check.True(await h.Daemon!.AnalyticsSampler.SampleAsync().ConfigureAwait(false), "sampled");
                    JsonNode gauges = await OkJson(h, "/analytics/gauges?range=hour&metric=ConnectionsOpen").ConfigureAwait(false);
                    Check.True(gauges["Series"]![0]!["Points"]!.AsArray().Any(pt => (long)pt!["SampleCount"]! > 0), "gauges sampled (F3)");
                    Check.True(gauges["Series"]![0]!["Points"]![0]!.AsObject().ContainsKey("Last"), "null gauge values written");
                    JsonNode catalog = await OkJson(h, "/analytics/catalog?range=day").ConfigureAwait(false);
                    Check.Equal(8, catalog["Protocols"]!.AsArray().Count, "protocols");
                    Check.Equal("QuarterHour", (string?)catalog["Tiers"]![1]!["Resolution"], "tier resolution");
                    Check.True(catalog["Settings"]!["FlushIntervalSeconds"] != null, "settings block");
                }),

                HttpCase(s, "BadRequestsOverHttp", "Invalid parameters answer 400 naming the parameter", async h =>
                {
                    foreach (string q in new[]
                    {
                        "/analytics/series?range=year", "/analytics/series?bucketMinutes=5", "/analytics/series?top=99",
                        "/analytics/series?metric=counter", "/analytics/series?range=week&bucketMinutes=1",
                        "/analytics/breakdown?groupBy=none", "/analytics/histogram?groupBy=endpoint", "/analytics/gauges",
                        "/analytics/gauges?metric=ConnectionsOpen&tcpEndpoint=x", "/analytics/series?metric=latency&latency=originConnect&groupBy=endpoint"
                    })
                    {
                        Resp r = await Mgmt(h, "GET", q).ConfigureAwait(false);
                        Check.Equal(400, r.Status, q + ": " + r.Body);
                        Check.Contains((string?)JsonNode.Parse(r.Body)!["Description"] ?? "", "Invalid '", "names the parameter: " + q);
                    }
                    Resp unknownRange = await Mgmt(h, "GET", "/analytics/series?range=year").ConfigureAwait(false);
                    Check.Contains((string?)JsonNode.Parse(unknownRange.Body)!["Description"] ?? "", "'year' is not one of hour, day, week, month", "lists the allowed values");
                }),

                HttpCase(s, "AccessRules", "Reads accept read-only credentials; DELETE needs write access and confirm=true", async h =>
                {
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                    Check.True(await h.Daemon!.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "flushed");
                    Check.Equal(401, (await Send(h, "GET", Base + "/analytics/series", null).ConfigureAwait(false)).Status, "no token");
                    Check.Equal(401, (await Send(h, "GET", Base + "/analytics/live", null).ConfigureAwait(false)).Status, "no token live");

                    string user = await CreateUser(h, "ro-analytics").ConfigureAwait(false);
                    string token = await CreateCredential(h, user, "ro", true).ConfigureAwait(false);
                    foreach (string path in new[] { "/analytics/series", "/analytics/breakdown", "/analytics/histogram", "/analytics/gauges?metric=InstanceReady", "/analytics/catalog", "/analytics/live" })
                        Check.Equal(200, (await Bearer(h, "GET", path, token).ConfigureAwait(false)).Status, "read-only reads " + path);
                    Check.Equal(403, (await Bearer(h, "DELETE", "/analytics?confirm=true", token).ConfigureAwait(false)).Status, "read-only cannot reset");

                    Resp noConfirm = await Mgmt(h, "DELETE", "/analytics").ConfigureAwait(false);
                    Check.Equal(400, noConfirm.Status, "confirm required");
                    Check.Contains(noConfirm.Body, "confirm", "names confirm");
                    Check.Equal(1L, (long)(await OkJson(h, "/analytics/series?range=hour").ConfigureAwait(false))["Totals"]!["Count"]!, "nothing deleted");

                    Resp reset = await Mgmt(h, "DELETE", "/analytics?confirm=true").ConfigureAwait(false);
                    Check.Equal(200, reset.Status, "reset: " + reset.Body);
                    Check.True((long)JsonNode.Parse(reset.Body)!["DeletedRows"]! > 0, "rows deleted");
                    Check.Equal(0L, (long)(await OkJson(h, "/analytics/series?range=hour").ConfigureAwait(false))["Totals"]!["Count"]!, "cleared");
                }),

                HttpCase(s, "LiveRoute", "The live route reports the last 10 seconds, listeners, readiness, and draining origins from memory", async h =>
                {
                    for (int i = 0; i < 20; i++) V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                    JsonNode live = await OkJson(h, "/analytics/live").ConfigureAwait(false);
                    Check.True(live.AsObject().ContainsKey("AsOfUtc") && !live.AsObject().ContainsKey("FromUtc"), "not windowed");
                    Check.Equal(h.Daemon!.AnalyticsFlush.InstanceId, (string?)live["InstanceId"], "instance");
                    Check.Equal("Ready", (string?)live["State"], "state string");
                    Check.Equal(2.0, (double)live["RequestsPerSecond"]!, "20 requests over 10 seconds");
                    Check.Equal(1, (int)live["ListenerCount"]!, "one listener");
                    JsonNode listener = live["Listeners"]![0]!;
                    Check.Equal("default", (string?)listener["ListenerId"], "listener id");
                    Check.Equal("Http", (string?)listener["Type"], "listener type");
                    Check.True((bool)listener["Bound"]!, "bound");
                    Check.Equal(2.0, (double)listener["RequestsPerSecond"]!, "listener rate");
                    Check.True(listener.AsObject().ContainsKey("MaxConnections") && listener["MaxConnections"] == null, "HTTP has no limit");
                    Check.Equal("Ready", (string?)live["InstanceDrain"]!["State"], "instance drain");
                    Check.Equal(0, (int)live["DrainingOriginCount"]!, "nothing draining");
                    Check.Equal(0L, (long)live["WebSocketTunnelsOpen"]!, "tunnels");

                    Check.Equal(200, (await Mgmt(h, "POST", "/origins/Server 1/drain").ConfigureAwait(false)).Status, "drain");
                    Check.Equal(200, (await Mgmt(h, "POST", "/instance/drain").ConfigureAwait(false)).Status, "drain instance");
                    JsonNode drained = await OkJson(h, "/analytics/live").ConfigureAwait(false);
                    Check.Equal("Drained", (string?)drained["State"], "drained state");
                    Check.Equal(1, (int)drained["DrainingOriginCount"]!, "one draining origin");
                    Check.Equal("Server 1", (string?)drained["DrainingOrigins"]![0]!["Identifier"], "draining origin");
                    Check.True(drained["DrainingOrigins"]![0]!["DrainStartedUtc"] != null, "drain start");
                }),

                PolicyTestKit.AsyncCase(s, "LiveTcp", "TCP listeners report open connections, the limit, and one connection row per PROXY protocol", async () =>
                {
                    using (TcpProxyHarness h = new TcpProxyHarness(1, configure: settings => settings.Listeners.Tcp[0].MaxConnections = 50))
                    {
                        h.Start();
                        using (Socket socket = await h.ConnectAsync().ConfigureAwait(false))
                        {
                            Check.True(await V6IntKit.WaitUntilAsync(() => h.Daemon.TcpProxy.OpenConnections == 1, 5000).ConfigureAwait(false), "open");
                            AnalyticsLiveResponse live = await h.Daemon.AnalyticsQuery.LiveAsync().ConfigureAwait(false);
                            AnalyticsLiveListener tcp = live.Listeners.Single(l => l.ListenerId == TcpProxyHarness.ListenerId);
                            Check.Equal(ListenerTypeEnum.Tcp, tcp.Type, "type");
                            Check.Equal(1L, tcp.OpenConnections, "open");
                            Check.Equal(1L, tcp.ActiveRequests, "active");
                            Check.Equal((int?)50, tcp.MaxConnections, "limit");
                            AnalyticsLiveConnection row = live.Connections.Single(c => c.ListenerId == TcpProxyHarness.ListenerId);
                            Check.Equal(AnalyticsProtocolEnum.Tcp, row.Protocol, "protocol");
                            Check.Equal(1L, row.Open, "row open");
                            Check.Equal(1L, live.InstanceDrain.TcpConnections, "instance drain TCP");
                        }
                    }
                }),

                HttpCase(s, "SettingsHotApply", "Analytics settings are listed as runtime or restart and PUT applies them in place", async h =>
                {
                    Resp get = await Mgmt(h, "GET", "/settings").ConfigureAwait(false);
                    JsonNode settings = JsonNode.Parse(get.Body)!;
                    JsonArray runtime = settings["runtimeEditableSettings"]!.AsArray();
                    JsonArray restart = settings["restartRequiredSettings"]!.AsArray();
                    foreach (string name in new[] { "Analytics.Enable", "Analytics.CaptureClients", "Analytics.ExcludePaths", "Analytics.MaxSeries", "Analytics.FlushIntervalSeconds" })
                        Check.True(runtime.Any(x => (string?)x == name), "runtime " + name);
                    foreach (string name in new[] { "Analytics.InstanceId", "Analytics.RecorderStripes" })
                        Check.True(restart.Any(x => (string?)x == name), "restart " + name);

                    AnalyticsSettings live = h.Settings.Analytics;
                    settings["Analytics"]!["CaptureClients"] = false;
                    settings["Analytics"]!["ExcludePaths"] = new JsonArray("/api/use*");
                    settings["Analytics"]!["FlushIntervalSeconds"] = 30;
                    Resp put = await Mgmt(h, "PUT", "/settings", settings.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    Check.True(ReferenceEquals(live, h.Settings.Analytics), "same live object");
                    Check.False(live.CaptureClients, "capture off");
                    Check.Equal(30, live.FlushIntervalSeconds, "flush interval");
                    long before = h.Daemon!.AnalyticsFlush.SnapshotUnflushed().RecordCount;
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "excluded at once");
                    Check.Equal(before, h.Daemon.AnalyticsFlush.SnapshotUnflushed().RecordCount, "exclude path applied without waiting for the flush loop");

                    // Out-of-range numbers are clamped and an invalid InstanceId falls back to the default; a valid one is
                    // stored for the next start while this run keeps its identifier.
                    string runningId = h.Daemon.AnalyticsFlush.InstanceId;
                    settings["Analytics"]!["FlushIntervalSeconds"] = 999;
                    settings["Analytics"]!["MaxSeries"] = 5;
                    settings["Analytics"]!["LargeBodyThresholdBytes"] = 1;
                    settings["Analytics"]!["InstanceId"] = "bad id";
                    put = await Mgmt(h, "PUT", "/settings", settings.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "clamped put: " + put.Body);
                    Check.Equal(60, live.FlushIntervalSeconds, "flush interval clamped");
                    Check.Equal(100, live.MaxSeries, "max series clamped");
                    Check.Equal(1048576L, live.LargeBodyThresholdBytes, "large body threshold clamped");
                    Check.True(live.InstanceId == null, "invalid instance id falls back");
                    settings["Analytics"]!["InstanceId"] = "sb-a:9000";
                    put = await Mgmt(h, "PUT", "/settings", settings.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "instance id put: " + put.Body);
                    Check.Equal("sb-a:9000", live.InstanceId, "instance id stored");
                    Check.Equal(runningId, h.Daemon.AnalyticsFlush.InstanceId, "running instance keeps its id until restart");
                    Check.Equal("sb-a:9000", (string?)JsonNode.Parse(put.Body)!["Analytics"]!["InstanceId"], "returned by the settings view");
                }),

                HttpCase(s, "OpenApi", "The OpenAPI document describes every analytics route and its response schemas", async h =>
                {
                    Resp doc = await Send(h, "GET", Base + "/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, doc.Status, "document");
                    foreach (string needle in new[] { "/analytics/series", "/analytics/breakdown", "/analytics/histogram", "/analytics/gauges", "/analytics/catalog", "/analytics/live", "AnalyticsSeriesResponse", "AnalyticsLiveResponse", "LatencySummary" })
                        Check.Contains(doc.Body, needle, needle);
                }),

                GrpcCase(s, "CountBreakdownErrors", "Host, userAgent, and grpcStatus breakdowns carry success and error counts from the gateway, ordered by errors and errorRate", async (h, origin) =>
                {
                    for (int i = 0; i < 3; i++)
                        V6IntKit.Status(200, await V6IntKit.GetHostAsync(h, "shop.example.test", "/api/users", "User-Agent", "curl/8.4.0").ConfigureAwait(false), "shop ok");
                    for (int i = 0; i < 2; i++)
                        V6IntKit.Status(400, await V6IntKit.GetHostAsync(h, "api.example.test", "/no/such/route", "User-Agent", "okhttp/4.12.0").ConfigureAwait(false), "api no route");
                    h.Origins[0].ForcedStatusCode = 500;
                    V6IntKit.Status(500, await V6IntKit.GetHostAsync(h, "api.example.test", "/api/users", "User-Agent", "okhttp/4.12.0").ConfigureAwait(false), "api origin error");
                    h.Origins[0].ForcedStatusCode = 0;
                    foreach (string method in new[] { "Unary", "Unary", "Fail", "TrailersOnly" }) await GrpcCallAsync(h, method).ConfigureAwait(false);
                    Check.True(await V6IntKit.WaitUntilAsync(() => h.Daemon!.AnalyticsFlush.SnapshotUnflushed().RecordCount >= 10, 5000).ConfigureAwait(false), "ten records");
                    Check.True(await h.Daemon!.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "flushed");

                    JsonNode hosts = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=host").ConfigureAwait(false);
                    Check.Equal("127.0.0.1,api.example.test,shop.example.test", RowValues(hosts), "hosts by count");
                    CheckRow(Row(hosts, "shop.example.test"), 3, 3, 0, 0, "shop");
                    CheckRow(Row(hosts, "api.example.test"), 3, 0, 2, 1, "api");
                    CheckRow(Row(hosts, "127.0.0.1"), 4, 4, 0, 0, "gRPC calls end in HTTP 200");
                    Check.Equal(1.0, (double)Row(hosts, "api.example.test")["ErrorRate"]!, "api error rate");
                    Check.Equal("api.example.test,127.0.0.1,shop.example.test", RowValues(await OkJson(h, "/analytics/breakdown?range=hour&groupBy=host&orderBy=errors").ConfigureAwait(false)), "by errors");
                    Check.Equal("api.example.test,127.0.0.1,shop.example.test", RowValues(await OkJson(h, "/analytics/breakdown?range=hour&groupBy=host&orderBy=errorRate").ConfigureAwait(false)), "by error rate, ties by count");
                    JsonNode top1 = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=host&orderBy=errors&top=1").ConfigureAwait(false);
                    CheckRow(top1["Rows"]!.AsArray()[1]!, 7, 7, 0, 0, "(other) sums the rest");

                    JsonNode agents = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=userAgent").ConfigureAwait(false);
                    CheckRow(Row(agents, "curl"), 3, 3, 0, 0, "curl");
                    CheckRow(Row(agents, "okhttp"), 3, 0, 2, 1, "okhttp");
                    Check.Equal("okhttp", (string?)(await OkJson(h, "/analytics/breakdown?range=hour&groupBy=userAgent&orderBy=errorRate").ConfigureAwait(false))["Rows"]!.AsArray()[0]!["Value"], "okhttp first by error rate");

                    JsonNode grpc = await OkJson(h, "/analytics/breakdown?range=hour&groupBy=grpcStatus&orderBy=errors").ConfigureAwait(false);
                    Check.Equal("FAILED_PRECONDITION,NOT_FOUND,OK", RowValues(grpc), "gRPC statuses by errors");
                    CheckRow(Row(grpc, "OK"), 2, 2, 0, 0, "OK");
                    CheckRow(Row(grpc, "NOT_FOUND"), 1, 0, 1, 0, "NOT_FOUND is a client error");
                    CheckRow(Row(grpc, "FAILED_PRECONDITION"), 1, 0, 1, 0, "FAILED_PRECONDITION is a client error");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 analytics API (" + TestDatabaseProvider.Name + ")", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static AnalyticsQuery Parse(AnalyticsViewEnum view, string query)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                values[eq < 0 ? pair : pair.Substring(0, eq)] = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1));
            }
            return AnalyticsQuery.Parse(view, name => values.TryGetValue(name, out string? v) ? v : null);
        }

        private static void Bad(AnalyticsViewEnum view, string query, string parameter)
        {
            try
            {
                Parse(view, query);
            }
            catch (AnalyticsQueryException e)
            {
                Check.Equal(parameter, e.Parameter, "parameter named for " + query + " (" + e.Message + ")");
                return;
            }
            throw new InvalidOperationException("Expected a 400 for '" + query + "'.");
        }

        private static async Task BadAsync(Rig r, AnalyticsViewEnum view, string query, string parameter)
        {
            try
            {
                await r.Query.SeriesAsync(Parse(view, query)).ConfigureAwait(false);
            }
            catch (AnalyticsQueryException e)
            {
                Check.Equal(parameter, e.Parameter, "parameter named for " + query + " (" + e.Message + ")");
                return;
            }
            throw new InvalidOperationException("Expected a 400 for '" + query + "'.");
        }

        private static async Task Tier(Rig r, string query, int tier, int points)
        {
            AnalyticsSeriesResponse response = await r.Query.SeriesAsync(Parse(AnalyticsViewEnum.Series, query)).ConfigureAwait(false);
            Check.Equal(tier, response.BucketMinutes, "tier for " + query);
            Check.Equal(points, response.Series.Single().Points.Count, "points for " + query);
            Check.Equal(tier * 60, response.BucketSeconds, "seconds for " + query);
        }

        private static string Window(DateTime from, DateTime to)
        {
            return "fromUtc=" + from.ToString("yyyy-MM-ddTHH:mm:ssZ") + "&toUtc=" + to.ToString("yyyy-MM-ddTHH:mm:ssZ");
        }

        private static void Near(double expected, double? actual, double relative, string label)
        {
            Check.True(actual.HasValue, label + " present");
            double error = Math.Abs(actual!.Value - expected) / expected;
            Check.True(error <= relative, label + ": " + actual.Value + " vs " + expected + " (" + (error * 100).ToString("0.00") + "%)");
        }

        private static AnalyticsSeriesKey Key(string endpoint, string origin, int status)
        {
            return new AnalyticsSeriesKey("default", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, endpoint, null, origin, ClientHttpVersionEnum.Http11,
                AnalyticsClassifier.StatusClass(status), status, ResponseSourceEnum.Origin, null);
        }

        private static TestCaseDescriptor RigCase(string suiteId, string caseId, string displayName, Func<Rig, Task> body)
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
                        await body(new Rig(db)).ConfigureAwait(false);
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

        // A harness with the default endpoint and a gRPC endpoint (POST /{*rest}) on GrpcTestOrigin, over h2c.
        private static TestCaseDescriptor GrpcCase(string suiteId, string caseId, string name, Func<ProxyHarness, GrpcTestOrigin, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    GrpcTestOrigin origin = new GrpcTestOrigin();
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: settings =>
                    {
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        ApiEndpoint ep = V6IntKit.Endpoint("grpc", "grpc-origin");
                        V6IntKit.Routes(ep, "POST", "/test.Echo/{*rest}");
                        settings.Endpoints.Add(ep);
                        OriginServer o = new OriginServer
                        {
                            Identifier = "grpc-origin",
                            Name = "grpc-origin",
                            Hostname = "127.0.0.1",
                            Port = origin.Port,
                            Ssl = false,
                            HealthCheckIntervalMs = 60000,
                            HealthyThreshold = 1,
                            MaxParallelRequests = 100,
                            RateLimitRequestsThreshold = 1000
                        };
                        o.Connection.Protocol = OriginProtocolEnum.Http2;
                        settings.Origins.Add(o);
                    });
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        await body(h, origin).ConfigureAwait(false);
                    }
                    finally
                    {
                        h.Dispose();
                        origin.Dispose();
                    }
                });
        }

        // One unary gRPC call over h2c, read to the end so the trailers arrive.
        private static async Task GrpcCallAsync(ProxyHarness h, string method)
        {
            using (HttpClient http = new HttpClient { DefaultRequestVersion = System.Net.HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact })
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.Url("/test.Echo/" + method)))
            {
                req.Version = System.Net.HttpVersion.Version20;
                req.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                req.Content = new ByteArrayContent(GrpcTestOrigin.Frame(Encoding.UTF8.GetBytes("x")));
                req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/grpc");
                req.Headers.TryAddWithoutValidation("TE", "trailers");
                using (HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)resp.StatusCode, "gRPC " + method + " HTTP status");
                    await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        private static string RowValues(JsonNode breakdown)
        {
            return String.Join(",", breakdown["Rows"]!.AsArray().Select(r => (string?)r!["Value"] ?? "(other)"));
        }

        private static JsonNode Row(JsonNode breakdown, string value)
        {
            JsonNode? row = breakdown["Rows"]!.AsArray().FirstOrDefault(r => (string?)r!["Value"] == value);
            Check.True(row != null, "row " + value + " in " + RowValues(breakdown));
            return row!;
        }

        private static void CheckRow(JsonNode row, long count, long success, long clientErrors, long serverErrors, string label)
        {
            Check.Equal(count, (long)row["Count"]!, label + " count");
            Check.Equal(success, (long)row["SuccessCount"]!, label + " successes");
            Check.Equal(clientErrors, (long)row["ClientErrorCount"]!, label + " client errors");
            Check.Equal(serverErrors, (long)row["ServerErrorCount"]!, label + " server errors");
            Check.Equal(count == 0 ? 0.0 : Math.Round((double)(clientErrors + serverErrors) / count, 4), (double)row["ErrorRate"]!, label + " error rate");
        }

        private static async Task<JsonNode> OkJson(ProxyHarness h, string path)
        {
            Resp r = await Mgmt(h, "GET", path).ConfigureAwait(false);
            Check.Equal(200, r.Status, path + ": " + r.Body);
            return JsonNode.Parse(r.Body)!;
        }

        private static async Task<string> CreateUser(ProxyHarness h, string name)
        {
            Resp user = await Mgmt(h, "POST", "/users", new { Username = name, Email = name + "@example.com", FirstName = "F", LastName = "L", Active = true, IsAdmin = false }).ConfigureAwait(false);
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

        #endregion

        #region Private-Classes

        // A settable UTC clock.
        private sealed class Clock
        {
            public DateTime Now;

            public Clock(DateTime now)
            {
                Now = now;
            }

            public DateTime Func()
            {
                return Now;
            }
        }

        // One instance ("node-a") on a temporary database at _Base: recorder, flush, reader, and query service.
        private sealed class Rig
        {
            public TempDatabase Db { get; }

            public Clock Clock { get; } = new Clock(_Base);

            public SwitchboardSettings Settings { get; } = new SwitchboardSettings();

            public AnalyticsRecorder Recorder { get; }

            public AnalyticsFlushService Flush { get; }

            public AnalyticsQueryService Query { get; }

            public Rig(TempDatabase db)
            {
                Db = db;
                Recorder = new AnalyticsRecorder(Settings.Analytics);
                Flush = new AnalyticsFlushService(Settings, Recorder, db.Driver, "node-a", "test", null, Clock.Func);
                AnalyticsReader reader = new AnalyticsReader(db.Driver, Flush, Clock.Func);
                Query = new AnalyticsQueryService(db.Driver, reader, Flush, Settings, "node-a", "test", Clock.Func);
            }

            public async Task FlushAsync()
            {
                Check.True(await Flush.FlushAsync().ConfigureAwait(false), "flushed");
            }
        }

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        #endregion
    }
}
