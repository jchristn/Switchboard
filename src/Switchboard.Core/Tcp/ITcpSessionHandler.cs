#nullable enable

namespace Switchboard.Core.Tcp
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Serves one connection of a TCP endpoint in place of the byte relay (v7.1, E8): it reads and writes the client
    /// through <see cref="TcpSessionContext.ClientStream"/>, opens origin connections with
    /// <see cref="TcpSessionContext.DialOriginAsync"/>, and may hand the rest of the session to
    /// <see cref="TcpRelay.PumpAsync"/>. Created by an <see cref="ITcpSessionHandlerFactory"/>, one per connection.
    /// </summary>
    /// <remarks>
    /// <para>The session lasts as long as <see cref="RunAsync"/>. When it returns, the connection closes: with the close
    /// reason <c>HandlerClosed</c> (or the end <see cref="TcpRelay.PumpAsync"/> saw, when the handler relayed), both
    /// sockets ending with a FIN. When it throws, both sockets are reset and the close reason is <c>HandlerError</c>,
    /// unless the exception came from a failed dial (<see cref="TcpOriginDialException"/>: the dial's own reason, such as
    /// <c>ConnectRefused</c>) or from a reset of the client or origin stream (<c>ClientRst</c>, <c>OriginRst</c>).</para>
    /// <para>The token passed to <see cref="RunAsync"/> is cancelled when the proxy closes the connection: the endpoint's
    /// idle timeout (no byte in either direction on the client or any origin stream) or lifetime limit, a drain deadline,
    /// or a shutdown. The handler should then return promptly. A handler still running a second
    /// (<see cref="TcpProxyService.HandlerExitGraceMs"/>) later has its sockets reset so its reads and writes fail. A
    /// drain is announced earlier through <see cref="TcpSessionContext.DrainToken"/>.</para>
    /// <para>A handler that also implements <see cref="System.IAsyncDisposable"/> or <see cref="System.IDisposable"/> is
    /// disposed after <see cref="RunAsync"/> ends. Origin connections the handler left open are closed for it.</para>
    /// </remarks>
    public interface ITcpSessionHandler
    {
        /// <summary>
        /// Serve the connection until the session ends.
        /// </summary>
        /// <param name="context">The connection. Never null.</param>
        /// <param name="token">Cancelled when the proxy closes the connection.</param>
        /// <returns>A task that completes when the session ends.</returns>
        Task RunAsync(TcpSessionContext context, CancellationToken token);
    }
}
