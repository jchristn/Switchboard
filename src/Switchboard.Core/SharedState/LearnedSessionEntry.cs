#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;

    /// <summary>
    /// A learned affinity session this instance recorded or refreshed, kept in memory for the <c>AffinitySessions</c>
    /// gauge, for <see cref="Policies.LearnedStoreFailureEnum.LocalFallback"/>, and for
    /// <see cref="Policies.AffinityPolicy.LearnedRefreshIntervalSeconds"/> (7.2.0): the origin it names, when its
    /// time-to-live ends, and when this instance last wrote it to the store. Never holds the learned value or its key.
    /// </summary>
    internal sealed class LearnedSessionEntry
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the origin the session is recorded against. Never null.
        /// </summary>
        public string OriginId { get; }

        /// <summary>
        /// UTC ticks at which the entry expires in the store.
        /// </summary>
        public long ExpiresTicks { get; }

        /// <summary>
        /// UTC ticks at which this instance last wrote the entry to the store (recorded or refreshed its time-to-live);
        /// 0 when it has not written it.
        /// </summary>
        public long LastRefreshTicks { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="originId">Origin identifier. Cannot be null.</param>
        /// <param name="expiresTicks">UTC ticks at which the entry expires.</param>
        /// <param name="lastRefreshTicks">UTC ticks of this instance's last write of the entry; 0 for none.</param>
        /// <exception cref="ArgumentNullException">Thrown when originId is null.</exception>
        public LearnedSessionEntry(string originId, long expiresTicks, long lastRefreshTicks = 0)
        {
            OriginId = originId ?? throw new ArgumentNullException(nameof(originId));
            ExpiresTicks = expiresTicks;
            LastRefreshTicks = lastRefreshTicks;
        }

        #endregion
    }
}
