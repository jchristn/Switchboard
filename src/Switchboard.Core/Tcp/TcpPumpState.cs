namespace Switchboard.Core.Tcp
{
    using System;
    using System.Threading;

    /// <summary>
    /// Shared state of the two directions of one relay (<see cref="TcpRelay"/>): which side ended its stream first, and the
    /// first unexpected exception a stream threw. Thread-safe.
    /// </summary>
    internal sealed class TcpPumpState
    {
        private int _FirstFin = 0;
        private Exception _Fault = null;

        /// <summary>
        /// True when the client ended its stream first.
        /// </summary>
        internal bool ClientFinFirst => Volatile.Read(ref _FirstFin) == 1;

        /// <summary>
        /// The first exception a stream threw that is not a reset, a cancellation, or a closed stream; null when none.
        /// </summary>
        internal Exception Fault => Volatile.Read(ref _Fault);

        /// <summary>
        /// Record a side that ended its stream; the first call wins.
        /// </summary>
        /// <param name="client">True for the client, false for the origin.</param>
        internal void NoteFin(bool client)
        {
            Interlocked.CompareExchange(ref _FirstFin, client ? 1 : 2, 0);
        }

        /// <summary>
        /// Record an unexpected exception from a stream; the first call wins.
        /// </summary>
        /// <param name="fault">Exception.</param>
        internal void NoteFault(Exception fault)
        {
            Interlocked.CompareExchange(ref _Fault, fault, null);
        }
    }
}
