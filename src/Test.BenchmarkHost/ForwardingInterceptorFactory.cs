namespace Test.BenchmarkHost
{
    using Switchboard.Core;

    /// <summary>
    /// Creates a <see cref="ForwardingInterceptor"/> per WebSocket connection. Thread safe.
    /// </summary>
    public sealed class ForwardingInterceptorFactory : IWebSocketInterceptorFactory
    {
        #region Public-Methods

        /// <inheritdoc />
        public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
        {
            return ForwardingInterceptor.Instance;
        }

        #endregion
    }
}
