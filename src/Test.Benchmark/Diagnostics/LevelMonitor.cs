namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Client.ServerSettings;
    using Test.Benchmark.Metrics;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Watches one HTTP load level, warmup included, second by second, so that a level with errors can be explained
    /// afterwards (<see cref="EvidenceWriter"/>):
    /// <list type="bullet">
    /// <item>the load client: sends, completions, failures, in flight (as the level's <see cref="ITimelineSink"/>);</item>
    /// <item>the harness process: GC pause time, thread pool queue, how late a 100 ms tick runs, CPU;</item>
    /// <item>the Switchboard process: CPU and threads;</item>
    /// <item>the gateway: <c>/_sb/health</c> latency every 250 ms, <c>analytics/live</c> (in flight, open connections)
    /// and <c>origins/health</c> (health, and every health check result with its time) every second, each on its own
    /// HTTP client so the load's connection pool cannot delay them;</item>
    /// <item>the stub origins: requests and slowest handler per second, and every health check as it arrived.</item>
    /// </list>
    /// The pollers run on the harness's thread pool, so a stalled harness also delays them; the tick lag and the thread
    /// pool queue say when that happened. Thread safe.
    /// </summary>
    public sealed class LevelMonitor : ITimelineSink, IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Level key, <c>{arm}/{mode}/{level}</c>. Never null.
        /// </summary>
        public string Key { get; }

        #endregion

        #region Private-Members

        private const int _TickMs = 100;
        private const int _LivenessIntervalMs = 250;
        private const int _ManagementIntervalMs = 1000;

        private readonly BenchStack _Stack;
        private readonly object _Lock = new object();
        private readonly Dictionary<long, TimelineSecond> _Rows = new Dictionary<long, TimelineSecond>();
        private readonly Dictionary<string, GatewayHealthCheck> _Checks = new Dictionary<string, GatewayHealthCheck>(StringComparer.Ordinal);
        private readonly List<string> _Notes = new List<string>();
        private readonly HashSet<string> _HttpOrigins;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly HttpClient _Liveness;
        private readonly HttpClient _Management;
        private Thread? _Vitals = null;
        private Task? _LivenessLoop = null;
        private Task? _ManagementLoop = null;
        private DateTime _StartedUtc = DateTime.UtcNow;
        private DateTime? _MeasuredUtc = null;
        private DateTime _EndedUtc = DateTime.UtcNow;
        private int _Stopped = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a monitor for a level. Nothing runs until <see cref="Start"/>.
        /// </summary>
        /// <param name="stack">The running stack.</param>
        /// <param name="key">Level key.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public LevelMonitor(BenchStack stack, string key)
        {
            _Stack = stack ?? throw new ArgumentNullException(nameof(stack));
            Key = key ?? throw new ArgumentNullException(nameof(key));
            _HttpOrigins = new HashSet<string>(stack.Topology.AllOrigins().Select(o => o.Id), StringComparer.Ordinal);
            _Liveness = SwitchboardClient.CreateHttpClient(2, 10);
            _Management = SwitchboardClient.CreateHttpClient(2, 10);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start recording: the stubs' activity logs, the vitals thread, and the gateway pollers (when the server runs).
        /// </summary>
        public void Start()
        {
            _StartedUtc = DateTime.UtcNow;
            foreach (HttpStubOrigin stub in HttpStubs()) stub.Activity.Enabled = true;
            _Vitals = new Thread(VitalsLoop) { IsBackground = true, Name = "level-monitor", Priority = ThreadPriority.AboveNormal };
            _Vitals.Start();
            if (_Stack.Server != null && _Stack.Server.IsRunning && _Stack.Topology.HttpListeners.Count > 0)
            {
                _LivenessLoop = Task.Run(() => LivenessLoopAsync(_Cts.Token));
                _ManagementLoop = Task.Run(() => ManagementLoopAsync(_Cts.Token));
            }
        }

        /// <summary>
        /// Mark the start of the measured window (the end of the warmup).
        /// </summary>
        public void MarkMeasured()
        {
            _MeasuredUtc = DateTime.UtcNow;
        }

        /// <summary>
        /// Stop recording, take a last <c>origins/health</c> poll, and build the evidence.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The level's evidence, timeline built and indicators evaluated. Never null.</returns>
        public async Task<LevelEvidence> StopAsync(CancellationToken token)
        {
            if (Interlocked.Exchange(ref _Stopped, 1) == 0)
            {
                _EndedUtc = DateTime.UtcNow;
                _Cts.Cancel();
                await WaitQuietlyAsync(_LivenessLoop).ConfigureAwait(false);
                await WaitQuietlyAsync(_ManagementLoop).ConfigureAwait(false);
                _Vitals?.Join(2000);
                foreach (HttpStubOrigin stub in HttpStubs()) stub.Activity.Enabled = false;
                if (_LivenessLoop != null) await PollOriginsAsync(token).ConfigureAwait(false);
            }

            LevelEvidence evidence = new LevelEvidence
            {
                Key = Key,
                StartedUtc = _StartedUtc,
                MeasuredUtc = _MeasuredUtc,
                EndedUtc = _EndedUtc
            };
            List<HttpStubOrigin> stubs = HttpStubs();
            foreach (HttpStubOrigin stub in stubs) evidence.HealthArrivals.AddRange(stub.Activity.HealthArrivals(_StartedUtc, _EndedUtc.AddSeconds(2)));

            Dictionary<long, TimelineSecond> rows;
            lock (_Lock)
            {
                rows = new Dictionary<long, TimelineSecond>(_Rows);
                evidence.GatewayChecks = _Checks.Values.Where(c => c.AtUtc >= _StartedUtc.AddMilliseconds(TimelineBuilder.MatchWindowMs) && c.AtUtc <= _EndedUtc.AddSeconds(2))
                    .OrderBy(c => c.AtUtc).ThenBy(c => c.OriginId, StringComparer.Ordinal).ToList();
                evidence.CollectionNotes.AddRange(_Notes);
            }

            Dictionary<string, SecondRing> rings = stubs.ToDictionary(s => s.Id, s => s.Activity.Requests, StringComparer.Ordinal);
            List<string> originIds = stubs.Select(s => s.Id).ToList();
            TimelineBuilder.Build(evidence, rows, originIds, rings);
            evidence.Indicators = StallIndicators.Evaluate(evidence.Seconds, evidence.FirstErrorUtc);
            return evidence;
        }

        /// <inheritdoc />
        public void OnSent()
        {
            long second = SecondRing.UnixSecond(DateTime.UtcNow);
            lock (_Lock)
            {
                Row(second).Sent++;
            }
        }

        /// <inheritdoc />
        public void OnSuccess(double latencyMs)
        {
            long second = SecondRing.UnixSecond(DateTime.UtcNow);
            lock (_Lock)
            {
                TimelineSecond row = Row(second);
                row.Ok++;
                if (latencyMs > row.ClientMaxMs) row.ClientMaxMs = latencyMs;
            }
        }

        /// <inheritdoc />
        public void OnFailure(string kind)
        {
            long second = SecondRing.UnixSecond(DateTime.UtcNow);
            lock (_Lock)
            {
                TimelineSecond row = Row(second);
                row.Failed++;
                row.Errors.TryGetValue(kind, out long count);
                row.Errors[kind] = count + 1;
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _Stopped, 1) == 0)
            {
                _Cts.Cancel();
                await WaitQuietlyAsync(_LivenessLoop).ConfigureAwait(false);
                await WaitQuietlyAsync(_ManagementLoop).ConfigureAwait(false);
                _Vitals?.Join(2000);
                foreach (HttpStubOrigin stub in HttpStubs()) stub.Activity.Enabled = false;
            }
            _Liveness.Dispose();
            _Management.Dispose();
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private List<HttpStubOrigin> HttpStubs()
        {
            return _Stack.Stubs.Stubs.OfType<HttpStubOrigin>().ToList();
        }

        private TimelineSecond Row(long second)
        {
            if (!_Rows.TryGetValue(second, out TimelineSecond? row))
            {
                row = new TimelineSecond { Utc = SecondRing.FromUnixSecond(second) };
                _Rows[second] = row;
            }
            return row;
        }

        private void VitalsLoop()
        {
            CancellationToken token = _Cts.Token;
            ServerProcess? server = _Stack.Server;
            long currentSecond = SecondRing.UnixSecond(DateTime.UtcNow);
            long lastTick = Stopwatch.GetTimestamp();
            long secondStart = lastTick;
            TimeSpan lastPause = GC.GetTotalPauseDuration();
            int lastGen2 = GC.CollectionCount(2);
            TimeSpan lastCpu = Environment.CpuUsage.TotalTime;
            TimeSpan? lastServerCpu = server?.ProcessorTime();

            while (!token.WaitHandle.WaitOne(_TickMs))
            {
                long now = Stopwatch.GetTimestamp();
                double lagMs = Math.Max(0, Stopwatch.GetElapsedTime(lastTick, now).TotalMilliseconds - _TickMs);
                lastTick = now;
                long second = SecondRing.UnixSecond(DateTime.UtcNow);
                long queue = ThreadPool.PendingWorkItemCount;
                int threads = ThreadPool.ThreadCount;

                lock (_Lock)
                {
                    // A late tick covers every second the harness did not run in, so a stall marks the seconds it spanned.
                    long stallStart = lagMs >= 1 ? SecondRing.UnixSecond(DateTime.UtcNow.AddMilliseconds(-lagMs)) : second;
                    for (long s = stallStart; s <= second; s++)
                    {
                        TimelineSecond covered = Row(s);
                        covered.TickLagMaxMs = Math.Max(covered.TickLagMaxMs ?? 0, lagMs);
                    }
                    TimelineSecond row = Row(second);
                    row.ThreadPoolQueueMax = Math.Max(row.ThreadPoolQueueMax ?? 0, queue);
                    row.ThreadPoolThreads = threads;
                }

                if (second == currentSecond) continue;

                // The second just ended: GC pause and CPU since the last boundary go to it.
                double wallMs = Math.Max(1, Stopwatch.GetElapsedTime(secondStart, now).TotalMilliseconds);
                secondStart = now;
                TimeSpan pause = GC.GetTotalPauseDuration();
                int gen2 = GC.CollectionCount(2);
                TimeSpan cpu = Environment.CpuUsage.TotalTime;
                TimeSpan? serverCpu = server?.ProcessorTime();
                int? serverThreads = server?.ThreadCount();
                lock (_Lock)
                {
                    TimelineSecond ended = Row(currentSecond);
                    ended.HarnessGcPauseMs = (pause - lastPause).TotalMilliseconds;
                    ended.HarnessGen2 = gen2 - lastGen2;
                    ended.HarnessCpuPercent = (cpu - lastCpu).TotalMilliseconds / wallMs * 100.0;
                    if (serverCpu.HasValue && lastServerCpu.HasValue) ended.ServerCpuPercent = (serverCpu.Value - lastServerCpu.Value).TotalMilliseconds / wallMs * 100.0;
                    ended.ServerThreads = serverThreads;
                }
                lastPause = pause;
                lastGen2 = gen2;
                lastCpu = cpu;
                lastServerCpu = serverCpu;
                currentSecond = second;
            }
        }

        private async Task LivenessLoopAsync(CancellationToken token)
        {
            string url = SwitchboardClient.LivenessUrl(_Stack.Topology.HttpListeners[0]);
            while (!token.IsCancellationRequested)
            {
                long start = Stopwatch.GetTimestamp();
                long second = SecondRing.UnixSecond(DateTime.UtcNow);
                bool ok = false;
                try
                {
                    using (HttpResponseMessage response = await _Liveness.GetAsync(url, token).ConfigureAwait(false))
                    {
                        ok = (int)response.StatusCode == 200;
                    }
                }
                catch (HttpRequestException)
                {
                }
                catch (TaskCanceledException) when (!token.IsCancellationRequested)
                {
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                lock (_Lock)
                {
                    TimelineSecond row = Row(second);
                    row.LivenessProbes++;
                    if (!ok) row.LivenessFailed++;
                    row.LivenessMaxMs = Math.Max(row.LivenessMaxMs ?? 0, ms);
                }

                if (!await DelayAsync(_LivenessIntervalMs - (int)ms, token).ConfigureAwait(false)) return;
            }
        }

        private async Task ManagementLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                long start = Stopwatch.GetTimestamp();
                await PollLiveAsync(token).ConfigureAwait(false);
                await PollOriginsAsync(token).ConfigureAwait(false);
                int elapsed = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (!await DelayAsync(_ManagementIntervalMs - elapsed, token).ConfigureAwait(false)) return;
            }
        }

        private async Task PollLiveAsync(CancellationToken token)
        {
            long start = Stopwatch.GetTimestamp();
            long second = SecondRing.UnixSecond(DateTime.UtcNow);
            string? body = await GetManagementAsync("analytics/live", token).ConfigureAwait(false);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long? active = null;
            long? open = null;
            if (body != null)
            {
                try
                {
                    using (JsonDocument doc = JsonDocument.Parse(body))
                    {
                        active = ReadLong(doc.RootElement, "ActiveRequests");
                        open = ReadLong(doc.RootElement, "OpenConnections");
                    }
                }
                catch (JsonException e)
                {
                    Note("analytics/live did not parse: " + e.Message);
                }
            }

            lock (_Lock)
            {
                TimelineSecond row = Row(second);
                row.ManagementMs = Math.Max(row.ManagementMs ?? 0, ms);
                if (active.HasValue) row.GatewayActiveRequests = active;
                if (open.HasValue) row.GatewayOpenConnections = open;
            }
        }

        private async Task PollOriginsAsync(CancellationToken token)
        {
            long second = SecondRing.UnixSecond(DateTime.UtcNow);
            string? body = await GetManagementAsync("origins/health?maxResults=1000", token).ConfigureAwait(false);
            if (body == null) return;

            int unhealthy = 0;
            List<GatewayHealthCheck> checks = new List<GatewayHealthCheck>();
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(body))
                {
                    if (!doc.RootElement.TryGetProperty("Objects", out JsonElement objects) || objects.ValueKind != JsonValueKind.Array) return;
                    foreach (JsonElement origin in objects.EnumerateArray())
                    {
                        string id = origin.TryGetProperty("Identifier", out JsonElement idElement) ? idElement.GetString() ?? "" : "";
                        if (!_HttpOrigins.Contains(id)) continue;
                        if (origin.TryGetProperty("IsHealthy", out JsonElement healthy) && healthy.ValueKind == JsonValueKind.False) unhealthy++;
                        if (!origin.TryGetProperty("History", out JsonElement history) || history.ValueKind != JsonValueKind.Array) continue;
                        foreach (JsonElement record in history.EnumerateArray())
                        {
                            if (!record.TryGetProperty("TimestampUtc", out JsonElement at) || at.ValueKind != JsonValueKind.String) continue;
                            if (!DateTime.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime atUtc)) continue;
                            bool success = record.TryGetProperty("Success", out JsonElement s) && s.ValueKind == JsonValueKind.True;
                            checks.Add(new GatewayHealthCheck { OriginId = id, AtUtc = atUtc, Success = success });
                        }
                    }
                }
            }
            catch (JsonException e)
            {
                Note("origins/health did not parse: " + e.Message);
                return;
            }

            lock (_Lock)
            {
                Row(second).UnhealthyOrigins = unhealthy;
                foreach (GatewayHealthCheck c in checks)
                {
                    string key = c.OriginId + "|" + c.AtUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                    if (!_Checks.ContainsKey(key)) _Checks[key] = c;
                }
            }
        }

        private async Task<string?> GetManagementAsync(string pathAndQuery, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, SwitchboardClient.ManagementUrl(_Stack.Topology, pathAndQuery)))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServerManagementSection.BenchAdminToken);
                try
                {
                    using (HttpResponseMessage response = await _Management.SendAsync(request, token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) return null;
                        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    }
                }
                catch (HttpRequestException)
                {
                    return null;
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }

        private void Note(string text)
        {
            lock (_Lock)
            {
                if (_Notes.Count < 20 && !_Notes.Contains(text)) _Notes.Add(text);
            }
        }

        private static long? ReadLong(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long result) ? result : null;
        }

        private static async Task<bool> DelayAsync(int ms, CancellationToken token)
        {
            try
            {
                if (ms > 0) await Task.Delay(ms, token).ConfigureAwait(false);
                return !token.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private static async Task WaitQuietlyAsync(Task? task)
        {
            if (task == null) return;
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        #endregion
    }
}
