#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 H2: request history volume controls. The endpoint <c>History</c> policy (enabled, sample rate, errors always
    /// kept), its resolution order, the bounded write queue that drops records rather than slowing requests, and the
    /// <c>switchboard_history_records_total</c> counter.
    /// </summary>
    public static partial class V7HistorySuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_History";
        private const string IntSuiteId = "V7Int_History";

        // A window that is not aligned to the minute or the 7 minute interval: six buckets, the last one short.
        private static readonly DateTime _WindowStart = new DateTime(2026, 1, 1, 10, 7, 13, DateTimeKind.Utc).AddTicks(1234560);
        private static readonly DateTime _WindowEnd = _WindowStart.AddMinutes(40).AddSeconds(-1.5);

        private static readonly string[] _QueryIndexes = new[]
        {
            "idx_history_time", "idx_history_success_time", "idx_history_endpoint_time", "idx_history_origin_time",
            "idx_history_listener_time", "idx_history_path_id", "idx_tcp_sessions_closed_id", "idx_tcp_sessions_listener_time",
            "idx_tcp_sessions_outcome_time", "idx_mgmt_history_time", "idx_mgmt_history_principal_time", "idx_mgmt_history_route_time",
            "idx_analytics_slow_requests_created_id", "idx_analytics_slow_requests_total_id"
        };

        private static readonly string[] _SupersededIndexes = new[]
        {
            "idx_history_timestamp", "idx_history_endpoint", "idx_history_listener", "idx_tcp_sessions_closed",
            "idx_mgmt_history_timestamp", "idx_mgmt_history_principal", "idx_analytics_slow_requests_created"
        };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "History defaults: enabled, every request, errors always; SampleRate is clamped", () =>
                {
                    HistoryPolicy p = new HistoryPolicy();
                    Check.True(p.Enabled, "enabled");
                    Check.True(p.SampleRate == 1.0, "sample rate 1.0");
                    Check.True(p.AlwaysRecordErrors, "errors always");
                    p.SampleRate = -0.5;
                    Check.True(p.SampleRate == 0.0, "clamped to 0");
                    p.SampleRate = 1.5;
                    Check.True(p.SampleRate == 1.0, "clamped to 1");
                    p.SampleRate = Double.NaN;
                    Check.True(p.SampleRate == 1.0, "NaN is 1");
                    Check.True(new ApiEndpoint().History == null, "endpoint inherits by default");
                    Check.True(new ApiEndpointConfig().History == null, "config inherits by default");
                }),
                PolicyTestKit.Case(s, "ResolutionOrder", "The endpoint's policy wins, then the listener default, then the built-in default", () =>
                {
                    HistoryPolicy endpoint = new HistoryPolicy { SampleRate = 0.1 };
                    HistoryPolicy listener = new HistoryPolicy { SampleRate = 0.2 };
                    Check.True(ReferenceEquals(endpoint, HistoryPolicyResolver.Resolve(endpoint, listener)), "endpoint");
                    Check.True(ReferenceEquals(listener, HistoryPolicyResolver.Resolve(null, listener)), "listener");
                    HistoryPolicy fallback = HistoryPolicyResolver.Resolve(null, null);
                    Check.True(fallback.Enabled && fallback.SampleRate == 1.0 && fallback.AlwaysRecordErrors, "default");
                    fallback.Enabled = false;
                    Check.True(HistoryPolicyResolver.Default.Enabled, "the default cannot be changed through a resolved copy");
                }),
                PolicyTestKit.Case(s, "SamplerExact", "Sampling keeps SampleRate of 10,000 evenly spread decisions exactly", () =>
                {
                    foreach (double rate in new double[] { 0.0, 0.01, 0.25, 0.5, 0.9, 1.0 })
                    {
                        HistoryPolicy p = new HistoryPolicy { SampleRate = rate, AlwaysRecordErrors = false };
                        int kept = 0;
                        for (int i = 0; i < 10000; i++)
                        {
                            if (HistoryPolicyResolver.Decide(p, 200, (i + 0.5) / 10000.0) == HistoryDecisionEnum.Record) kept++;
                        }
                        Check.Equal((int)Math.Round(rate * 10000), kept, "rate " + rate);
                    }
                }),
                PolicyTestKit.Case(s, "SamplerRandomTolerance", "Sampling 10,000 seeded random decisions stays within 2 percentage points of SampleRate", () =>
                {
                    Random random = new Random(20261207);
                    foreach (double rate in new double[] { 0.05, 0.3, 0.5, 0.75 })
                    {
                        HistoryPolicy p = new HistoryPolicy { SampleRate = rate };
                        int kept = 0;
                        for (int i = 0; i < 10000; i++)
                        {
                            if (HistoryPolicyResolver.Decide(p, 200, random.NextDouble()) == HistoryDecisionEnum.Record) kept++;
                        }
                        double observed = kept / 10000.0;
                        Check.True(Math.Abs(observed - rate) <= 0.02, "rate " + rate + " observed " + observed);
                    }
                }),
                PolicyTestKit.Case(s, "ErrorsAlwaysKept", "4xx and 5xx are recorded whatever the sample rate, unless AlwaysRecordErrors is off", () =>
                {
                    HistoryPolicy p = new HistoryPolicy { SampleRate = 0.0 };
                    foreach (int status in new int[] { 400, 404, 429, 499, 500, 502, 504, 599 })
                        Check.Equal(HistoryDecisionEnum.Record, HistoryPolicyResolver.Decide(p, status, 0.99), "status " + status);
                    foreach (int status in new int[] { 101, 200, 204, 301, 304 })
                        Check.Equal(HistoryDecisionEnum.SampledOut, HistoryPolicyResolver.Decide(p, status, 0.0), "status " + status);
                    p.AlwaysRecordErrors = false;
                    Check.Equal(HistoryDecisionEnum.SampledOut, HistoryPolicyResolver.Decide(p, 500, 0.5), "errors sampled too");
                }),
                PolicyTestKit.Case(s, "DisabledDecidesNothing", "A disabled policy records nothing, errors included", () =>
                {
                    HistoryPolicy p = new HistoryPolicy { Enabled = false };
                    Check.Equal(HistoryDecisionEnum.Disabled, HistoryPolicyResolver.Decide(p, 200, 0.0), "success");
                    Check.Equal(HistoryDecisionEnum.Disabled, HistoryPolicyResolver.Decide(p, 500, 0.0), "error");
                }),
                PolicyTestKit.Case(s, "JsonRoundTrip", "History round-trips through the endpoint policies JSON, and null stays null", () =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("ep") { History = new HistoryPolicy { Enabled = true, SampleRate = 0.125, AlwaysRecordErrors = false } };
                    ApiEndpointConfig back = new ApiEndpointConfig("ep");
                    EndpointPolicySet.ApplyJson(EndpointPolicySet.ToJson(cfg), back);
                    Check.True(back.History != null && back.History.SampleRate == 0.125 && !back.History.AlwaysRecordErrors, "round trip");
                    ApiEndpointConfig none = new ApiEndpointConfig("ep2");
                    EndpointPolicySet.ApplyJson(EndpointPolicySet.ToJson(new ApiEndpointConfig("ep2")), none);
                    Check.True(none.History == null, "null stays null");
                    Check.True(PolicyCloner.EndpointSignature(cfg) != PolicyCloner.EndpointSignature(none), "signature changes");
                }),
                PolicyTestKit.Case(s, "QueueCapacityClamped", "RequestHistory.QueueCapacity defaults to 10000 and is clamped to 1..1000000", () =>
                {
                    RequestHistorySettings rh = new RequestHistorySettings();
                    Check.Equal(10000, rh.QueueCapacity, "default");
                    rh.QueueCapacity = 0;
                    Check.Equal(1, rh.QueueCapacity, "min");
                    rh.QueueCapacity = 5000000;
                    Check.Equal(1000000, rh.QueueCapacity, "max");
                }),
                PolicyTestKit.Case(s, "BatchSettingsClamped", "RequestHistory.BatchSize defaults to 100 (1..1000) and BatchMaxWaitMs to 50 (0..10000)", () =>
                {
                    RequestHistorySettings rh = new RequestHistorySettings();
                    Check.Equal(100, rh.BatchSize, "batch default");
                    Check.Equal(50, rh.BatchMaxWaitMs, "wait default");
                    rh.BatchSize = 0;
                    rh.BatchMaxWaitMs = -1;
                    Check.Equal(1, rh.BatchSize, "batch min");
                    Check.Equal(0, rh.BatchMaxWaitMs, "wait min");
                    rh.BatchSize = 5000;
                    rh.BatchMaxWaitMs = 50000;
                    Check.Equal(1000, rh.BatchSize, "batch max");
                    Check.Equal(10000, rh.BatchMaxWaitMs, "wait max");
                }),
                ServiceCase(s, "BatchedWrites", "Records are written in batches: 250 records with BatchSize 100 are all stored, and the counters match", 10000, async (db, svc) =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "batched" };
                    for (int i = 0; i < 250; i++) Check.True(svc.Submit(Context(svc, ep, 200)), "queued " + i);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(250L, svc.Written, "written");
                    Check.Equal(0L, svc.Dropped, "dropped");
                    Check.Equal(250L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "rows");
                }),
                ServiceCase(s, "BatchSingleRecordPromptly", "A lone record is stored within about BatchMaxWaitMs, without waiting for a full batch", 10000, async (db, svc) =>
                {
                    Check.True(svc.Submit(Context(svc, new ApiEndpoint { Identifier = "lone" }, 200)), "queued");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false), "flushed");
                    Check.Equal(1L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "row");
                }, settings => settings.BatchMaxWaitMs = 1000),
                ServiceCase(s, "BatchFailureFallsBack", "A batch the database rejects is stored one record at a time: only the bad record is dropped", 10000, async (db, svc) =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "dup" };
                    RequestCaptureContext first = Context(svc, ep, 200);
                    RequestCaptureContext duplicate = new RequestCaptureContext(first.RequestId) { HttpMethod = "GET", RequestPath = "/h", EndpointIdentifier = "dup", Endpoint = ep, StatusCode = 200 };
                    svc.Submit(first);
                    svc.Submit(duplicate);
                    for (int i = 0; i < 8; i++) svc.Submit(Context(svc, ep, 200));
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(9L, svc.Written, "written");
                    Check.Equal(1L, svc.Dropped, "dropped");
                    Check.Equal(9L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "rows");
                }, settings => settings.BatchMaxWaitMs = 2000),
                PolicyTestKit.AsyncCase(s, "DriverBatchAtomic", "InsertRequestHistoryBatchAsync stores a batch in one transaction: a rejected batch stores nothing", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        Guid shared = Guid.NewGuid();
                        List<RequestHistory> good = new List<RequestHistory>();
                        for (int i = 0; i < 5; i++) good.Add(new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/a", StatusCode = 200, TimestampUtc = DateTime.UtcNow });
                        Check.Equal(5, await db.Driver.InsertRequestHistoryBatchAsync(good).ConfigureAwait(false), "inserted");
                        Check.Equal(0, await db.Driver.InsertRequestHistoryBatchAsync(new List<RequestHistory>()).ConfigureAwait(false), "empty batch");
                        List<RequestHistory> bad = new List<RequestHistory>
                        {
                            new RequestHistory(shared) { HttpMethod = "GET", RequestPath = "/b", StatusCode = 200, TimestampUtc = DateTime.UtcNow },
                            new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/b", StatusCode = 200, TimestampUtc = DateTime.UtcNow },
                            new RequestHistory(shared) { HttpMethod = "GET", RequestPath = "/b", StatusCode = 200, TimestampUtc = DateTime.UtcNow }
                        };
                        bool threw = false;
                        try
                        {
                            await db.Driver.InsertRequestHistoryBatchAsync(bad).ConfigureAwait(false);
                        }
                        catch (System.Data.Common.DbException)
                        {
                            threw = true;
                        }
                        Check.True(threw, "duplicate key rejected");
                        Check.Equal(5L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "nothing of the rejected batch stored");
                        Check.Equal(6L, await InsertOneMoreAsync(db).ConfigureAwait(false), "connection still usable after the rollback");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),
                ServiceCase(s, "ServiceSubmit", "Submit applies the endpoint policy: disabled and sampled-out records are not written, errors are", 10000, async (db, svc) =>
                {
                    ApiEndpoint disabled = new ApiEndpoint { Identifier = "off", History = new HistoryPolicy { Enabled = false } };
                    ApiEndpoint sampled = new ApiEndpoint { Identifier = "none", History = new HistoryPolicy { SampleRate = 0.0 } };
                    ApiEndpoint inherit = new ApiEndpoint { Identifier = "inherit" };
                    Check.False(svc.Submit(Context(svc, disabled, 200)), "disabled success");
                    Check.False(svc.Submit(Context(svc, disabled, 500)), "disabled error");
                    Check.False(svc.Submit(Context(svc, sampled, 200)), "sampled out");
                    Check.True(svc.Submit(Context(svc, sampled, 503)), "error kept");
                    Check.True(svc.Submit(Context(svc, inherit, 200)), "inherited default keeps everything");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "flushed");
                    Check.Equal(2L, svc.Written, "written");
                    Check.Equal(2L, svc.Disabled, "disabled");
                    Check.Equal(1L, svc.SampledOut, "sampled out");
                    Check.Equal(2L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "rows");
                }),
                ServiceCase(s, "ServiceListenerDefault", "Submit uses the listener default when the endpoint sets no History", 10000, async (db, svc) =>
                {
                    ApiEndpoint inherit = new ApiEndpoint { Identifier = "inherit" };
                    HistoryPolicy listenerOff = new HistoryPolicy { Enabled = false };
                    Check.False(svc.Submit(Context(svc, inherit, 200), listenerOff), "listener default applies");
                    ApiEndpoint own = new ApiEndpoint { Identifier = "own", History = new HistoryPolicy() };
                    Check.True(svc.Submit(Context(svc, own, 200), listenerOff), "endpoint policy wins");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "flushed");
                    Check.Equal(1L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "rows");
                }),
                ServiceCase(s, "QueueFullDrops", "With a full queue, Submit drops records at once instead of waiting", 1, async (db, svc) =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "busy" };
                    int queued = 0;
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 500; i++)
                    {
                        if (svc.Submit(Context(svc, ep, 200))) queued++;
                    }
                    sw.Stop();
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.True(svc.Dropped > 0, "some dropped (" + svc.Dropped + ")");
                    Check.Equal(500L, svc.Written + svc.Dropped, "every record written or dropped");
                    Check.Equal((long)queued, svc.Written, "queued records written");
                    Check.True(sw.ElapsedMilliseconds < 5000, "submits did not wait for the database (" + sw.ElapsedMilliseconds + " ms)");
                }),
                ServiceCase(s, "Metric", "switchboard_history_records_total counts written, sampled_out, disabled, and dropped", 10000, async (db, svc) =>
                {
                    ConcurrentDictionary<string, long> counts = new ConcurrentDictionary<string, long>();
                    using MeterListener listener = new MeterListener();
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (instrument.Meter.Name == SwitchboardTelemetry.Meter.Name && instrument.Name == "switchboard_history_records_total") l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                    {
                        foreach (KeyValuePair<string, object?> t in tags)
                        {
                            if (t.Key == "outcome" && t.Value is string outcome) counts.AddOrUpdate(outcome, value, (k, v) => v + value);
                        }
                    });
                    listener.Start();
                    svc.Submit(Context(svc, new ApiEndpoint { Identifier = "a" }, 200));
                    svc.Submit(Context(svc, new ApiEndpoint { Identifier = "b", History = new HistoryPolicy { SampleRate = 0 } }, 200));
                    svc.Submit(Context(svc, new ApiEndpoint { Identifier = "c", History = new HistoryPolicy { Enabled = false } }, 200));
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "flushed");
                    Check.True(counts.GetValueOrDefault(TelemetryLabels.HistoryOutcome.Written) >= 1, "written");
                    Check.True(counts.GetValueOrDefault(TelemetryLabels.HistoryOutcome.SampledOut) >= 1, "sampled_out");
                    Check.True(counts.GetValueOrDefault(TelemetryLabels.HistoryOutcome.Disabled) >= 1, "disabled");
                }),
                DbCase(s, "TimeSeriesQueryMatchesRows", "Request history timeseries from the database's bucket aggregates equals the per-row result, at bucket edges and in a window that is not aligned", async db =>
                {
                    List<DateTime> times = EdgeTimes();
                    TimeSeriesAggregator expected = new TimeSeriesAggregator(_WindowStart, _WindowEnd, 7);
                    List<RequestHistory> rows = new List<RequestHistory>();
                    for (int i = 0; i < times.Count; i++)
                    {
                        RequestHistory row = new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/q", TimestampUtc = times[i], StatusCode = i % 3 == 0 ? 500 : 200, Success = i % 3 != 0, DurationMs = 10 + i };
                        rows.Add(row);
                        expected.Add(row);
                    }
                    // Through the driver: the client stamps the current time on every record it creates.
                    await db.Driver.InsertRequestHistoryBatchAsync(rows).ConfigureAwait(false);
                    TimeSeriesAggregator actual = new TimeSeriesAggregator(_WindowStart, _WindowEnd, 7);
                    await db.Client.RequestHistory.FillTimeSeriesAsync(actual).ConfigureAwait(false);
                    Check.Equal(Json(expected.Build()), Json(actual.Build()), "buckets");
                    Check.Equal(times.Count(t => t >= _WindowStart && t < _WindowEnd), actual.Build().Sum(b => b.Total), "rows in the window");
                    Check.Equal((times.Count + 2) / 3, (int)await db.Client.RequestHistory.CountFailedAsync().ConfigureAwait(false), "failed count");
                }),
                DbCase(s, "ManagementQueriesMatchRows", "Management API history timeseries and breakdowns from the database equal the per-row results", async db =>
                {
                    List<DateTime> times = EdgeTimes();
                    string[] routes = new[] { "/_sb/v1.0/origins", "/_sb/v1.0/origins/{guid}", "/_sb/v1.0/history" };
                    string?[] principals = new[] { "deploy-bot", null, "admin" };
                    List<ManagementHistoryRecord> rows = new List<ManagementHistoryRecord>();
                    for (int i = 0; i < times.Count; i++)
                    {
                        rows.Add(new ManagementHistoryRecord
                        {
                            TimestampUtc = times[i],
                            HttpMethod = "GET",
                            RouteTemplate = routes[i % routes.Length],
                            RequestPath = routes[i % routes.Length],
                            StatusCode = i % 4 == 0 ? 403 : 200,
                            Success = i % 4 != 0,
                            DurationMs = 0.25 * i,
                            Principal = principals[i % principals.Length]
                        });
                    }
                    await db.Client.ManagementHistory.CreateManyAsync(rows).ConfigureAwait(false);

                    TimeSeriesAggregator expected = new TimeSeriesAggregator(_WindowStart, _WindowEnd, 7);
                    foreach (ManagementHistoryRecord row in rows) expected.Add(row);
                    TimeSeriesAggregator actual = new TimeSeriesAggregator(_WindowStart, _WindowEnd, 7);
                    await db.Client.ManagementHistory.FillTimeSeriesAsync(actual).ConfigureAwait(false);
                    Check.Equal(Json(expected.Build()), Json(actual.Build()), "buckets");
                    Check.Equal(times.Count(t => t >= _WindowStart && t < _WindowEnd), actual.Build().Sum(b => b.Total), "rows in the window");

                    foreach (string groupBy in ManagementHistoryBreakdownAggregator.GroupByValues)
                    {
                        ManagementHistoryBreakdownAggregator want = new ManagementHistoryBreakdownAggregator(groupBy, "/_sb/v1.0");
                        foreach (ManagementHistoryRecord row in rows)
                        {
                            if (row.TimestampUtc >= _WindowStart && row.TimestampUtc < _WindowEnd) want.Add(row);
                        }
                        ManagementHistoryBreakdownAggregator got = new ManagementHistoryBreakdownAggregator(groupBy, "/_sb/v1.0");
                        await db.Client.ManagementHistory.FillBreakdownAsync(got, _WindowStart, _WindowEnd).ConfigureAwait(false);
                        Check.Equal(Json(want.Build(10)), Json(got.Build(10)), "breakdown by " + groupBy);
                    }
                }),
                DbCase(s, "TcpTimeSeriesQueryMatchesRows", "TCP session timeseries from the database equals the per-row result, open connections included", async db =>
                {
                    List<DateTime> times = EdgeTimes();
                    TcpOutcomeEnum[] outcomes = Enum.GetValues<TcpOutcomeEnum>();
                    TcpSessionTimeSeriesAggregator expected = new TcpSessionTimeSeriesAggregator(_WindowStart, _WindowEnd, 7);
                    for (int i = 0; i < times.Count; i++)
                    {
                        TcpSessionRecord row = new TcpSessionRecord
                        {
                            TcpEndpointIdentifier = "tcp-1",
                            ClientAddress = "10.0.0.1",
                            ClientPort = 40000 + i,
                            ConnectedUtc = times[i].AddMinutes(-(i % 5) * 4).AddTicks(-(i * 30)),
                            ClosedUtc = times[i],
                            ConnectLatencyMs = i % 2 == 0 ? 1.5 * i : null,
                            DurationMs = (i % 5) * 240000.0,
                            BytesFromClient = i % 6 == 0 ? -1 : 100 * i,
                            BytesToClient = 1000 * i,
                            Outcome = outcomes[i % outcomes.Length]
                        };
                        await db.Client.TcpSessions.CreateAsync(row).ConfigureAwait(false);
                        if (row.ClosedUtc >= _WindowStart && row.ClosedUtc < _WindowEnd) expected.Add(row);
                    }
                    TcpSessionTimeSeriesAggregator actual = new TcpSessionTimeSeriesAggregator(_WindowStart, _WindowEnd, 7);
                    await db.Client.TcpSessions.FillTimeSeriesAsync(actual).ConfigureAwait(false);
                    Check.Equal(Json(expected.Build()), Json(actual.Build()), "buckets");
                    Check.Equal(times.Count(t => t >= _WindowStart && t < _WindowEnd), actual.Build().Sum(x => x.Total), "sessions in the window");
                }),
                DbCase(s, "QueryIndexesIdempotent", "The query indexes exist after creation, survive reopening the database twice, and replace the older single-column indexes", async db =>
                {
                    // A database from before: one of the older single-column indexes is still there.
                    await db.ExecuteRawAsync("CREATE INDEX IF NOT EXISTS idx_history_timestamp ON request_history(timestamp_utc)").ConfigureAwait(false);
                    Check.Equal(1L, await CountIndexesAsync(db, _SupersededIndexes).ConfigureAwait(false), "older index present");
                    for (int i = 0; i < 2; i++)
                    {
                        IDatabaseDriver again = await db.OpenDriverAsync().ConfigureAwait(false);
                        again.Dispose();
                    }
                    Check.Equal((long)_QueryIndexes.Length, await CountIndexesAsync(db, _QueryIndexes).ConfigureAwait(false), "query indexes");
                    Check.Equal(0L, await CountIndexesAsync(db, _SupersededIndexes).ConfigureAwait(false), "superseded indexes");
                }),
            };
            cases.AddRange(CleanupUnitCases(s));
            cases.AddRange(PacerUnitCases(s));
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Request history volume (unit)", cases: cases);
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

        // Times on, just before, and just after every bucket edge of the window (microseconds, which both
        // providers store exactly), outside it on both sides, and inside buckets.
        private static List<DateTime> EdgeTimes()
        {
            TimeSpan micro = TimeSpan.FromTicks(10);
            List<DateTime> times = new List<DateTime>();
            for (int b = 0; b <= 6; b++)
            {
                DateTime edge = b < 6 ? _WindowStart.AddMinutes(7 * b) : _WindowEnd;
                times.Add(edge - micro);
                times.Add(edge);
                times.Add(edge + micro);
                if (b < 6) times.Add(edge.AddMinutes(3).AddTicks(4567890));
            }
            times.Add(_WindowStart.AddHours(-2));
            times.Add(_WindowEnd.AddHours(2));
            return times;
        }

        private static string Json(object value)
        {
            return JsonSerializer.Serialize(value);
        }

        private static Task<long> CountIndexesAsync(TempDatabase db, string[] names)
        {
            string list = String.Join(",", names.Select(n => "'" + n + "'"));
            string sql = db.IsPostgres
                ? "SELECT COUNT(*) FROM pg_indexes WHERE schemaname = current_schema() AND indexname IN (" + list + ")"
                : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name IN (" + list + ")";
            return db.ScalarRawAsync(sql);
        }

        private static async Task<long> InsertOneMoreAsync(TempDatabase db)
        {
            await db.Client.RequestHistory.CreateAsync(new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/c", StatusCode = 200 }).ConfigureAwait(false);
            return await db.Client.RequestHistory.CountAsync().ConfigureAwait(false);
        }

        private static TestCaseDescriptor ServiceCase(string suiteId, string caseId, string name, int queueCapacity, Func<TempDatabase, RequestHistoryCaptureService, Task> body, Action<RequestHistorySettings>? configure = null)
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
                        RequestHistorySettings settings = new RequestHistorySettings { Enable = true, QueueCapacity = queueCapacity };
                        configure?.Invoke(settings);
                        using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, QuietLogging()))
                        {
                            await body(db, svc).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                });
        }

        private static RequestCaptureContext Context(RequestHistoryCaptureService svc, ApiEndpoint endpoint, int status)
        {
            RequestCaptureContext context = svc.BeginCapture(Guid.NewGuid());
            context.HttpMethod = "GET";
            context.RequestPath = "/h";
            context.EndpointIdentifier = endpoint.Identifier;
            context.Endpoint = endpoint;
            context.StatusCode = status;
            return context;
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "SampledRate", "SampleRate 0.5: about half of 400 proxied requests are recorded", 1, Configure(new HistoryPolicy { SampleRate = 0.5 }), async h =>
                {
                    RequestHistoryCaptureService svc = Service(h);
                    for (int i = 0; i < 400; i++)
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                    }
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.True(svc.Written >= 120 && svc.Written <= 280, "written " + svc.Written + " of 400");
                    Check.Equal(400L, svc.Written + svc.SampledOut, "every request decided once");
                }),
                V6IntKit.Case(s, "ErrorsAlwaysKept", "SampleRate 0 still records every 5xx, and no 2xx", 1, Configure(new HistoryPolicy { SampleRate = 0.0 }), async h =>
                {
                    RequestHistoryCaptureService svc = Service(h);
                    h.Origins[0].ForcedStatusCode = 500;
                    for (int i = 0; i < 20; i++) Check.Equal(500, (await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false)).Status, "error");
                    h.Origins[0].ForcedStatusCode = 0;
                    for (int i = 0; i < 20; i++) Check.Equal(200, (await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false)).Status, "success");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(20L, svc.Written, "errors written");
                    Check.Equal(20L, svc.SampledOut, "successes sampled out");
                }),
                V6IntKit.Case(s, "DisabledWritesNothing", "History.Enabled false: nothing is written, errors included", 1, Configure(new HistoryPolicy { Enabled = false }), async h =>
                {
                    RequestHistoryCaptureService svc = Service(h);
                    for (int i = 0; i < 10; i++) await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    h.Origins[0].ForcedStatusCode = 503;
                    for (int i = 0; i < 10; i++) await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(0L, svc.Written, "nothing written");
                    Check.Equal(20L, svc.Disabled, "all disabled");
                }),
                V6IntKit.Case(s, "DefaultRecordsAll", "An endpoint without History records every request, as in v6", 1, Configure(null), async h =>
                {
                    RequestHistoryCaptureService svc = Service(h);
                    for (int i = 0; i < 25; i++) await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(25L, svc.Written, "all written");
                }),
            };
            cases.AddRange(CleanupIntegrationCases(s));
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Request history volume (integration)", cases: cases);
        }

        private static Action<SwitchboardSettings> Configure(HistoryPolicy? policy)
        {
            Action<SwitchboardSettings> single = V6IntKit.Single(ep => ep.History = policy);
            return settings =>
            {
                single(settings);
                settings.RequestHistory.Enable = true;
            };
        }

        private static RequestHistoryCaptureService Service(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(h.Daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        #endregion
    }
}
