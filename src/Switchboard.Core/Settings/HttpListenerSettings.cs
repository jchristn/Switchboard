#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Policies;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// One HTTP listener for gateway traffic: a socket that receives proxied requests (REST, S3, WebSockets, SSE, gRPC).
    /// It extends Watson's <see cref="WebserverSettings"/>, so every Watson option (<c>Hostname</c>, <c>Port</c>,
    /// <c>Ssl</c> including mutual TLS, <c>Protocols</c> for HTTP/2 and HTTP/3, <c>IO</c>, <c>Timeout</c>,
    /// <c>Headers</c>, <c>AccessControl</c>, <c>AltSvc</c>, <c>Debug</c>, <c>Telemetry</c>) is set per listener, with
    /// Watson's defaults (host name <c>localhost</c>, port 8000, TLS off). Routing and policies stay on endpoints, which
    /// name the listeners they serve in <c>ApiEndpoint.Listeners</c>. Listeners are read at startup; changes need a
    /// restart. One default differs from Watson's: <c>IO.EnableKeepAlive</c> is true (see <see cref="IO"/>).
    /// </summary>
    /// <remarks>Not thread safe for writes; settings are treated as read-only once the listener starts, except for the
    /// TLS certificate, which ACME replaces in place.</remarks>
    public class HttpListenerSettings : WebserverSettings
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier, unique across <c>Listeners.Http</c> and <c>Listeners.Tcp</c>. Letters, digits,
        /// <c>-</c>, and <c>_</c>, at most 64 characters. Endpoints refer to it in their <c>Listeners</c> list, and it is
        /// available to requests as <c>RequestFacts.ListenerId</c>. Required; an empty or invalid value is reported by
        /// settings validation and stops startup. Default is null.
        /// </summary>
        public string? Id
        {
            get => _Id;
            set => _Id = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Request history default for requests received on this listener, used by endpoints that do not set their own
        /// <c>History</c> policy. Resolution order: the endpoint's <c>History</c>, then this value, then the built-in
        /// default (every request recorded); the global <c>RequestHistory.Enable</c> switch applies first. Default is
        /// null (no listener default). Read at startup.
        /// </summary>
        public HistoryPolicy? History { get; set; } = null;

        /// <summary>
        /// Input and output settings (Watson <see cref="IOSettings"/>). Same object as the base class's <c>IO</c>. On a
        /// listener, <c>EnableKeepAlive</c> defaults to true (Watson's default is false), so clients reuse connections;
        /// set it to false to answer every response with <c>Connection: close</c>, as v6 did. A settings file's
        /// <c>IO</c> section is applied to the existing object, so the fields it leaves out keep these defaults and a
        /// value it sets (including <c>"EnableKeepAlive": false</c>) is kept. Assigning a new <see cref="IOSettings"/>
        /// in code replaces the defaults with Watson's. Never null.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public new IOSettings IO
        {
            get => base.IO;
            set => base.IO = value;
        }

        #endregion

        #region Private-Members

        private string? _Id = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with Watson's defaults, keep-alive on (<c>IO.EnableKeepAlive</c>), and no identifier.
        /// </summary>
        public HttpListenerSettings()
        {
            base.IO.EnableKeepAlive = true;
        }

        /// <summary>
        /// Instantiate with Watson's defaults and keep-alive on (<c>IO.EnableKeepAlive</c>).
        /// </summary>
        /// <param name="id">Listener identifier; see <see cref="Id"/>.</param>
        /// <param name="hostname">Address to bind: a host name, an IP address, or <c>*</c>.</param>
        /// <param name="port">Port, 1 to 65535.</param>
        /// <param name="ssl">True to enable TLS.</param>
        public HttpListenerSettings(string id, string hostname, int port, bool ssl = false)
            : base(hostname, port, ssl)
        {
            Id = id;
            base.IO.EnableKeepAlive = true;
        }

        #endregion
    }
}
