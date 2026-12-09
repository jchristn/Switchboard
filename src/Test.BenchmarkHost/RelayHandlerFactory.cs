namespace Test.BenchmarkHost
{
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Creates the <see cref="RelayHandler"/> for every TCP session. Thread safe.
    /// </summary>
    public sealed class RelayHandlerFactory : ITcpSessionHandlerFactory
    {
        #region Public-Methods

        /// <inheritdoc />
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            return RelayHandler.Instance;
        }

        #endregion
    }
}
