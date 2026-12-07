#nullable enable

namespace Switchboard.Core.Services
{
    /// <summary>
    /// A host that serves one configured listener (for example a TCP listener host for a <c>Listeners.Tcp</c> entry).
    /// Registered with <c>SwitchboardDaemon.Drainables</c>, it is drained at shutdown like any <see cref="IDrainable"/>,
    /// and the listener API (<c>GET /listeners</c>) reads <see cref="IsBound"/>, <see cref="IDrainable.ActiveCount"/>,
    /// and <see cref="EndpointCount"/> from it by <see cref="ListenerId"/>. A configured listener with no registered
    /// host is reported as not bound.
    /// </summary>
    /// <remarks>Implementations must be thread safe.</remarks>
    public interface IListenerHost : IDrainable
    {
        /// <summary>
        /// The listener identifier (<c>Listeners.Tcp[].Id</c> or <c>Listeners.Http[].Id</c>). Never null.
        /// </summary>
        string ListenerId { get; }

        /// <summary>
        /// True while the socket is bound and accepting.
        /// </summary>
        bool IsBound { get; }

        /// <summary>
        /// Endpoints this listener serves (for a TCP listener, 0 or 1 TCP endpoint).
        /// </summary>
        int EndpointCount { get; }
    }
}
