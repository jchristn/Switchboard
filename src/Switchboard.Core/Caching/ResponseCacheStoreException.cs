#nullable enable

namespace Switchboard.Core.Caching
{
    using System;

    /// <summary>
    /// The response cache store could not complete an operation whose failure the caller must see, such as a purge
    /// against a store that cannot be reached. Lookups and writes do not throw: they count as misses and skipped stores.
    /// </summary>
    public sealed class ResponseCacheStoreException : Exception
    {
        #region Public-Members

        /// <summary>
        /// Values deleted before the failure.
        /// </summary>
        public int DeletedBeforeFailure { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">What failed.</param>
        /// <param name="deletedBeforeFailure">Values deleted before the failure.</param>
        /// <param name="inner">Underlying exception; may be null.</param>
        public ResponseCacheStoreException(string message, int deletedBeforeFailure = 0, Exception? inner = null)
            : base(message, inner)
        {
            DeletedBeforeFailure = deletedBeforeFailure;
        }

        #endregion
    }
}
