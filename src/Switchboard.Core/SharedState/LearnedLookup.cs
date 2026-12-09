#nullable enable

namespace Switchboard.Core.SharedState
{
    /// <summary>
    /// The result of a learned affinity lookup for one request (7.2.0): the origin to route to, if any, and whether the
    /// store failed and what <see cref="Policies.AffinityPolicy.LearnedOnStoreFailure"/> made of that. Never holds the
    /// learned value or its key. Immutable.
    /// </summary>
    internal sealed class LearnedLookup
    {
        #region Public-Members

        /// <summary>
        /// Nothing looked up: the request carries no key.
        /// </summary>
        public static readonly LearnedLookup None = new LearnedLookup(null, false, false, false);

        /// <summary>
        /// The origin identifier recorded for the key (from the store, or from this instance's memory when
        /// <see cref="FromLocalMemory"/>); null for a miss.
        /// </summary>
        public string? Origin { get; }

        /// <summary>
        /// True when the store could not be read (an exception, a timeout, or the store reporting itself unavailable).
        /// </summary>
        public bool StoreFailed { get; }

        /// <summary>
        /// True when <see cref="Origin"/> came from this instance's own memory because the store failed
        /// (<see cref="Policies.LearnedStoreFailureEnum.LocalFallback"/>).
        /// </summary>
        public bool FromLocalMemory { get; }

        /// <summary>
        /// True when the request must be answered 503 because the store failed
        /// (<see cref="Policies.LearnedStoreFailureEnum.Reject503"/>).
        /// </summary>
        public bool Reject { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="origin">Recorded origin identifier; null for a miss.</param>
        /// <param name="storeFailed">True when the store could not be read.</param>
        /// <param name="fromLocalMemory">True when the origin came from this instance's memory.</param>
        /// <param name="reject">True when the request must be rejected.</param>
        public LearnedLookup(string? origin, bool storeFailed, bool fromLocalMemory, bool reject)
        {
            Origin = origin;
            StoreFailed = storeFailed;
            FromLocalMemory = fromLocalMemory;
            Reject = reject;
        }

        #endregion
    }
}
