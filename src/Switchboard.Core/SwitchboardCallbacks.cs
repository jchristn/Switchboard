namespace Switchboard.Core
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;
    using WatsonWebserver.Core;

    /// <summary>
    /// Switchboard callbacks.
    /// </summary>
    public class SwitchboardCallbacks
    {
        #region Public-Members

        /// <summary>
        /// Authenticate and authorize a request.  This method will pass to your application an HttpContextBase object.  Your application should return a populated AuthContext object.
        /// </summary>
        public Func<HttpContextBase, Task<AuthContext>> AuthenticateAndAuthorize { get; set; }

        /// <summary>
        /// TCP session handler factories by key (v7.1, E8). A TCP endpoint whose <c>Handler</c> names a key serves each
        /// connection through the factory registered under it instead of relaying bytes; a key with no factory closes
        /// the connection at accept (close reason <c>HandlerError</c>) and is reported by <c>/config/validate</c> as
        /// <c>HookHandlerNotRegistered</c>. Keys are compared ordinally (case-sensitive). Registering or removing a key
        /// takes effect for connections accepted afterwards; open sessions keep their handler. Thread-safe for concurrent
        /// reads and writes (a <see cref="ConcurrentDictionary{TKey, TValue}"/>). Never null; empty by default.
        /// </summary>
        public IDictionary<string, ITcpSessionHandlerFactory> TcpSessionHandlers { get; } = new ConcurrentDictionary<string, ITcpSessionHandlerFactory>(StringComparer.Ordinal);

        #endregion

        #region Private-Members

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Switchboard callbacks.
        /// </summary>
        public SwitchboardCallbacks()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
