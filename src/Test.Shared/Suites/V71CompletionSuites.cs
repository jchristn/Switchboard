#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// v7.1.0 plan item E6: request and TCP session completion callbacks (<see cref="SwitchboardCallbacks.RequestCompleted"/>,
    /// <see cref="SwitchboardCallbacks.TcpSessionCompleted"/>), their bounded queue, drops, and shutdown drain.
    /// </summary>
    public static partial class V71CompletionSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_Completion";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "CallbacksDefaults", "No completion callback by default; CompletionQueueCapacity defaults to 10,000 and clamps to 100 and 1,000,000", () =>
                {
                    SwitchboardCallbacks c = new SwitchboardCallbacks();
                    Check.True(c.RequestCompleted == null, "no request callback");
                    Check.True(c.TcpSessionCompleted == null, "no TCP session callback");
                    Check.Equal(10000, c.CompletionQueueCapacity, "default capacity");
                    c.CompletionQueueCapacity = 1;
                    Check.Equal(100, c.CompletionQueueCapacity, "minimum");
                    c.CompletionQueueCapacity = Int32.MaxValue;
                    Check.Equal(1000000, c.CompletionQueueCapacity, "maximum");
                }),

                PolicyTestKit.Case(s, "OriginPath", "The origin path is the target's path without query or fragment, for an absolute URL or a path and query", () =>
                {
                    Check.Equal("/v1/users", GatewayService.PathOf("http://127.0.0.1:8000/v1/users?api_key=secret"), "absolute URL, query dropped");
                    Check.Equal("/prefix/a", GatewayService.PathOf("https://origin.example/prefix/a#frag"), "fragment dropped");
                    Check.Equal("/", GatewayService.PathOf("http://origin.example"), "no path");
                    Check.Equal("/ws/echo", GatewayService.PathOf("/ws/echo?room=1"), "path and query");
                    Check.True(GatewayService.PathOf(null!) == null && GatewayService.PathOf("") == null, "nothing sent");
                }),

                PolicyTestKit.Case(s, "SummaryJson", "Summaries serialize to JSON without State", () =>
                {
                    GatewayRequestSummary r = new GatewayRequestSummary { RequestId = "r1", State = new object(), ResponseSource = ResponseSourceEnum.Hook, HistoryTags = new Dictionary<string, string> { ["tenant"] = "acme" } };
                    string json = JsonSerializer.Serialize(r);
                    Check.False(json.Contains("\"State\"", StringComparison.Ordinal), "request State not serialized");
                    Check.Contains(json, "\"Hook\"", "source as a string");
                    Check.Contains(json, "acme", "tags");
                    TcpSessionSummary t = new TcpSessionSummary { ConnectionId = Guid.NewGuid(), State = "secret-state", CloseReason = TcpCloseReasonEnum.HandlerClosed };
                    string tcp = JsonSerializer.Serialize(t);
                    Check.False(tcp.Contains("secret-state", StringComparison.Ordinal), "TCP State not serialized");
                }),

                PolicyTestKit.AsyncCase(s, "LazyStart", "A dispatcher that was never used has no queue and no consumer, drains at once, and disposes at once", async () =>
                {
                    CompletionDispatcher d = new CompletionDispatcher();
                    Check.False(d.Started, "no queue before the first summary");
                    Check.Equal(0, d.Capacity, "no capacity yet");
                    Check.True(await d.DrainAsync(TimeSpan.Zero), "nothing to drain");
                    d.Dispose(TimeSpan.FromSeconds(5));
                    Check.False(d.Started, "still no queue");
                }),

                PolicyTestKit.AsyncCase(s, "DeliversInOrder", "Every queued summary reaches its callback once, in order, on one consumer", async () =>
                {
                    using CompletionDispatcher d = new CompletionDispatcher();
                    List<string> seen = new List<string>();
                    int concurrent = 0;
                    int maxConcurrent = 0;
                    Action<GatewayRequestSummary> cb = r =>
                    {
                        int now = Interlocked.Increment(ref concurrent);
                        if (now > maxConcurrent) maxConcurrent = now;
                        lock (seen) seen.Add(r.RequestId);
                        Interlocked.Decrement(ref concurrent);
                    };
                    for (int i = 0; i < 500; i++) Check.True(d.Enqueue(cb, new GatewayRequestSummary { RequestId = i.ToString() }, 1000), "queued " + i);
                    Check.True(await d.DrainAsync(TimeSpan.FromSeconds(30)), "drained");
                    Check.Equal(500, seen.Count, "all delivered");
                    for (int i = 0; i < 500; i++) Check.Equal(i.ToString(), seen[i], "order " + i);
                    Check.Equal(1, maxConcurrent, "one at a time");
                    Check.Equal(500L, d.Delivered, "delivered count");
                    Check.Equal(1000, d.Capacity, "capacity from the first summary");
                }),

                PolicyTestKit.AsyncCase(s, "OverflowDropsAndCounts", "A full queue drops and counts; every summary is delivered or counted, and the drop metric moves", async () =>
                {
                    long metricDrops = 0;
                    using MeterListener listener = new MeterListener();
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (instrument.Meter.Name == SwitchboardTelemetry.Meter.Name && instrument.Name == "switchboard_completion_dropped_total") l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => Interlocked.Add(ref metricDrops, value));
                    listener.Start();

                    using CompletionDispatcher d = new CompletionDispatcher();
                    using ManualResetEventSlim gate = new ManualResetEventSlim(false);
                    int delivered = 0;
                    Action<GatewayRequestSummary> cb = r =>
                    {
                        gate.Wait(TimeSpan.FromSeconds(30));
                        Interlocked.Increment(ref delivered);
                    };
                    int queued = 0;
                    for (int i = 0; i < 400; i++)
                    {
                        if (d.Enqueue(cb, new GatewayRequestSummary { RequestId = i.ToString() }, 100)) queued++;
                    }
                    Check.True(d.DroppedRequests >= 400 - 101, "at most the capacity plus the one in the callback was kept (" + d.DroppedRequests + " dropped)");
                    Check.Equal(400L, queued + d.DroppedRequests, "queued or dropped");
                    gate.Set();
                    Check.True(await d.DrainAsync(TimeSpan.FromSeconds(30)), "drained");
                    Check.Equal(queued, delivered, "every queued summary delivered");
                    Check.Equal(400L, delivered + d.DroppedRequests, "exactly one delivery or one counted drop each");
                    Check.True(Interlocked.Read(ref metricDrops) >= d.DroppedRequests, "switchboard_completion_dropped_total counted the drops");
                }),

                PolicyTestKit.AsyncCase(s, "ThrowingCallback", "A throwing callback is counted, never retried, and does not stop the consumer", async () =>
                {
                    using CompletionDispatcher d = new CompletionDispatcher();
                    int calls = 0;
                    Action<TcpSessionSummary> cb = t =>
                    {
                        Interlocked.Increment(ref calls);
                        throw new InvalidOperationException("callback failed");
                    };
                    for (int i = 0; i < 10; i++) d.Enqueue(cb, new TcpSessionSummary { ConnectionId = Guid.NewGuid() }, 100);
                    Check.True(await d.DrainAsync(TimeSpan.FromSeconds(30)), "drained");
                    Check.Equal(10, calls, "one call each, no retry");
                    Check.Equal(10L, d.Failed, "failures counted");
                    int after = 0;
                    d.Enqueue(t => Interlocked.Increment(ref after), new TcpSessionSummary(), 100);
                    Check.True(await d.DrainAsync(TimeSpan.FromSeconds(30)), "drained again");
                    Check.Equal(1, after, "the consumer keeps going");
                }),

                PolicyTestKit.AsyncCase(s, "DisposeDrains", "Dispose waits for queued summaries; summaries after it are counted as dropped", async () =>
                {
                    CompletionDispatcher d = new CompletionDispatcher();
                    int delivered = 0;
                    Action<GatewayRequestSummary> cb = r =>
                    {
                        Thread.Sleep(10);
                        Interlocked.Increment(ref delivered);
                    };
                    for (int i = 0; i < 50; i++) d.Enqueue(cb, new GatewayRequestSummary(), 100);
                    d.Dispose(TimeSpan.FromSeconds(30));
                    Check.Equal(50, delivered, "all delivered before Dispose returned");
                    Check.False(d.Enqueue(cb, new GatewayRequestSummary(), 100), "not queued after Dispose");
                    Check.Equal(1L, d.DroppedRequests, "counted as dropped");
                    await Task.CompletedTask;
                }),

                PolicyTestKit.AsyncCase(s, "DisposeAbandons", "A callback that does not return in time: Dispose counts the rest as dropped, so each summary is delivered or counted", async () =>
                {
                    CompletionDispatcher d = new CompletionDispatcher();
                    using ManualResetEventSlim gate = new ManualResetEventSlim(false);
                    int delivered = 0;
                    Action<GatewayRequestSummary> cb = r =>
                    {
                        gate.Wait(TimeSpan.FromSeconds(30));
                        Interlocked.Increment(ref delivered);
                    };
                    for (int i = 0; i < 20; i++) d.Enqueue(cb, new GatewayRequestSummary(), 100);
                    d.Dispose(TimeSpan.FromMilliseconds(200));
                    gate.Set();
                    DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                    while (d.Pending > 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
                    Check.Equal(0L, d.Pending, "nothing left");
                    Check.True(d.DroppedRequests > 0, "the rest were dropped");
                    Check.Equal(20L, delivered + d.DroppedRequests, "delivered or counted");
                }),

                PolicyTestKit.AsyncCase(s, "SharedQueue", "Request and TCP summaries share one queue and are counted by kind", async () =>
                {
                    using CompletionDispatcher d = new CompletionDispatcher();
                    using ManualResetEventSlim gate = new ManualResetEventSlim(false);
                    ConcurrentQueue<string> kinds = new ConcurrentQueue<string>();
                    Action<GatewayRequestSummary> rc = r => { gate.Wait(TimeSpan.FromSeconds(30)); kinds.Enqueue("request"); };
                    Action<TcpSessionSummary> tc = t => kinds.Enqueue("tcp");
                    d.Enqueue(rc, new GatewayRequestSummary(), 100);
                    for (int i = 0; i < 150; i++) d.Enqueue(tc, new TcpSessionSummary(), 100);
                    Check.True(d.DroppedTcpSessions > 0, "TCP summaries dropped when full");
                    Check.Equal(0L, d.DroppedRequests, "no request dropped");
                    gate.Set();
                    Check.True(await d.DrainAsync(TimeSpan.FromSeconds(30)), "drained");
                    Check.Equal(151L, kinds.Count + d.DroppedTcpSessions, "delivered or counted");
                })
            };

            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 completion callbacks (unit)", cases: cases);
        }

        #endregion
    }
}
