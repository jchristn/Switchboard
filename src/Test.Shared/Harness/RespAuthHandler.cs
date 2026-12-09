#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// A RESP-aware TCP session handler factory for tests (E8 acceptance): each session answers <c>AUTH</c> itself
    /// against <see cref="Password"/>, refuses every other command until then, then relays commands to an origin and
    /// replies back, keeps <c>SUBSCRIBE</c> sessions, and when its origin goes away dials again (reaching a surviving
    /// origin) and subscribes again to its channels, hiding the repeated confirmations. See <see cref="RespAuthSession"/>.
    /// Thread safe.
    /// </summary>
    public sealed class RespAuthHandler : ITcpSessionHandlerFactory
    {
        #region Public-Members

        /// <summary>
        /// The password <c>AUTH</c> must give.
        /// </summary>
        public string Password { get; }

        /// <summary>
        /// Sessions created.
        /// </summary>
        public int Sessions => Volatile.Read(ref _Sessions);

        /// <summary>
        /// Origin connections opened again after one was lost, across sessions.
        /// </summary>
        public int Reconnects => Volatile.Read(ref _Reconnects);

        /// <summary>
        /// Times a session subscribed again after a reconnect.
        /// </summary>
        public int Resubscribes => Volatile.Read(ref _Resubscribes);

        /// <summary>
        /// Identifier of the origin the latest dial reached, or null.
        /// </summary>
        public string? LastOriginId => Volatile.Read(ref _LastOriginId);

        #endregion

        #region Private-Members

        private int _Sessions = 0;
        private int _Reconnects = 0;
        private int _Resubscribes = 0;
        private string? _LastOriginId = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="password">Password for <c>AUTH</c>. Cannot be null.</param>
        public RespAuthHandler(string password)
        {
            Password = password ?? throw new ArgumentNullException(nameof(password));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the session for a connection.
        /// </summary>
        /// <param name="context">Connection.</param>
        /// <returns>A new session.</returns>
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            Interlocked.Increment(ref _Sessions);
            return new RespAuthSession(this);
        }

        #endregion

        #region Internal-Methods

        internal void NoteDial(string originId, bool reconnect)
        {
            Volatile.Write(ref _LastOriginId, originId);
            if (reconnect) Interlocked.Increment(ref _Reconnects);
        }

        internal void NoteResubscribe()
        {
            Interlocked.Increment(ref _Resubscribes);
        }

        #endregion
    }
}
