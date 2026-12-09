namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using Test.Benchmark.Diagnostics;
    using Test.Benchmark.Metrics;
    using Test.Benchmark.Probes;

    /// <summary>
    /// Renders a report as Markdown: title, incomplete banner, provenance table, then the tables for its kind.
    /// </summary>
    public static class MarkdownRenderer
    {
        #region Public-Methods

        /// <summary>
        /// Render a report.
        /// </summary>
        /// <param name="report">Report.</param>
        /// <returns>Markdown. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="report"/> is null.</exception>
        public static string Render(BenchReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Switchboard benchmark: " + report.Kind + " (" + report.Dataset + (String.IsNullOrEmpty(report.Label) ? "" : ", " + report.Label) + ")");
            sb.AppendLine();
            if (report.Incomplete)
            {
                sb.AppendLine("**Incomplete run: " + Escape(report.IncompleteReason ?? "unknown") + ". These results are not comparable.**");
                sb.AppendLine();
            }

            sb.AppendLine("**Result: " + (report.Passed ? "passed" : "FAILED") + "**");
            sb.AppendLine();
            RenderProvenance(sb, report);

            if (report.Notes.Count > 0)
            {
                sb.AppendLine("## Notes");
                sb.AppendLine();
                foreach (string note in report.Notes) sb.AppendLine("- " + note);
                sb.AppendLine();
            }

            if (report.Routing.Count > 0) RenderRouting(sb, report);
            if (report.Load.Count > 0) RenderLoad(sb, report);
            if (report.Connect.Count > 0) RenderConnect(sb, report);
            if (report.Failover.Count > 0) RenderFailover(sb, report);
            if (report.Drain.Count > 0) RenderDrain(sb, report);
            return sb.ToString();
        }

        /// <summary>
        /// Format a number with invariant culture.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="format">Format string.</param>
        /// <returns>Text. Never null.</returns>
        public static string F(double value, string format)
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Format bytes as MiB.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Text. Never null.</returns>
        public static string MiB(double bytes)
        {
            return F(bytes / 1048576.0, "0.0") + " MiB";
        }

        #endregion

        #region Private-Methods

        private static void RenderProvenance(StringBuilder sb, BenchReport report)
        {
            Provenance p = report.Provenance;
            sb.AppendLine("## Provenance");
            sb.AppendLine();
            sb.AppendLine("| Field | Value |");
            sb.AppendLine("|---|---|");
            Row(sb, "Started (UTC)", p.StartedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            Row(sb, "SUT URL", p.SutUrl);
            Row(sb, "Product commit", p.ProductCommit);
            Row(sb, "Harness", p.HarnessVersion + " at " + p.HarnessCommit);
            Row(sb, "Server assembly", p.ServerAssembly + " (sha256 " + Short(p.ServerAssemblySha256) + ", core " + Short(p.CoreAssemblySha256) + ")");
            if (p.Hooks.Length > 0) Row(sb, "Hooks arm", p.Hooks);
            Row(sb, "Machine", p.MachineName + " (id " + p.MachineId + ")");
            Row(sb, "OS", p.OperatingSystem);
            Row(sb, "CPU", p.Cpu + ", " + p.CoreCount + " logical processors, " + MiB(p.MemoryBytes));
            Row(sb, "Runtime", p.Runtime);
            Row(sb, "Dataset", p.Dataset + " (sha256 " + Short(p.DatasetSha256) + ")");
            Row(sb, "HTTP client", p.HttpClient);
            if (!String.IsNullOrEmpty(p.EnvironmentNote)) Row(sb, "Environment note", p.EnvironmentNote);
            if (report.ServerReadyMs > 0) Row(sb, "Server ready", F(report.ServerReadyMs, "0") + " ms");
            if (report.ServerIdleBytes > 0) Row(sb, "Server memory at start", MiB(report.ServerIdleBytes));
            Row(sb, "Command line", "`" + p.CommandLine + "`");
            Row(sb, "Options", String.Join(", ", p.Options.Select(kv => kv.Key + "=" + kv.Value)));
            if (p.DirtyPaths.Count > 0) Row(sb, "Dirty paths", String.Join(", ", p.DirtyPaths.Select(d => d.Trim())));
            sb.AppendLine();
        }

        private static void RenderRouting(StringBuilder sb, BenchReport report)
        {
            sb.AppendLine("## Routing and payload integrity");
            sb.AppendLine();
            sb.AppendLine("| Arm | Executions | Passed | Correct-route rate | Integrity checks | Integrity rate | Origins seen |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
            foreach (RoutingArmSummary s in report.Routing)
            {
                sb.AppendLine("| " + s.Arm + " | " + s.Executions + " | " + s.Passed + " | " + F(s.CorrectRouteRate, "0.0000") + " | " + s.IntegrityChecked
                    + " | " + F(s.IntegrityRate, "0.0000") + " | " + s.OriginsSeen + "/" + s.OriginsExpected + " |");
            }
            sb.AppendLine();

            foreach (RoutingArmSummary s in report.Routing)
            {
                sb.AppendLine("### By probe type (" + s.Arm + ")");
                sb.AppendLine();
                sb.AppendLine("| Type | Passed | Total | Rate |");
                sb.AppendLine("|---|---:|---:|---:|");
                foreach (KeyValuePair<string, RateTally> kv in s.ByType)
                    sb.AppendLine("| " + kv.Key + " | " + kv.Value.Passed + " | " + kv.Value.Total + " | " + F(kv.Value.Rate, "0.0000") + (kv.Value.Total < 20 ? " (indicative)" : "") + " |");
                sb.AppendLine();
                sb.AppendLine("### By listener (" + s.Arm + ")");
                sb.AppendLine();
                sb.AppendLine("| Listener | Passed | Total | Rate |");
                sb.AppendLine("|---|---:|---:|---:|");
                foreach (KeyValuePair<string, RateTally> kv in s.ByCategory)
                    sb.AppendLine("| " + kv.Key + " | " + kv.Value.Passed + " | " + kv.Value.Total + " | " + F(kv.Value.Rate, "0.0000") + " |");
                sb.AppendLine();
            }

            List<ProbeOutcome> failures = report.Probes.Where(o => !o.Passed).Take(25).ToList();
            sb.AppendLine("## Failures");
            sb.AppendLine();
            if (failures.Count == 0)
            {
                sb.AppendLine("None.");
            }
            else
            {
                sb.AppendLine("| Arm | Probe | Repeat | Status | Stub | Error |");
                sb.AppendLine("|---|---|---:|---:|---|---|");
                foreach (ProbeOutcome o in failures)
                    sb.AppendLine("| " + o.Arm + " | " + o.ProbeId + " | " + o.Repeat + " | " + o.Status + " | " + (o.StubId ?? "") + " | " + Escape(o.Error ?? "") + " |");
            }
            sb.AppendLine();
        }

        private static void RenderLoad(StringBuilder sb, BenchReport report)
        {
            sb.AppendLine("## Load");
            sb.AppendLine();
            sb.AppendLine("Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).");
            sb.AppendLine();
            sb.AppendLine("| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (LoadLevelResult r in report.Load)
            {
                LatencySummary s = r.Summary;
                sb.AppendLine("| " + r.Arm + " | " + r.Mode + " | " + r.Level + " | " + F(s.PerSecond, "0") + " | " + F(s.P50Ms, "0.000") + " | " + F(s.P90Ms, "0.000")
                    + " | " + F(s.P95Ms, "0.000") + " | " + F(s.P99Ms, "0.000") + " | " + F(s.MaxMs, "0.0") + " | " + F(s.MeanMs, "0.000") + " | " + s.Failed
                    + " | " + F(s.ErrorRate, "0.0000") + " | " + (r.ServerMemoryStartBytes > 0 ? MiB(r.ServerMemoryStartBytes) : "") + " | "
                    + (r.ServerMemoryPeakBytes > 0 ? MiB(r.ServerMemoryPeakBytes) : "") + " |");
            }
            sb.AppendLine();

            List<LoadLevelResult> withErrors = report.Load.Where(r => r.Errors.Count > 0).ToList();
            if (withErrors.Count > 0)
            {
                sb.AppendLine("### Errors by kind");
                sb.AppendLine();
                foreach (LoadLevelResult r in withErrors)
                    sb.AppendLine("- " + r.Key + ": " + String.Join(", ", r.Errors.Select(kv => kv.Key + " " + kv.Value)));
                sb.AppendLine();
            }

            foreach (LoadLevelResult r in report.Load.Where(r => r.Timeline.Count > 0 || r.EvidenceDirectory != null))
            {
                sb.AppendLine("### Timeline around the failure: " + r.Key);
                sb.AppendLine();
                if (r.EvidenceDirectory != null)
                {
                    sb.AppendLine("Evidence (server data and logs, the whole timeline, every health check): `" + r.EvidenceDirectory + "`.");
                    sb.AppendLine();
                }
                foreach (string indicator in r.Indicators) sb.AppendLine("- " + indicator);
                if (r.Indicators.Count > 0) sb.AppendLine();
                TimelineRenderer.Render(sb, r.Timeline);
            }
        }

        private static void RenderConnect(StringBuilder sb, BenchReport report)
        {
            sb.AppendLine("## Connection setup");
            sb.AppendLine();
            sb.AppendLine("| Arm | Connections | Connect p50 ms | Connect p95 ms | Connect p99 ms | First request p50 ms | First request p95 ms | First request p99 ms | Sequential conn/s | Parallel conn/s | Errors |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (ConnectResult c in report.Connect)
            {
                sb.AppendLine("| " + c.Arm + " | " + c.FirstRequestMs.Succeeded + " | " + F(c.ConnectMs.P50Ms, "0.000") + " | " + F(c.ConnectMs.P95Ms, "0.000") + " | "
                    + F(c.ConnectMs.P99Ms, "0.000") + " | " + F(c.FirstRequestMs.P50Ms, "0.000") + " | " + F(c.FirstRequestMs.P95Ms, "0.000") + " | "
                    + F(c.FirstRequestMs.P99Ms, "0.000") + " | " + F(c.FirstRequestMs.PerSecond, "0") + " | " + F(c.Parallel.PerSecond, "0") + " (" + c.ParallelConcurrency + " workers) | "
                    + (c.FirstRequestMs.Failed + c.Parallel.Failed) + " |");
            }
            sb.AppendLine();

            foreach (ConnectResult c in report.Connect.Where(c => c.HeldConnections > 0))
            {
                sb.AppendLine("Idle keep-alive connections held through " + c.Arm + ": " + c.HeldConnectionsOpen + " of " + c.HeldConnections
                    + " open; server memory per connection " + F(c.ServerBytesPerConnection / 1024.0, "0.0") + " KiB.");
                sb.AppendLine();
            }
        }

        private static void RenderFailover(StringBuilder sb, BenchReport report)
        {
            sb.AppendLine("## Failover");
            sb.AppendLine();
            sb.AppendLine("One origin of a two-origin group is stopped mid-run (connections closed, port refused), then restarted. Failover time is the time from the stop to the last client-visible error.");
            sb.AppendLine();
            sb.AppendLine("| Scenario | MaxRetries | Workers | Stopped origin | Requests while stopped | Errors while stopped | Failover ms | Served by stopped origin | Steady p99 ms | Stopped p99 ms | Stopped max ms | Recovery ms |");
            sb.AppendLine("|---|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (FailoverResult f in report.Failover)
            {
                sb.AppendLine("| " + f.Scenario + " | " + f.MaxRetries + " | " + f.Concurrency + " | " + f.StoppedOrigin + " | " + f.RequestsWhileStopped + " | " + f.ErrorsWhileStopped
                    + " | " + F(f.FailoverMs, "0") + " | " + f.ServedByStoppedOrigin + " | " + F(f.SteadyP99Ms, "0.000") + " | " + F(f.StoppedP99Ms, "0.000") + " | "
                    + F(f.StoppedMaxMs, "0.0") + " | " + (f.RecoveryMs < 0 ? "not recovered" : F(f.RecoveryMs, "0")) + " |");
            }
            sb.AppendLine();
            foreach (FailoverResult f in report.Failover.Where(f => f.Errors.Count > 0))
                sb.AppendLine("- " + f.Scenario + " errors: " + String.Join(", ", f.Errors.Select(kv => kv.Key + " " + kv.Value)));
            sb.AppendLine();
        }

        private static void RenderDrain(StringBuilder sb, BenchReport report)
        {
            sb.AppendLine("## Drain");
            sb.AppendLine();
            sb.AppendLine("Connections are held open on every origin of a TCP endpoint, one origin is drained through the management API, then undrained. Times are milliseconds after the drain call returned. Held connections on the drained origin must keep working until DrainTimeoutMs and then close; new connections must go elsewhere at once.");
            sb.AppendLine();
            sb.AppendLine("| Scenario | Listener | Drained origin | DrainTimeoutMs | Held (drained / others) | Round trips during drain | Closed early | Still open | First close ms | Last close ms | Others closed | New conns during drain | To drained | New conn errors | Undrain recovery ms | Result |");
            sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|");
            foreach (DrainResult d in report.Drain)
            {
                sb.AppendLine("| " + d.Scenario + " | " + d.Listener + " | " + d.DrainedOrigin + " | " + d.DrainTimeoutMs + " | " + d.HeldOnDrained + " / " + d.HeldOnOthers
                    + " | " + d.DrainedRoundTripsDuringDrain + " | " + d.DrainedClosedEarly + " | " + d.DrainedStillOpen + " | " + F(d.DrainedFirstCloseMs, "0") + " | "
                    + F(d.DrainedLastCloseMs, "0") + " | " + d.OthersClosed + " | " + d.NewConnectionsDuringDrain + " | " + d.NewConnectionsToDrained + " | " + d.NewConnectionErrors
                    + " | " + (d.UndrainRecoveryMs < 0 ? "not recovered" : F(d.UndrainRecoveryMs, "0")) + " | " + (d.Passed ? "passed" : "FAILED") + " |");
            }
            sb.AppendLine();
            foreach (DrainResult d in report.Drain.Where(d => d.DrainedCloseKinds.Count > 0))
                sb.AppendLine("- " + d.Scenario + " drained connections ended with: " + String.Join(", ", d.DrainedCloseKinds.Select(kv => kv.Key + " " + kv.Value)));
            sb.AppendLine();
        }

        private static void Row(StringBuilder sb, string name, string value)
        {
            sb.AppendLine("| " + name + " | " + Escape(value) + " |");
        }

        private static string Escape(string text)
        {
            return text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        }

        private static string Short(string hash)
        {
            return hash.Length > 12 ? hash.Substring(0, 12) : hash;
        }

        #endregion
    }
}
