namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;

    /// <summary>
    /// Reads the seconds before the first error of a failed level and says which side stalled: the harness (which hosts
    /// the stub origins), the gateway, or the path between them. Each indicator is one sentence prefixed with its side in
    /// brackets. These are pointers for a person reading the evidence, not a verdict. Pure functions; thread safe.
    /// </summary>
    public static class StallIndicators
    {
        #region Public-Members

        /// <summary>
        /// Seconds before the first error that are read. The bench origins need two failed checks at 1 s, so the cause
        /// starts two to three seconds before the first 502; 8 leaves room.
        /// </summary>
        public const int LookBackSeconds = 8;

        /// <summary>
        /// Harness tick lag, GC pause in one second, or liveness latency at or above this counts as a stall, milliseconds.
        /// </summary>
        public const double StallMs = 250;

        /// <summary>
        /// A gap between health check arrivals at or above this means the gateway's probes stopped arriving,
        /// milliseconds (the interval is 1,000).
        /// </summary>
        public const double ProbeGapMs = 1800;

        /// <summary>
        /// Harness thread pool queue length at or above this counts as starvation.
        /// </summary>
        public const long QueueLength = 500;

        /// <summary>
        /// Gateway-side signs within this many seconds of a harness stall are not counted: they follow from the stall.
        /// </summary>
        public const int ClearanceSeconds = 2;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Evaluate the seconds from <see cref="LookBackSeconds"/> before the first error to one second after it.
        /// </summary>
        /// <param name="seconds">Every second of the level, oldest first.</param>
        /// <param name="firstErrorUtc">Start of the first second with an error, or null.</param>
        /// <returns>Indicators, the summary line last. Never null; empty when there was no error.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="seconds"/> is null.</exception>
        public static List<string> Evaluate(IReadOnlyList<TimelineSecond> seconds, DateTime? firstErrorUtc)
        {
            ArgumentNullException.ThrowIfNull(seconds);
            List<string> found = new List<string>();
            if (!firstErrorUtc.HasValue) return found;

            DateTime from = firstErrorUtc.Value.AddSeconds(-LookBackSeconds);
            DateTime to = firstErrorUtc.Value.AddSeconds(1);
            List<TimelineSecond> window = seconds.Where(r => r.Utc >= from && r.Utc <= to).ToList();
            if (window.Count == 0) return found;

            List<TimelineSecond> harnessStalled = window.Where(HarnessStalled).ToList();
            bool harness = harnessStalled.Count > 0;
            if (harness)
            {
                found.Add("[harness] The harness process (load client and stub origins) stalled: " + String.Join("; ", harnessStalled.Select(DescribeHarness))
                    + ". Health checks answered late by the stubs time out at the gateway, which then marks every origin unhealthy together. Gateway-side signs within "
                    + ClearanceSeconds + " s of these seconds are not counted.");
            }

            // Gateway-side signs count only away from a harness stall: a frozen stub records no arrival and answers late,
            // which looks the same from the gateway.
            List<DateTime> stalls = harnessStalled.Select(r => r.Utc).ToList();
            Func<TimelineSecond, bool> clear = r => !stalls.Any(t => Math.Abs((t - r.Utc).TotalSeconds) <= ClearanceSeconds);

            List<TimelineSecond> gaps = window.Where(r => r.MaxProbeGapMs.HasValue && r.MaxProbeGapMs.Value >= ProbeGapMs && clear(r)).ToList();
            if (gaps.Count > 0)
            {
                found.Add("[gateway] Health checks stopped arriving at the stubs while the harness ran on time: longest gap "
                    + F(gaps.Max(r => r.MaxProbeGapMs!.Value)) + " ms at " + Times(gaps) + ". The gateway did not send its probes (its health check loop or thread pool stalled), or could not connect.");
            }

            List<TimelineSecond> late = window.Where(r => r.MaxArrivalToRecordedMs.HasValue && r.MaxArrivalToRecordedMs.Value >= StallMs && r.StubMaxHandleMs < 50 && clear(r)).ToList();
            if (late.Count > 0)
            {
                found.Add("[gateway or network] Probes reached the stubs and were answered within 50 ms, but the gateway recorded the result up to "
                    + F(late.Max(r => r.MaxArrivalToRecordedMs!.Value)) + " ms later at " + Times(late)
                    + ". The response's way back (loopback) or the gateway's continuation after it (thread pool) was slow.");
            }

            int withoutArrival = window.Where(clear).Sum(r => r.ChecksFailedWithoutArrival);
            if (withoutArrival > 0)
            {
                found.Add("[gateway or network] " + withoutArrival + " failed health checks have no arrival at the stub in the "
                    + F(TimelineBuilder.MatchWindowMs) + " ms before them: the probe never reached the stub (not sent, or the connection failed). The server log names the error.");
            }

            List<TimelineSecond> slowLiveness = window.Where(r => ((r.LivenessMaxMs.HasValue && r.LivenessMaxMs.Value >= StallMs) || r.LivenessFailed > 0) && clear(r)).ToList();
            if (slowLiveness.Count > 0)
            {
                found.Add("[gateway] The gateway's liveness route answered slowly or not at all while the harness ran on time: "
                    + String.Join("; ", slowLiveness.Select(r => Time(r) + " " + (r.LivenessMaxMs.HasValue ? F(r.LivenessMaxMs.Value) + " ms" : "no answer") + (r.LivenessFailed > 0 ? ", " + r.LivenessFailed + " failed" : ""))) + ".");
            }

            List<TimelineSecond> idleServer = window.Where(r => r.ServerCpuPercent.HasValue && r.ServerCpuPercent.Value < 5 && (r.Ok + r.Failed) > 0).ToList();
            if (idleServer.Count > 0)
            {
                found.Add("[gateway] The Switchboard process used under 5% of a core while load was running at " + Times(idleServer)
                    + ": it was blocked or not scheduled, not busy.");
            }

            if (found.Count == 0)
            {
                found.Add("[none] No indicator fired in the " + LookBackSeconds + " s before the first error: the harness ran on time, health checks kept arriving and completing, and the gateway answered liveness. Read the server log in server/logs for the first unhealthy origin.");
            }
            else
            {
                List<string> sides = found.Select(f => f.Substring(1, f.IndexOf(']') - 1)).Distinct().ToList();
                found.Add("Points at: " + String.Join(", then ", sides) + ".");
            }
            return found;
        }

        #endregion

        #region Private-Methods

        private static bool HarnessStalled(TimelineSecond r)
        {
            return (r.TickLagMaxMs.HasValue && r.TickLagMaxMs.Value >= StallMs)
                || (r.HarnessGcPauseMs.HasValue && r.HarnessGcPauseMs.Value >= StallMs)
                || (r.ThreadPoolQueueMax.HasValue && r.ThreadPoolQueueMax.Value >= QueueLength);
        }

        private static string DescribeHarness(TimelineSecond r)
        {
            List<string> parts = new List<string>();
            if (r.TickLagMaxMs.HasValue && r.TickLagMaxMs.Value >= StallMs) parts.Add("tick " + F(r.TickLagMaxMs.Value) + " ms late");
            if (r.HarnessGcPauseMs.HasValue && r.HarnessGcPauseMs.Value >= StallMs) parts.Add("GC paused " + F(r.HarnessGcPauseMs.Value) + " ms");
            if (r.ThreadPoolQueueMax.HasValue && r.ThreadPoolQueueMax.Value >= QueueLength) parts.Add("thread pool queue " + r.ThreadPoolQueueMax.Value);
            return Time(r) + " " + String.Join(", ", parts);
        }

        private static string Times(List<TimelineSecond> rows)
        {
            return String.Join(", ", rows.Select(Time));
        }

        private static string Time(TimelineSecond r)
        {
            return r.Utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static string F(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
