namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;

    /// <summary>
    /// Renders timeline seconds as a Markdown table, with a legend. Stateless; thread safe.
    /// </summary>
    public static class TimelineRenderer
    {
        #region Public-Methods

        /// <summary>
        /// Append the legend and the table.
        /// </summary>
        /// <param name="sb">Target.</param>
        /// <param name="rows">Seconds, oldest first.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static void Render(StringBuilder sb, IReadOnlyList<TimelineSecond> rows)
        {
            ArgumentNullException.ThrowIfNull(sb);
            ArgumentNullException.ThrowIfNull(rows);
            sb.AppendLine("Client: sent, ok, failed (main kind), in flight, slowest ms. Gateway: `/_sb/health` slowest ms (failed), `analytics/live` ActiveRequests and call ms, unhealthy HTTP origins, health checks recorded ok/failed (failed with no stub arrival), slowest stub-arrival-to-recorded ms. Stubs: origins that got a health check / all, longest gap between health checks ms, requests, slowest handler ms. Harness: GC pause ms, thread pool queue, monitor tick late ms, CPU %. Server: CPU %. Empty: not measured.");
            sb.AppendLine();
            sb.AppendLine("| UTC | Phase | Sent | Ok | Failed | In flight | Client max ms | Liveness ms | GW active | Mgmt ms | Unhealthy | Checks ok/fail | Probe to recorded ms | Probed | Probe gap ms | Stub req | Stub max ms | GC pause ms | TP queue | Tick late ms | Harness CPU % | Server CPU % |");
            sb.AppendLine("|---|---|---:|---:|---|---:|---:|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (TimelineSecond r in rows)
            {
                string mainError = r.Errors.Count > 0 ? " (" + r.Errors.OrderByDescending(kv => kv.Value).First().Key + ")" : "";
                string liveness = r.LivenessMaxMs.HasValue ? F(r.LivenessMaxMs.Value, "0.0") + (r.LivenessFailed > 0 ? " (" + r.LivenessFailed + " failed)" : "") : "";
                string checks = r.GatewayChecksOk + r.GatewayChecksFailed > 0
                    ? r.GatewayChecksOk + "/" + r.GatewayChecksFailed + (r.ChecksFailedWithoutArrival > 0 ? " (" + r.ChecksFailedWithoutArrival + " no arrival)" : "")
                    : "";
                sb.AppendLine("| " + r.Utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " | " + r.Phase + " | " + r.Sent + " | " + r.Ok + " | " + r.Failed + mainError
                    + " | " + N(r.InFlight) + " | " + F(r.ClientMaxMs, "0.0") + " | " + liveness + " | " + N(r.GatewayActiveRequests) + " | " + D(r.ManagementMs, "0.0")
                    + " | " + N(r.UnhealthyOrigins) + " | " + checks + " | " + D(r.MaxArrivalToRecordedMs, "0.0") + " | " + r.ProbedOrigins + "/" + r.TotalOrigins
                    + " | " + D(r.MaxProbeGapMs, "0") + " | " + r.StubRequests + " | " + F(r.StubMaxHandleMs, "0.0") + " | " + D(r.HarnessGcPauseMs, "0.0")
                    + " | " + N(r.ThreadPoolQueueMax) + " | " + D(r.TickLagMaxMs, "0") + " | " + D(r.HarnessCpuPercent, "0") + " | " + D(r.ServerCpuPercent, "0") + " |");
            }
            sb.AppendLine();
        }

        #endregion

        #region Private-Methods

        private static string F(double value, string format)
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string D(double? value, string format)
        {
            return value.HasValue ? F(value.Value, format) : "";
        }

        private static string N(long? value)
        {
            return value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "";
        }

        private static string N(int? value)
        {
            return value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "";
        }

        #endregion
    }
}
