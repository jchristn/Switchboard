#nullable enable

namespace Switchboard.Core.Tcp
{
    /// <summary>
    /// Creates the session handler for each connection of a TCP endpoint whose <c>Handler</c> names this factory's key
    /// (v7.1, E8). Register an instance in <see cref="SwitchboardCallbacks.TcpSessionHandlers"/> under the key.
    /// </summary>
    /// <remarks>
    /// <see cref="Create"/> is called once per accepted connection, on the connection's own task, after the PROXY
    /// protocol header (when the listener accepts one), the IP filter, and the connection caps; it may be called from
    /// many threads at once, so an implementation must be thread-safe. An exception thrown by <see cref="Create"/>, or a
    /// null return, closes the connection with a reset and the close reason <c>HandlerError</c>.
    /// </remarks>
    public interface ITcpSessionHandlerFactory
    {
        /// <summary>
        /// Create the handler for one connection.
        /// </summary>
        /// <param name="context">The connection. Never null.</param>
        /// <returns>The handler. Must not be null.</returns>
        ITcpSessionHandler Create(TcpSessionContext context);
    }
}
