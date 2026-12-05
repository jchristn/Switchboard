#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;

    /// <summary>
    /// Tracks requests and retries per scope over a sliding window (one-second buckets) and decides whether
    /// another retry fits within the budget: retries in the window may not exceed
    /// <c>BudgetMinRetries + BudgetPercent% of requests</c>. Thread-safe.
    /// </summary>
    public class RetryBudget
    {
        #region Private-Members

        private readonly ConcurrentDictionary<string, Window> _Windows = new ConcurrentDictionary<string, Window>(StringComparer.Ordinal);
        private readonly Func<DateTime> _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate using the system clock.
        /// </summary>
        public RetryBudget() : this(() => DateTime.UtcNow)
        {
        }

        /// <summary>
        /// Instantiate with a clock, for deterministic testing.
        /// </summary>
        /// <param name="clock">Function returning the current UTC time.</param>
        /// <exception cref="ArgumentNullException">Thrown when clock is null.</exception>
        public RetryBudget(Func<DateTime> clock)
        {
            _Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a request (first attempt).
        /// </summary>
        /// <param name="scope">Scope, for example the endpoint identifier.</param>
        /// <param name="policy">Retry policy; nothing is recorded when the budget is disabled.</param>
        public void RecordRequest(string scope, RetryPolicy? policy)
        {
            if (policy == null || policy.BudgetPercent <= 0) return;
            Window w = _Windows.GetOrAdd(scope ?? "", _ => new Window());
            lock (w)
            {
                w.Advance(_Clock(), policy.BudgetWindowSeconds);
                w.Requests[w.Index]++;
            }
        }

        /// <summary>
        /// Try to reserve a retry within the budget. When the budget is disabled, always succeeds.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="policy">Retry policy; may be null (always succeeds).</param>
        /// <returns>True if the retry may proceed (and was counted).</returns>
        public bool TryAcquireRetry(string scope, RetryPolicy? policy)
        {
            if (policy == null || policy.BudgetPercent <= 0) return true;
            Window w = _Windows.GetOrAdd(scope ?? "", _ => new Window());
            lock (w)
            {
                w.Advance(_Clock(), policy.BudgetWindowSeconds);
                long requests = 0;
                long retries = 0;
                for (int i = 0; i < w.Size; i++)
                {
                    requests += w.Requests[i];
                    retries += w.Retries[i];
                }

                double allowed = policy.BudgetMinRetries + (requests * policy.BudgetPercent / 100.0);
                if (retries + 1 > allowed) return false;
                w.Retries[w.Index]++;
                return true;
            }
        }

        #endregion

        #region Private-Methods

        private class Window
        {
            public long[] Requests = new long[1];
            public long[] Retries = new long[1];
            public int Size = 1;
            public int Index = 0;
            public long CurrentSecond = 0;

            public void Advance(DateTime now, int windowSeconds)
            {
                if (windowSeconds != Size)
                {
                    Size = windowSeconds;
                    Requests = new long[Size];
                    Retries = new long[Size];
                    Index = 0;
                    CurrentSecond = 0;
                }

                long second = now.Ticks / TimeSpan.TicksPerSecond;
                if (CurrentSecond == 0)
                {
                    CurrentSecond = second;
                    return;
                }

                long steps = second - CurrentSecond;
                if (steps <= 0) return;
                if (steps >= Size)
                {
                    Array.Clear(Requests);
                    Array.Clear(Retries);
                    Index = 0;
                }
                else
                {
                    for (long s = 0; s < steps; s++)
                    {
                        Index = (Index + 1) % Size;
                        Requests[Index] = 0;
                        Retries[Index] = 0;
                    }
                }
                CurrentSecond = second;
            }
        }

        #endregion
    }
}
