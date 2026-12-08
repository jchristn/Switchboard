#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// History cleanup pacing (<see cref="HistoryCleanupPacer"/>): time-budgeted chunks that adapt to the measured
    /// delete rate, a duty cycle that leaves the database to the history writers, and waiting while a writer queue is
    /// over its threshold. The pacer runs on a manual clock against a fake chunk delete, so no timing is real; one case
    /// runs a real cleanup held back by writer pressure.
    /// </summary>
    public static partial class V7HistorySuites
    {
        #region Pacer-Unit

        private static List<TestCaseDescriptor> PacerUnitCases(string s)
        {
            return new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "PacerAdaptsChunkSize", "Cleanup chunks start small and follow the measured delete rate toward the target time, within the size limits", async () =>
                {
                    // 0.5 ms a row: 200 rows take 100 ms, so the next chunk is 150 rows (75 ms) and stays there.
                    FakeCleanup slow = new FakeCleanup(30000, 0.5);
                    Check.Equal(30000, await slow.Pacer.RunAsync(slow.DeleteAsync).ConfigureAwait(false), "all deleted");
                    Check.Equal(200, slow.Sizes[0], "first chunk is the initial size");
                    Check.True(slow.Sizes.Skip(1).All(size => size == 150), "then the size that takes the target time: " + Describe(slow.Sizes));
                    Check.True(slow.Durations.Skip(1).All(d => d <= TimeSpan.FromMilliseconds(75.01)), "every later statement within the target time");
                    Check.Equal(slow.Sizes.Count, (int)slow.Pacer.Statements, "statements counted");

                    // Cheap rows: the size at most doubles per statement, up to the maximum.
                    FakeCleanup fast = new FakeCleanup(60000, 0.001);
                    await fast.Pacer.RunAsync(fast.DeleteAsync).ConfigureAwait(false);
                    Check.Equal(400, fast.Sizes[1], "doubles at most");
                    Check.Equal(5000, fast.Sizes.Max(), "capped at the maximum");
                    Check.True(fast.Sizes.Zip(fast.Sizes.Skip(1), (a, b) => b >= a).All(x => x), "never shrinks on cheap rows: " + Describe(fast.Sizes));
                    Check.Equal(5000, fast.Pacer.ChunkSize, "learned size kept for the next run");

                    // Very slow rows: the size at most halves per statement, down to the minimum.
                    FakeCleanup crawl = new FakeCleanup(1000, 5);
                    await crawl.Pacer.RunAsync(crawl.DeleteAsync).ConfigureAwait(false);
                    Check.Equal(100, crawl.Sizes[1], "halves at most");
                    Check.Equal(50, crawl.Sizes[2], "down to the minimum");
                    Check.True(crawl.Sizes.Skip(2).All(size => size == 50), "stays at the minimum: " + Describe(crawl.Sizes));
                }),
                PolicyTestKit.AsyncCase(s, "PacerDutyCycle", "After each statement the cleanup waits at least twice as long as the statement took, so it holds the database at most a third of the time", async () =>
                {
                    FakeCleanup run = new FakeCleanup(20000, 0.5);
                    DateTime started = run.Clock.Now;
                    await run.Pacer.RunAsync(run.DeleteAsync).ConfigureAwait(false);

                    // A pause follows every full chunk; the last statement deletes less than asked and ends the run.
                    Check.Equal(run.Sizes.Count - 1, run.Waits.Count, "one pause per full chunk");
                    for (int i = 0; i < run.Waits.Count; i++)
                    {
                        Check.True(run.Waits[i] >= run.Durations[i] + run.Durations[i], "pause " + i + " at least twice the statement");
                        Check.True(run.Waits[i] >= TimeSpan.FromMilliseconds(50), "pause " + i + " at least the minimum");
                    }

                    double busy = run.Durations.Sum(d => d.TotalMilliseconds);
                    double total = (run.Clock.Now - started).TotalMilliseconds;
                    Check.True(busy / total <= 0.34, "database share " + (busy / total).ToString("0.000"));

                    // Fast statements still pause for the minimum.
                    FakeCleanup fast = new FakeCleanup(3000, 0.001);
                    await fast.Pacer.RunAsync(fast.DeleteAsync).ConfigureAwait(false);
                    Check.True(fast.Waits.All(w => w == TimeSpan.FromMilliseconds(50)), "minimum pause for fast statements");
                }),
                PolicyTestKit.AsyncCase(s, "PacerYieldsToWriters", "No statement runs while a writer queue is over a quarter full; each wait halves the chunk size and is counted", async () =>
                {
                    FakeCleanup run = new FakeCleanup(5000, 0.1);
                    run.Fill = 0.6;
                    run.ReleaseAfterPolls = 5;
                    run.RaiseOnStatement = 3;
                    Check.Equal(5000, await run.Pacer.RunAsync(run.DeleteAsync).ConfigureAwait(false), "everything deleted");

                    Check.True(run.FillAtStatement.All(f => f <= 0.25), "every statement ran with the queues at most a quarter full");
                    Check.Equal(100, run.Sizes[0], "the first chunk is halved by the wait before it");
                    Check.Equal(2, run.PressureEpisodes, "waited before the first statement and after the queue filled again");
                    Check.Equal(TimeSpan.FromMilliseconds(1000), run.Pacer.PressureWaitTime, "two waits of five 100 ms polls");
                    Check.Equal("100,200,400,375", Describe(run.Sizes.Take(4).ToList()), "growing, then the learned 750 (75 ms at 0.1 ms a row) halved by the second wait");
                }),
                PolicyTestKit.AsyncCase(s, "PacerMaxPressureWait", "A writer queue that never drains delays each statement by at most MaxPressureWait, then the smallest chunk runs", async () =>
                {
                    FakeCleanup run = new FakeCleanup(120, 0.1);
                    run.Fill = 1.0;
                    run.ReleaseAfterPolls = Int32.MaxValue;
                    await run.Pacer.RunAsync(run.DeleteAsync).ConfigureAwait(false);

                    Check.Equal("50,50,50", Describe(run.Sizes), "minimum chunks only");
                    Check.True(run.Pacer.PressureWaitTime >= TimeSpan.FromSeconds(30), "waited the maximum before each: " + run.Pacer.PressureWaitTime);
                    Check.True(run.Pacer.PressureWaitTime < TimeSpan.FromSeconds(31), "and no longer: " + run.Pacer.PressureWaitTime);
                }),
                PolicyTestKit.AsyncCase(s, "PacerFixedAndCancel", "A fixed pacer deletes exactly its size with no pauses; a cancelled token stops a run", async () =>
                {
                    FakeCleanup run = new FakeCleanup(10, 1);
                    run.Pacer = HistoryCleanupPacer.Fixed(4);
                    run.Pacer.Clock = run.Clock.Func();
                    await run.Pacer.RunAsync(run.DeleteAsync).ConfigureAwait(false);
                    Check.Equal("4,4,4", Describe(run.Sizes), "fixed size");
                    Check.Equal(0, run.Waits.Count, "no pauses");

                    FakeCleanup cancelled = new FakeCleanup(100000, 0.5);
                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        cancelled.CancelOnStatement = 2;
                        cancelled.Cancel = cts;
                        await Check.ThrowsAsync<OperationCanceledException>(() => cancelled.Pacer.RunAsync(cancelled.DeleteAsync, cts.Token), "cancelled").ConfigureAwait(false);
                    }
                    Check.Equal(2, cancelled.Sizes.Count, "no statement after cancellation");
                }),
                PolicyTestKit.AsyncCase(s, "PacerRunsTakeTurns", "Two cleanups on one pacer take turns: the second deletes nothing until the first has finished", async () =>
                {
                    HistoryCleanupPacer pacer = HistoryCleanupPacer.Fixed(10);
                    TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    List<string> calls = new List<string>();
                    Task<int> first = pacer.RunAsync(async (size, token) =>
                    {
                        lock (calls) calls.Add("first");
                        await release.Task.ConfigureAwait(false);
                        return 3;
                    });
                    Task<int> second = pacer.RunAsync((size, token) =>
                    {
                        lock (calls) calls.Add("second");
                        return Task.FromResult(4);
                    });

                    await Task.Delay(200).ConfigureAwait(false);
                    Check.False(second.IsCompleted, "second waits");
                    lock (calls) Check.Equal("first", String.Join(",", calls), "only the first has run");

                    release.SetResult(true);
                    Check.Equal(3, await first.ConfigureAwait(false), "first result");
                    Check.Equal(4, await second.ConfigureAwait(false), "second result");
                    Check.Equal("first,second", String.Join(",", calls), "in turn");
                }),
                DbCase(s, "CleanupWaitsForWriterQueue", "A real MaxRecords cleanup deletes nothing while a history writer queue is over its threshold, then finishes", async db =>
                {
                    await InsertTiedRowsAsync(db).ConfigureAwait(false);
                    RequestHistorySettings settings = new RequestHistorySettings { Enable = true, RetentionDays = 0, MaxRecords = 5 };
                    using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, QuietLogging()))
                    {
                        Check.True(svc.CleanupPacer.PressureSource != null, "watches its own queue by default");
                        Check.Equal(0.0, svc.QueueFill, "idle queue is empty");

                        double fill = 0.9;
                        svc.CleanupPacer.PressureSource = () => Volatile.Read(ref fill);
                        svc.CleanupPacer.PressurePollInterval = TimeSpan.FromMilliseconds(20);
                        Task<int> cleanup = svc.RunCleanupAsync();
                        await Task.Delay(500).ConfigureAwait(false);
                        Check.False(cleanup.IsCompleted, "still waiting for the writers");
                        Check.Equal(30L, await db.Client.RequestHistory.CountAsync().ConfigureAwait(false), "nothing deleted while the queue is full");

                        Volatile.Write(ref fill, 0.0);
                        Check.Equal(25, await cleanup.ConfigureAwait(false), "trimmed once the queue drained");
                        Check.True(svc.CleanupPacer.PressureWaitTime >= TimeSpan.FromMilliseconds(400), "wait counted: " + svc.CleanupPacer.PressureWaitTime);
                    }
                }),
            };
        }

        #endregion

        #region Pacer-Helpers

        private static string Describe(List<int> sizes)
        {
            return String.Join(",", sizes);
        }

        // A chunked delete of a fixed number of rows on a manual clock: each statement advances the clock by its rows
        // times a per-row cost; the pacer's waits advance it too, and the pauses after statements are recorded.
        // Optional writer pressure: Fill is read by the pacer, drops to 0 after ReleaseAfterPolls polls of one wait,
        // and rises to 0.9 again at statement RaiseOnStatement.
        private sealed class FakeCleanup
        {
            public PolicyTestKit.ManualClock Clock { get; } = new PolicyTestKit.ManualClock();
            public HistoryCleanupPacer Pacer { get; set; }
            public List<int> Sizes { get; } = new List<int>();
            public List<TimeSpan> Durations { get; } = new List<TimeSpan>();
            public List<TimeSpan> Waits { get; } = new List<TimeSpan>();
            public List<double> FillAtStatement { get; } = new List<double>();
            public double Fill { get; set; } = 0;
            public int ReleaseAfterPolls { get; set; } = 0;
            public int RaiseOnStatement { get; set; } = 0;
            public int CancelOnStatement { get; set; } = 0;
            public CancellationTokenSource? Cancel { get; set; } = null;
            public int PressureEpisodes { get; private set; } = 0;

            private readonly double _MsPerRow;
            private int _Remaining;
            private int _Polls = 0;
            private bool _Waiting = false;

            public FakeCleanup(int rows, double msPerRow)
            {
                _Remaining = rows;
                _MsPerRow = msPerRow;
                Pacer = new HistoryCleanupPacer();
                Pacer.Clock = Clock.Func();
                Pacer.Delay = DelayAsync;
                Pacer.PressureSource = ReadFill;
            }

            public Task<int> DeleteAsync(int size, CancellationToken token)
            {
                Sizes.Add(size);
                FillAtStatement.Add(Fill);
                _Waiting = false;
                int deleted = Math.Min(size, _Remaining);
                _Remaining -= deleted;
                TimeSpan duration = TimeSpan.FromMilliseconds(deleted * _MsPerRow);
                Durations.Add(duration);
                Clock.Now = Clock.Now + duration;
                if (Sizes.Count == RaiseOnStatement)
                {
                    Fill = 0.9;
                    _Polls = 0;
                }
                if (Sizes.Count == CancelOnStatement) Cancel?.Cancel();
                return Task.FromResult(deleted);
            }

            private double ReadFill()
            {
                if (Fill > 0.25 && !_Waiting)
                {
                    _Waiting = true;
                    PressureEpisodes++;
                }
                return Fill;
            }

            private Task DelayAsync(TimeSpan delay, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Clock.Now = Clock.Now + delay;
                if (_Waiting)
                {
                    _Polls++;
                    if (_Polls >= ReleaseAfterPolls)
                    {
                        Fill = 0;
                        _Polls = 0;
                    }
                }
                else
                {
                    Waits.Add(delay);
                }
                return Task.CompletedTask;
            }
        }

        #endregion
    }
}
