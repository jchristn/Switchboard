#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Request history volume controls for an endpoint: whether its requests are recorded, the fraction kept, and
    /// whether errors are kept regardless of sampling. The global <c>RequestHistory.Enable</c> setting still turns
    /// all recording off. An endpoint whose <c>History</c> is null inherits the default (see
    /// <see cref="HistoryPolicyResolver"/>). Not thread-safe for writes; treat an instance as read-only once it is
    /// in use.
    /// </summary>
    public class HistoryPolicy
    {
        #region Public-Members

        /// <summary>
        /// True to record this endpoint's requests. False records nothing, errors included. Default is true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Fraction of requests recorded, chosen at random per request. 1.0 (the default) records every request and
        /// 0.0 records none, apart from errors kept by <see cref="AlwaysRecordErrors"/>. Minimum is 0.0. Maximum is
        /// 1.0. Values are clamped; NaN is treated as 1.0.
        /// </summary>
        public double SampleRate
        {
            get => _SampleRate;
            set => _SampleRate = Double.IsNaN(value) ? 1.0 : Math.Clamp(value, 0.0, 1.0);
        }

        /// <summary>
        /// True to record every response with a 4xx or 5xx status, whatever the <see cref="SampleRate"/>.
        /// Has no effect when <see cref="Enabled"/> is false. Default is true.
        /// </summary>
        public bool AlwaysRecordErrors { get; set; } = true;

        /// <summary>
        /// Redaction rules for the records this policy keeps (v7.4.0), applied after the global
        /// <c>RequestHistory.Redaction.Rules</c> unless <see cref="HistoryRedactionPolicy.ReplaceGlobalRules"/> is set.
        /// The rules also apply to the slow request list, the gateway's log lines, and spans for the same requests (see
        /// <see cref="HistoryRedactor"/>). Like the rest of the policy they are not merged: an endpoint's own
        /// <c>History</c> replaces the listener's default whole. Ignored for TCP endpoints and TCP listeners. Null (the
        /// default) adds no rules.
        /// </summary>
        public HistoryRedactionPolicy? Redaction { get; set; } = null;

        #endregion

        #region Private-Members

        private double _SampleRate = 1.0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: enabled, every request recorded, errors always recorded.
        /// </summary>
        public HistoryPolicy()
        {
        }

        #endregion
    }
}
