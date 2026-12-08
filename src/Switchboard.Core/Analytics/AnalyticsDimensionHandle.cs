#nullable enable

namespace Switchboard.Core.Analytics
{
    using System.Threading;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The recording handle of one dimension value: one interlocked cell per status class. Thread-safe.
    /// </summary>
    public sealed class AnalyticsDimensionHandle
    {
        #region Public-Members

        /// <summary>
        /// Dimension key.
        /// </summary>
        public AnalyticsCounterKey Key { get; }

        #endregion

        #region Private-Members

        private long _Success = 0;
        private long _ClientError = 0;
        private long _ServerError = 0;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsDimensionHandle(AnalyticsCounterKey key)
        {
            Key = key;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add requests of a status class.
        /// </summary>
        /// <param name="statusClass">Status class of the requests.</param>
        /// <param name="delta">Amount.</param>
        public void Add(StatusClassEnum statusClass, long delta)
        {
            switch (statusClass)
            {
                case StatusClassEnum.Success:
                    Interlocked.Add(ref _Success, delta);
                    break;
                case StatusClassEnum.ClientError:
                    Interlocked.Add(ref _ClientError, delta);
                    break;
                default:
                    Interlocked.Add(ref _ServerError, delta);
                    break;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the counts, draining them when <paramref name="reset"/> is true.
        /// </summary>
        /// <param name="reset">True to drain.</param>
        /// <returns>Counts, or null when nothing was counted.</returns>
        internal AnalyticsDimensionCount? Collect(bool reset)
        {
            long success = reset ? Interlocked.Exchange(ref _Success, 0) : Volatile.Read(ref _Success);
            long clientError = reset ? Interlocked.Exchange(ref _ClientError, 0) : Volatile.Read(ref _ClientError);
            long serverError = reset ? Interlocked.Exchange(ref _ServerError, 0) : Volatile.Read(ref _ServerError);
            long count = success + clientError + serverError;
            if (count == 0) return null;
            return new AnalyticsDimensionCount(count, success, clientError, serverError);
        }

        #endregion
    }
}
