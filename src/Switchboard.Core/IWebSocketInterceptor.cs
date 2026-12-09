#nullable enable

namespace Switchboard.Core
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Sees every complete text and binary message of one WebSocket connection and decides what happens to it. Created
    /// by an <see cref="IWebSocketInterceptorFactory"/> per connection. Ping, pong, and close frames are handled by
    /// Switchboard and never reach the interceptor; fragmented messages are reassembled first, up to the endpoint's
    /// <c>Hooks.WebSocketMaxMessageBytes</c>.
    /// <para>
    /// Messages of one direction are handed over one at a time, in order, and the next message of that direction waits
    /// for the verdict. The two directions run concurrently, so <see cref="OnClientMessageAsync"/> and
    /// <see cref="OnOriginMessageAsync"/> may run at the same time and must not share unsynchronized state.
    /// </para>
    /// <para>
    /// Each call gets the time in <see cref="SwitchboardCallbacks.HookTimeoutMs"/>. An exception, a null verdict, an
    /// invalid verdict, or a timeout closes both sides with 1011. When the connection ends, an interceptor that
    /// implements <see cref="System.IAsyncDisposable"/> or <see cref="System.IDisposable"/> is disposed.
    /// </para>
    /// </summary>
    public interface IWebSocketInterceptor
    {
        /// <summary>
        /// A message from the client, on its way to the origin.
        /// </summary>
        /// <param name="message">The message. Its payload is valid only until the returned task completes; copy it to keep it.</param>
        /// <param name="token">Cancelled at the hook timeout and when the connection closes.</param>
        /// <returns>The verdict. Must not be null.</returns>
        Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token);

        /// <summary>
        /// A message from the origin, on its way to the client.
        /// </summary>
        /// <param name="message">The message. Its payload is valid only until the returned task completes; copy it to keep it.</param>
        /// <param name="token">Cancelled at the hook timeout and when the connection closes.</param>
        /// <returns>The verdict. Must not be null.</returns>
        Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token);
    }
}
