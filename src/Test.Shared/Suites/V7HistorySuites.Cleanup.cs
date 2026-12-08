#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// History retention cleanup: the request history <c>MaxRecords</c> trim (set-based, exact to the cap, newest kept in
    /// list order with ties on the timestamp broken by request ID), chunked deletes, retention deletes for request, TCP
    /// session, and management history, and the first cleanup shortly after startup.
    /// </summary>
    public static partial class V7HistorySuites
    {
        #region Private-Members

        private static readonly DateTime _CleanupBase = DateTime.UtcNow.AddHours(-1);

        #endregion

        #region Cleanup-Unit

        private static List<TestCaseDescriptor> CleanupUnitCases(string s)
        {
            return new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "CleanupFirstDelay", "The first cleanup runs 60 to 90 seconds after startup, never later than the cleanup interval", () =>
                {
                    Random rng = new Random(7);
                    for (int i = 0; i < 200; i++)
                    {
                        TimeSpan delay = HistoryCleanupSchedule.FirstDelay(TimeSpan.FromSeconds(3600), rng);
                        Check.True(delay >= HistoryCleanupSchedule.FirstRunDelay, "at least the first run delay: " + delay);
                        Check.True(delay <= HistoryCleanupSchedule.FirstRunDelay + HistoryCleanupSchedule.FirstRunJitter, "at most delay plus jitter: " + delay);
                    }
                    Check.Equal(TimeSpan.FromSeconds(60), HistoryCleanupSchedule.FirstDelay(TimeSpan.FromSeconds(60), new Random(1)), "capped at the interval");
                    Check.True(HistoryCleanupSchedule.FirstDelay(TimeSpan.FromSeconds(3600)) < TimeSpan.FromSeconds(3600), "shared random source");
                }),
                DbCase(s, "MaxRecordsTrimsToCap", "MaxRecords cleanup deletes exactly the excess and keeps the newest rows in list order, ties on the timestamp included", async db =>
                {
                    List<RequestHistory> rows = await InsertTiedRowsAsync(db).ConfigureAwait(false);
                    List<Guid> newestFirst = await NewestFirstAsync(db).ConfigureAwait(false);
                    Check.Equal(rows.Count, newestFirst.Count, "all rows listed");

                    RequestHistorySettings settings = new RequestHistorySettings { Enable = true, RetentionDays = 0, MaxRecords = 15 };
                    using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, QuietLogging()))
                    {
                        Check.Equal(15, await svc.RunCleanupAsync().ConfigureAwait(false), "deleted the excess");
                        Check.Equal(0, await svc.RunCleanupAsync().ConfigureAwait(false), "second run deletes nothing");
                    }

                    List<Guid> kept = await NewestFirstAsync(db).ConfigureAwait(false);
                    Check.Equal(String.Join(",", newestFirst.Take(15)), String.Join(",", kept), "the newest 15 in list order are kept");

                    // The boundary falls inside the group of ten rows that share one timestamp.
                    HashSet<Guid> keptSet = new HashSet<Guid>(kept);
                    DateTime tie = _CleanupBase.AddSeconds(10);
                    Check.True(rows.Where(r => r.TimestampUtc > tie).All(r => keptSet.Contains(r.RequestId)), "every newer row kept");
                    Check.True(rows.Where(r => r.TimestampUtc < tie).All(r => !keptSet.Contains(r.RequestId)), "every older row deleted");
                    Check.Equal(5, rows.Count(r => r.TimestampUtc == tie && keptSet.Contains(r.RequestId)), "five of the tied rows kept");
                }),
                DbCase(s, "MaxRecordsAtOrBelowCap", "MaxRecords cleanup deletes nothing at or below the cap, and keep must be at least 1", async db =>
                {
                    List<RequestHistory> rows = await InsertTiedRowsAsync(db).ConfigureAwait(false);
                    Check.Equal(0, await db.Driver.DeleteRequestHistoryBeyondAsync(rows.Count, HistoryCleanupPacer.Fixed(4)).ConfigureAwait(false), "at the cap");
                    Check.Equal(0, await db.Driver.DeleteRequestHistoryBeyondAsync(rows.Count + 100, HistoryCleanupPacer.Fixed(4)).ConfigureAwait(false), "below the cap");
                    Check.Equal((long)rows.Count, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "nothing deleted");
                    await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => db.Driver.DeleteRequestHistoryBeyondAsync(0, HistoryCleanupPacer.Fixed(4)), "keep 0").ConfigureAwait(false);
                }),
                DbCase(s, "MaxRecordsChunked", "The MaxRecords trim runs in several bounded statements and still keeps exactly the newest rows", async db =>
                {
                    await InsertTiedRowsAsync(db).ConfigureAwait(false);
                    List<Guid> newestFirst = await NewestFirstAsync(db).ConfigureAwait(false);

                    // 30 rows, keep 22: 8 to delete in chunks of 4 (two full chunks, then an empty one).
                    Check.Equal(8, await db.Driver.DeleteRequestHistoryBeyondAsync(22, HistoryCleanupPacer.Fixed(4)).ConfigureAwait(false), "exact multiple of the chunk");
                    Check.Equal(String.Join(",", newestFirst.Take(22)), String.Join(",", await NewestFirstAsync(db).ConfigureAwait(false)), "newest 22 kept");

                    // Keep 7: 15 more in chunks of 4 (three full chunks and a partial one).
                    Check.Equal(15, await db.Driver.DeleteRequestHistoryBeyondAsync(7, HistoryCleanupPacer.Fixed(4)).ConfigureAwait(false), "several chunks");
                    Check.Equal(String.Join(",", newestFirst.Take(7)), String.Join(",", await NewestFirstAsync(db).ConfigureAwait(false)), "newest 7 kept");

                    // Keep 1 with one row per statement.
                    Check.Equal(6, await db.Driver.DeleteRequestHistoryBeyondAsync(1, HistoryCleanupPacer.Fixed(1)).ConfigureAwait(false), "chunks of one");
                    Check.Equal(String.Join(",", newestFirst.Take(1)), String.Join(",", await NewestFirstAsync(db).ConfigureAwait(false)), "newest kept");
                }),
                DbCase(s, "RetentionChunked", "Retention deletes for request, TCP session, and management history run in bounded statements and keep newer rows", async db =>
                {
                    DateTime old = DateTime.UtcNow.AddDays(-30);
                    DateTime cutoff = DateTime.UtcNow.AddDays(-7);

                    List<RequestHistory> history = new List<RequestHistory>();
                    for (int i = 0; i < 11; i++) history.Add(Row(old.AddMinutes(i)));
                    for (int i = 0; i < 4; i++) history.Add(Row(DateTime.UtcNow.AddMinutes(-i)));
                    await db.Driver.InsertRequestHistoryBatchAsync(history).ConfigureAwait(false);
                    Check.Equal(11, await db.Driver.DeleteRequestHistoryOlderThanAsync(cutoff, HistoryCleanupPacer.Fixed(3)).ConfigureAwait(false), "request history in chunks of 3");
                    Check.Equal(4L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "recent request history kept");
                    Check.Equal(0, await db.Client.RequestHistory.DeleteOlderThanAsync(cutoff).ConfigureAwait(false), "client: nothing left to delete");

                    List<TcpSessionRecord> sessions = new List<TcpSessionRecord>();
                    for (int i = 0; i < 7; i++) sessions.Add(Session(old.AddMinutes(i), i));
                    for (int i = 0; i < 2; i++) sessions.Add(Session(DateTime.UtcNow.AddMinutes(-i), 100 + i));
                    await db.Client.TcpSessions.CreateManyAsync(sessions).ConfigureAwait(false);
                    Check.Equal(7, await db.Driver.DeleteTcpSessionsOlderThanAsync(cutoff, HistoryCleanupPacer.Fixed(2)).ConfigureAwait(false), "TCP sessions in chunks of 2");
                    Check.Equal(2L, await db.Client.TcpSessions.CountAsync().ConfigureAwait(false), "recent TCP sessions kept");

                    List<ManagementHistoryRecord> calls = new List<ManagementHistoryRecord>();
                    for (int i = 0; i < 5; i++) calls.Add(Call(old.AddMinutes(i)));
                    for (int i = 0; i < 2; i++) calls.Add(Call(DateTime.UtcNow.AddMinutes(-i)));
                    await db.Client.ManagementHistory.CreateManyAsync(calls).ConfigureAwait(false);
                    Check.Equal(5, await db.Driver.DeleteManagementHistoryOlderThanAsync(cutoff, HistoryCleanupPacer.Fixed(2)).ConfigureAwait(false), "management history in chunks of 2");
                    Check.Equal(2L, await db.Client.ManagementHistory.CountAsync().ConfigureAwait(false), "recent management history kept");
                }),
                DbCase(s, "RetentionThenMaxRecords", "One cleanup run applies RetentionDays, then MaxRecords to what is left", async db =>
                {
                    List<RequestHistory> rows = new List<RequestHistory>();
                    for (int i = 0; i < 6; i++) rows.Add(Row(DateTime.UtcNow.AddDays(-30).AddMinutes(i)));
                    for (int i = 0; i < 9; i++) rows.Add(Row(DateTime.UtcNow.AddMinutes(-i)));
                    await db.Driver.InsertRequestHistoryBatchAsync(rows).ConfigureAwait(false);

                    RequestHistorySettings settings = new RequestHistorySettings { Enable = true, RetentionDays = 7, MaxRecords = 4 };
                    using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, QuietLogging()))
                    {
                        Check.Equal(11, await svc.RunCleanupAsync().ConfigureAwait(false), "6 aged out plus 5 over the cap");
                    }

                    List<Guid> kept = await NewestFirstAsync(db).ConfigureAwait(false);
                    List<Guid> expected = rows.Skip(6).Take(4).Select(r => r.RequestId).ToList();
                    Check.Equal(String.Join(",", expected), String.Join(",", kept), "the four newest kept");
                }),
                DbCase(s, "CleanupRunsAtStartup", "The cleanup task's first run comes after the startup delay, not a whole cleanup interval later", async db =>
                {
                    await InsertTiedRowsAsync(db).ConfigureAwait(false);
                    List<Guid> newestFirst = await NewestFirstAsync(db).ConfigureAwait(false);

                    // The interval is at least 60 seconds, so a trim within the wait can only be the first run.
                    RequestHistorySettings settings = new RequestHistorySettings { Enable = true, RetentionDays = 0, MaxRecords = 5, CleanupIntervalSeconds = 3600 };
                    using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, QuietLogging(), TimeSpan.FromMilliseconds(200)))
                    {
                        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
                        while (DateTime.UtcNow < deadline && await db.Client.RequestHistory.CountAsync().ConfigureAwait(false) > 5)
                            await Task.Delay(100).ConfigureAwait(false);
                    }

                    Check.Equal(String.Join(",", newestFirst.Take(5)), String.Join(",", await NewestFirstAsync(db).ConfigureAwait(false)), "trimmed to the newest 5 at startup");
                }),
            };
        }

        #endregion

        #region Cleanup-Integration

        private static List<TestCaseDescriptor> CleanupIntegrationCases(string s)
        {
            Action<SwitchboardSettings> configure = Configure(null);
            Action<SwitchboardSettings> capped = settings =>
            {
                configure(settings);
                settings.RequestHistory.MaxRecords = 10;
                settings.RequestHistory.RetentionDays = 7;
            };

            return new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "MaxRecordsCleanup", "Proxied requests over MaxRecords: a cleanup run deletes exactly the excess and keeps the newest", 1, capped, async h =>
                {
                    RequestHistoryCaptureService svc = Service(h);
                    for (int i = 0; i < 25; i++) Check.Equal(200, (await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false)).Status, "status");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(25L, svc.Written, "written");

                    RequestHistoryEnumerationQuery query = new RequestHistoryEnumerationQuery { Ordering = EnumerationOrderEnum.CreatedDescending, MaxResults = 100 };
                    List<Guid> before = (await h.Daemon!.Client.RequestHistory.EnumerateAsync(query).ConfigureAwait(false)).Objects.Select(r => r.RequestId).ToList();
                    Check.Equal(25, before.Count, "rows before");

                    Check.Equal(15, await svc.RunCleanupAsync().ConfigureAwait(false), "excess deleted");
                    List<Guid> after = (await h.Daemon!.Client.RequestHistory.EnumerateAsync(query).ConfigureAwait(false)).Objects.Select(r => r.RequestId).ToList();
                    Check.Equal(String.Join(",", before.Take(10)), String.Join(",", after), "newest 10 kept");
                }),
            };
        }

        #endregion

        #region Cleanup-Helpers

        // 30 rows a second apart, except rows 10 to 19, which share one timestamp.
        private static async Task<List<RequestHistory>> InsertTiedRowsAsync(TempDatabase db)
        {
            List<RequestHistory> rows = new List<RequestHistory>();
            for (int i = 0; i < 30; i++)
            {
                int second = i >= 10 && i < 20 ? 10 : i;
                rows.Add(Row(_CleanupBase.AddSeconds(second)));
            }
            await db.Driver.InsertRequestHistoryBatchAsync(rows).ConfigureAwait(false);
            return rows;
        }

        private static async Task<List<Guid>> NewestFirstAsync(TempDatabase db)
        {
            RequestHistoryEnumerationQuery query = new RequestHistoryEnumerationQuery { Ordering = EnumerationOrderEnum.CreatedDescending, MaxResults = 100 };
            EnumerationResult<RequestHistory> page = await db.Client.RequestHistory.EnumerateAsync(query).ConfigureAwait(false);
            return page.Objects.Select(r => r.RequestId).ToList();
        }

        private static RequestHistory Row(DateTime timestampUtc)
        {
            return new RequestHistory(Guid.NewGuid())
            {
                TimestampUtc = timestampUtc,
                HttpMethod = "GET",
                RequestPath = "/cleanup",
                StatusCode = 200,
                Success = true
            };
        }

        private static TcpSessionRecord Session(DateTime closedUtc, int port)
        {
            return new TcpSessionRecord
            {
                TcpEndpointIdentifier = "tcp-cleanup",
                ClientAddress = "10.0.0.1",
                ClientPort = 40000 + port,
                ConnectedUtc = closedUtc.AddSeconds(-5),
                ClosedUtc = closedUtc,
                Outcome = TcpOutcomeEnum.Clean
            };
        }

        private static ManagementHistoryRecord Call(DateTime timestampUtc)
        {
            return new ManagementHistoryRecord
            {
                TimestampUtc = timestampUtc,
                HttpMethod = "GET",
                RouteTemplate = "/_sb/v1.0/origins",
                RequestPath = "/_sb/v1.0/origins",
                StatusCode = 200,
                Success = true
            };
        }

        #endregion
    }
}
