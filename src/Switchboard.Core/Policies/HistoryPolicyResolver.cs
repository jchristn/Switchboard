#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Resolves the <see cref="HistoryPolicy"/> that applies to a request and decides whether the request is
    /// recorded. Resolution order: the endpoint's own <c>History</c>, then a default supplied by the listener the
    /// request arrived on, then <see cref="Default"/>. The global <c>RequestHistory.Enable</c> switch is applied by
    /// the capture service before any of this. TCP endpoints and listeners use the same policy and resolution for
    /// their connection log lines (TCP connections have no history table). Stateless and thread-safe.
    /// </summary>
    public static class HistoryPolicyResolver
    {
        #region Public-Members

        /// <summary>
        /// The policy used when neither the endpoint nor the listener sets one: enabled, every request recorded,
        /// errors always recorded. A new instance on every read, so callers cannot change the default.
        /// </summary>
        public static HistoryPolicy Default
        {
            get => new HistoryPolicy();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Resolve the effective policy.
        /// </summary>
        /// <param name="endpointPolicy">The endpoint's <c>History</c>; null when the endpoint does not set one.</param>
        /// <param name="listenerDefault">The default of the listener the request arrived on; null when the listener
        /// sets none (or listeners carry no history default).</param>
        /// <returns>The first non-null of the two, else <see cref="Default"/>. Never null.</returns>
        public static HistoryPolicy Resolve(HistoryPolicy? endpointPolicy, HistoryPolicy? listenerDefault = null)
        {
            return endpointPolicy ?? listenerDefault ?? Default;
        }

        /// <summary>
        /// Decide whether a request is recorded.
        /// </summary>
        /// <param name="policy">Effective policy; null is <see cref="Default"/>.</param>
        /// <param name="statusCode">Response status code sent to the client. 400 to 599 is an error.</param>
        /// <param name="roll">A random number from 0.0 (inclusive) to 1.0 (exclusive). The request is in the sample when
        /// it is below <see cref="HistoryPolicy.SampleRate"/>.</param>
        /// <returns>The decision.</returns>
        public static HistoryDecisionEnum Decide(HistoryPolicy? policy, int statusCode, double roll)
        {
            return Decide(policy, statusCode >= 400 && statusCode <= 599, roll);
        }

        /// <summary>
        /// Decide whether a record (a request, or a TCP connection's log lines) is kept, given whether it is an error.
        /// </summary>
        /// <param name="policy">Effective policy; null is <see cref="Default"/>.</param>
        /// <param name="error">True when the record is an error: a 4xx or 5xx response, or a TCP connection that ended
        /// with a reset. <see cref="HistoryPolicy.AlwaysRecordErrors"/> keeps errors whatever the sample.</param>
        /// <param name="roll">A random number from 0.0 (inclusive) to 1.0 (exclusive). The record is in the sample when
        /// it is below <see cref="HistoryPolicy.SampleRate"/>.</param>
        /// <returns>The decision.</returns>
        public static HistoryDecisionEnum Decide(HistoryPolicy? policy, bool error, double roll)
        {
            policy ??= Default;
            if (!policy.Enabled) return HistoryDecisionEnum.Disabled;
            if (policy.AlwaysRecordErrors && error) return HistoryDecisionEnum.Record;
            if (policy.SampleRate >= 1.0) return HistoryDecisionEnum.Record;
            if (policy.SampleRate <= 0.0) return HistoryDecisionEnum.SampledOut;
            return roll < policy.SampleRate ? HistoryDecisionEnum.Record : HistoryDecisionEnum.SampledOut;
        }

        /// <summary>
        /// Decide whether a request is recorded, rolling with <see cref="Random.Shared"/>.
        /// </summary>
        /// <param name="policy">Effective policy; null is <see cref="Default"/>.</param>
        /// <param name="statusCode">Response status code sent to the client.</param>
        /// <returns>The decision.</returns>
        public static HistoryDecisionEnum Decide(HistoryPolicy? policy, int statusCode)
        {
            return Decide(policy, statusCode, Random.Shared.NextDouble());
        }

        #endregion
    }
}
