#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Specialized;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Options for an upgrade tunnel to an origin.
    /// </summary>
    public class TunnelOptions
    {
        #region Public-Members

        /// <summary>
        /// Origin host name.
        /// </summary>
        public string Hostname { get; set; } = "localhost";

        /// <summary>
        /// Address to connect to instead of resolving <see cref="Hostname"/> (an instance expanded from DNS); the
        /// hostname is still used for TLS. Null (the default) resolves the hostname.
        /// </summary>
        public System.Net.IPAddress? ConnectAddress { get; set; } = null;

        /// <summary>
        /// Origin port.
        /// </summary>
        public int Port { get; set; } = 80;

        /// <summary>
        /// True to connect with TLS.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// The origin's TLS settings, used when <see cref="Ssl"/> is true. Null is the defaults.
        /// </summary>
        public OriginTlsSettings? Tls { get; set; } = null;

        /// <summary>
        /// The complete HTTP/1.1 request head sent to the origin, ending with an empty line.
        /// </summary>
        public string RequestHead { get; set; } = "";

        /// <summary>
        /// Connect timeout in milliseconds. Default is 10,000.
        /// </summary>
        public int ConnectTimeoutMs { get; set; } = 10000;

        /// <summary>
        /// Maximum milliseconds to wait for the origin's response head. Default is 30,000.
        /// </summary>
        public int HandshakeTimeoutMs { get; set; } = 30000;

        /// <summary>
        /// Close the tunnel after this many milliseconds without traffic in either direction. Zero disables.
        /// </summary>
        public int IdleTimeoutMs { get; set; } = 0;

        /// <summary>
        /// Headers appended to the origin's response head before it is relayed to the client. May be null.
        /// </summary>
        public NameValueCollection? AdditionalResponseHeaders { get; set; } = null;

        /// <summary>
        /// Maximum size of the origin's response head in bytes. Default is 65,536.
        /// </summary>
        public int MaxResponseHeadBytes { get; set; } = 65536;

        /// <summary>
        /// Invoked as bytes are relayed, with the direction (true for client to origin) and the byte count, so
        /// callers can record throughput while the tunnel runs instead of only when it closes. Invoked from the
        /// relay tasks; must be cheap, thread-safe, and must not throw. May be null.
        /// </summary>
        public Action<bool, long>? OnBytesRelayed { get; set; } = null;

        /// <summary>
        /// Invoked once when the origin's response head has been relayed to the client, with its status code
        /// (101 when the upgrade was accepted). Must not throw. May be null.
        /// </summary>
        public Action<int>? OnResponseStarted { get; set; } = null;

        /// <summary>
        /// Message relay for an intercepted WebSocket connection (<c>Hooks.WebSocketInterceptor</c>). When set and the
        /// origin answers 101, the tunnel relays the response head to the client and hands the connection to this delegate
        /// instead of pumping bytes: the client stream, the origin stream, the bytes already read past the origin's
        /// response head (for the origin side, never written to the client), the response head, and the result to fill in
        /// (byte counts, idle close). The tunnel closes the origin connection when the task completes. Null (the default)
        /// relays bytes.
        /// </summary>
        internal Func<Stream, Stream, byte[], string, TunnelResult, CancellationToken, Task>? MessageRelay { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TunnelOptions()
        {
        }

        #endregion
    }
}
