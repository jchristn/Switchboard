#nullable enable

namespace Switchboard.Core.Analytics
{
    using System.Threading;

    /// <summary>
    /// The recording handle of one named counter or dimension count: a single interlocked cell.
    /// </summary>
    public sealed class AnalyticsCounterHandle
    {
        #region Public-Members

        /// <summary>
        /// Counter key.
        /// </summary>
        public AnalyticsCounterKey Key { get; }

        #endregion

        #region Private-Members

        private long _Value = 0;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsCounterHandle(AnalyticsCounterKey key)
        {
            Key = key;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add to the counter.
        /// </summary>
        /// <param name="delta">Amount.</param>
        public void Add(long delta)
        {
            Interlocked.Add(ref _Value, delta);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the value, draining it when <paramref name="reset"/> is true.
        /// </summary>
        /// <param name="reset">True to drain.</param>
        /// <returns>Value.</returns>
        internal long Collect(bool reset)
        {
            return reset ? Interlocked.Exchange(ref _Value, 0) : Volatile.Read(ref _Value);
        }

        #endregion
    }
}
