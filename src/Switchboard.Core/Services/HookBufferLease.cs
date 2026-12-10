#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// One reservation from a <see cref="HookBufferBudget"/>: the bytes one decision body, buffered response, pending event
    /// or line, or WebSocket message direction holds. It grows before bytes are read (<see cref="TryResize"/>), shrinks as
    /// they are let go, and releases everything when disposed; disposing twice is harmless. A refused growth counts one
    /// rejection of its kind. Not thread-safe; one owner at a time.
    /// </summary>
    internal sealed class HookBufferLease : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// Bytes this lease holds.
        /// </summary>
        internal long Bytes { get; private set; } = 0;

        /// <summary>
        /// True once a growth was refused.
        /// </summary>
        internal bool Refused { get; private set; } = false;

        #endregion

        #region Private-Members

        private readonly HookBufferBudget _Budget;
        private readonly string _Kind;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="budget">Budget.</param>
        /// <param name="kind">Rejection label.</param>
        internal HookBufferLease(HookBufferBudget budget, string kind)
        {
            _Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            _Kind = kind ?? throw new ArgumentNullException(nameof(kind));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Hold exactly <paramref name="total"/> bytes: reserve the difference when growing (which may be refused) or release
        /// it when shrinking (which always succeeds).
        /// </summary>
        /// <param name="total">Bytes to hold; negative is treated as 0.</param>
        /// <returns>False when growing was refused; the lease then keeps what it held.</returns>
        internal bool TryResize(long total)
        {
            total = Math.Max(0, total);
            if (total > Bytes)
            {
                if (!_Budget.TryReserve(total - Bytes))
                {
                    Refused = true;
                    HookBufferTelemetry.RecordRejection(_Kind);
                    return false;
                }
            }
            else if (total < Bytes)
            {
                _Budget.Release(Bytes - total);
            }
            Bytes = total;
            return true;
        }

        /// <summary>
        /// Reserve <paramref name="bytes"/> more.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>False when refused.</returns>
        internal bool TryGrow(long bytes)
        {
            return TryResize(Bytes + Math.Max(0, bytes));
        }

        /// <summary>
        /// Release everything held.
        /// </summary>
        public void Dispose()
        {
            if (Bytes <= 0) return;
            _Budget.Release(Bytes);
            Bytes = 0;
        }

        #endregion
    }
}
