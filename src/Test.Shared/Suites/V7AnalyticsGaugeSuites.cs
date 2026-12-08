#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.SharedState;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 analytics gauges, slow requests, and the recorder additions (../../../archive/V7_ANALYTICS_PLAN.md F3, F8, and the core gaps):
    /// the gauge catalog, sample rows, series building (gaps, summed and averaged gauges, shared rows, ranking), the
    /// sampler on the selected database provider with several instances, the top-values sketch, the slow request ring
    /// and its storage, dimension caps, open-connection tracking, zero allocation, and peak concurrency.
    /// </summary>
    public static class V7AnalyticsGaugeSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (no network, no database).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites (database on the selected provider, and real sockets).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { StorageSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_AnalyticsGauges";
        private const string StorageSuiteId = "V7Int_AnalyticsGauges";
        private const string AdminToken = "sbadmin";

        private static readonly DateTime _Base = new DateTime(2026, 6, 1, 13, 47, 20, DateTimeKind.Utc);

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Catalog", "Every gauge has one definition, and names are found case-insensitively", () =>
                {
                    Check.Equal(31, AnalyticsGaugeNames.Definitions.Count, "gauges");
                    Check.Equal(31, AnalyticsGaugeNames.Definitions.Select(d => d.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "unique");
                    Check.Equal(AnalyticsGaugeNames.ConnectionsOpen, AnalyticsGaugeNames.Find("connectionsopen")!.Name, "case-insensitive");
                    Check.True(AnalyticsGaugeNames.Find("NoSuchGauge") == null, "unknown");
                    AnalyticsGaugeDefinition open = AnalyticsGaugeNames.Find(AnalyticsGaugeNames.ConnectionsOpen)!;
                    Check.Equal(GaugeScopeEnum.Instance, open.Scope, "instance scope");
                    Check.True(open.Dimensions.Contains(AnalyticsDimensionEnum.Listener) && open.Dimensions.Contains(AnalyticsDimensionEnum.Protocol), "listener and protocol");
                    AnalyticsGaugeDefinition healthy = AnalyticsGaugeNames.Find(AnalyticsGaugeNames.OriginHealthy)!;
                    Check.Equal(GaugeScopeEnum.Shared, healthy.Scope, "shared");
                    Check.Equal(AnalyticsUnitEnum.Boolean, healthy.Unit, "boolean");
                    Check.Equal(GaugeKindEnum.Delta, AnalyticsGaugeNames.Find(AnalyticsGaugeNames.GcPauseMs)!.Kind, "GC pause is a delta");
                    Check.Equal(GaugeKindEnum.Delta, AnalyticsGaugeNames.Find(AnalyticsGaugeNames.GcCollections)!.Kind, "GC collections are a delta");
                    Check.Equal(GaugeKindEnum.Delta, AnalyticsGaugeNames.Find(AnalyticsGaugeNames.WebSocketTunnelsOpened)!.Kind, "tunnels opened are a delta");
                    Check.Equal(GaugeKindEnum.Level, AnalyticsGaugeNames.Find(AnalyticsGaugeNames.ThreadPoolThreads)!.Kind, "threads are a level");
                }),

                PolicyTestKit.Case(s, "SampleRowAddMerge", "A sample row keeps last, min, max, sum, and count; merging equals adding every reading", () =>
                {
                    AnalyticsSampleRow a = new AnalyticsSampleRow { Gauge = AnalyticsGaugeNames.ConnectionsOpen };
                    foreach (double v in new double[] { 5, 2, 9 }) a.Add(v);
                    Check.Equal(9.0, a.Last, "last");
                    Check.Equal(2.0, a.Min, "min");
                    Check.Equal(9.0, a.Max, "max");
                    Check.Equal(16.0, a.Sum, "sum");
                    Check.Equal(3L, a.SampleCount, "count");
                    AnalyticsSampleRow b = new AnalyticsSampleRow { Gauge = AnalyticsGaugeNames.ConnectionsOpen };
                    foreach (double v in new double[] { 1, 4 }) b.Add(v);
                    AnalyticsSampleRow merged = a.Clone();
                    merged.Merge(b);
                    Check.Equal(4.0, merged.Last, "newer last");
                    Check.Equal(1.0, merged.Min, "merged min");
                    Check.Equal(9.0, merged.Max, "merged max");
                    Check.Equal(21.0, merged.Sum, "merged sum");
                    Check.Equal(5L, merged.SampleCount, "merged count");
                    merged.Merge(new AnalyticsSampleRow());
                    Check.Equal(5L, merged.SampleCount, "an empty row changes nothing");
                    Check.Equal(3L, a.SampleCount, "clone is a copy");
                }),

                PolicyTestKit.Case(s, "GaugeSamples", "Sample rows become gauge samples; shared rows of one bucket and origin merge across instances, instance rows do not", () =>
                {
                    DateTime start = AnalyticsTiers.Floor(_Base, 1).AddMinutes(-1);
                    List<AnalyticsSampleRow> rows = new List<AnalyticsSampleRow>
                    {
                        Row("node-a", AnalyticsGaugeNames.ConnectionsOpen, start, "default", 10, 20),
                        Row("node-b", AnalyticsGaugeNames.ConnectionsOpen, start, "default", 30, 50),
                        Shared("node-a", AnalyticsGaugeNames.OriginHealthy, start, "o1", 1),
                        Shared("node-b", AnalyticsGaugeNames.OriginHealthy, start, "o1", 0),
                        Shared("node-b", AnalyticsGaugeNames.OriginHealthy, start, "o2", 1),
                        Shared("node-b", AnalyticsGaugeNames.OriginHealthy, start.AddMinutes(1), "o1", 1)
                    };
                    List<AnalyticsGaugeSample> result = AnalyticsReader.ToGaugeSamples(rows);
                    Check.Equal(2, result.Count(x => x.Gauge == AnalyticsGaugeNames.ConnectionsOpen), "instance rows kept apart");
                    AnalyticsGaugeSample a = result.Single(x => x.Gauge == AnalyticsGaugeNames.ConnectionsOpen && x.InstanceId == "node-a");
                    Check.Equal(20.0, a.Last, "last");
                    Check.Equal(10.0, a.Min, "min");
                    Check.Equal(30.0, a.Sum, "sum");
                    Check.Equal(2L, a.Count, "count");
                    Check.Equal("default", a.Listener, "listener");
                    Check.Equal(start, a.BucketStartUtc, "bucket");
                    AnalyticsGaugeSample o1 = result.Single(x => x.Origin == "o1" && x.BucketStartUtc == start);
                    Check.Equal(2L, o1.Count, "shared rows merged");
                    Check.Equal(1.0, o1.Sum, "merged sum");
                    Check.Equal(3, result.Count(x => x.Gauge == AnalyticsGaugeNames.OriginHealthy), "other origins and buckets apart");
                    Check.Equal(1L, rows[2].SampleCount, "input rows unchanged");
                }),

                PolicyTestKit.Case(s, "Sketch", "The top-values sketch keeps its capacity, the most frequent values, the total count, and status counts that add up", () =>
                {
                    AnalyticsSketch sketch = new AnalyticsSketch(3);
                    for (int i = 0; i < 50; i++) sketch.Offer("a", i < 40 ? StatusClassEnum.Success : StatusClassEnum.ServerError);
                    for (int i = 0; i < 20; i++) sketch.Offer("b", i < 15 ? StatusClassEnum.Success : StatusClassEnum.ClientError);
                    for (int i = 0; i < 10; i++) sketch.Offer("c", StatusClassEnum.Success);
                    for (int i = 0; i < 5; i++) sketch.Offer("rare" + i, StatusClassEnum.ClientError);
                    sketch.Offer(null, StatusClassEnum.Success);
                    sketch.Offer("", StatusClassEnum.Success);
                    Check.Equal(3, sketch.Count, "capacity");
                    Check.Equal(85L, sketch.TotalCount, "total");
                    List<KeyValuePair<string, AnalyticsDimensionCount>> top = sketch.Top();
                    Check.Equal("a", top[0].Key, "first");
                    Check.Equal(50L, top[0].Value.Count, "exact first count");
                    Check.Equal(40L, top[0].Value.SuccessCount, "first successes");
                    Check.Equal(10L, top[0].Value.ServerErrorCount, "first server errors");
                    Check.Equal(0L, top[0].Value.ClientErrorCount, "first client errors");
                    Check.Equal("b", top[1].Key, "second");
                    Check.Equal(5L, top[1].Value.ClientErrorCount, "second client errors");
                    Check.Equal(85L, top.Sum(v => v.Value.SuccessCount + v.Value.ClientErrorCount + v.Value.ServerErrorCount), "status counts add up past evictions");
                    Check.Equal(10L, top.Sum(v => v.Value.ClientErrorCount), "client errors inherited, not lost");
                    Check.Equal(3, sketch.Drain().Count, "drained");
                    Check.Equal(0, sketch.Count, "empty after drain");
                }),

                PolicyTestKit.Case(s, "SlowRingBounds", "The slow request ring holds at most its capacity (oldest overwritten) and at most the per-minute limit", () =>
                {
                    AnalyticsSlowRequestRing ring = new AnalyticsSlowRequestRing(5);
                    for (int i = 0; i < 8; i++) Check.True(ring.TryAdd(Slow(i), _Base, 100), "taken " + i);
                    Check.Equal(5, ring.Count, "capacity");
                    Check.Equal(3L, ring.Dropped, "overwritten counted");
                    List<SlowRequest> drained = new List<SlowRequest>();
                    Check.Equal(5, ring.Drain(drained), "drained");
                    Check.Equal("3,4,5,6,7", String.Join(",", drained.Select(r => (int)r.TotalMs!.Value)), "oldest first, oldest overwritten");
                    Check.Equal(0, ring.Count, "empty");

                    DateTime minute = _Base.AddMinutes(1);
                    for (int i = 0; i < 4; i++) ring.TryAdd(Slow(i), minute, 2);
                    Check.Equal(2, ring.Count, "per-minute limit");
                    Check.True(ring.TryAdd(Slow(9), minute.AddMinutes(1), 2), "the next minute starts over");
                    Check.True(!ring.TryAdd(Slow(10), minute.AddMinutes(1), 0), "0 takes none");
                    ring.Clear();
                    Check.Equal(0, ring.Count, "cleared");
                    Check.Throws<ArgumentOutOfRangeException>(() => new AnalyticsSlowRequestRing(0), "capacity checked");
                }),

                PolicyTestKit.Case(s, "RecorderSlowRequests", "The recorder takes slow requests at the threshold, clears the client address unless CaptureClients, and drains them", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings { CaptureClients = false, SlowRequestThresholdMs = 500, SlowRequestMaxPerMinute = 3 });
                    Check.True(!recorder.IsSlow(499), "below");
                    Check.True(recorder.IsSlow(500), "at threshold");
                    SlowRequest r = Slow(600);
                    r.ClientIp = "10.0.0.1";
                    Check.True(recorder.AddSlowRequest(r, _Base), "kept");
                    Check.True(r.ClientIp == null, "client address cleared");
                    for (int i = 0; i < 5; i++) recorder.AddSlowRequest(Slow(700 + i), _Base);
                    List<SlowRequest> drained = new List<SlowRequest>();
                    Check.Equal(3, recorder.DrainSlowRequests(drained), "per-minute limit");

                    recorder.ApplySettings(new AnalyticsSettings { CaptureClients = true, SlowRequestMaxPerMinute = 0 });
                    Check.True(!recorder.IsSlow(100000), "0 per minute takes none");
                    recorder.ApplySettings(new AnalyticsSettings { CaptureClients = true });
                    SlowRequest kept = Slow(5000);
                    kept.ClientIp = "10.0.0.2";
                    recorder.AddSlowRequest(kept, _Base.AddMinutes(1));
                    Check.Equal("10.0.0.2", kept.ClientIp, "client address kept with CaptureClients");
                }),

                PolicyTestKit.Case(s, "Sketches", "Recorder sketches become capped dimensions; client kinds only with CaptureClients", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings { CaptureClients = false });
                    for (int i = 0; i < 40; i++)
                    {
                        for (int n = 0; n <= i; n++)
                            recorder.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "host" + i + ".example", n == 0 ? StatusClassEnum.ServerError : StatusClassEnum.Success);
                    }
                    recorder.AddSketch(AnalyticsDimensionKinds.ClientIp, "default", "ep", "10.0.0.1", StatusClassEnum.Success);
                    recorder.AddSketch(AnalyticsDimensionKinds.UserAgent, "default", "ep", "curl", StatusClassEnum.Success);
                    AnalyticsRollupSet set = recorder.Drain();
                    Check.True(set.Dimensions.Keys.All(k => k.Name == AnalyticsDimensionKinds.Host), "no client kinds without CaptureClients");
                    long total = set.Dimensions.Values.Sum(v => v.Count);
                    Check.Equal(820L, total, "every host request counted");
                    Check.Equal(40L, set.Dimensions.Values.Sum(v => v.ServerErrorCount), "one server error per host");
                    int folded = set.CapDimensions();
                    Check.Equal(8, folded, "40 hosts keep 32");
                    Check.Equal(33, set.Dimensions.Count, "32 plus (other)");
                    Check.Equal(total, set.Dimensions.Values.Sum(v => v.Count), "counts still add up");
                    AnalyticsDimensionCount other = set.Dimensions.Single(k => k.Key.Value == AnalyticsSeriesKey.Other).Value;
                    Check.Equal(36L, other.Count, "the smallest eight in (other)");
                    Check.Equal(8L, other.ServerErrorCount, "their errors in (other)");
                    Check.Equal(28L, other.SuccessCount, "their successes in (other)");
                    Check.Equal(40L, set.Dimensions.Values.Sum(v => v.ServerErrorCount), "errors still add up");

                    recorder.ApplySettings(new AnalyticsSettings { CaptureClients = true });
                    recorder.AddSketch(AnalyticsDimensionKinds.ClientIp, "default", "ep", "10.0.0.1", StatusClassEnum.Success);
                    Check.Equal(1, recorder.Drain().Dimensions.Count, "client kind with CaptureClients");
                }),

                PolicyTestKit.Case(s, "CapDimensions", "Status codes keep 64 values and gRPC statuses 17 per endpoint; other endpoints are capped apart", () =>
                {
                    AnalyticsRollupSet set = new AnalyticsRollupSet();
                    for (int i = 0; i < 70; i++) set.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.StatusCode, "default", "ep", null, null, (200 + i).ToString()), 100 - i);
                    for (int i = 0; i < 20; i++) set.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.GrpcStatus, "default", "ep", null, null, "S" + i), 1);
                    for (int i = 0; i < 10; i++) set.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.StatusCode, "default", "other", null, null, (500 + i).ToString()), 1);
                    Check.Equal(6 + 3, set.CapDimensions(), "folded");
                    Check.Equal(65, set.Dimensions.Keys.Count(k => k.Name == AnalyticsDimensionKinds.StatusCode && k.Endpoint == "ep"), "64 plus (other)");
                    Check.Equal(18, set.Dimensions.Keys.Count(k => k.Name == AnalyticsDimensionKinds.GrpcStatus), "17 plus (other)");
                    Check.Equal(10, set.Dimensions.Keys.Count(k => k.Endpoint == "other"), "other endpoint untouched");
                    Check.True(set.Dimensions.ContainsKey(new AnalyticsCounterKey(AnalyticsDimensionKinds.StatusCode, "default", "ep", null, null, "200")), "highest kept");
                    Check.True(!set.Dimensions.ContainsKey(new AnalyticsCounterKey(AnalyticsDimensionKinds.StatusCode, "default", "ep", null, null, "269")), "lowest folded");
                }),

                PolicyTestKit.Case(s, "OpenTracker", "Open cells track current and peak per listener and dimension; Drain reports and resets the peak", () =>
                {
                    AnalyticsOpenTracker tracker = new AnalyticsOpenTracker();
                    AnalyticsOpenCell http = tracker.Cell("default", "Http11");
                    AnalyticsOpenCell h2 = tracker.Cell("default", "Http2");
                    Check.True(ReferenceEquals(http, tracker.Cell("default", "Http11")), "one cell per key");
                    Check.Equal(1L, http.Open(), "first");
                    Check.Equal(2L, http.Open(), "second");
                    Check.Equal(3L, http.Open(), "third");
                    http.Close();
                    http.Close();
                    h2.Open();
                    h2.CountOpened();
                    Check.Equal(2L, tracker.CurrentOf("default"), "current per listener");
                    List<AnalyticsOpenSnapshot> first = tracker.Drain();
                    AnalyticsOpenSnapshot s1 = first.Single(x => x.Key.Dimension == "Http11");
                    Check.Equal(1L, s1.Current, "current");
                    Check.Equal(3L, s1.Peak, "peak");
                    Check.Equal(3L, s1.Opened, "opened");
                    Check.Equal(2L, s1.Closed, "closed");
                    Check.Equal(2L, first.Single(x => x.Key.Dimension == "Http2").Opened, "opened counted without open tracking too");
                    List<AnalyticsOpenSnapshot> second = tracker.Drain();
                    AnalyticsOpenSnapshot s2 = second.Single(x => x.Key.Dimension == "Http11");
                    Check.Equal(1L, s2.Peak, "peak restarts at the current count");
                    Check.Equal(0L, s2.Opened, "opened resets");
                }),

                PolicyTestKit.Case(s, "PeakLastHour", "An open cell keeps the highest count of the last hour, from opens or from observed levels", () =>
                {
                    AnalyticsOpenTracker tracker = new AnalyticsOpenTracker();
                    AnalyticsOpenCell tcp = tracker.Cell("tcp1", "Tcp");
                    for (int i = 0; i < 5; i++) tcp.Open();
                    for (int i = 0; i < 4; i++) tcp.Close();
                    tracker.Drain();
                    Check.Equal(1L, tcp.Current, "current");
                    Check.Equal(5L, tcp.PeakLastHour, "peak survives the drain");
                    AnalyticsOpenCell http = tracker.Cell("default", "Http11");
                    http.CountOpened();
                    http.ObserveLevel(12);
                    http.ObserveLevel(3);
                    http.ObserveLevel(-1);
                    Check.Equal(0L, http.Current, "observing changes no count");
                    Check.Equal(12L, http.PeakLastHour, "highest observed level");
                }),

                PolicyTestKit.Case(s, "OpenTrackerCap", "Past MaxKeys new keys share the listener's (other) cell", () =>
                {
                    AnalyticsOpenTracker tracker = new AnalyticsOpenTracker();
                    for (int i = 0; i < AnalyticsOpenTracker.MaxKeys; i++) tracker.Cell("default", "k" + i);
                    AnalyticsOpenCell over = tracker.Cell("default", "one-more");
                    Check.True(ReferenceEquals(over, tracker.Cell("default", "another")), "(other) shared");
                    over.Open();
                    Check.True(tracker.Drain().Any(x => x.Key.Dimension == AnalyticsSeriesKey.Other && x.Current == 1), "(other) reported");
                }),

                PolicyTestKit.Case(s, "ZeroAllocation", "Counters, dimensions, a known sketch value, open cells, and records with concurrency allocate nothing", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsCounterKey counter = new AnalyticsCounterKey(AnalyticsCounterNames.Retries, "default", "ep", null, null);
                    AnalyticsCounterKey dimension = new AnalyticsCounterKey(AnalyticsDimensionKinds.StatusCode, "default", "ep", null, null, "200");
                    AnalyticsSeriesKey key = new AnalyticsSeriesKey("default", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, "ep", null, "o1",
                        ClientHttpVersionEnum.Http11, StatusClassEnum.Success, 200, ResponseSourceEnum.Origin, null);
                    AnalyticsOpenCell cell = recorder.InFlight.Cell("default", "ep");
                    for (int i = 0; i < 1000; i++)
                    {
                        recorder.AddCounter(counter);
                        recorder.AddDimension(dimension, StatusClassEnum.Success);
                        recorder.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.ClientError);
                        recorder.Record(key, i, i, i, 0, i, i, cell.Open());
                        cell.Close();
                    }
                    // A per-record allocation would show as megabytes over 100,000 rounds. The runtime can still make a
                    // one-time allocation of a few KB on this thread during a run (tiered recompilation landing inside
                    // the loop), so measure up to three runs and require one of them to allocate nothing at all.
                    long rounds = 1000;
                    long smallest = Int64.MaxValue;
                    for (int attempt = 0; attempt < 3 && smallest != 0; attempt++)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        for (int i = 0; i < 100000; i++)
                        {
                            recorder.AddCounter(counter);
                            recorder.AddDimension(dimension, StatusClassEnum.Success);
                            recorder.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.ClientError);
                            recorder.Record(key, i, i, i, 0, i, i, cell.Open());
                            cell.Close();
                        }
                        smallest = Math.Min(smallest, GC.GetAllocatedBytesForCurrentThread() - before);
                        rounds += 100000;
                    }
                    Check.Equal(0L, smallest, "bytes allocated by 100,000 rounds (the smallest of up to three runs)");
                    AnalyticsRollupSet set = recorder.Drain();
                    Check.Equal(rounds, set.Counters[counter], "counted");
                    Check.Equal(rounds, set.Dimensions[dimension].Count, "dimension");
                    Check.Equal(rounds, set.Dimensions[dimension].SuccessCount, "dimension successes");
                    Check.Equal(rounds, set.Dimensions.Single(k => k.Key.Name == AnalyticsDimensionKinds.Host).Value.ClientErrorCount, "sketch client errors");
                    Check.Equal(1L, set.Series[key].PeakConcurrent, "one at a time");
                }),

