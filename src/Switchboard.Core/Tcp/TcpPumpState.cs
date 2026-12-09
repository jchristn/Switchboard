namespace Switchboard.Core.Tcp
{
    using System.Threading;

    /// <summary>
    /// Shared state of the two directions of one relay (<see cref="TcpRelay"/>): which side ended its stream first.
    /// Thread-safe.
    /// </summary>
    internal sealed class TcpPumpState
    {
        private int _FirstFin = 0;

        /// <summary>
        /// True when the client ended its stream first.
        /// </summary>
        internal bool ClientFinFirst => Volatile.Read(ref _FirstFin) == 1;

        /// <summary>
        /// Record a side that ended its stream; the first call wins.
        /// </summary>
        /// <param name="client">True for the client, false for the origin.</param>
        internal void NoteFin(bool client)
        {
            Interlocked.CompareExchange(ref _FirstFin, client ? 1 : 2, 0);
        }
    }
}
