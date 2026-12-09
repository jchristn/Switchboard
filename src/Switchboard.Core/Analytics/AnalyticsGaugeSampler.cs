#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// The gauge sampler (ANALYTICS.md, Gauges; ../../../archive/V7_ANALYTICS_PLAN.md F3): every <c>Analytics.SampleIntervalSeconds</c> it
    /// reads every gauge, folds each reading into the open bucket of every tier (last, minimum, maximum, sum, count), and
    /// writes the open buckets to <c>analytics_samples</c>. <c>Shared</c> gauges are sampled only while this instance is
    /// the shared sampler (<see cref="AnalyticsReader.SharedSampler"/>: the live instance with the lowest identifier,
    /// or this one while no instance has flushed). On first use of a bucket, this instance's stored rows of it are read
    /// back, so a restart inside a bucket adds to it. A failed write keeps the buckets for the next one. Thread-safe.
    /// </summary>
    public sealed class AnalyticsGaugeSampler : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// This instance's identifier.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// Samples taken.
        /// </summary>
        public long Samples
        {
            get { return Interlocked.Read(ref _Samples); }
        }

        /// <summary>
        /// Writes that failed (their buckets were kept for the next write).
        /// </summary>
        public long WriteFailures
        {
            get { return Interlocked.Read(ref _WriteFailures); }
        }

        /// <summary>
        /// Whether this instance sampled the <c>Shared</c> gauges at the last sample.
        /// </summary>
        public bool IsSharedSampler
        {
            get { return Volatile.Read(ref _IsSharedSampler) == 1; }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[AnalyticsGaugeSampler] ";
        private const int MaxUnwrittenRows = 100000;

        private readonly SwitchboardSettings _Settings;
        private readonly IDatabaseDriver _Driver;
        private readonly Func<List<AnalyticsGaugeReading>> _Collect;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private readonly SemaphoreSlim _Lock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<int, DateTime> _OpenStart = new Dictionary<int, DateTime>();
        private readonly Dictionary<int, Dictionary<string, AnalyticsSampleRow>> _OpenRows = new Dictionary<int, Dictionary<string, AnalyticsSampleRow>>();
        private readonly List<AnalyticsSampleRow> _Unwritten = new List<AnalyticsSampleRow>();
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();

        private long _Samples = 0;
        private long _WriteFailures = 0;
        private int _IsSharedSampler = 0;
        private Task? _Loop = null;
        private int _Stopped = 0;
        private bool _LastWriteFailed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Live settings (<c>Analytics.Enable</c>, <c>SampleIntervalSeconds</c>).</param>
        /// <param name="driver">Database driver.</param>
        /// <param name="instanceId">This instance's identifier.</param>
        /// <param name="collect">Reads every gauge (usually <see cref="AnalyticsGaugeCollector.Collect"/>).</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="clock">UTC clock; null uses <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when a required argument is null or empty.</exception>
        public AnalyticsGaugeSampler(SwitchboardSettings settings, IDatabaseDriver driver, string instanceId, Func<List<AnalyticsGaugeReading>> collect, LoggingModule? logging, Func<DateTime>? clock = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Driver = driver ?? throw new ArgumentNullException(nameof(driver));
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            InstanceId = instanceId;
            _Collect = collect ?? throw new ArgumentNullException(nameof(collect));
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True once the sampling loop has been started (<see cref="Start"/>). The daemon starts it only while <c>Analytics.Enable</c> is true, or once it is switched on (7.1.0).
        /// </summary>
        public bool IsRunning => Volatile.Read(ref _Loop) != null;

        /// <summary>
        /// Start the background loop. Calling it again does nothing.
        /// </summary>
        public void Start()
        {
            if (_Loop != null) return;
            _Loop = Task.Run(() => LoopAsync(_Cts.Token));
        }

        /// <summary>
        /// Take one sample now and write the open buckets.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the write succeeded.</returns>
        public async Task<bool> SampleAsync(CancellationToken token = default)
        {
            await _Lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                DateTime now = _Clock();
                bool shared = await DecideSharedAsync(now, token).ConfigureAwait(false);
                Volatile.Write(ref _IsSharedSampler, shared ? 1 : 0);

                List<AnalyticsGaugeReading> readings = _Collect();
                List<AnalyticsSampleRow> touched = new List<AnalyticsSampleRow>();
                foreach (int tier in AnalyticsTiers.Minutes)
                {
                    DateTime start = AnalyticsTiers.Floor(now, tier);
                    Dictionary<string, AnalyticsSampleRow> rows = await OpenBucketAsync(tier, start, token).ConfigureAwait(false);
                    foreach (AnalyticsGaugeReading reading in readings)
                    {
                        AnalyticsGaugeDefinition? definition = AnalyticsGaugeNames.Find(reading.Gauge);
                        if (definition == null) continue;
                        if (definition.Scope == GaugeScopeEnum.Shared && !shared) continue;
                        if (Double.IsNaN(reading.Value) || Double.IsInfinity(reading.Value)) continue;
                        string key = reading.RowKey();
                        if (!rows.TryGetValue(key, out AnalyticsSampleRow? row))
                        {
                            row = new AnalyticsSampleRow
                            {
                                BucketMinutes = tier,
                                BucketStartUtc = start,
                                InstanceId = InstanceId,
                                Scope = definition.Scope,
                                Gauge = definition.Name,
                                Listener = reading.Listener,
                                Protocol = reading.Protocol,
                                Endpoint = reading.Endpoint,
                                Origin = reading.Origin,
                                Certificate = reading.Certificate
                            };
                            rows[key] = row;
                        }
                        row.Add(reading.Value);
                    }
                    touched.AddRange(rows.Values);
                }
                Interlocked.Increment(ref _Samples);

                List<AnalyticsSampleRow> write = new List<AnalyticsSampleRow>(_Unwritten);
                foreach (AnalyticsSampleRow row in touched) write.Add(row.Clone());
                try
                {
                    await _Driver.WriteAnalyticsSamplesAsync(write, token).ConfigureAwait(false);
                    _Unwritten.Clear();
                    _LastWriteFailed = false;
                    Switchboard.Core.Telemetry.AnalyticsTelemetry.RecordSamplerRun(true);
                    return true;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    Interlocked.Increment(ref _WriteFailures);
                    _LastWriteFailed = true;
                    Switchboard.Core.Telemetry.AnalyticsTelemetry.RecordSamplerRun(false);
                    _Logging?.Warn(_Header + "sample write failed, kept for the next write: " + e.GetType().Name + ": " + e.Message);
                    return false;
                }
            }
            finally
            {
                _Lock.Release();
            }
        }

        /// <summary>
        /// Prune sample rows past each tier's retention.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        public async Task<int> PruneAsync(CancellationToken token = default)
        {
            DateTime now = _Clock();
            int deleted = 0;
            foreach (int tier in AnalyticsTiers.Minutes)
            {
                DateTime cutoff = AnalyticsTiers.Floor(now - AnalyticsTiers.Retention(_Settings.Analytics, tier), tier);
                deleted += await _Driver.DeleteAnalyticsSamplesOlderThanAsync(tier, cutoff, token).ConfigureAwait(false);
            }
            return deleted;
        }

        /// <summary>
        /// Forget the open buckets (after the analytics tables were cleared), so the next sample starts them over.
        /// </summary>
        public void ResetOpenBuckets()
        {
            _Lock.Wait();
            try
            {
                _OpenStart.Clear();
                _OpenRows.Clear();
                _Unwritten.Clear();
                _LastWriteFailed = false;
            }
            finally
            {
                _Lock.Release();
            }
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref _Stopped, 1) == 1) return;
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            if (_Loop != null)
            {
                try { await _Loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }

        /// <summary>
        /// Stop the loop and release resources.
        /// </summary>
        public void Dispose()
        {
            try
            {
                StopAsync().Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
            }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<bool> DecideSharedAsync(DateTime now, CancellationToken token)
        {
            try
            {
                List<AnalyticsInstanceInfo> instances = await _Driver.ReadAnalyticsInstancesAsync(token).ConfigureAwait(false);
                string? sampler = AnalyticsReader.SharedSampler(instances, now);
                return sampler == null || String.Equals(sampler, InstanceId, StringComparison.Ordinal);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "instances could not be read, shared gauges skipped: " + e.GetType().Name);
                return false;
            }
        }

        private async Task<Dictionary<string, AnalyticsSampleRow>> OpenBucketAsync(int tier, DateTime start, CancellationToken token)
        {
            if (_OpenStart.TryGetValue(tier, out DateTime open) && open == start && _OpenRows.TryGetValue(tier, out Dictionary<string, AnalyticsSampleRow>? current))
                return current;

            // The previous bucket closes; when the last write failed, its rows go with the next write.
            if (_LastWriteFailed && _OpenRows.TryGetValue(tier, out Dictionary<string, AnalyticsSampleRow>? closed))
            {
                foreach (AnalyticsSampleRow row in closed.Values) _Unwritten.Add(row.Clone());
                if (_Unwritten.Count > MaxUnwrittenRows) _Unwritten.RemoveRange(0, _Unwritten.Count - MaxUnwrittenRows);
            }
            Dictionary<string, AnalyticsSampleRow> rows = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
            try
            {
                AnalyticsSampleQuery query = new AnalyticsSampleQuery
                {
                    BucketMinutes = tier,
                    FromUtc = start,
                    ToUtc = start.AddMinutes(tier)
                };
                foreach (AnalyticsSampleRow stored in await _Driver.ReadAnalyticsSamplesAsync(query, token).ConfigureAwait(false))
                {
                    if (!String.Equals(stored.InstanceId, InstanceId, StringComparison.Ordinal)) continue;
                    string key = stored.RowKey();
                    if (rows.TryGetValue(key, out AnalyticsSampleRow? existing)) existing.Merge(stored);
                    else rows[key] = stored;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "open bucket of tier " + tier.ToString(CultureInfo.InvariantCulture) + " could not be read back: " + e.GetType().Name);
            }
            _OpenStart[tier] = start;
            _OpenRows[tier] = rows;
            return rows;
        }

        private async Task LoopAsync(CancellationToken token)
        {
            DateTime nextSample = DateTime.UtcNow;
            DateTime nextPrune = DateTime.UtcNow.AddMinutes(1);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    if (!_Settings.Analytics.Enable) continue;
                    DateTime now = DateTime.UtcNow;
                    if (now >= nextSample)
                    {
                        nextSample = now.AddSeconds(_Settings.Analytics.SampleIntervalSeconds);
                        await SampleAsync(token).ConfigureAwait(false);
                    }
                    if (now >= nextPrune)
                    {
                        nextPrune = now + AnalyticsFlushService.PruneInterval;
                        await PruneAsync(token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "sampler loop error: " + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        #endregion
    }
}