PolicyTestKit.Case(s, "CollectorProcessAndTunnels", "The collector reads thread pool threads, GC collections since the last sample, and WebSocket tunnels opened since the last sample", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsGaugeCollector collector = new AnalyticsGaugeCollector(recorder, new SwitchboardSettings(), _Base.AddHours(-1), () => _Base);
                    AnalyticsOpenCell tunnels = recorder.WebSocketTunnels.Cell("default", "chat");
                    tunnels.Open();
                    tunnels.Open();
                    tunnels.Close();
                    List<AnalyticsGaugeReading> first = collector.Collect();
                    Check.True(first.Single(r => r.Gauge == AnalyticsGaugeNames.ThreadPoolThreads).Value >= 1, "thread pool threads");
                    Check.False(first.Any(r => r.Gauge == AnalyticsGaugeNames.GcCollections), "no GC delta before a previous sample");
                    AnalyticsGaugeReading opened = first.Single(r => r.Gauge == AnalyticsGaugeNames.WebSocketTunnelsOpened);
                    Check.Equal(2.0, opened.Value, "two tunnels opened");
                    Check.Equal("default", opened.Listener, "listener");
                    Check.Equal("chat", opened.Endpoint, "endpoint");
                    Check.Equal(1.0, first.Single(r => r.Gauge == AnalyticsGaugeNames.WebSocketTunnelsOpen).Value, "one open");
                    GC.Collect(0);
                    List<AnalyticsGaugeReading> second = collector.Collect();
                    Check.True(second.Single(r => r.Gauge == AnalyticsGaugeNames.GcCollections).Value >= 1, "a collection since the last sample");
                    Check.Equal(0.0, second.Single(r => r.Gauge == AnalyticsGaugeNames.WebSocketTunnelsOpened).Value, "opened resets");
                    Check.Equal(3600.0, second.Single(r => r.Gauge == AnalyticsGaugeNames.InstanceUptimeSeconds).Value, "uptime");
                }),

                PolicyTestKit.AsyncCase(s, "SharedStoreCounters", "Shared store operations are counted with their total time, and failures apart; cancelled calls are not failures", async () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    FaultySharedStateStore faulty = new FaultySharedStateStore();
                    InstrumentedSharedStateStore store = new InstrumentedSharedStateStore(faulty) { Analytics = recorder };
                    await store.SetAsync("k", "v", TimeSpan.FromMinutes(1)).ConfigureAwait(false);
                    Check.Equal("v", await store.GetAsync("k").ConfigureAwait(false), "read back");
                    faulty.Fail = true;
                    try
                    {
                        await store.IncrementAsync("n", 1, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
                        Check.True(false, "the store failed");
                    }
                    catch (SharedStateStoreException)
                    {
                    }
                    AnalyticsRollupSet set = recorder.Drain();
                    Check.Equal(3L, set.Counters[Counter(AnalyticsCounterNames.SharedStoreOperations)], "operations");
                    Check.Equal(1L, set.Counters[Counter(AnalyticsCounterNames.SharedStoreFailures)], "failures");
                    Check.True(set.Counters.ContainsKey(Counter(AnalyticsCounterNames.SharedStoreMicroseconds)), "time counted");
                    store.Analytics = null;
                    faulty.Fail = false;
                    await store.SetAsync("k", "v", TimeSpan.FromMinutes(1)).ConfigureAwait(false);
                    Check.False(recorder.Drain().Counters.ContainsKey(Counter(AnalyticsCounterNames.SharedStoreOperations)), "no recorder, nothing counted");
                }),

                PolicyTestKit.Case(s, "OtherInstanceState", "The live route reads another instance's state and open connections from its newest samples", () =>
                {
                    DateTime older = AnalyticsTiers.Floor(_Base, 1).AddMinutes(-2);
                    DateTime newer = older.AddMinutes(1);
                    Func<string, DateTime, double, string?, AnalyticsGaugeSample> sample = (gauge, bucket, last, listener) =>
                        new AnalyticsGaugeSample { InstanceId = "node-b", Gauge = gauge, BucketStartUtc = bucket, Last = last, Count = 1, Listener = listener };
                    List<AnalyticsGaugeSample> samples = new List<AnalyticsGaugeSample>
                    {
                        sample(AnalyticsGaugeNames.InstanceReady, older, 1, null),
                        sample(AnalyticsGaugeNames.InstanceDrained, older, 0, null),
                        sample(AnalyticsGaugeNames.InstanceReady, newer, 0, null),
                        sample(AnalyticsGaugeNames.InstanceDrained, newer, 1, null),
                        sample(AnalyticsGaugeNames.InstanceShuttingDown, newer, 0, null),
                        sample(AnalyticsGaugeNames.ConnectionsOpen, older, 50, "web"),
                        sample(AnalyticsGaugeNames.ConnectionsOpen, newer, 7, "web"),
                        sample(AnalyticsGaugeNames.ConnectionsOpen, newer, 3, "echo")
                    };
                    Check.Equal(InstanceStateEnum.Drained, AnalyticsQueryService.StateFromSamples(samples), "newest bucket says drained");
                    Check.Equal(10L, AnalyticsQueryService.OpenFromSamples(samples), "newest bucket, every listener");
                    samples.Add(sample(AnalyticsGaugeNames.InstanceShuttingDown, newer.AddMinutes(1), 1, null));
                    Check.Equal(InstanceStateEnum.ShuttingDown, AnalyticsQueryService.StateFromSamples(samples), "shutting down wins");
                    List<AnalyticsGaugeSample> starting = new List<AnalyticsGaugeSample> { sample(AnalyticsGaugeNames.InstanceReady, newer, 0, null) };
                    Check.Equal(InstanceStateEnum.Starting, AnalyticsQueryService.StateFromSamples(starting), "sampled but not ready");
                    Check.True(AnalyticsQueryService.StateFromSamples(new List<AnalyticsGaugeSample>()) == null, "no samples, no state");
                    Check.True(AnalyticsQueryService.OpenFromSamples(starting) == null, "no connection samples");
                }),

                PolicyTestKit.Case(s, "ProtocolFallback", "A response with a lower major HTTP version than requested is a protocol fallback", () =>
                {
                    Check.True(Switchboard.Core.Services.GatewayService.IsProtocolFallback(System.Net.HttpVersion.Version20, System.Net.HttpVersion.Version11), "HTTP/2 to HTTP/1.1");
                    Check.True(Switchboard.Core.Services.GatewayService.IsProtocolFallback(System.Net.HttpVersion.Version30, System.Net.HttpVersion.Version20), "HTTP/3 to HTTP/2");
                    Check.False(Switchboard.Core.Services.GatewayService.IsProtocolFallback(System.Net.HttpVersion.Version11, System.Net.HttpVersion.Version10), "HTTP/1.1 and HTTP/1.0 are one version");
                    Check.False(Switchboard.Core.Services.GatewayService.IsProtocolFallback(System.Net.HttpVersion.Version20, System.Net.HttpVersion.Version20), "same version");
                    Check.False(Switchboard.Core.Services.GatewayService.IsProtocolFallback(null!, System.Net.HttpVersion.Version11), "unknown request version");
                }),

