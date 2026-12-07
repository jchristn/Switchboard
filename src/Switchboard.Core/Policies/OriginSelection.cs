#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// Result of origin selection.
    /// </summary>
    public class OriginSelection
    {
        #region Public-Members

        /// <summary>
        /// Selected origin, or null when none is available or the request was rejected.
        /// </summary>
        public OriginServer? Origin { get; set; } = null;

        /// <summary>
        /// Why the origin was selected.
        /// </summary>
        public SelectionReasonEnum Reason { get; set; } = SelectionReasonEnum.None;

        /// <summary>
        /// True when a pinning rule with <see cref="PinningFallbackEnum.Reject"/> matched but its origin was
        /// unavailable, so the request must be rejected with 503.
        /// </summary>
        public bool Rejected { get; set; } = false;

        /// <summary>
        /// The pinning rule that matched, if any.
        /// </summary>
        public PinningRule? MatchedRule { get; set; } = null;

        /// <summary>
        /// True when a learned affinity origin was given but could not be selected (unavailable, excluded, or no
        /// longer bound to the endpoint), so another origin was chosen.
        /// </summary>
        public bool LearnedOriginUnavailable { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginSelection()
        {
        }

        #endregion
    }
}
