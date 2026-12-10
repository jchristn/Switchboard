#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// The hook buffer budget of one daemon (<see cref="HookBufferSettings.MaxTotalBytes"/>, plan item SB-5): a count of
    /// the bytes held for hooks, which reservations (<see cref="HookBufferLease"/>) add to and release. With a maximum of 0
    /// every reservation succeeds and the count only feeds <c>switchboard_hook_buffer_bytes</c>. Thread-safe.
    /// </summary>
    internal sealed class HookBufferBudget
    {
        #region Internal-Members

        /// <summary>
        /// Most bytes held at once; 0 means no limit.
        /// </summary>
        internal long MaxTotalBytes { get; }

        /// <summary>
        /// Bytes reserved now.
        /// </summary>
        internal long ReservedBytes
        {
            get => Interlocked.Read(ref _Reserved);
        }

        #endregion

        #region Private-Members

        private long _Reserved = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxTotalBytes">Most bytes held at once; 0 (or less) means no limit.</param>
        internal HookBufferBudget(long maxTotalBytes)
        {
            MaxTotalBytes = Math.Max(0, maxTotalBytes);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Start a reservation of zero bytes for one body, response, item stream, or message direction.
        /// </summary>
        /// <param name="kind">What it holds (<see cref="HookBufferTelemetry.Kind"/>), the label of a refusal.</param>
        /// <returns>The lease; dispose it to release what it holds.</returns>
        internal HookBufferLease Lease(string kind)
        {
            return new HookBufferLease(this, kind);
        }

        /// <summary>
        /// Reserve bytes when they fit the maximum.
        /// </summary>
        /// <param name="bytes">Bytes; zero or less always succeeds and reserves nothing.</param>
        /// <returns>True when reserved.</returns>
        internal bool TryReserve(long bytes)
        {
            if (bytes <= 0) return true;
            while (true)
            {
                long current = Interlocked.Read(ref _Reserved);
                long next = current + bytes;
                if (MaxTotalBytes > 0 && next > MaxTotalBytes) return false;
                if (Interlocked.CompareExchange(ref _Reserved, next, current) == current)
                {
                    HookBufferTelemetry.RecordBytes(bytes);
                    return true;
                }
            }
        }

        /// <summary>
        /// Release bytes reserved earlier.
        /// </summary>
        /// <param name="bytes">Bytes; zero or less does nothing.</param>
        internal void Release(long bytes)
        {
            if (bytes <= 0) return;
            Interlocked.Add(ref _Reserved, -bytes);
            HookBufferTelemetry.RecordBytes(-bytes);
        }

        #endregion
    }
}