PolicyTestKit.Case(s, "PeakConcurrent", "A series keeps the highest concurrency per drain; merging keeps the higher", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsSeriesKey key = new AnalyticsSeriesKey("default", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, "ep", null, "o1",
                        ClientHttpVersionEnum.Http11, StatusClassEnum.Success, 200, ResponseSourceEnum.Origin, null);
                    recorder.Record(key, 1, 1, 1, 0, 0, 0, 3);
                    recorder.Record(key, 1, 1, 1, 0, 0, 0, 7);
                    recorder.Record(key, 1, 1, 1, 0, 0, 0, 2);
                    recorder.Record(key, 1, 1, 1, 0, 0, 0);
                    AnalyticsRollupSet first = recorder.Drain();
                    Check.Equal(7L, first.Series[key].PeakConcurrent, "peak");
                    recorder.Record(key, 1, 1, 1, 0, 0, 0, 4);
                    AnalyticsRollupSet second = recorder.Drain();
                    Check.Equal(4L, second.Series[key].PeakConcurrent, "reset per drain");
                    second.Merge(first);
                    Check.Equal(7L, second.Series[key].PeakConcurrent, "merge keeps the higher");
                }),

                PolicyTestKit.Case(s, "UserAgentProduct", "The user agent dimension is the first product token", () =>
                {
                    Check.Equal("Mozilla", AnalyticsClassifier.UserAgentProduct("Mozilla/5.0 (X11; Linux x86_64)"), "browser");
                    Check.Equal("curl", AnalyticsClassifier.UserAgentProduct("curl/8.4.0"), "curl");
                    Check.Equal("grpc-dotnet", AnalyticsClassifier.UserAgentProduct("grpc-dotnet/2.60.0 (.NET 10.0)"), "gRPC");
                    Check.Equal("Go-http-client", AnalyticsClassifier.UserAgentProduct("  Go-http-client/1.1"), "leading spaces");
                    Check.True(AnalyticsClassifier.UserAgentProduct(null) == null, "null");
                    Check.True(AnalyticsClassifier.UserAgentProduct("   ") == null, "blank");
                }),

                PolicyTestKit.Case(s, "SharedSamplerChoice", "The shared sampler is the live instance with the lowest id; none alive is null", () =>
                {
                    List<AnalyticsInstanceInfo> instances = new List<AnalyticsInstanceInfo>
                    {
                        new AnalyticsInstanceInfo { InstanceId = "node-b", LastFlushUtc = _Base, FlushIntervalSeconds = 15 },
                        new AnalyticsInstanceInfo { InstanceId = "node-a", LastFlushUtc = _Base.AddMinutes(-5), FlushIntervalSeconds = 15 },
                        new AnalyticsInstanceInfo { InstanceId = "node-c", LastFlushUtc = _Base, FlushIntervalSeconds = 15 }
                    };
                    Check.Equal("node-b", AnalyticsReader.SharedSampler(instances, _Base), "node-a is not alive");
                    Check.True(AnalyticsReader.SharedSampler(instances, _Base.AddHours(1)) == null, "none alive");
                }),

                PolicyTestKit.Case(s, "OriginStateBeforeFirstCheck", "An origin with no completed health check has no state reading (a gap); after a check, or when draining, it has one", () =>
                {
                    OriginServer unchecked1 = new OriginServer { Identifier = "fresh", Name = "fresh", Hostname = "127.0.0.1", Port = 9 };
                    OriginServer checkedDown = new OriginServer { Identifier = "down", Name = "down", Hostname = "127.0.0.1", Port = 9 };
                    OriginServer draining = new OriginServer { Identifier = "drain", Name = "drain", Hostname = "127.0.0.1", Port = 9 };
                    checkedDown.FirstCheckUtc = _Base;
                    draining.ApplyDrain(true, _Base);
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Origins = new List<OriginServer> { unchecked1, checkedDown, draining };
                    AnalyticsGaugeCollector collector = new AnalyticsGaugeCollector(new AnalyticsRecorder(new AnalyticsSettings()), settings, _Base, () => _Base);
                    List<AnalyticsGaugeReading> readings = collector.Collect();
                    string[] states = new string[] { AnalyticsGaugeNames.OriginHealthy, AnalyticsGaugeNames.OriginUnhealthy, AnalyticsGaugeNames.OriginEjected, AnalyticsGaugeNames.OriginDraining };
                    Check.Equal(0, readings.Count(r => r.Origin == "fresh" && states.Contains(r.Gauge)), "unknown before the first check");
                    Check.True(readings.Any(r => r.Origin == "fresh" && r.Gauge == AnalyticsGaugeNames.OriginActiveRequests), "load gauges still read");
                    Check.Equal(1.0, readings.Single(r => r.Origin == "down" && r.Gauge == AnalyticsGaugeNames.OriginUnhealthy).Value, "checked and failing is unhealthy");
                    Check.Equal(1.0, readings.Single(r => r.Origin == "drain" && r.Gauge == AnalyticsGaugeNames.OriginDraining).Value, "draining is known without a check");
                    unchecked1.FirstCheckUtc = _Base;
                    unchecked1.Healthy = true;
                    readings = collector.Collect();
                    Check.Equal(1.0, readings.Single(r => r.Origin == "fresh" && r.Gauge == AnalyticsGaugeNames.OriginHealthy).Value, "healthy once checked");
                })
            };
            return new TestSuiteDescriptor(s, "v7 analytics gauges and slow requests (unit)", cases);
        }

        #endregion

        #region Storage

        private static TestSuiteDescriptor StorageSuite()
        {
            string s = StorageSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                DbCase(s, "SamplerTiers", "The sampler writes every tier with aligned starts; a later sample adds to the open buckets, a new minute starts a row", async db =>
                {
                    Clock clock = new Clock(_Base);
                    double value = 10;
                    using (AnalyticsGaugeSampler sampler = Sampler(db.Driver, "node-a", clock, () => new List<AnalyticsGaugeReading>
                    {
                        new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsOpen, value, listener: "default", protocol: "Http11"),
                        new AnalyticsGaugeReading(AnalyticsGaugeNames.ProcessCpuPercent, Double.NaN),
                        new AnalyticsGaugeReading("NoSuchGauge", 1)
                    }))
                    {
                        Check.True(await sampler.SampleAsync().ConfigureAwait(false), "first");
                        value = 30;
                        clock.Now = clock.Now.AddSeconds(15);
                        Check.True(await sampler.SampleAsync().ConfigureAwait(false), "second");
                        value = 5;
                        clock.Now = AnalyticsTiers.Floor(_Base, 1).AddMinutes(1).AddSeconds(1);
                        Check.True(await sampler.SampleAsync().ConfigureAwait(false), "next minute");
                    }

                    foreach (int tier in AnalyticsTiers.Minutes)
                    {
                        List<AnalyticsSampleRow> rows = await db.Driver.ReadAnalyticsSamplesAsync(Window(tier)).ConfigureAwait(false);
                        Check.True(rows.All(r => r.Gauge == AnalyticsGaugeNames.ConnectionsOpen), "NaN and unknown gauges skipped, tier " + tier);
                        Check.True(rows.All(r => r.BucketStartUtc == AnalyticsTiers.Floor(r.BucketStartUtc, tier) && r.BucketStartUtc.Kind == DateTimeKind.Utc), "aligned, tier " + tier);
                        Check.Equal(3L, rows.Sum(r => r.SampleCount), "three samples, tier " + tier);
                        Check.Equal(45.0, rows.Sum(r => r.Sum), "sum, tier " + tier);
                    }
                    List<AnalyticsSampleRow> minutes = (await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false)).OrderBy(r => r.BucketStartUtc).ToList();
                    Check.Equal(2, minutes.Count, "two minutes");
                    AnalyticsSampleRow m = minutes[0];
                    Check.Equal("node-a", m.InstanceId, "instance");
                    Check.Equal("default", m.Listener, "listener");
                    Check.Equal("Http11", m.Protocol, "protocol");
                    Check.Equal(30.0, m.Last, "last");
                    Check.Equal(10.0, m.Min, "min");
                    Check.Equal(30.0, m.Max, "max");
                    Check.Equal(2L, m.SampleCount, "count");
                    AnalyticsSampleRow hour = (await db.Driver.ReadAnalyticsSamplesAsync(Window(60)).ConfigureAwait(false)).Single();
                    Check.Equal(5.0, hour.Last, "hour last");
                    Check.Equal(5.0, hour.Min, "hour min");
                }),

                DbCase(s, "SamplerRestart", "A new sampler in the same bucket continues the stored row instead of replacing it", async db =>
                {
                    Clock clock = new Clock(_Base);
                    using (AnalyticsGaugeSampler first = Sampler(db.Driver, "node-a", clock, () => Uptime(100)))
                    {
                        await first.SampleAsync().ConfigureAwait(false);
                    }
                    clock.Now = clock.Now.AddSeconds(10);
                    using (AnalyticsGaugeSampler second = Sampler(db.Driver, "node-a", clock, () => Uptime(5)))
                    {
                        await second.SampleAsync().ConfigureAwait(false);
                    }
                    AnalyticsSampleRow row = (await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false)).Single();
                    Check.Equal(2L, row.SampleCount, "both samples");
                    Check.Equal(105.0, row.Sum, "sum");
                    Check.Equal(5.0, row.Last, "last");
                    Check.Equal(100.0, row.Max, "max");
                }),

                DbCase(s, "SamplerInstances", "Two instances sample their own instance gauges; only the live one with the lowest id samples shared gauges, and another takes over when it stops", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsFlushService flushA = Flusher(db.Driver, "node-a", clock);
                    AnalyticsFlushService flushB = Flusher(db.Driver, "node-b", clock);
                    await flushA.FlushAsync().ConfigureAwait(false);
                    await flushB.FlushAsync().ConfigureAwait(false);
                    List<AnalyticsInstanceInfo> instances = await db.Driver.ReadAnalyticsInstancesAsync().ConfigureAwait(false);
                    Check.Equal(2, instances.Count, "both instances registered");

                    using (AnalyticsGaugeSampler a = Sampler(db.Driver, "node-a", clock, () => Mixed(2, 1)))
                    using (AnalyticsGaugeSampler b = Sampler(db.Driver, "node-b", clock, () => Mixed(3, 0)))
                    {
                        await a.SampleAsync().ConfigureAwait(false);
                        await b.SampleAsync().ConfigureAwait(false);
                        List<AnalyticsSampleRow> rows = await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false);
                        Check.Equal(2, rows.Count(r => r.Gauge == AnalyticsGaugeNames.ConnectionsOpen), "one instance row each");
                        AnalyticsSampleRow shared = rows.Single(r => r.Gauge == AnalyticsGaugeNames.OriginHealthy);
                        Check.Equal("node-a", shared.InstanceId, "node-a samples shared gauges");
                        Check.Equal(GaugeScopeEnum.Shared, shared.Scope, "scope stored");
                        Check.Equal(1.0, shared.Last, "node-a's reading");

                        // The analytics API reads the samples through the reader (AnalyticsQueryService.GaugeSamples).
                        AnalyticsReader reader = new AnalyticsReader(db.Driver, flushA, clock.Func);
                        AnalyticsBucketQuery bq = new AnalyticsBucketQuery { BucketMinutes = 1, FromUtc = AnalyticsTiers.Floor(_Base, 1), ToUtc = AnalyticsTiers.Floor(_Base, 1).AddMinutes(1) };
                        List<string> names = new List<string> { AnalyticsGaugeNames.ConnectionsOpen, AnalyticsGaugeNames.OriginHealthy };
                        List<AnalyticsGaugeSample> samples = await reader.ReadGaugeSamplesAsync(bq, names).ConfigureAwait(false);
                        Check.Equal(2, samples.Count(x => x.Gauge == AnalyticsGaugeNames.ConnectionsOpen), "one sample per instance");
                        Check.Equal("node-a", samples.Single(x => x.Gauge == AnalyticsGaugeNames.OriginHealthy).InstanceId, "one shared sample");
                        bq.Instances = new List<string> { "node-b" };
                        samples = await reader.ReadGaugeSamplesAsync(bq, names).ConfigureAwait(false);
                        Check.Equal(3.0, samples.Single(x => x.Gauge == AnalyticsGaugeNames.ConnectionsOpen).Last, "instance filter");
                        Check.Equal(1, samples.Count(x => x.Gauge == AnalyticsGaugeNames.OriginHealthy), "instance filter leaves shared gauges alone");

                        AnalyticsQueryService query = new AnalyticsQueryService(db.Driver, reader, flushA, new SwitchboardSettings(), "node-a", "test", clock.Func);
                        query.GaugeSamples = reader.ReadGaugeSamplesAsync;
                        AnalyticsGaugesResponse gauges = await query.GaugesAsync(AnalyticsQuery.Parse(AnalyticsViewEnum.Gauges, n => n == "range" ? "hour" : n == "metric" ? "ConnectionsOpen,OriginHealthy" : null)).ConfigureAwait(false);
                        Check.True(!gauges.Partial, "sampled");
                        AnalyticsGaugePoint open = gauges.Series[0].Points.Single(p => p.SampleCount > 0);
                        Check.Equal(5.0, open.Last!.Value, "summed across instances");
                        Check.Equal(AnalyticsTiers.Floor(_Base, 1), open.BucketStartUtc, "bucket");
                        Check.Equal(1.0, gauges.Series[1].Points.Single(p => p.SampleCount > 0).Last!.Value, "shared gauge from node-a");

                        // node-a stops flushing; once it is no longer alive node-b samples the shared gauges.
                        clock.Now = AnalyticsTiers.Floor(_Base, 1).AddMinutes(2).AddSeconds(5);
                        await flushB.FlushAsync().ConfigureAwait(false);
                        await b.SampleAsync().ConfigureAwait(false);
                        rows = await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false);
                        AnalyticsSampleRow later = rows.Single(r => r.Gauge == AnalyticsGaugeNames.OriginHealthy && r.BucketStartUtc == AnalyticsTiers.Floor(clock.Now, 1));
                        Check.Equal("node-b", later.InstanceId, "node-b took over");
                        Check.Equal(0.0, later.Last, "node-b's reading");
                    }
                }),

                DbCase(s, "SamplesFiltersAndPrune", "Sample reads filter by gauge and dimension; prune removes rows past each tier's retention", async db =>
                {
                    DateTime old = AnalyticsTiers.Floor(_Base.AddDays(-30), 1);
                    DateTime recent = AnalyticsTiers.Floor(_Base, 1);
                    List<AnalyticsSampleRow> rows = new List<AnalyticsSampleRow>
                    {
                        Row("node-a", AnalyticsGaugeNames.ConnectionsOpen, old, "default", 1),
                        Row("node-a", AnalyticsGaugeNames.ConnectionsOpen, recent, "default", 2),
                        Row("node-a", AnalyticsGaugeNames.ConnectionsOpen, recent, "admin", 3),
                        Shared("node-a", AnalyticsGaugeNames.OriginHealthy, recent, "o1", 1),
                        Shared("node-a", AnalyticsGaugeNames.OriginHealthy, recent, "o2", 0)
                    };
                    await db.Driver.WriteAnalyticsSamplesAsync(rows).ConfigureAwait(false);
                    AnalyticsSampleQuery q = new AnalyticsSampleQuery { BucketMinutes = 1, FromUtc = recent, ToUtc = recent.AddMinutes(1), Listeners = new List<string> { "admin" } };
                    List<AnalyticsSampleRow> read = await db.Driver.ReadAnalyticsSamplesAsync(q).ConfigureAwait(false);
                    Check.Equal(1, read.Count(r => r.Gauge == AnalyticsGaugeNames.ConnectionsOpen), "listener filter");
                    Check.Equal(2, read.Count(r => r.Gauge == AnalyticsGaugeNames.OriginHealthy), "gauges without a listener ignore it");
                    q = new AnalyticsSampleQuery { BucketMinutes = 1, FromUtc = recent, ToUtc = recent.AddMinutes(1), Gauges = new List<string> { AnalyticsGaugeNames.OriginHealthy }, Origins = new List<string> { "o2" } };
                    read = await db.Driver.ReadAnalyticsSamplesAsync(q).ConfigureAwait(false);
                    Check.Equal("o2", read.Single().Origin, "gauge and origin filter");

                    Clock clock = new Clock(_Base);
                    using (AnalyticsGaugeSampler sampler = Sampler(db.Driver, "node-a", clock, () => new List<AnalyticsGaugeReading>()))
                    {
                        Check.Equal(1, await sampler.PruneAsync().ConfigureAwait(false), "the 30 day old minute");
                    }
                    Check.Equal(4, (await db.Driver.ReadAnalyticsSamplesAsync(Window(1, 60)).ConfigureAwait(false)).Count, "recent kept");
                }),

                DbCase(s, "SlowRequestStorage", "Slow requests round-trip, enumerate with filters, ordering, and paging, and are pruned", async db =>
                {
                    List<SlowRequest> requests = new List<SlowRequest>();
                    for (int i = 0; i < 6; i++)
                    {
                        SlowRequest r = Slow(1000 + i * 100);
                        r.CreatedUtc = _Base.AddSeconds(i);
                        r.InstanceId = i % 2 == 0 ? "node-a" : "node-b";
                        r.StatusCode = i < 4 ? 200 : 502;
                        r.StatusClass = i < 4 ? StatusClassEnum.Success : StatusClassEnum.ServerError;
                        r.Source = i < 4 ? ResponseSourceEnum.Origin : ResponseSourceEnum.NoOrigin;
                        requests.Add(r);
                    }
                    SlowRequest tcp = new SlowRequest
                    {
                        CreatedUtc = _Base.AddSeconds(10),
                        InstanceId = "node-a",
                        ListenerId = "tcp1",
                        Protocol = AnalyticsProtocolEnum.Tcp,
                        TcpEndpointIdentifier = "db",
                        OriginIdentifier = "pg1",
                        CloseReason = TcpCloseReasonEnum.ClientFin,
                        Outcome = TcpOutcomeEnum.Clean,
                        TtfbMs = 2500,
                        TotalMs = 60000,
                        BytesIn = 10,
                        BytesOut = 20,
                        ConnectionGUID = Guid.NewGuid()
                    };
                    requests.Add(tcp);
                    await db.Driver.InsertSlowRequestsAsync(requests).ConfigureAwait(false);
                    await db.Driver.InsertSlowRequestsAsync(new List<SlowRequest> { requests[0] }).ConfigureAwait(false);

                    EnumerationResult<SlowRequest> all = await db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { MaxResults = 100 }).ConfigureAwait(false);
                    Check.Equal(7, all.Objects.Count, "a repeated id is not stored twice");
                    Check.Equal(tcp.Id, all.Objects[0].Id, "newest first");
                    SlowRequest back = all.Objects.Single(r => r.Id == requests[1].Id);
                    Check.Equal(requests[1].Path, back.Path, "path");
                    Check.Equal(requests[1].RequestId, back.RequestId, "request id");
                    Check.Equal(1100.0, back.TotalMs!.Value, "total");
                    Check.Equal(ClientHttpVersionEnum.Http11, back.ClientHttpVersion, "client version");
                    Check.Equal(_Base.AddSeconds(1), back.CreatedUtc, "created");
                    SlowRequest tcpBack = all.Objects[0];
                    Check.Equal(TcpCloseReasonEnum.ClientFin, tcpBack.CloseReason, "close reason");
                    Check.Equal(tcp.ConnectionGUID, tcpBack.ConnectionGUID, "connection");
                    Check.True(tcpBack.StatusCode == null && tcpBack.Source == null, "TCP has no status");

                    EnumerationResult<SlowRequest> page = await db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { Protocol = "Tcp" }).ConfigureAwait(false);
                    Check.Equal(1, page.Objects.Count, "protocol");
                    page = await db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { StatusClass = "ServerError", InstanceId = "node-a" }).ConfigureAwait(false);
                    Check.Equal(1, page.Objects.Count, "status class and instance");
                    page = await db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { ExcludeStatus = "502", MaxResults = 100 }).ConfigureAwait(false);
                    Check.Equal(5, page.Objects.Count, "excluded status; TCP kept");
                    page = await db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { Ordering = EnumerationOrderEnum.NameDescending, MaxResults = 2 }).ConfigureAwait(false);
                    Check.Equal(60000.0, page.Objects[0].TotalMs!.Value, "slowest first");
                    Check.True(page.ContinuationToken != null && !page.EndOfResults, "more pages");
                    EnumerationResult<SlowRequest> next = await db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { Ordering = EnumerationOrderEnum.NameDescending, MaxResults = 10, ContinuationToken = page.ContinuationToken }).ConfigureAwait(false);
                    Check.Equal(5, next.Objects.Count, "second page");
                    Check.True(next.Objects.All(r => r.TotalMs <= page.Objects[1].TotalMs), "continues in order");
                    Check.Throws<EnumerationQueryException>(() => db.Driver.EnumerateSlowRequestsAsync(new SlowRequestEnumerationQuery { ExcludeStatus = "200" }).GetAwaiter().GetResult(), "excludeStatus is 400 to 599");

                    Check.Equal(6, await db.Driver.DeleteSlowRequestsOlderThanAsync(_Base.AddSeconds(10)).ConfigureAwait(false), "pruned");
                }),

                DbCase(s, "SlowRequestFlush", "The flush writes the recorder's slow requests with its instance id", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsFlushService flush = Flusher(db.Driver, "node-a", clock);
                    SlowRequest r = Slow(2500);
                    r.InstanceId = "node-a";
                    flush.Recorder.AddSlowRequest(r, _Base);
                    Check.True(await flush.FlushAsync().ConfigureAwait(false), "flushed");
                    EnumerationResult<SlowRequest> stored = await db.Driver.EnumerateSlowRequestsAsync(null).ConfigureAwait(false);
                    Check.Equal(r.Id, stored.Objects.Single().Id, "stored");
                    Check.Equal("node-a", stored.Objects.Single().InstanceId, "instance");
                }),

                DbCase(s, "AnalyticsApiWiring", "The analytics API reports PeakConcurrent, and DELETE /analytics clears gauge samples, slow requests, and the sampler's open buckets", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsFlushService flush = Flusher(db.Driver, "node-a", clock);
                    AnalyticsReader reader = new AnalyticsReader(db.Driver, flush, clock.Func);
                    AnalyticsQueryService query = new AnalyticsQueryService(db.Driver, reader, flush, new SwitchboardSettings(), "node-a", "test", clock.Func);
                    AnalyticsSeriesKey key = new AnalyticsSeriesKey("default", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, "ep", null, "o1",
                        ClientHttpVersionEnum.Http11, StatusClassEnum.Success, 200, ResponseSourceEnum.Origin, null);
                    flush.Recorder.Record(key, 1000, 500, 400, 100, 0, 0, 6);
                    flush.Recorder.Record(key, 1000, 500, 400, 100, 0, 0, 2);
                    flush.Recorder.AddSlowRequest(Slow(3000), _Base);
                    Check.True(await flush.FlushAsync().ConfigureAwait(false), "flushed");

                    AnalyticsSeriesResponse series = await query.SeriesAsync(AnalyticsQuery.Parse(AnalyticsViewEnum.Series, n => n == "range" ? "hour" : n == "metric" ? "concurrency" : null)).ConfigureAwait(false);
                    Check.Equal((long?)6, series.Totals.PeakConcurrent, "total peak");
                    Check.True(series.Series.SelectMany(x => x.Points).Any(pt => pt.PeakConcurrent == 6), "point peak");

                    double uptime = 100;
                    using (AnalyticsGaugeSampler sampler = Sampler(db.Driver, "node-a", clock, () => Uptime(uptime)))
                    {
                        query.Sampler = sampler;
                        await sampler.SampleAsync().ConfigureAwait(false);
                        Check.True((await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false)).Count == 1, "sampled");
                        AnalyticsResetResponse reset = await query.ResetAsync().ConfigureAwait(false);
                        Check.True(reset.DeletedRows > 0, "deleted");
                        Check.Equal(0, (await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false)).Count, "samples cleared");
                        Check.Equal(0, (await db.Driver.EnumerateSlowRequestsAsync(null).ConfigureAwait(false)).Objects.Count, "slow requests cleared");

                        // The sampler starts its bucket over instead of writing the cleared readings back.
                        uptime = 200;
                        clock.Now = clock.Now.AddSeconds(5);
                        await sampler.SampleAsync().ConfigureAwait(false);
                        AnalyticsSampleRow row = (await db.Driver.ReadAnalyticsSamplesAsync(Window(1)).ConfigureAwait(false)).Single();
                        Check.Equal(1L, row.SampleCount, "one sample after the reset");
                        Check.Equal(200.0, row.Sum, "only the new reading");
                    }

                    flush.Recorder.AddSlowRequest(Slow(4000), _Base);
                    await query.ResetAsync().ConfigureAwait(false);
                    await flush.FlushAsync().ConfigureAwait(false);
                    Check.Equal(0, (await db.Driver.EnumerateSlowRequestsAsync(null).ConfigureAwait(false)).Objects.Count, "unwritten slow requests discarded");
                }),

                DbCase(s, "PeakConcurrentStored", "Peak concurrency is stored with the rollup and survives the read-back merge", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsFlushService flush = Flusher(db.Driver, "node-a", clock);
                    AnalyticsSeriesKey key = new AnalyticsSeriesKey("default", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, "ep", null, "o1",
                        ClientHttpVersionEnum.Http11, StatusClassEnum.Success, 200, ResponseSourceEnum.Origin, null);
                    flush.Recorder.Record(key, 1000, 500, 400, 100, 0, 0, 9);
                    await flush.FlushAsync().ConfigureAwait(false);
                    clock.Now = clock.Now.AddSeconds(15);
                    flush.Recorder.Record(key, 1000, 500, 400, 100, 0, 0, 4);
                    await flush.FlushAsync().ConfigureAwait(false);
                    foreach (int tier in AnalyticsTiers.Minutes)
                    {
                        AnalyticsStoredBucket bucket = (await db.Driver.ReadAnalyticsBucketsAsync(new AnalyticsBucketQuery { BucketMinutes = tier, FromUtc = _Base.AddDays(-1), ToUtc = _Base.AddDays(1) }).ConfigureAwait(false)).Single();
                        Check.Equal(9L, bucket.Rollups.Series[key].PeakConcurrent, "peak, tier " + tier);
                        Check.Equal(2L, bucket.Rollups.Series[key].Count, "count, tier " + tier);
                    }
                }),

                V6IntKit.Case(s, "GatewaySlowRequestRoute", "A slow request through the gateway is listed by GET /analytics/slow-requests and POST /analytics/slow-requests/enumerate", 1, null, async h =>
                {
                    h.Origins[0].ArtificialDelayMs = 150;
                    h.Settings.Analytics.SlowRequestThresholdMs = 100;
                    h.Daemon!.AnalyticsRecorder.ApplySettings(h.Settings.Analytics);
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "slow");
                    h.Origins[0].ArtificialDelayMs = 0;
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/data").ConfigureAwait(false), "fast");
                    await Task.Delay(200).ConfigureAwait(false);
                    Check.True(await h.Daemon.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "flushed");

                    V6Response list = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/analytics/slow-requests?endpoint=test-endpoint"), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(200, list, "list");
                    using (JsonDocument doc = JsonDocument.Parse(list.Body))
                    {
                        JsonElement objects = doc.RootElement.GetProperty("Objects");
                        Check.Equal(1, objects.GetArrayLength(), "only the slow one");
                        JsonElement first = objects[0];
                        Check.Equal("/api/users", first.GetProperty("Path").GetString(), "path");
                        Check.Equal(200, first.GetProperty("StatusCode").GetInt32(), "status");
                        Check.True(first.GetProperty("TotalMs").GetDouble() >= 100, "total at least the threshold");
                        Check.True(!String.IsNullOrEmpty(first.GetProperty("ClientIp").GetString()), "client address with CaptureClients (the default)");
                        Check.Equal("o1", first.GetProperty("OriginIdentifier").GetString(), "origin");
                    }

                    V6Response enumerate = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/analytics/slow-requests/enumerate"), HttpMethod.Post, null, "{\"StatusClass\":\"ServerError\"}", "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(200, enumerate, "enumerate");
                    using (JsonDocument doc = JsonDocument.Parse(enumerate.Body))
                    {
                        Check.Equal(0, doc.RootElement.GetProperty("Objects").GetArrayLength(), "filtered out");
                    }

                    V6IntKit.Status(400, await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/analytics/slow-requests?protocol=Smtp"), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false), "bad protocol");
                    V6IntKit.Status(401, await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/analytics/slow-requests"), HttpMethod.Get, null, null).ConfigureAwait(false), "no credentials");
                }, enableManagement: true)
            };
            return new TestSuiteDescriptor(s, "v7 analytics gauges and slow requests (storage and routes)", cases);
        }

        #endregion

        #region Private-Methods

        private static AnalyticsCounterKey Counter(string name)
        {
            return new AnalyticsCounterKey(name, null, null, null, null);
        }

        private static AnalyticsSampleRow Row(string instance, string gauge, DateTime start, string? listener, params double[] values)
        {
            AnalyticsSampleRow row = new AnalyticsSampleRow
            {
                BucketMinutes = 1,
                BucketStartUtc = start,
                InstanceId = instance,
                Scope = GaugeScopeEnum.Instance,
                Gauge = gauge,
                Listener = listener,
                Protocol = listener != null ? "Http11" : null
            };
            foreach (double v in values) row.Add(v);
            return row;
        }

        private static AnalyticsSampleRow Shared(string instance, string gauge, DateTime start, string origin, params double[] values)
        {
            AnalyticsSampleRow row = new AnalyticsSampleRow
            {
                BucketMinutes = 1,
                BucketStartUtc = start,
                InstanceId = instance,
                Scope = GaugeScopeEnum.Shared,
                Gauge = gauge,
                Origin = origin
            };
            foreach (double v in values) row.Add(v);
            return row;
        }

        private static SlowRequest Slow(double totalMs)
        {
            return new SlowRequest
            {
                InstanceId = "node-a",
                CreatedUtc = _Base,
                ListenerId = "default",
                Protocol = AnalyticsProtocolEnum.Http11,
                ClientHttpVersion = ClientHttpVersionEnum.Http11,
                EndpointIdentifier = "ep",
                OriginIdentifier = "o1",
                OriginProtocol = ClientHttpVersionEnum.Http11,
                HttpMethod = "GET",
                Path = "/slow/" + totalMs,
                StatusCode = 200,
                StatusClass = StatusClassEnum.Success,
                Source = ResponseSourceEnum.Origin,
                TtfbMs = totalMs / 2,
                OriginMs = totalMs / 2,
                TotalMs = totalMs,
                BytesIn = 0,
                BytesOut = 100,
                RequestId = Guid.NewGuid()
            };
        }

        private static List<AnalyticsGaugeReading> Uptime(double value)
        {
            return new List<AnalyticsGaugeReading> { new AnalyticsGaugeReading(AnalyticsGaugeNames.InstanceUptimeSeconds, value) };
        }

        private static List<AnalyticsGaugeReading> Mixed(double open, double healthy)
        {
            return new List<AnalyticsGaugeReading>
            {
                new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsOpen, open, listener: "default", protocol: "Http11"),
                new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginHealthy, healthy, origin: "o1")
            };
        }

        private static AnalyticsSampleQuery Window(int tier, int days = 1)
        {
            return new AnalyticsSampleQuery { BucketMinutes = tier, FromUtc = _Base.AddDays(-days), ToUtc = _Base.AddDays(1) };
        }

        private static AnalyticsGaugeSampler Sampler(IDatabaseDriver driver, string instanceId, Clock clock, Func<List<AnalyticsGaugeReading>> collect)
        {
            return new AnalyticsGaugeSampler(new SwitchboardSettings(), driver, instanceId, collect, null, clock.Func);
        }

        private static AnalyticsFlushService Flusher(IDatabaseDriver driver, string instanceId, Clock clock)
        {
            return new AnalyticsFlushService(new SwitchboardSettings(), new AnalyticsRecorder(new AnalyticsSettings()), driver, instanceId, "test", null, clock.Func);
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

        #endregion
    }
}
