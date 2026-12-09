namespace SampleGateway
{
    using Switchboard.Core;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Creates one <see cref="PasswordGateHandler"/> per TCP connection, registered in
    /// <see cref="SwitchboardCallbacks.TcpSessionHandlers"/> under <see cref="Key"/>. Thread safe.
    /// </summary>
    public sealed class PasswordGateFactory : ITcpSessionHandlerFactory
    {
        #region Public-Members

        /// <summary>
        /// The key the <c>tenant-tcp</c> TCP endpoint names in <c>Handler</c>.
        /// </summary>
        public const string Key = "password-gate";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the handler for one accepted connection.
        /// </summary>
        /// <param name="context">The connection.</param>
        /// <returns>The handler.</returns>
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            return new PasswordGateHandler();
        }

        #endregion
    }
}
