namespace SampleGateway
{
    using System.Threading;

    /// <summary>
    /// Usage counters for one tenant, written by the completion callbacks. Thread safe (interlocked counters).
    /// </summary>
    public sealed class TenantUsage
    {
        #region Public-Members

        /// <summary>
        /// HTTP requests that ended, refused ones included.
        /// </summary>
        public long Requests => Interlocked.Read(ref _Requests);

        /// <summary>
        /// HTTP requests that ended with a status of 400 or more.
        /// </summary>
        public long Refused => Interlocked.Read(ref _Refused);

        /// <summary>
        /// Request body bytes received from clients (for a WebSocket, the bytes through the tunnel).
        /// </summary>
        public long BytesIn => Interlocked.Read(ref _BytesIn);

        /// <summary>
        /// Response body bytes sent to clients.
        /// </summary>
        public long BytesOut => Interlocked.Read(ref _BytesOut);

        /// <summary>
        /// TCP sessions that ended after the tenant authenticated.
        /// </summary>
        public long TcpSessions => Interlocked.Read(ref _TcpSessions);

        /// <summary>
        /// Bytes the TCP sessions exchanged with the client, both directions.
        /// </summary>
        public long TcpBytes => Interlocked.Read(ref _TcpBytes);

        #endregion

        #region Private-Members

        private long _Requests;
        private long _Refused;
        private long _BytesIn;
        private long _BytesOut;
        private long _TcpSessions;
        private long _TcpBytes;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one HTTP request.
        /// </summary>
        /// <param name="statusCode">Status the client got.</param>
        /// <param name="bytesIn">Body bytes received.</param>
        /// <param name="bytesOut">Body bytes sent.</param>
        public void AddRequest(int statusCode, long bytesIn, long bytesOut)
        {
            Interlocked.Increment(ref _Requests);
            if (statusCode >= 400) Interlocked.Increment(ref _Refused);
            Interlocked.Add(ref _BytesIn, bytesIn);
            Interlocked.Add(ref _BytesOut, bytesOut);
        }

        /// <summary>
        /// Count one TCP session.
        /// </summary>
        /// <param name="bytes">Bytes exchanged with the client, both directions.</param>
        public void AddTcpSession(long bytes)
        {
            Interlocked.Increment(ref _TcpSessions);
            Interlocked.Add(ref _TcpBytes, bytes);
        }

        #endregion
    }
}
