#nullable enable

namespace Switchboard.Core.Caching
{
    /// <summary>
    /// What a request's own <c>Cache-Control</c> (or <c>Pragma: no-cache</c>) asks of the cache.
    /// </summary>
    public sealed class RequestCacheIntent
    {
        #region Public-Members

        /// <summary>
        /// <c>no-store</c>: neither answer from nor store into the cache.
        /// </summary>
        public bool NoStore { get; set; } = false;

        /// <summary>
        /// <c>no-cache</c>, <c>max-age=0</c>, or <c>Pragma: no-cache</c>: do not answer from the cache without asking
        /// the origin; the origin's response may still be stored.
        /// </summary>
        public bool NoCache { get; set; } = false;

        /// <summary>
        /// <c>only-if-cached</c>: answer from the cache or with 504, never from the origin.
        /// </summary>
        public bool OnlyIfCached { get; set; } = false;

        /// <summary>
        /// <c>max-age</c>: the oldest entry, in seconds, the client accepts; null when not given.
        /// </summary>
        public long? MaxAgeSeconds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RequestCacheIntent()
        {
        }

        #endregion
    }
}
