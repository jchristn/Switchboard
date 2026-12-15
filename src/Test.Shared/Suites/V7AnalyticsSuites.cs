#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 analytics foundations (../../../archive/V7_ANALYTICS_PLAN.md F1, F2, F7, and the F9.4 count check): the series key, the latency
    /// and size histograms and their codec, the recorder (concurrency, zero allocation, the off switch, overflow into
    /// <c>(other)</c>), the tiers, the flush into all four tiers on the selected database provider, restart in the middle
    /// of a bucket, retention, two instances on one database, and the gateway and TCP record points against the
    /// request and connection metrics.
    /// </summary>
    public static class V7AnalyticsSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (no network, no database).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites (database on the selected provider, and real sockets).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { StorageSuite(), RecordPointSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Analytics";
        private const string StorageSuiteId = "V7Int_AnalyticsStorage";
        private const string RecordSuiteId = "V7Int_AnalyticsRecordPoints";

        private static readonly DateTime _Base = new DateTime(2026, 6, 1, 13, 47, 20, DateTimeKind.Utc);

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "HistogramAccuracy", "Latency percentiles are within 3.2% of the exact percentiles over 100,000 values", () =>
                {
                    Random random = new Random(7);
                    AnalyticsHistogram h = new AnalyticsHistogram();
                    List<long> values = new List<long>();
                    for (int i = 0; i < 100000; i++)
                    {
                        long v = (long)Math.Exp(random.NextDouble() * 16);
                        values.Add(v);
                        h.Record(v);
                    }
                    values.Sort();
                    foreach (double p in new double[] { 50, 90, 95, 99, 99.9 })
                    {
                        long exact = values[(int)Math.Ceiling(p / 100.0 * values.Count) - 1];
                        double estimate = h.GetPercentile(p);
                        double error = exact == 0 ? estimate : Math.Abs(estimate - exact) / exact;
                        Check.True(exact < 16 ? Math.Abs(estimate - exact) <= 1 : error <= 0.032, "p" + p + ": exact " + exact + ", estimate " + estimate);
                    }
                    Check.Equal(values.Sum(), h.Sum, "sum is exact");
                    Check.Equal(values.Max(), h.Max, "max is exact");
                }),

                PolicyTestKit.Case(s, "SizeHistogramBuckets", "Size buckets are powers of two from 0 to 2^40", () =>
                {
                    Check.Equal(0, AnalyticsSizeHistogram.GetBucketIndex(0), "0");
                    Check.Equal(1, AnalyticsSizeHistogram.GetBucketIndex(1), "1");
                    Check.Equal(2, AnalyticsSizeHistogram.GetBucketIndex(2), "2");
                    Check.Equal(2, AnalyticsSizeHistogram.GetBucketIndex(3), "3");
                    Check.Equal(11, AnalyticsSizeHistogram.GetBucketIndex(1024), "1024");
                    Check.Equal(41, AnalyticsSizeHistogram.GetBucketIndex(1L << 45), "past 2^40");
                }),

                PolicyTestKit.Case(s, "MergeExact", "Merging two histograms equals one histogram of every value; the codec round-trips and refuses trailing bytes", () =>
                {
                    Random random = new Random(11);
                    AnalyticsHistogram a = new AnalyticsHistogram();
                    AnalyticsHistogram b = new AnalyticsHistogram();
                    AnalyticsHistogram all = new AnalyticsHistogram();
                    for (int i = 0; i < 20000; i++)
                    {
                        long v = random.Next(0, 5000000);
                        (i % 2 == 0 ? a : b).Record(v);
                        all.Record(v);
                    }
                    a.Merge(b);
                    Check.True(a.ContentEquals(all), "merged equals combined");
                    Check.Equal(all.GetPercentile(99), a.GetPercentile(99), "p99 equal");

                    byte[] encoded = AnalyticsHistogramCodec.Encode(all);
                    Check.True(AnalyticsHistogramCodec.DecodeHistogram(encoded).ContentEquals(all), "round trip");
                    Check.True(encoded.Length < AnalyticsHistogram.Buckets * 4, "sparse encoding is compact (" + encoded.Length + " bytes)");
                    byte[] trailing = encoded.Concat(new byte[] { 0 }).ToArray();
                    Check.False(AnalyticsHistogramCodec.TryDecodeHistogram(trailing, out _), "trailing byte refused");
                    Check.False(AnalyticsHistogramCodec.TryDecodeSizeHistogram(encoded, out _), "kind byte checked");
                }),

                PolicyTestKit.Case(s, "SeriesKey", "Series keys compare by value, fold into (other), and keep null dimensions null", () =>
                {
                    AnalyticsSeriesKey a = HttpKey("ep", "o1", 200);
                    AnalyticsSeriesKey b = HttpKey(new string(new char[] { 'e', 'p' }), "o1", 200);
                    Check.True(a.Equals(b) && a.GetHashCode() == b.GetHashCode(), "equal by value");
                    Check.False(a.Equals(HttpKey("ep", "o1", 201)), "status code is in the key");
                    AnalyticsSeriesKey folded = a.Fold();
                    Check.Equal("(other)", folded.Endpoint, "endpoint folded");
                    Check.Equal("(other)", folded.Origin, "origin folded");
                    Check.True(folded.TcpEndpoint == null, "TCP endpoint stays null");
                    Check.Equal(StatusClassEnum.ClientError, AnalyticsClassifier.StatusClass(404), "404");
                    Check.Equal(StatusClassEnum.Success, AnalyticsClassifier.StatusClass(304), "304");
                    Check.Equal(StatusClassEnum.ServerError, AnalyticsClassifier.StatusClass(502), "502");
                    Check.Equal(ClientHttpVersionEnum.Http2, AnalyticsClassifier.ClientVersion("HTTP/2"), "HTTP/2");
                    Check.Equal(ClientHttpVersionEnum.Http11, AnalyticsClassifier.ClientVersion("HTTP/1.0"), "HTTP/1.0 counts as 1.1");
                    Check.True(AnalyticsClassifier.IsGrpc("application/grpc+proto") && !AnalyticsClassifier.IsGrpc("application/grpcx"), "gRPC content types");
                }),

                PolicyTestKit.Case(s, "SourceAndCloseReasons", "Policy labels map to response sources; close reasons map to status classes and outcomes", () =>
                {
                    Check.Equal(ResponseSourceEnum.NoRoute, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.HostMismatch), "host mismatch");
                    Check.Equal(ResponseSourceEnum.RateLimited, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.OriginCapacity), "origin capacity");
                    Check.Equal(ResponseSourceEnum.Blocked, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.Http10Blocked), "http/1.0");
                    Check.Equal(ResponseSourceEnum.AuthFailed, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.Auth), "auth");
                    Check.Equal(ResponseSourceEnum.NoOrigin, AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.PinnedUnavailable), "pinned");
                    Check.Equal(StatusClassEnum.Success, TcpCloseReasons.ToStatusClass(TcpCloseReasonEnum.ShutDown), "shutdown");
                    Check.Equal(StatusClassEnum.ClientError, TcpCloseReasons.ToStatusClass(TcpCloseReasonEnum.RejectedLimit), "rejected limit");
                    Check.Equal(StatusClassEnum.ServerError, TcpCloseReasons.ToStatusClass(TcpCloseReasonEnum.DnsError), "dns");
                    Check.Equal(TcpOutcomeEnum.DialFailure, TcpCloseReasons.ToOutcome(TcpCloseReasonEnum.NoHealthyOrigin), "outcome");
                    Check.Equal(TcpOutcomeEnum.Clean, TcpCloseReasons.ToOutcome(TcpCloseReasonEnum.OriginFin), "clean");
                }),

                PolicyTestKit.Case(s, "TierAlignment", "Buckets align to UTC multiples of 1, 15, 60, and 360 minutes", () =>
                {
                    Check.Equal(new DateTime(2026, 6, 1, 13, 47, 0, DateTimeKind.Utc), AnalyticsTiers.Floor(_Base, 1), "minute");
                    Check.Equal(new DateTime(2026, 6, 1, 13, 45, 0, DateTimeKind.Utc), AnalyticsTiers.Floor(_Base, 15), "quarter hour");
                    Check.Equal(new DateTime(2026, 6, 1, 13, 0, 0, DateTimeKind.Utc), AnalyticsTiers.Floor(_Base, 60), "hour");
                    Check.Equal(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc), AnalyticsTiers.Floor(_Base, 360), "six hours");
                    Check.Equal(new DateTime(2026, 6, 1, 18, 0, 0, DateTimeKind.Utc), AnalyticsTiers.Ceiling(_Base, 360), "ceiling");
                    DateTime boundary = new DateTime(2026, 6, 1, 18, 0, 0, DateTimeKind.Utc);
                    Check.Equal(boundary, AnalyticsTiers.Ceiling(boundary, 360), "a boundary is its own ceiling");
                    AnalyticsSettings settings = new AnalyticsSettings();
                    Check.Equal(1, AnalyticsReader.ChooseBucketMinutes(_Base.AddHours(-1), _Base, settings, _Base), "an hour uses minutes");
                    Check.Equal(15, AnalyticsReader.ChooseBucketMinutes(_Base.AddDays(-1), _Base, settings, _Base), "a day uses quarter hours");
                    Check.Equal(60, AnalyticsReader.ChooseBucketMinutes(_Base.AddDays(-7), _Base, settings, _Base), "a week uses hours");
                    Check.Equal(360, AnalyticsReader.ChooseBucketMinutes(_Base.AddDays(-30), _Base, settings, _Base), "a month uses six hours");
                    Check.Equal(15, AnalyticsReader.ChooseBucketMinutes(_Base.AddDays(-2), _Base.AddDays(-2).AddHours(1), settings, _Base), "past minute retention raises the tier");
                }),

                PolicyTestKit.Case(s, "SettingsClamp", "Analytics settings clamp into range, validate InstanceId, and resolve stripes and the default instance", () =>
                {
                    AnalyticsSettings a = new AnalyticsSettings { FlushIntervalSeconds = 1, MaxSeries = 5, RecorderStripes = 5, SixHourRetentionDays = 100000, LargeBodyThresholdBytes = 1 };
                    Check.Equal(5, a.FlushIntervalSeconds, "flush clamped");
                    Check.Equal(100, a.MaxSeries, "max series clamped");
                    Check.Equal(8, a.ResolveStripes(), "5 stripes round up to 8");
                    Check.Equal(3650, a.SixHourRetentionDays, "retention clamped");
                    Check.Equal(1048576L, a.LargeBodyThresholdBytes, "large body clamped");
                    a.InstanceId = "bad id!";
                    Check.True(a.InstanceId == null, "invalid id falls back");
                    a.InstanceId = "node-1.a:9000";
                    Check.Equal("node-1.a:9000", a.ResolveInstanceId(1), "explicit id");
                    a.InstanceId = null;
                    string resolved = a.ResolveInstanceId(9000);
                    Check.True(resolved.EndsWith(":9000", StringComparison.Ordinal) && AnalyticsSettings.IsValidInstanceId(resolved), "default " + resolved);
                    a.ExcludePaths = Enumerable.Range(0, 100).Select(i => "/p" + i).ToList();
                    Check.Equal(64, a.ExcludePaths.Count, "at most 64 globs");
                }),

                PolicyTestKit.Case(s, "RecorderConcurrency", "8 threads recording 20,000 records each are all counted, with exact sums", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings { RecorderStripes = 4 });
                    AnalyticsSeriesKey key = HttpKey("ep", "o1", 200);
                    Thread[] threads = new Thread[8];
                    for (int t = 0; t < threads.Length; t++)
                    {
                        threads[t] = new Thread(() =>
                        {
                            for (int i = 0; i < 20000; i++) recorder.Record(key, 1000 + i % 7, 500, 400, 100, 10, 20);
                        });
                        threads[t].Start();
                    }
                    AnalyticsRollupSet mid = recorder.Drain();
                    foreach (Thread t in threads) t.Join();
                    AnalyticsRollupSet rest = recorder.Drain();
                    mid.Merge(rest);
                    AnalyticsSeriesRollup r = mid.Series[key];
                    Check.Equal(160000L, r.Count, "count");
                    Check.Equal(160000L, r.Total.Count, "histogram count");
                    Check.Equal(1600000L, r.BytesIn, "bytes in");
                    Check.Equal(3200000L, r.BytesOut, "bytes out");
                    Check.Equal(1006L, r.Total.Max, "max");
                    Check.True(recorder.Drain().IsEmpty, "drained to empty");
                }),

                PolicyTestKit.Case(s, "ZeroAllocation", "Recording an existing series allocates nothing, and recording while off is a no-op", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsSeriesKey key = HttpKey("ep", "o1", 200);
                    AnalyticsSetupKey setup = new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, "o1", null, null, null);
                    AnalyticsCounterKey counter = new AnalyticsCounterKey(AnalyticsCounterNames.OriginConnectionsNew, null, null, null, "o1");
                    for (int i = 0; i < 1000; i++)
                    {
                        recorder.Record(key, i, i, i, 0, i, i);
                        recorder.RecordSetup(setup, i);
                        recorder.AddCounter(counter);
                    }
                    // A series allocates a stripe the first time a processor records it, so a thread moved to another
                    // processor during a round allocates one. Each stripe is allocated once, so a round that allocates nothing
                    // comes after a bounded number of rounds; anything allocated per record fails every round.
                    long before;
                    long on;
                    int rounds = 0;
                    do
                    {
                        before = GC.GetAllocatedBytesForCurrentThread();
                        for (int i = 0; i < 100000; i++)
                        {
                            AnalyticsSeriesKey k = HttpKey("ep", "o1", 200);
                            recorder.Record(k, i, i, i, 0, i, i);
                            recorder.RecordSetup(setup, i);
                            recorder.AddCounter(counter);
                        }
                        on = GC.GetAllocatedBytesForCurrentThread() - before;
                        rounds++;
                    }
                    while (on != 0 && rounds <= 2 * recorder.Stripes);
                    Check.Equal(0L, on, "bytes allocated by 100,000 records");

                    recorder.Enabled = false;
                    AnalyticsRollupSet drained = recorder.Drain();
                    before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 100000; i++) recorder.Record(HttpKey("other", "o2", 500), i, i, i, 0, i, i);
                    Check.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes allocated while off");
                    Check.True(recorder.Drain().IsEmpty, "nothing recorded while off");
                    Check.Equal(1000L + 100000L * rounds, drained.Series[key].Count, "every record before");
                }),

                PolicyTestKit.Case(s, "Overflow", "Past MaxSeries new series fold into (other) and are counted", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings { MaxSeries = 100 });
                    for (int i = 0; i < 150; i++) recorder.Record(HttpKey("ep" + i, "o1", 200), 10, 10, 5, 5, 0, 0);
                    for (int i = 0; i < 150; i++) recorder.Record(HttpKey("ep" + i, "o1", 200), 10, 10, 5, 5, 0, 0);
                    Check.Equal(101, recorder.SeriesCount, "100 series plus (other)");
                    Check.Equal(50L, recorder.OverflowedSeries, "50 series folded");
                    AnalyticsRollupSet set = recorder.Drain();
                    AnalyticsSeriesRollup other = set.Series.Values.Single(r => r.Key.Endpoint == "(other)");
                    Check.Equal(100L, other.Count, "folded records kept");
                    Check.Equal(300L, set.RecordCount, "no record lost");
                }),

                PolicyTestKit.Case(s, "SharedSampler", "The live instance with the lowest identifier samples shared gauges", () =>
                {
                    List<AnalyticsInstanceInfo> list = new List<AnalyticsInstanceInfo>
                    {
                        new AnalyticsInstanceInfo { InstanceId = "b", LastFlushUtc = _Base, FlushIntervalSeconds = 15 },
                        new AnalyticsInstanceInfo { InstanceId = "a", LastFlushUtc = _Base.AddSeconds(-31), FlushIntervalSeconds = 15 },
                        new AnalyticsInstanceInfo { InstanceId = "c", LastFlushUtc = _Base.AddSeconds(-10), FlushIntervalSeconds = 15 }
                    };
                    Check.Equal("b", AnalyticsReader.SharedSampler(list, _Base), "a is dead, b is lowest alive");
                    Check.True(AnalyticsReader.SharedSampler(list, _Base.AddHours(1)) == null, "none alive");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 analytics recorder, histograms, and tiers (unit)", cases: cases);
        }

        #endregion

        #region Storage

        private static TestSuiteDescriptor StorageSuite()
        {
            string s = StorageSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                DbCase(s, "FlushAllTiers", "A flush writes the minute into all four tiers at aligned bucket starts, with setups, counters, and dimensions", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService flush = Flusher(db.Driver, recorder, "node-a", clock);
                    for (int i = 0; i < 3; i++) recorder.Record(HttpKey("ep", "o1", 200), 2000, 1000, 800, 200, 100, 300);
                    recorder.Record(HttpKey("ep", "(none)", 502, ResponseSourceEnum.NoOrigin), 50, 50, -1, -1, 0, 0);
                    recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, "o1", null, null, null), 750);
                    recorder.RecordSetupUnmeasured(new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, "o1", null, null, null));
                    recorder.AddCounter(new AnalyticsCounterKey(AnalyticsCounterNames.OriginConnectionsReused, null, null, null, "o1"), 2);
                    recorder.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.GrpcStatus, "default", "ep", null, null, "14"), AnalyticsClassifier.GrpcStatusClass(14));
                    Check.True(await flush.FlushAsync().ConfigureAwait(false), "flushed");

                    foreach (int tier in AnalyticsTiers.Minutes)
                    {
                        List<AnalyticsStoredBucket> buckets = await db.Driver.ReadAnalyticsBucketsAsync(Window(tier)).ConfigureAwait(false);
                        Check.Equal(1, buckets.Count, "one bucket in tier " + tier);
                        AnalyticsStoredBucket b = buckets[0];
                        Check.Equal(AnalyticsTiers.Floor(_Base, tier), b.BucketStartUtc, "aligned start, tier " + tier);
                        Check.Equal(DateTimeKind.Utc, b.BucketStartUtc.Kind, "UTC");
                        Check.Equal("node-a", b.InstanceId, "instance");
                        Check.Equal(4L, b.Rollups.RecordCount, "records, tier " + tier);
                        AnalyticsSeriesRollup ok = b.Rollups.Series[HttpKey("ep", "o1", 200)];
                        Check.Equal(3L, ok.Origin.Count, "origin histogram");
                        Check.Equal(900L, ok.ResponseSize.Sum, "response bytes");
                        AnalyticsSeriesRollup failed = b.Rollups.Series[HttpKey("ep", "(none)", 502, ResponseSourceEnum.NoOrigin)];
                        Check.Equal(0L, failed.Origin.Count, "no origin time");
                        AnalyticsSetupRollup setup = b.Rollups.Setup.Values.Single();
                        Check.Equal(1L, setup.Histogram.Count, "setup measured");
                        Check.Equal(1L, setup.Unmeasured, "setup unmeasured");
                        Check.Equal(2L, b.Rollups.Counters.Values.Single(), "counter");
                        Check.Equal("14", b.Rollups.Dimensions.Keys.Single().Value, "gRPC status");
                        Check.Equal(1L, b.Rollups.Dimensions.Values.Single().ServerErrorCount, "gRPC status error stored, tier " + tier);
                        Check.Equal(0L, b.Rollups.Dimensions.Values.Single().SuccessCount, "no success, tier " + tier);
                    }

                    List<AnalyticsInstanceInfo> instances = await db.Driver.ReadAnalyticsInstancesAsync().ConfigureAwait(false);
                    Check.Equal("node-a", instances.Single().InstanceId, "instance listed");
                    Check.Equal(_Base, instances.Single().LastFlushUtc, "last flush");
                }),

                DbCase(s, "FlushAccumulates", "Later flushes add to the open buckets; the hour equals the sum of its minutes", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService flush = Flusher(db.Driver, recorder, "node-a", clock);
                    for (int minute = 0; minute < 5; minute++)
                    {
                        for (int i = 0; i <= minute; i++) recorder.Record(HttpKey("ep", "o1", 200), 1000 * (i + 1), 500, 400, 100, 1, 1);
                        await flush.FlushAsync().ConfigureAwait(false);
                        clock.Now = clock.Now.AddSeconds(30);
                        await flush.FlushAsync().ConfigureAwait(false);
                        clock.Now = clock.Now.AddSeconds(30);
                    }
                    List<AnalyticsStoredBucket> minutes = await db.Driver.ReadAnalyticsBucketsAsync(Window(1)).ConfigureAwait(false);
                    List<AnalyticsStoredBucket> hours = await db.Driver.ReadAnalyticsBucketsAsync(Window(60)).ConfigureAwait(false);
                    Check.Equal(5, minutes.Count, "five minute buckets");
                    Check.Equal(15L, minutes.Sum(b => b.Rollups.RecordCount), "minute total");
                    AnalyticsHistogram merged = new AnalyticsHistogram();
                    foreach (AnalyticsStoredBucket b in minutes) merged.Merge(b.Rollups.Series.Values.Single().Total);
                    List<AnalyticsStoredBucket> sixHours = await db.Driver.ReadAnalyticsBucketsAsync(Window(360)).ConfigureAwait(false);
                    Check.Equal(15L, sixHours.Single().Rollups.RecordCount, "six-hour total");
                    long hourTotal = hours.Sum(b => b.Rollups.RecordCount);
                    Check.Equal(15L, hourTotal, "hour total (13:47 to 13:51 spans one hour)");
                    Check.True(merged.ContentEquals(hours.Single().Rollups.Series.Values.Single().Total), "hour histogram is the sum of its minutes");
                }),

                DbCase(s, "RestartMidBucket", "A restarted instance reads its open buckets back: nothing dropped, nothing double counted", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsRecorder first = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService a = Flusher(db.Driver, first, "node-a", clock);
                    for (int i = 0; i < 3; i++) first.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await a.StopAsync().ConfigureAwait(false);

                    // Same minute, new process.
                    clock.Now = _Base.AddSeconds(20);
                    AnalyticsRecorder second = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService b = Flusher(db.Driver, second, "node-a", clock);
                    for (int i = 0; i < 2; i++) second.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await b.FlushAsync().ConfigureAwait(false);
                    await b.FlushAsync().ConfigureAwait(false);
                    clock.Now = _Base.AddMinutes(2);
                    second.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await b.FlushAsync().ConfigureAwait(false);

                    List<AnalyticsStoredBucket> minutes = await db.Driver.ReadAnalyticsBucketsAsync(Window(1)).ConfigureAwait(false);
                    Check.Equal(5L, minutes.First().Rollups.RecordCount, "first minute: 3 before and 2 after the restart");
                    Check.Equal(6L, minutes.Sum(m => m.Rollups.RecordCount), "every minute");
                    foreach (int tier in new int[] { 15, 60, 360 })
                    {
                        List<AnalyticsStoredBucket> coarse = await db.Driver.ReadAnalyticsBucketsAsync(Window(tier)).ConfigureAwait(false);
                        Check.Equal(6L, coarse.Single().Rollups.RecordCount, "tier " + tier);
                    }
                }),

                DbCase(s, "Retention", "The janitor deletes each tier's buckets past its retention", async db =>
                {
                    Clock clock = new Clock(_Base.AddHours(-30));
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService flush = Flusher(db.Driver, recorder, "node-a", clock);
                    recorder.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await flush.FlushAsync().ConfigureAwait(false);
                    clock.Now = _Base;
                    recorder.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                    await flush.FlushAsync().ConfigureAwait(false);

                    int deleted = await flush.PruneAsync().ConfigureAwait(false);
                    Check.True(deleted > 0, "rows deleted");
                    List<AnalyticsStoredBucket> minutes = await db.Driver.ReadAnalyticsBucketsAsync(Window(1, 2)).ConfigureAwait(false);
                    Check.Equal(1, minutes.Count, "the 30-hour-old minute is gone (26 hours)");
                    List<AnalyticsStoredBucket> hours = await db.Driver.ReadAnalyticsBucketsAsync(Window(60, 2)).ConfigureAwait(false);
                    Check.Equal(2, hours.Count, "both hours kept (35 days)");
                    DateTime? oldest = await db.Driver.ReadAnalyticsOldestBucketAsync(60).ConfigureAwait(false);
                    Check.Equal(AnalyticsTiers.Floor(_Base.AddHours(-30), 60), oldest, "oldest hour");
                }),

                DbCase(s, "TwoInstances", "Two instances on one database write their own rows; reads merge them and group by instance", async db =>
                {
                    Clock clock = new Clock(_Base);
                    IDatabaseDriver second = await db.OpenDriverAsync().ConfigureAwait(false);
                    try
                    {
                        AnalyticsRecorder ra = new AnalyticsRecorder(new AnalyticsSettings());
                        AnalyticsRecorder rb = new AnalyticsRecorder(new AnalyticsSettings());
                        AnalyticsFlushService a = Flusher(db.Driver, ra, "node-a", clock);
                        AnalyticsFlushService b = Flusher(second, rb, "node-b", clock);
                        for (int i = 0; i < 2; i++) ra.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                        for (int i = 0; i < 3; i++) rb.Record(HttpKey("ep", "o1", 200), 3000, 500, 400, 100, 1, 1);
                        rb.Record(HttpKey("ep", "o2", 503), 3000, 500, 400, 100, 1, 1);
                        await a.FlushAsync().ConfigureAwait(false);
                        await b.FlushAsync().ConfigureAwait(false);
                        await a.FlushAsync().ConfigureAwait(false);

                        AnalyticsReader reader = new AnalyticsReader(db.Driver, a, clock.Func);
                        List<AnalyticsGroupedRollup> all = await reader.ReadSeriesAsync(Window(60), AnalyticsDimensionEnum.None, null).ConfigureAwait(false);
                        Check.Equal(6L, all.Single().Rollup.Count, "merged across instances");
                        Check.Equal(6L, all.Single().Rollup.Total.Count, "merged histogram counts every request");
                        List<AnalyticsGroupedRollup> byInstance = await reader.ReadSeriesAsync(Window(60), AnalyticsDimensionEnum.Instance, null).ConfigureAwait(false);
                        Check.Equal("node-a=2,node-b=4", String.Join(",", byInstance.Select(g => g.Group + "=" + g.Rollup.Count)), "per instance");
                        List<AnalyticsGroupedRollup> byOrigin = await reader.ReadSeriesAsync(Window(1), AnalyticsDimensionEnum.Origin, k => k.StatusClass == StatusClassEnum.Success).ConfigureAwait(false);
                        Check.Equal("o1=5", String.Join(",", byOrigin.Select(g => g.Group + "=" + g.Rollup.Count)), "filtered and grouped");

                        AnalyticsBucketQuery onlyB = Window(60);
                        onlyB.Instances = new List<string> { "node-b" };
                        List<AnalyticsStoredBucket> bRows = await second.ReadAnalyticsBucketsAsync(onlyB).ConfigureAwait(false);
                        Check.Equal(4L, bRows.Single().Rollups.RecordCount, "instance filter");

                        List<AnalyticsInstanceInfo> instances = await reader.ReadInstancesAsync().ConfigureAwait(false);
                        Check.Equal("node-a,node-b", String.Join(",", instances.Select(i => i.InstanceId)), "both instances");
                        Check.True(instances.All(i => i.IsAlive(_Base.AddSeconds(10))), "both alive");
                        Check.Equal("node-a", AnalyticsReader.SharedSampler(instances, _Base.AddSeconds(10)), "lowest live instance samples shared gauges");

                        // The open bucket includes this instance's unwritten records.
                        ra.Record(HttpKey("ep", "o1", 200), 1000, 500, 400, 100, 1, 1);
                        List<AnalyticsGroupedRollup> live = await reader.ReadSeriesAsync(Window(60), AnalyticsDimensionEnum.None, null).ConfigureAwait(false);
                        Check.Equal(7L, live.Single().Rollup.Count, "unflushed record visible at once");
                    }
                    finally
                    {
                        second.Dispose();
                    }
                }),

                DbCase(s, "DimensionStatusCounts", "Dimension counts keep requests by status class in every tier, and merge across instances", async db =>
                {
                    Clock clock = new Clock(_Base);
                    IDatabaseDriver second = await db.OpenDriverAsync().ConfigureAwait(false);
                    try
                    {
                        AnalyticsRecorder ra = new AnalyticsRecorder(new AnalyticsSettings());
                        AnalyticsRecorder rb = new AnalyticsRecorder(new AnalyticsSettings());
                        AnalyticsFlushService a = Flusher(db.Driver, ra, "node-a", clock);
                        AnalyticsFlushService b = Flusher(second, rb, "node-b", clock);
                        for (int i = 0; i < 3; i++) ra.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.Success);
                        ra.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.ServerError);
                        for (int i = 0; i < 2; i++) rb.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.ClientError);
                        ra.AddDimension(new AnalyticsCounterKey(AnalyticsDimensionKinds.GrpcStatus, "default", "ep", null, null, "5"), StatusClassEnum.ClientError);
                        await a.FlushAsync().ConfigureAwait(false);
                        clock.Now = _Base.AddMinutes(1);
                        ra.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.Success);
                        await a.FlushAsync().ConfigureAwait(false);
                        await b.FlushAsync().ConfigureAwait(false);

                        foreach (int tier in AnalyticsTiers.Minutes)
                        {
                            AnalyticsRollupSet merged = new AnalyticsRollupSet();
                            foreach (AnalyticsStoredBucket bucket in await db.Driver.ReadAnalyticsBucketsAsync(Window(tier)).ConfigureAwait(false)) merged.Merge(bucket.Rollups);
                            AnalyticsDimensionCount host = merged.Dimensions.Single(k => k.Key.Name == AnalyticsDimensionKinds.Host).Value;
                            Check.Equal(7L, host.Count, "host count, tier " + tier);
                            Check.Equal(4L, host.SuccessCount, "host successes, tier " + tier);
                            Check.Equal(2L, host.ClientErrorCount, "host client errors from node-b, tier " + tier);
                            Check.Equal(1L, host.ServerErrorCount, "host server errors, tier " + tier);
                            AnalyticsDimensionCount grpc = merged.Dimensions.Single(k => k.Key.Name == AnalyticsDimensionKinds.GrpcStatus).Value;
                            Check.Equal(1L, grpc.ClientErrorCount, "gRPC NOT_FOUND, tier " + tier);
                        }
                    }
                    finally
                    {
                        second.Dispose();
                    }
                }),

                DbCase(s, "DimensionStatusMigration", "A dimension table without the status columns gains them once; its rows keep their totals with zero by status", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    AnalyticsFlushService flush = Flusher(db.Driver, recorder, "node-a", clock);
                    for (int i = 0; i < 4; i++) recorder.AddSketch(AnalyticsDimensionKinds.Host, "default", "ep", "api.example", StatusClassEnum.ServerError);
                    await flush.FlushAsync().ConfigureAwait(false);
                    string[] columns = new string[] { "success_count", "client_error_count", "server_error_count" };
                    foreach (string column in columns) await db.ExecuteRawAsync("ALTER TABLE analytics_dimension_counts DROP COLUMN " + column).ConfigureAwait(false);
                    TestDatabaseLease.ClearPools();
                    Check.Equal(0L, await db.Lease.CountColumnsAsync("analytics_dimension_counts", columns).ConfigureAwait(false), "columns removed");

                    IDatabaseDriver second = db.Lease.CreateDriver();
                    try
                    {
                        await second.OpenAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        Check.Equal(3L, await db.Lease.CountColumnsAsync("analytics_dimension_counts", columns).ConfigureAwait(false), "columns added once");
                        AnalyticsDimensionCount old = (await second.ReadAnalyticsBucketsAsync(Window(1)).ConfigureAwait(false)).Single().Rollups.Dimensions.Values.Single();
                        Check.Equal(4L, old.Count, "total kept");
                        Check.Equal(0L, old.SuccessCount + old.ClientErrorCount + old.ServerErrorCount, "zero by status");
                    }
                    finally
                    {
                        second.Dispose();
                        TestDatabaseLease.ClearPools();
                    }
                }),

                DbCase(s, "SelfTelemetry", "Instruments about analytics itself: series, overflow, stored and recorder bytes, flushes with duration, sampler runs, slow requests dropped (F9.2)", async db =>
                {
                    Clock clock = new Clock(_Base);
                    AnalyticsSettings settings = new AnalyticsSettings { MaxSeries = 100, SlowRequestMaxPerMinute = 1 };
                    AnalyticsRecorder recorder = new AnalyticsRecorder(settings);
                    AnalyticsFlushService flush = Flusher(db.Driver, recorder, "node-a", clock);
                    // The meter is process-wide, and the gateways other suites share keep flushing on their own timers.
                    using (CounterCollector metrics = new CounterCollector(ownFlowOnly: true))
                    {
                        AnalyticsTelemetry.SetSource(flush);
                        try
                        {
                            for (int i = 0; i < 102; i++) recorder.Record(HttpKey("ep" + i, "o1", 200), 2000, 1000, 800, 200, 100, 300);
                            for (int i = 0; i < 3; i++) recorder.AddSlowRequest(new SlowRequest { CreatedUtc = _Base, InstanceId = "node-a", TotalMs = 5000 }, _Base);
                            Check.True(await flush.FlushAsync().ConfigureAwait(false), "flushed");
                            Check.Equal(1.0, metrics.Sum("switchboard_analytics_flushes_total", "outcome", AnalyticsTelemetry.Outcome.Success), "one successful flush");
                            Check.Equal(0.0, metrics.Sum("switchboard_analytics_flushes_total", "outcome", AnalyticsTelemetry.Outcome.Failure), "no failed flush");
                            Check.Equal(1.0, metrics.Count("switchboard_analytics_flush_duration_seconds"), "one flush duration");

                            AnalyticsGaugeSampler sampler = new AnalyticsGaugeSampler(new SwitchboardSettings(), db.Driver, "node-a", () => new List<AnalyticsGaugeReading>(), null, clock.Func);
                            Check.True(await sampler.SampleAsync().ConfigureAwait(false), "sampled");
                            Check.Equal(1.0, metrics.Sum("switchboard_analytics_sampler_runs_total", "outcome", AnalyticsTelemetry.Outcome.Success), "one sampler run");

                            Check.True(flush.StoredBytes == null, "not measured before a prune");
                            await flush.PruneAsync().ConfigureAwait(false);
                            if (TestDatabaseProvider.IsPostgres) Check.True(flush.StoredBytes > 0, "PostgreSQL reports stored bytes");
                            else Check.True(flush.StoredBytes == null || flush.StoredBytes > 0, "SQLite reports stored bytes when dbstat is available");

                            metrics.Observe();
                            Check.Equal((double)recorder.SeriesCount, metrics.Sum("switchboard_analytics_series"), "series gauge");
                            Check.True(recorder.SeriesCount <= 101, "series capped near MaxSeries");
                            Check.True(metrics.Sum("switchboard_analytics_overflow_total") >= 1, "overflow counted");
                            Check.Equal((double)recorder.OverflowedSeries, metrics.Sum("switchboard_analytics_overflow_total"), "overflow equals the recorder's count");
                            Check.True(metrics.Sum("switchboard_analytics_recorder_bytes") > 0, "recorder bytes");
                            Check.Equal(2.0, metrics.Sum("switchboard_analytics_slow_requests_dropped_total"), "two slow requests over the per-minute cap");
                            Check.Equal((double)(flush.StoredBytes ?? 0), metrics.Sum("switchboard_analytics_stored_bytes"), "stored bytes gauge");
                        }
                        finally
                        {
                            AnalyticsTelemetry.ClearSource(flush);
                        }
                        metrics.Observe();
                        Check.Equal((double)recorder.SeriesCount, metrics.Sum("switchboard_analytics_series"), "nothing reported once the source is cleared");
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 analytics storage, tiers, retention, and instances (" + TestDatabaseProvider.Name + ")", cases: cases);
        }

        #endregion

        #region Record-Points

        private static TestSuiteDescriptor RecordPointSuite()
        {
            string s = RecordSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "GatewayCountsMatchMetrics", "Gateway records match switchboard_requests_total, with sources, origins, setups, and connection counters", 1, null, async h =>
                {
                    using (CounterCollector metrics = new CounterCollector())
                    {
                        for (int i = 0; i < 5; i++) V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                        for (int i = 0; i < 2; i++) V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/no/such/route").ConfigureAwait(false), "no route");
                        await Task.Delay(200).ConfigureAwait(false);

                        AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                        long requests = (long)metrics.Sum("switchboard_requests_total");
                        Check.Equal(7L, requests, "metric");
                        Check.Equal(requests, set.RecordCount, "analytics count equals switchboard_requests_total");

                        AnalyticsSeriesRollup proxied = set.Series.Values.Single(r => r.Key.Source == ResponseSourceEnum.Origin);
                        Check.Equal(5L, proxied.Count, "proxied count");
                        Check.Equal("test-endpoint", proxied.Key.Endpoint, "endpoint");
                        Check.Equal("o1", proxied.Key.Origin, "origin");
                        Check.Equal(ClientHttpVersionEnum.Http11, proxied.Key.OriginProtocol, "origin protocol");
                        Check.Equal(AnalyticsProtocolEnum.Http11, proxied.Key.Protocol, "protocol");
                        Check.Equal(5L, proxied.Origin.Count, "origin times");
                        Check.Equal(5L, proxied.Overhead.Count, "overhead");
                        Check.True(proxied.ResponseSize.Sum > 0, "response bytes");
                        AnalyticsSeriesRollup noRoute = set.Series.Values.Single(r => r.Key.Source == ResponseSourceEnum.NoRoute);
                        Check.Equal(2L, noRoute.Count, "no route");
                        Check.Equal("(none)", noRoute.Key.Endpoint, "no endpoint");
                        Check.Equal("(none)", noRoute.Key.Origin, "no origin");

                        Check.True(set.Setup.Keys.Any(k => k.Kind == LatencyKindEnum.OriginConnect && k.Origin == "o1"), "origin connect setup");
                        Check.True(set.Setup.Keys.Any(k => k.Kind == LatencyKindEnum.OriginDns), "origin DNS setup");
                        Check.Equal(5L, set.Setup.Where(kvp => kvp.Key.Kind == LatencyKindEnum.OriginPoolWait).Sum(kvp => kvp.Value.Histogram.Count), "pool wait per request");
                        long newConnections = set.Counters.Where(kvp => kvp.Key.Name == AnalyticsCounterNames.OriginConnectionsNew).Sum(kvp => kvp.Value);
                        long reused = set.Counters.Where(kvp => kvp.Key.Name == AnalyticsCounterNames.OriginConnectionsReused).Sum(kvp => kvp.Value);
                        Check.Equal(5L, newConnections + reused, "every request opened or reused a connection");
                        Check.True(newConnections >= 1, "at least one new connection");

                        Check.True(await h.Daemon.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "flushed through the daemon");
                        AnalyticsBucketQuery q = new AnalyticsBucketQuery { BucketMinutes = 60, FromUtc = DateTime.UtcNow.AddHours(-2), ToUtc = DateTime.UtcNow.AddHours(1) };
                        List<AnalyticsGroupedRollup> bySource = await h.Daemon.AnalyticsReader.ReadSeriesAsync(q, AnalyticsDimensionEnum.Source, null).ConfigureAwait(false);
                        Check.Equal(7L, bySource.Sum(g => g.Rollup.Count), "stored");
                    }
                }),

                V6IntKit.Case(s, "ExcludePathsAndOff", "ExcludePaths and Enable false keep requests out of analytics", 1, null, async h =>
                {
                    h.Settings.Analytics.ExcludePaths = new List<string> { "/api/use*" };
                    h.Daemon!.AnalyticsRecorder.ApplySettings(h.Settings.Analytics);
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "excluded");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/data").ConfigureAwait(false), "recorded");
                    // A request is recorded just after its response is sent, so wait for the record before turning analytics off.
                    Check.True(await V6IntKit.WaitUntilAsync(() => h.Daemon.AnalyticsFlush.SnapshotUnflushed().RecordCount == 1, 10000).ConfigureAwait(false), "the recorded request arrives");
                    h.Settings.Analytics.Enable = false;
                    h.Daemon.AnalyticsRecorder.ApplySettings(h.Settings.Analytics);
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/data").ConfigureAwait(false), "off");
                    await Task.Delay(500).ConfigureAwait(false);
                    Check.Equal(1L, h.Daemon.AnalyticsFlush.SnapshotUnflushed().RecordCount, "one record");
                }),

                PolicyTestKit.AsyncCase(s, "StreamCountsMatchMetrics", "Server-sent event streams and WebSocket tunnels match switchboard_requests_total, one record each, by protocol (F9.4)", async () =>
                {
                    using (CounterCollector metrics = new CounterCollector())
                    using (V6WebSocketOriginHost wsOrigin = new V6WebSocketOriginHost("ws-a"))
                    {
                        wsOrigin.Start();
                        ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                        {
                            settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(wsOrigin));
                            settings.Endpoints.Add(V6WebSocketIntegrationSuites.BuildEndpoint("ws-ep", new List<V6WebSocketOriginHost> { wsOrigin }));
                        });
                        try
                        {
                            await h.StartAsync().ConfigureAwait(false);
                            for (int i = 0; i < 2; i++)
                            {
                                V6Response sse = await V6IntKit.GetAsync(h, "/events").ConfigureAwait(false);
                                V6IntKit.Status(200, sse, "event stream");
                                Check.True(sse.Body.Contains("Connection closing"), "whole stream relayed");
                            }

                            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                            using (ClientWebSocket ws = new ClientWebSocket())
                            {
                                await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + h.ProxyPort + "/ws/echo"), cts.Token).ConfigureAwait(false);
                                byte[] hello = Encoding.UTF8.GetBytes("hello");
                                await ws.SendAsync(new ArraySegment<byte>(hello), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
                                byte[] buffer = new byte[64];
                                WebSocketReceiveResult echoed = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token).ConfigureAwait(false);
                                Check.Equal(hello.Length, echoed.Count, "echo");
                                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
                            }

                            Check.True(await V6IntKit.WaitUntilAsync(() =>
                                h.Daemon!.AnalyticsFlush.SnapshotUnflushed().RecordCount == 3 && (long)metrics.Sum("switchboard_requests_total") == 3, 10000).ConfigureAwait(false),
                                "three records and three counted requests");
                            AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                            Check.Equal((long)metrics.Sum("switchboard_requests_total"), set.RecordCount, "analytics count equals switchboard_requests_total");
                            Check.Equal(2L, set.Series.Values.Where(r => r.Key.Protocol == AnalyticsProtocolEnum.Sse).Sum(r => r.Count), "two event streams");
                            Check.Equal(1L, set.Series.Values.Where(r => r.Key.Protocol == AnalyticsProtocolEnum.WebSocket).Sum(r => r.Count), "one tunnel");
                        }
                        finally
                        {
                            h.Dispose();
                        }
                    }
                }),

                PolicyTestKit.AsyncCase(s, "TcpCountsMatchMetrics", "TCP records match switchboard_tcp_connections_total, one per connection, with the origin connect setup", async () =>
                {
                    using (CounterCollector metrics = new CounterCollector())
                    using (TcpProxyHarness h = new TcpProxyHarness(1))
                    {
                        h.Start();
                        for (int i = 0; i < 3; i++)
                        {
                            using (Socket socket = await h.ConnectAsync().ConfigureAwait(false))
                            {
                                byte[] payload = Encoding.ASCII.GetBytes("hello " + i);
                                await socket.SendAsync(payload, SocketFlags.None).ConfigureAwait(false);
                                byte[] buffer = new byte[64];
                                int read = await socket.ReceiveAsync(buffer, SocketFlags.None).ConfigureAwait(false);
                                Check.Equal(payload.Length, read, "echo");
                                socket.Shutdown(SocketShutdown.Send);
                                while (await socket.ReceiveAsync(buffer, SocketFlags.None).ConfigureAwait(false) > 0) { }
                            }
                        }
                        Check.True(await V6IntKit.WaitUntilAsync(() => h.Daemon.AnalyticsFlush.SnapshotUnflushed().RecordCount == 3, 5000).ConfigureAwait(false), "three records");

                        AnalyticsRollupSet set = h.Daemon.AnalyticsFlush.SnapshotUnflushed();
                        // Each connection is counted once in switchboard_tcp_connections_total, and once in analytics.
                        Check.Equal(3L, (long)metrics.Sum("switchboard_tcp_connections_total", "outcome", TcpTelemetry.Outcome.Relayed), "three relayed");
                        Check.Equal((long)metrics.Sum("switchboard_tcp_connections_total"), set.RecordCount, "analytics count equals switchboard_tcp_connections_total");
                        AnalyticsSeriesRollup r = set.Series.Values.Single();
                        Check.Equal(AnalyticsProtocolEnum.Tcp, r.Key.Protocol, "protocol");
                        Check.Equal(TcpProxyHarness.EndpointId, r.Key.TcpEndpoint, "TCP endpoint");
                        Check.True(r.Key.Endpoint == null && r.Key.ClientHttpVersion == null && r.Key.Source == null, "HTTP dimensions do not apply");
                        Check.Equal((TcpCloseReasonEnum?)TcpCloseReasonEnum.ClientFin, r.Key.CloseReason, "client closed first");
                        Check.Equal(StatusClassEnum.Success, r.Key.StatusClass, "success");
                        Check.Equal(3L * 7, r.BytesIn, "bytes client to origin");
                        Check.Equal(3L * 7, r.BytesOut, "bytes origin to client");
                        Check.Equal(3L, set.Setup.Single(kvp => kvp.Key.Kind == LatencyKindEnum.TcpOriginConnect).Value.Histogram.Count, "origin connect setups");
                    }
                }),

                PolicyTestKit.AsyncCase(s, "TcpNoEndpoint", "A TCP connection on a listener with no endpoint is recorded as NoEndpoint", async () =>
                {
                    using (TcpProxyHarness h = new TcpProxyHarness(1, configure: settings => settings.TcpEndpoints.Clear()))
                    {
                        h.Start();
                        using (Socket socket = await h.ConnectAsync().ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[16];
                            try { while (await socket.ReceiveAsync(buffer, SocketFlags.None).ConfigureAwait(false) > 0) { } }
                            catch (SocketException) { }
                        }
                        Check.True(await V6IntKit.WaitUntilAsync(() => h.Daemon.AnalyticsFlush.SnapshotUnflushed().RecordCount == 1, 5000).ConfigureAwait(false), "one record");
                        AnalyticsSeriesRollup r = h.Daemon.AnalyticsFlush.SnapshotUnflushed().Series.Values.Single();
                        Check.Equal((TcpCloseReasonEnum?)TcpCloseReasonEnum.NoEndpoint, r.Key.CloseReason, "close reason");
                        Check.Equal("(none)", r.Key.TcpEndpoint, "no TCP endpoint");
                        Check.Equal(StatusClassEnum.ClientError, r.Key.StatusClass, "client error");
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 analytics record points (gateway and TCP)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static AnalyticsSeriesKey HttpKey(string endpoint, string origin, int status, ResponseSourceEnum source = ResponseSourceEnum.Origin)
        {
            return new AnalyticsSeriesKey("default", AnalyticsProtocolEnum.Http11, ClientHttpVersionEnum.Http11, endpoint, null, origin,
                source == ResponseSourceEnum.Origin ? ClientHttpVersionEnum.Http11 : (ClientHttpVersionEnum?)null,
                AnalyticsClassifier.StatusClass(status), status, source, null);
        }

        private static AnalyticsBucketQuery Window(int tier, int days = 1)
        {
            return new AnalyticsBucketQuery { BucketMinutes = tier, FromUtc = _Base.AddDays(-days), ToUtc = _Base.AddDays(1) };
        }

        private static AnalyticsFlushService Flusher(IDatabaseDriver driver, AnalyticsRecorder recorder, string instanceId, Clock clock)
        {
            return new AnalyticsFlushService(new SwitchboardSettings(), recorder, driver, instanceId, "test", null, clock.Func);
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

        // Sums Switchboard counter measurements by instrument name while it is alive.
        private sealed class CounterCollector : IDisposable
        {
            private readonly MeterListener _Listener = new MeterListener();
            private readonly Dictionary<string, double> _Sums = new Dictionary<string, double>(StringComparer.Ordinal);
            private readonly object _Lock = new object();
            private readonly AsyncLocal<bool> _OwnFlow = new AsyncLocal<bool>();
            private readonly bool _OwnFlowOnly;

            // ownFlowOnly counts only what the creating case measures itself (and what it awaits), not what other
            // gateways running in this process measure meanwhile.
            public CounterCollector(bool ownFlowOnly = false)
            {
                _OwnFlowOnly = ownFlowOnly;
                _OwnFlow.Value = true;
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName) l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                {
                    Add(instrument.Name, measurement);
                    foreach (KeyValuePair<string, object?> tag in tags)
                        Add(instrument.Name + "|" + tag.Key + "=" + tag.Value, measurement);
                });
                _Listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, state) =>
                {
                    Add(instrument.Name, measurement);
                    Add("#" + instrument.Name, 1);
                });
                _Listener.Start();
            }

            // Number of double measurements (histogram records) of one instrument.
            public double Count(string name)
            {
                return Sum("#" + name);
            }

            // Take one reading of every observable instrument; the readings are added to the sums.
            public void Observe()
            {
                _Listener.RecordObservableInstruments();
            }

            public double Sum(string name)
            {
                lock (_Lock) return _Sums.TryGetValue(name, out double value) ? value : 0;
            }

            // Measurements of one instrument that carried one tag value.
            public double Sum(string name, string tagKey, string tagValue)
            {
                return Sum(name + "|" + tagKey + "=" + tagValue);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }

            private void Add(string name, double value)
            {
                if (_OwnFlowOnly && !_OwnFlow.Value) return;
                lock (_Lock)
                {
                    _Sums.TryGetValue(name, out double current);
                    _Sums[name] = current + value;
                }
            }
        }

        #endregion
    }
}
