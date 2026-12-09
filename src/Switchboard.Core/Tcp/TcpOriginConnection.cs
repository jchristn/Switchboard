#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.IO;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A connection to one origin, opened by <see cref="TcpSessionContext.DialOriginAsync"/> for a session handler
    /// (v7.1, E8). The PROXY protocol v2 header was already sent when the endpoint asks for it, so the first byte written
    /// to <see cref="Stream"/> is the handler's. Disposing closes the connection (with a FIN) and gives back the origin's
    /// connection slot (<c>MaxParallelRequests</c>); connections the handler leaves open are closed when the session ends.
    /// </summary>
    /// <remarks>Dispose is thread-safe and idempotent. The stream supports one reader and one writer at a time.</remarks>
    public sealed class TcpOriginConnection : IAsyncDisposable, IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The origin's stream. Reads and writes reset the session's idle clock. A reset or error of the origin surfaces
        /// as <see cref="IOException"/>; a read returning 0 means the origin ended its stream. Disposing the stream does not
        /// close the connection; dispose this object. Never null.
        /// </summary>
        public Stream Stream => _Stream;

        /// <summary>
        /// Identifier of the origin connected to (for an origin expanded from DNS, the expanded instance's identifier).
        /// Never null.
        /// </summary>
        public string OriginId { get; }

        /// <summary>
        /// The origin address and port connected to, or null when it could not be read.
        /// </summary>
        public IPEndPoint? OriginEndPoint { get; }

        /// <summary>
        /// True once the connection was disposed or closed with the session.
        /// </summary>
        public bool IsClosed => Volatile.Read(ref _Closed) == 1;

        #endregion

        #region Internal-Members

        internal OriginServer Origin => _Origin;

        #endregion

        #region Private-Members

        private readonly TcpSocketStream _Stream;
        private readonly OriginServer _Origin;
        private readonly TcpSessionContext _Session;
        private int _Closed = 0;

        #endregion

        #region Constructors-and-Factories

        internal TcpOriginConnection(TcpSocketStream stream, OriginServer origin, IPEndPoint? endPoint, TcpSessionContext session)
        {
            _Stream = stream;
            _Origin = origin;
            _Session = session;
            OriginId = origin.Identifier;
            OriginEndPoint = endPoint;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Close the connection with a FIN and give back the origin's connection slot. Thread-safe and idempotent.
        /// </summary>
        public void Dispose()
        {
            Close(false);
        }

        /// <summary>
        /// Close the connection with a FIN and give back the origin's connection slot. Thread-safe and idempotent.
        /// </summary>
        /// <returns>A completed task.</returns>
        public ValueTask DisposeAsync()
        {
            Close(false);
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Internal-Methods

        // Close the socket (with a reset when asked), give the slot back once, and leave the session's open list.
        internal void Close(bool reset)
        {
            if (Interlocked.Exchange(ref _Closed, 1) == 1) return;
            TcpProxyConnection.CloseSocket(_Stream.Socket, reset);
            _Origin.TcpConnectionClosed();
            _Session.Released(this);
        }

        #endregion
    }
}
