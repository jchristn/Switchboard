namespace Test.BenchmarkHost
{
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// A WebSocket interceptor whose verdict is always <see cref="WebSocketVerdict.Forward()"/>, so the message relay runs
    /// with no work of the application's own. Stateless and thread safe; one instance serves every connection.
    /// </summary>
    public sealed class ForwardingInterceptor : IWebSocketInterceptor
    {
        #region Public-Members

        /// <summary>
        /// The shared instance. Never null.
        /// </summary>
        public static ForwardingInterceptor Instance { get; } = new ForwardingInterceptor();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            return Task.FromResult(WebSocketVerdict.Forward());
        }

        /// <inheritdoc />
        public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            return Task.FromResult(WebSocketVerdict.Forward());
        }

        #endregion
    }
}
