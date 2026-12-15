#nullable enable

namespace Switchboard.Core.Certificates
{
    /// <summary>
    /// A decision of the on-demand TLS gate (7.4.0). Immutable.
    /// </summary>
    internal sealed class OnDemandGateDecision
    {
        /// <summary>
        /// The decision.
        /// </summary>
        internal OnDemandGateResultEnum Result { get; }

        /// <summary>
        /// Why the name was refused; null when allowed.
        /// </summary>
        internal string? Reason { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="result">Decision.</param>
        /// <param name="reason">Reason; null when allowed.</param>
        internal OnDemandGateDecision(OnDemandGateResultEnum result, string? reason)
        {
            Result = result;
            Reason = reason;
        }
    }
}
