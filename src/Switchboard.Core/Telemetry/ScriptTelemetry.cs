#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Metrics of scripts, on <see cref="SwitchboardTelemetry.Meter"/>. The hooks that run scripts are also counted by
    /// <see cref="HookTelemetry"/>. Thread safe; never throws. Added in 7.5.0.
    /// </summary>
    public static class ScriptTelemetry
    {
        #region Private-Members

        private static readonly Counter<long> _InvocationsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_script_invocations_total", "{invocation}", "Script calls, by script, language, stage (request, response), and outcome (ok, error, timeout, invalid_result, cancelled).");
        private static readonly Histogram<double> _DurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_script_duration_seconds", "s", "Time a script call took in seconds, including the wait for a free worker, by script, language, and stage.");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record one call.
        /// </summary>
        /// <param name="script">Name of the script.</param>
        /// <param name="language">Language.</param>
        /// <param name="stage"><c>request</c> or <c>response</c>.</param>
        /// <param name="outcome"><c>ok</c>, <c>error</c>, <c>timeout</c>, <c>invalid_result</c>, or <c>cancelled</c>.</param>
        /// <param name="seconds">Duration in seconds.</param>
        public static void Record(string script, string language, string stage, string outcome, double seconds)
        {
            try
            {
                KeyValuePair<string, object?> scriptTag = new KeyValuePair<string, object?>("script", script);
                KeyValuePair<string, object?> languageTag = new KeyValuePair<string, object?>("language", language);
                KeyValuePair<string, object?> stageTag = new KeyValuePair<string, object?>("stage", stage);
                _InvocationsTotal.Add(1, scriptTag, languageTag, stageTag, new KeyValuePair<string, object?>("outcome", outcome));
                _DurationSeconds.Record(seconds, scriptTag, languageTag, stageTag);
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        #endregion
    }
}
