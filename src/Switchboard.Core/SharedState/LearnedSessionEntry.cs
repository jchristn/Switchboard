#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;

    /// <summary>
    /// A learned affinity session this instance recorded or refreshed, kept in memory for the <c>AffinitySessions</c>
    /// gauge: the origin it names and when its time-to-live ends. Never holds the learned value or its key.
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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="originId">Origin identifier. Cannot be null.</param>
        /// <param name="expiresTicks">UTC ticks at which the entry expires.</param>
        /// <exception cref="ArgumentNullException">Thrown when originId is null.</exception>
        public LearnedSessionEntry(string originId, long expiresTicks)
        {
            OriginId = originId ?? throw new ArgumentNullException(nameof(originId));
            ExpiresTicks = expiresTicks;
        }

        #endregion
    }
}
