#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// A TCP session handler (and its own factory) that runs a delegate for each connection, counting the sessions it
    /// created and finished. Thread safe.
    /// </summary>
    public sealed class DelegateTcpSessionHandler : ITcpSessionHandlerFactory, ITcpSessionHandler
    {
        #region Public-Members

        /// <summary>
        /// Sessions created.
        /// </summary>
        public int Created => Volatile.Read(ref _Created);

        /// <summary>
        /// Sessions whose delegate finished (returned or threw).
        /// </summary>
        public int Finished => Volatile.Read(ref _Finished);

        /// <summary>
        /// The last context created, or null.
        /// </summary>
        public TcpSessionContext? LastContext => Volatile.Read(ref _LastContext);

        #endregion

        #region Private-Members

        private readonly Func<TcpSessionContext, CancellationToken, Task> _Run;
        private int _Created = 0;
        private int _Finished = 0;
        private TcpSessionContext? _LastContext = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="run">The session body. Cannot be null.</param>
        public DelegateTcpSessionHandler(Func<TcpSessionContext, CancellationToken, Task> run)
        {
            _Run = run ?? throw new ArgumentNullException(nameof(run));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the handler for a connection (this instance).
        /// </summary>
        /// <param name="context">Connection.</param>
        /// <returns>This instance.</returns>
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            Interlocked.Increment(ref _Created);
            Volatile.Write(ref _LastContext, context);
            return this;
        }

        /// <summary>
        /// Run the delegate.
        /// </summary>
        /// <param name="context">Connection.</param>
        /// <param name="token">Cancelled when the proxy closes the connection.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(TcpSessionContext context, CancellationToken token)
        {
            try
            {
                await _Run(context, token).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Increment(ref _Finished);
            }
        }

        #endregion
    }
}
