namespace Switchboard.Core.Tcp
{
    /// <summary>
    /// How one direction of a TCP relay ended (<see cref="TcpProxyService"/>).
    /// </summary>
    internal enum TcpPumpResultEnum
    {
        /// <summary>
        /// The source ended its stream normally (FIN); the end was passed on.
        /// </summary>
        SourceEnded,

        /// <summary>
        /// Reading from the source failed (reset or socket error).
        /// </summary>
        SourceReset,

        /// <summary>
        /// Writing to the destination failed (reset or socket error).
        /// </summary>
        DestinationReset,

        /// <summary>
        /// The relay was stopped (a close request, or the sockets were closed).
        /// </summary>
        Cancelled
    }
}
