namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Turns what <see cref="LevelMonitor"/> collected into the per-second timeline: matches the gateway's health check
    /// results to the stub arrivals they belong to, computes the gaps between arrivals, and folds the per-origin numbers
    /// into each second. Pure functions; thread safe.
    /// </summary>
    public static class TimelineBuilder
    {
        #region Public-Members

        /// <summary>
        /// How far back from a recorded health check result a stub arrival may be to belong to it, milliseconds: the
        /// bench origins' probe timeout (1,000) plus 500.
        /// </summary>
        public const double MatchWindowMs = 1500;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Fill the evidence's timeline from the collected data. Sets <see cref="LevelEvidence.Seconds"/>,
        /// <see cref="LevelEvidence.Origins"/>, the matches on <see cref="LevelEvidence.GatewayChecks"/>, and the first and
        /// last error times.
        /// </summary>
        /// <param name="evidence">Evidence with <see cref="LevelEvidence.StartedUtc"/>, <see cref="LevelEvidence.EndedUtc"/>,
        /// <see cref="LevelEvidence.HealthArrivals"/>, and <see cref="LevelEvidence.GatewayChecks"/> set.</param>
        /// <param name="rows">Per-second rows by Unix second, with the client, gateway, and harness fields set.</param>
        /// <param name="originIds">HTTP origin identifiers.</param>
        /// <param name="requests">Per-origin request rings (count and slowest handler in microseconds); may miss origins.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static void Build(LevelEvidence evidence, IReadOnlyDictionary<long, TimelineSecond> rows, IReadOnlyList<string> originIds,
            IReadOnlyDictionary<string, SecondRing> requests)
        {
            ArgumentNullException.ThrowIfNull(evidence);
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(originIds);
            ArgumentNullException.ThrowIfNull(requests);

            long from = SecondRing.UnixSecond(evidence.StartedUtc);
            long to = SecondRing.UnixSecond(evidence.EndedUtc);
            Dictionary<long, TimelineSecond> seconds = new Dictionary<long, TimelineSecond>();
            for (long s = from; s <= to; s++)
            {
                TimelineSecond row = rows.TryGetValue(s, out TimelineSecond? existing) ? existing : new TimelineSecond();
                row.Utc = SecondRing.FromUnixSecond(s);
                row.Phase = evidence.MeasuredUtc.HasValue && row.Utc.AddSeconds(1) > evidence.MeasuredUtc.Value ? "measured" : "warmup";
                row.TotalOrigins = originIds.Count;
                seconds[s] = row;
            }

            MatchChecks(evidence.HealthArrivals, evidence.GatewayChecks);

            List<OriginProbeSecond> origins = new List<OriginProbeSecond>();
            foreach (string originId in originIds)
            {
                List<HealthArrival> arrivals = evidence.HealthArrivals.Where(a => a.OriginId == originId).OrderBy(a => a.AtUtc).ToList();
                List<GatewayHealthCheck> checks = evidence.GatewayChecks.Where(c => c.OriginId == originId).ToList();
                requests.TryGetValue(originId, out SecondRing? ring);
                int index = 0;
                DateTime? previous = null;
                for (long s = from; s <= to; s++)
                {
                    DateTime start = SecondRing.FromUnixSecond(s);
                    DateTime end = start.AddSeconds(1) < evidence.EndedUtc ? start.AddSeconds(1) : evidence.EndedUtc;
                    OriginProbeSecond o = new OriginProbeSecond { OriginId = originId, Utc = start };
                    while (index < arrivals.Count && arrivals[index].AtUtc < end)
                    {
                        HealthArrival a = arrivals[index];
                        if (a.AtUtc >= start)
                        {
                            o.Arrivals++;
                            o.MaxHandleMs = Math.Max(o.MaxHandleMs, a.HandleMs);
                            if (previous.HasValue) o.MaxGapMs = Max(o.MaxGapMs, (a.AtUtc - previous.Value).TotalMilliseconds);
                        }
                        previous = a.AtUtc;
                        index++;
                    }
                    if (previous.HasValue && end > previous.Value) o.MaxGapMs = Max(o.MaxGapMs, (end - previous.Value).TotalMilliseconds);

                    foreach (GatewayHealthCheck c in checks.Where(c => c.AtUtc >= start && c.AtUtc < start.AddSeconds(1)))
                    {
                        if (c.Success) o.GatewayOk++;
                        else o.GatewayFailed++;
                        if (!c.Success && !c.ArrivalUtc.HasValue) o.FailedWithoutArrival++;
                        if (c.ArrivalToRecordedMs.HasValue) o.MaxArrivalToRecordedMs = Max(o.MaxArrivalToRecordedMs, c.ArrivalToRecordedMs.Value);
                    }

                    if (ring != null)
                    {
                        o.Requests = ring.Count(s);
                        o.MaxRequestHandleMs = ring.Max(s) / 1000.0;
                    }
                    origins.Add(o);

                    TimelineSecond row = seconds[s];
                    if (o.Arrivals > 0) row.ProbedOrigins++;
                    if (o.MaxGapMs.HasValue) row.MaxProbeGapMs = Max(row.MaxProbeGapMs, o.MaxGapMs.Value);
                    if (o.MaxArrivalToRecordedMs.HasValue) row.MaxArrivalToRecordedMs = Max(row.MaxArrivalToRecordedMs, o.MaxArrivalToRecordedMs.Value);
                    row.GatewayChecksOk += o.GatewayOk;
                    row.GatewayChecksFailed += o.GatewayFailed;
                    row.ChecksFailedWithoutArrival += o.FailedWithoutArrival;
                    row.StubRequests += o.Requests;
                    row.StubMaxHandleMs = Math.Max(row.StubMaxHandleMs, o.MaxRequestHandleMs);
                }
            }

            List<TimelineSecond> ordered = seconds.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
            if (ordered.Any(r => r.Sent > 0))
            {
                long inFlight = 0;
                foreach (TimelineSecond r in ordered)
                {
                    inFlight += r.Sent - r.Ok - r.Failed;
                    r.InFlight = Math.Max(0, inFlight);
                }
            }

            evidence.Seconds = ordered;
            evidence.Origins = origins;
            List<TimelineSecond> failing = ordered.Where(r => r.Failed > 0).ToList();
            evidence.FirstErrorUtc = failing.Count > 0 ? failing[0].Utc : null;
            evidence.LastErrorUtc = failing.Count > 0 ? failing[failing.Count - 1].Utc : null;
        }

        /// <summary>
        /// Match each recorded health check, oldest first, to the latest stub arrival of its origin at or before it and at
        /// most <see cref="MatchWindowMs"/> before it, unless an earlier check already took that arrival (then the probe
        /// never arrived). Sets <see cref="GatewayHealthCheck.ArrivalUtc"/> and
        /// <see cref="GatewayHealthCheck.ArrivalToRecordedMs"/>; checks with no such arrival keep null.
        /// </summary>
        /// <param name="arrivals">Stub arrivals.</param>
        /// <param name="checks">Recorded checks.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static void MatchChecks(IReadOnlyList<HealthArrival> arrivals, IReadOnlyList<GatewayHealthCheck> checks)
        {
            ArgumentNullException.ThrowIfNull(arrivals);
            ArgumentNullException.ThrowIfNull(checks);
            foreach (IGrouping<string, GatewayHealthCheck> group in checks.GroupBy(c => c.OriginId))
            {
                List<HealthArrival> mine = arrivals.Where(a => a.OriginId == group.Key).OrderBy(a => a.AtUtc).ToList();
                bool[] used = new bool[mine.Count];
                foreach (GatewayHealthCheck c in group.OrderBy(c => c.AtUtc))
                {
                    c.ArrivalUtc = null;
                    c.ArrivalToRecordedMs = null;
                    for (int i = mine.Count - 1; i >= 0; i--)
                    {
                        if (mine[i].AtUtc > c.AtUtc) continue;
                        if ((c.AtUtc - mine[i].AtUtc).TotalMilliseconds > MatchWindowMs) break;
                        if (used[i]) break;
                        used[i] = true;
                        c.ArrivalUtc = mine[i].AtUtc;
                        c.ArrivalToRecordedMs = (c.AtUtc - mine[i].AtUtc).TotalMilliseconds;
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// The seconds around the failure, for the report: from <paramref name="before"/> seconds before the first error
        /// to <paramref name="after"/> seconds after the last, at most <paramref name="maxRows"/> rows (the rows after the
        /// first error are cut first).
        /// </summary>
        /// <param name="evidence">Built evidence.</param>
        /// <param name="before">Seconds before the first error. Minimum 0.</param>
        /// <param name="after">Seconds after the last error. Minimum 0.</param>
        /// <param name="maxRows">Most rows. Minimum 1.</param>
        /// <returns>Rows, oldest first. Empty when there was no error. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="evidence"/> is null.</exception>
        public static List<TimelineSecond> Window(LevelEvidence evidence, int before, int after, int maxRows)
        {
            ArgumentNullException.ThrowIfNull(evidence);
            if (!evidence.FirstErrorUtc.HasValue || !evidence.LastErrorUtc.HasValue) return new List<TimelineSecond>();
            DateTime from = evidence.FirstErrorUtc.Value.AddSeconds(-Math.Max(0, before));
            DateTime to = evidence.LastErrorUtc.Value.AddSeconds(Math.Max(0, after));
            return evidence.Seconds.Where(r => r.Utc >= from && r.Utc <= to).Take(Math.Max(1, maxRows)).ToList();
        }

        #endregion

        #region Private-Methods

        private static double Max(double? current, double value)
        {
            return current.HasValue ? Math.Max(current.Value, value) : value;
        }

        #endregion
    }
}
