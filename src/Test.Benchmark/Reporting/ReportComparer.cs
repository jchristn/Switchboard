namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using Test.Benchmark.Probes;

    /// <summary>
    /// Paired comparison of two reports of the same kind.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Routing: probes pair by <c>arm/probe/repeat</c>. Outcomes are deterministic (pass or fail, no noise), so any
    /// probe that fails in the candidate is a regression; there is nothing for a significance test to separate from
    /// noise. Rates are shown per arm.</item>
    /// <item>Load and connect: levels pair by key. Error rates are always gated. p95 latency and throughput are gated
    /// only with <c>--latency-tolerance</c> and only when both reports come from the same machine.</item>
    /// <item>Failover: scenarios pair by name. Gated on the stopped origin never serving and the origin recovering;
    /// timings are shown, not gated (they depend on health check timing).</item>
    /// <item>Drain: scenarios pair by name. Gated on <see cref="DrainResult.Passed"/>; timings are shown, not gated.</item>
    /// </list>
    /// </remarks>
    public static class ReportComparer
    {
        #region Public-Methods

        /// <summary>
        /// Compare two reports.
        /// </summary>
        /// <param name="baseline">Baseline report.</param>
        /// <param name="candidate">Candidate report.</param>
        /// <param name="latencyTolerance">Relative latency and throughput tolerance (0.2 is 20%); 0 to leave latency ungated.</param>
        /// <param name="allowPartial">True to accept mismatched item sets.</param>
        /// <param name="forceLatency">True to gate latency even when the machines differ.</param>
        /// <returns>Result. Never null.</returns>
        /// <exception cref="ArgumentException">Thrown when the report kinds differ.</exception>
        public static ComparisonResult Compare(BenchReport baseline, BenchReport candidate, double latencyTolerance, bool allowPartial, bool forceLatency)
        {
            if (!String.Equals(baseline.Kind, candidate.Kind, StringComparison.Ordinal))
                throw new ArgumentException("Cannot compare a " + baseline.Kind + " report with a " + candidate.Kind + " report.");

            ComparisonResult result = new ComparisonResult { Kind = candidate.Kind };
            result.SameMachine = String.Equals(baseline.Provenance.MachineId, candidate.Provenance.MachineId, StringComparison.Ordinal);
            result.LatencyGated = latencyTolerance > 0 && (result.SameMachine || forceLatency);
            result.LatencyTolerance = result.LatencyGated ? latencyTolerance : 0;
            if (latencyTolerance > 0 && !result.LatencyGated)
                result.Notes.Add("Latency not gated: the reports come from different machines (" + baseline.Provenance.MachineId + " and " + candidate.Provenance.MachineId
                    + "). Absolute latency is a property of hardware; compare on one machine.");

            if (candidate.Incomplete) result.Notes.Add("The candidate run is incomplete: " + candidate.IncompleteReason);
            if (baseline.Incomplete) result.Notes.Add("The baseline run is incomplete: " + baseline.IncompleteReason);
            if (candidate.Incomplete || baseline.Incomplete) result.Regression = true;
            if (!String.Equals(baseline.Provenance.DatasetSha256, candidate.Provenance.DatasetSha256, StringComparison.Ordinal))
                result.Notes.Add("The topologies differ (dataset hashes " + Short(baseline.Provenance.DatasetSha256) + " and " + Short(candidate.Provenance.DatasetSha256) + ").");

            switch (candidate.Kind)
            {
                case "routing":
                    CompareRouting(baseline, candidate, result);
                    break;
                case "load":
                    CompareLoad(baseline, candidate, result);
                    break;
                case "connect":
                    CompareConnect(baseline, candidate, result);
                    break;
                case "failover":
                    CompareFailover(baseline, candidate, result);
                    break;
                case "drain":
                    CompareDrain(baseline, candidate, result);
                    break;
                default:
                    result.Notes.Add("Unknown report kind " + candidate.Kind + ".");
                    result.Regression = true;
                    break;
            }

            if ((result.MissingInCandidate > 0 || result.MissingInBaseline > 0) && !allowPartial)
            {
                result.Notes.Add("Item sets differ: " + result.MissingInCandidate + " missing from the candidate, " + result.MissingInBaseline
                    + " missing from the baseline. Pass --allow-partial to accept.");
                result.Regression = true;
            }
            if (result.Rows.Any(r => r.Regression)) result.Regression = true;
            return result;
        }

        /// <summary>
        /// Render a comparison as Markdown.
        /// </summary>
        /// <param name="result">Comparison.</param>
        /// <returns>Markdown. Never null.</returns>
        public static string Render(ComparisonResult result)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Switchboard benchmark comparison: " + result.Kind);
            sb.AppendLine();
            sb.AppendLine("- Baseline: " + result.Baseline);
            sb.AppendLine("- Candidate: " + result.Candidate);
            sb.AppendLine("- Same machine: " + (result.SameMachine ? "yes" : "no"));
            sb.AppendLine("- Latency gated: " + (result.LatencyGated ? "yes, tolerance " + MarkdownRenderer.F(result.LatencyTolerance * 100, "0") + "%" : "no"));
            sb.AppendLine("- Missing from candidate: " + result.MissingInCandidate + "; missing from baseline: " + result.MissingInBaseline);
            sb.AppendLine();
            foreach (string note in result.Notes) sb.AppendLine("> " + note);
            if (result.Notes.Count > 0) sb.AppendLine();
            sb.AppendLine("| Key | Metric | Baseline | Candidate | Delta | Regression | Note |");
            sb.AppendLine("|---|---|---:|---:|---:|---|---|");
            foreach (ComparisonRow r in result.Rows)
                sb.AppendLine("| " + r.Key + " | " + r.Metric + " | " + r.Baseline + " | " + r.Candidate + " | " + r.Delta + " | " + (r.Regression ? "**yes**" : "no") + " | " + r.Note + " |");
            sb.AppendLine();
            sb.AppendLine("RESULT: " + (result.Regression ? "regression" : "no regression"));
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static void CompareRouting(BenchReport baseline, BenchReport candidate, ComparisonResult result)
        {
            Dictionary<string, ProbeOutcome> b = baseline.Probes.ToDictionary(Key, StringComparer.Ordinal);
            Dictionary<string, ProbeOutcome> c = candidate.Probes.ToDictionary(Key, StringComparer.Ordinal);
            result.MissingInCandidate = b.Keys.Count(k => !c.ContainsKey(k));
            result.MissingInBaseline = c.Keys.Count(k => !b.ContainsKey(k));

            foreach (RoutingArmSummary cs in candidate.Routing)
            {
                RoutingArmSummary? bs = baseline.Routing.FirstOrDefault(s => s.Arm == cs.Arm);
                result.Rows.Add(new ComparisonRow
                {
                    Key = cs.Arm,
                    Metric = "correct-route rate",
                    Baseline = bs != null ? MarkdownRenderer.F(bs.CorrectRouteRate, "0.0000") : "",
                    Candidate = MarkdownRenderer.F(cs.CorrectRouteRate, "0.0000"),
                    Delta = bs != null ? MarkdownRenderer.F(cs.CorrectRouteRate - bs.CorrectRouteRate, "+0.0000;-0.0000;0") : "",
                    Note = "gated per probe"
                });
                result.Rows.Add(new ComparisonRow
                {
                    Key = cs.Arm,
                    Metric = "integrity rate",
                    Baseline = bs != null ? MarkdownRenderer.F(bs.IntegrityRate, "0.0000") : "",
                    Candidate = MarkdownRenderer.F(cs.IntegrityRate, "0.0000"),
                    Delta = bs != null ? MarkdownRenderer.F(cs.IntegrityRate - bs.IntegrityRate, "+0.0000;-0.0000;0") : "",
                    Note = "gated per probe"
                });
            }

            foreach (KeyValuePair<string, ProbeOutcome> kv in c.Where(kv => !kv.Value.Passed))
            {
                b.TryGetValue(kv.Key, out ProbeOutcome? before);
                result.Rows.Add(new ComparisonRow
                {
                    Key = kv.Key,
                    Metric = "passed",
                    Baseline = before == null ? "(missing)" : (before.Passed ? "pass" : "fail"),
                    Candidate = "fail",
                    Delta = "",
                    Regression = true,
                    Note = kv.Value.Error ?? ""
                });
            }
        }

        private static void CompareLoad(BenchReport baseline, BenchReport candidate, ComparisonResult result)
        {
            Dictionary<string, LoadLevelResult> b = baseline.Load.ToDictionary(l => l.Key, StringComparer.Ordinal);
            result.MissingInCandidate = b.Keys.Count(k => candidate.Load.All(l => l.Key != k));
            result.MissingInBaseline = candidate.Load.Count(l => !b.ContainsKey(l.Key));
            foreach (LoadLevelResult cl in candidate.Load)
            {
                if (!b.TryGetValue(cl.Key, out LoadLevelResult? bl)) continue;
                AddErrorRow(result, cl.Key, bl.Summary.ErrorRate, cl.Summary.ErrorRate);
                AddLatencyRow(result, cl.Key, "p95 ms", bl.Summary.P95Ms, cl.Summary.P95Ms, true);
                AddLatencyRow(result, cl.Key, "req/s", bl.Summary.PerSecond, cl.Summary.PerSecond, false);
            }
        }

        private static void CompareConnect(BenchReport baseline, BenchReport candidate, ComparisonResult result)
        {
            result.MissingInCandidate = baseline.Connect.Count(bc => candidate.Connect.All(cc => cc.Arm != bc.Arm));
            result.MissingInBaseline = candidate.Connect.Count(cc => baseline.Connect.All(bc => bc.Arm != cc.Arm));
            foreach (ConnectResult cc in candidate.Connect)
            {
                ConnectResult? bc = baseline.Connect.FirstOrDefault(x => x.Arm == cc.Arm);
                if (bc == null) continue;
                AddErrorRow(result, cc.Arm, bc.FirstRequestMs.ErrorRate, cc.FirstRequestMs.ErrorRate);
                AddLatencyRow(result, cc.Arm, "first request p95 ms", bc.FirstRequestMs.P95Ms, cc.FirstRequestMs.P95Ms, true);
                AddLatencyRow(result, cc.Arm, "parallel conn/s", bc.Parallel.PerSecond, cc.Parallel.PerSecond, false);
            }
        }

        private static void CompareFailover(BenchReport baseline, BenchReport candidate, ComparisonResult result)
        {
            result.MissingInCandidate = baseline.Failover.Count(bf => candidate.Failover.All(cf => cf.Scenario != bf.Scenario));
            result.MissingInBaseline = candidate.Failover.Count(cf => baseline.Failover.All(bf => bf.Scenario != cf.Scenario));
            foreach (FailoverResult cf in candidate.Failover)
            {
                FailoverResult? bf = baseline.Failover.FirstOrDefault(x => x.Scenario == cf.Scenario);
                result.Rows.Add(new ComparisonRow
                {
                    Key = cf.Scenario,
                    Metric = "served by stopped origin",
                    Baseline = bf != null ? bf.ServedByStoppedOrigin.ToString() : "",
                    Candidate = cf.ServedByStoppedOrigin.ToString(),
                    Regression = cf.ServedByStoppedOrigin > 0,
                    Note = "gated: must be 0"
                });
                result.Rows.Add(new ComparisonRow
                {
                    Key = cf.Scenario,
                    Metric = "recovery ms",
                    Baseline = bf != null ? MarkdownRenderer.F(bf.RecoveryMs, "0") : "",
                    Candidate = MarkdownRenderer.F(cf.RecoveryMs, "0"),
                    Regression = cf.RecoveryMs < 0,
                    Note = "gated: must recover"
                });
                result.Rows.Add(new ComparisonRow
                {
                    Key = cf.Scenario,
                    Metric = "errors while stopped",
                    Baseline = bf != null ? bf.ErrorsWhileStopped.ToString() : "",
                    Candidate = cf.ErrorsWhileStopped.ToString(),
                    Note = "informational"
                });
                result.Rows.Add(new ComparisonRow
                {
                    Key = cf.Scenario,
                    Metric = "failover ms",
                    Baseline = bf != null ? MarkdownRenderer.F(bf.FailoverMs, "0") : "",
                    Candidate = MarkdownRenderer.F(cf.FailoverMs, "0"),
                    Note = "informational"
                });
            }
        }

        private static void CompareDrain(BenchReport baseline, BenchReport candidate, ComparisonResult result)
        {
            result.MissingInCandidate = baseline.Drain.Count(bd => candidate.Drain.All(cd => cd.Scenario != bd.Scenario));
            result.MissingInBaseline = candidate.Drain.Count(cd => baseline.Drain.All(bd => bd.Scenario != cd.Scenario));
            foreach (DrainResult cd in candidate.Drain)
            {
                DrainResult? bd = baseline.Drain.FirstOrDefault(x => x.Scenario == cd.Scenario);
                result.Rows.Add(new ComparisonRow
                {
                    Key = cd.Scenario,
                    Metric = "drain checks",
                    Baseline = bd != null ? (bd.Passed ? "pass" : "fail") : "",
                    Candidate = cd.Passed ? "pass" : "fail",
                    Regression = !cd.Passed,
                    Note = "gated: no early close, none left open, no new connection to the drained origin, recovery after undrain"
                });
                result.Rows.Add(new ComparisonRow
                {
                    Key = cd.Scenario,
                    Metric = "last close ms",
                    Baseline = bd != null ? MarkdownRenderer.F(bd.DrainedLastCloseMs, "0") : "",
                    Candidate = MarkdownRenderer.F(cd.DrainedLastCloseMs, "0"),
                    Note = "informational (DrainTimeoutMs " + cd.DrainTimeoutMs + ")"
                });
                result.Rows.Add(new ComparisonRow
                {
                    Key = cd.Scenario,
                    Metric = "undrain recovery ms",
                    Baseline = bd != null ? MarkdownRenderer.F(bd.UndrainRecoveryMs, "0") : "",
                    Candidate = MarkdownRenderer.F(cd.UndrainRecoveryMs, "0"),
                    Note = "informational"
                });
            }
        }

        private static void AddErrorRow(ComparisonResult result, string key, double baseline, double candidate)
        {
            bool regression = candidate > baseline + 0.001;
            result.Rows.Add(new ComparisonRow
            {
                Key = key,
                Metric = "error rate",
                Baseline = MarkdownRenderer.F(baseline, "0.0000"),
                Candidate = MarkdownRenderer.F(candidate, "0.0000"),
                Delta = MarkdownRenderer.F(candidate - baseline, "+0.0000;-0.0000;0"),
                Regression = regression,
                Note = "gated: at most +0.001"
            });
        }

        private static void AddLatencyRow(ComparisonResult result, string key, string metric, double baseline, double candidate, bool higherIsWorse)
        {
            double relative = baseline > 0 ? (candidate - baseline) / baseline : 0;
            bool regression = result.LatencyGated && baseline > 0
                && (higherIsWorse ? relative > result.LatencyTolerance : -relative > result.LatencyTolerance);
            result.Rows.Add(new ComparisonRow
            {
                Key = key,
                Metric = metric,
                Baseline = MarkdownRenderer.F(baseline, "0.000"),
                Candidate = MarkdownRenderer.F(candidate, "0.000"),
                Delta = MarkdownRenderer.F(relative * 100, "+0.0;-0.0;0") + "%",
                Regression = regression,
                Note = result.LatencyGated ? "gated" : "not gated"
            });
        }

        private static string Key(ProbeOutcome o)
        {
            return o.Arm + "/" + o.ProbeId + "#" + o.Repeat;
        }

        private static string Short(string hash)
        {
            return hash.Length > 12 ? hash.Substring(0, 12) : hash;
        }

        #endregion
    }
}
