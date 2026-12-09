namespace Test.BenchmarkHost
{
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// A TCP session handler that does what the byte relay does: dial an origin with the endpoint's rules, then relay
    /// both ways with <see cref="TcpRelay.PumpAsync"/> until both sides end. Stateless and thread safe; one instance
    /// serves every session.
    /// </summary>
    public sealed class RelayHandler : ITcpSessionHandler
    {
        #region Public-Members

        /// <summary>
        /// The shared instance. Never null.
        /// </summary>
        public static RelayHandler Instance { get; } = new RelayHandler();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task RunAsync(TcpSessionContext context, CancellationToken token)
        {
            await using (TcpOriginConnection origin = await context.DialOriginAsync(token).ConfigureAwait(false))
            {
                await TcpRelay.PumpAsync(context.ClientStream, origin.Stream, token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
