#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;

    /// <summary>
    /// The request attributes policies are evaluated against: method, path, host, headers, query, cookies,
    /// resolved client address, route parameters, and authenticated identity. Decoupled from the web server
    /// so every policy evaluator is unit-testable. Not thread-safe for mutation; build one per request.
    /// </summary>
    public class RequestFacts
    {
        #region Public-Members

        /// <summary>
        /// HTTP method, upper case. Default is <c>GET</c>.
        /// </summary>
        public string Method
        {
            get => _Method;
            set => _Method = String.IsNullOrEmpty(value) ? "GET" : value.ToUpperInvariant();
        }

        /// <summary>
        /// Request path without the query string. Default is <c>/</c>.
        /// </summary>
        public string Path
        {
            get => _Path;
            set => _Path = String.IsNullOrEmpty(value) ? "/" : value;
        }

        /// <summary>
        /// Client-facing host name, lower case and without the port. Null when unknown.
        /// </summary>
        public string? Host
        {
            get => _Host;
            set => _Host = NormalizeHost(value);
        }

        /// <summary>
        /// Client-facing port, or null when unknown.
        /// </summary>
        public int? Port { get; set; } = null;

        /// <summary>
        /// Client-facing scheme (<c>http</c> or <c>https</c>). Default is <c>http</c>.
        /// </summary>
        public string Scheme
        {
            get => _Scheme;
            set => _Scheme = String.IsNullOrEmpty(value) ? "http" : value.ToLowerInvariant();
        }

        /// <summary>
        /// Request headers (case-insensitive). Never null.
        /// </summary>
        public NameValueCollection Headers
        {
            get => _Headers;
            set
            {
                _Headers = value ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                _Cookies = null;
            }
        }

        /// <summary>
        /// Query-string parameters. Never null.
        /// </summary>
        public NameValueCollection Query
        {
            get => _Query;
            set => _Query = value ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        }

        /// <summary>
        /// Route parameters captured by the matched route pattern. Never null.
        /// </summary>
        public NameValueCollection RouteParameters
        {
            get => _RouteParameters;
            set => _RouteParameters = value ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        }

        /// <summary>
        /// Cookies parsed from the <c>Cookie</c> header on first access (names are case-sensitive; the first
        /// occurrence of a name wins). Never null.
        /// </summary>
        public IReadOnlyDictionary<string, string> Cookies
        {
            get
            {
                if (_Cookies == null) _Cookies = ParseCookies(_Headers.GetValues("cookie"));
                return _Cookies;
            }
        }

        /// <summary>
        /// Address of the directly connected peer. Null when unknown.
        /// </summary>
        public string? PeerIp { get; set; } = null;

        /// <summary>
        /// Resolved client address (equal to <see cref="PeerIp"/> unless the peer is a trusted proxy).
        /// Null when unknown.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        /// <summary>
        /// True when the directly connected peer is a trusted proxy.
        /// </summary>
        public bool PeerTrusted { get; set; } = false;

        /// <summary>
        /// Incoming <c>X-Forwarded-For</c> chain from a trusted peer, preserved when forwarding. Null otherwise.
        /// </summary>
        public string? TrustedForwardedFor { get; set; } = null;

        /// <summary>
        /// Authenticated identity, once known. Null when the request is not authenticated.
        /// </summary>
        public string? Identity { get; set; } = null;

        /// <summary>
        /// Switchboard request identifier. Null when not assigned.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Identifier of the matched endpoint. Null before matching.
        /// </summary>
        public string? EndpointId { get; set; } = null;

        /// <summary>
        /// Identifier of the selected origin. Null before selection.
        /// </summary>
        public string? OriginId { get; set; } = null;

        /// <summary>
        /// Identifier of the HTTP listener (<c>Listeners.Http[].Id</c>) that received the request. Route matching considers
        /// only endpoints that serve this listener. Null when the request did not come through a gateway listener (for
        /// example in unit tests), in which case every endpoint is considered.
        /// </summary>
        public string? ListenerId { get; set; } = null;

        /// <summary>
        /// The identifier <see cref="ListenerId"/> has been renamed to since startup (<c>PUT /settings</c>
        /// <c>ListenerRenames</c>), or null. Route matching also considers endpoints that name it, so a renamed listener
        /// keeps serving its endpoints until a restart binds it under the new identifier. History, telemetry, and analytics
        /// keep reporting <see cref="ListenerId"/>.
        /// </summary>
        public string? ListenerAlias { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// What the gateway notes for the request's analytics record. A struct held inline, so noting allocates nothing.
        /// </summary>
        internal Switchboard.Core.Analytics.AnalyticsRequestMarks AnalyticsMarks;

        /// <summary>
        /// The validated <see cref="GatewayDecision"/> the decision hook returned for this request with
        /// <see cref="GatewayDecisionKindEnum.Continue"/>, or null when no decision hook ran. Read by the origin request
        /// builders (path, query, and header rewrites on every attempt) and carries <see cref="GatewayDecision.State"/>,
        /// <see cref="GatewayDecision.ResponseMode"/>, and the other fields later hooks use. A field, so a request without
        /// a hook allocates nothing.
        /// </summary>
        internal GatewayDecision? Decision;

        /// <summary>
        /// The validated <see cref="GatewayDecision"/> with <see cref="GatewayDecisionKindEnum.Respond"/> that answered this
        /// request, or null. Kept apart from <see cref="Decision"/> so nothing that rewrites origin requests sees it; read
        /// only for the completion summary's state and tags (plan item E6).
        /// </summary>
        internal GatewayDecision? RespondDecision;

        /// <summary>
        /// The target of the last request sent to an origin: the absolute URL for a proxied request, the path and query for
        /// a WebSocket upgrade. Null when nothing was sent. Holds a string the request already built, so noting it allocates
        /// nothing; the completion summary derives <see cref="GatewayRequestSummary.OriginPath"/> from it (plan item E6).
        /// </summary>
        internal string? OriginTarget;

        /// <summary>
        /// The response transform the decision asked for (plan item E5), or null when it asked for none or no decision
        /// hook ran. A field, so a request without a transform allocates nothing.
        /// </summary>
        internal Switchboard.Core.Services.ResponseTransformPlan? ResponseTransform;

        /// <summary>
        /// The request body filter the decision asked for (plan item SB-12), with its run once the body was filtered, or
        /// null when it asked for none. A field, so a request without a filter allocates nothing.
        /// </summary>
        internal RequestBodyFilterPlan? RequestBodyFilter;

        /// <summary>
        /// Headers copied from a forward authentication service's 2xx answer onto the origin request (7.4.0), or null when
        /// forward authentication did not authenticate the request.
        /// </summary>
        internal System.Collections.Specialized.NameValueCollection? ForwardAuthHeaders;

        /// <summary>
        /// True when HTTP Basic authentication authenticated the request and its <c>StripFromRequest</c> is on, so the
        /// <c>Authorization</c> header is not forwarded to the origin (7.4.0).
        /// </summary>
        internal bool StripAuthorization;

        /// <summary>
        /// History default of the listener the request arrived on (v7.4.0), for the redaction rules the gateway applies
        /// to log lines, spans, and analytics. Null when the listener sets none.
        /// </summary>
        internal HistoryPolicy? ListenerHistory;

        /// <summary>
        /// Redactor built for this request's log lines, spans, and analytics (v7.4.0), cached with the endpoint it was
        /// built for (<see cref="RedactorEndpoint"/>). Null until first used.
        /// </summary>
        internal HistoryRedactor? Redactor;

        /// <summary>
        /// The endpoint <see cref="Redactor"/> was built for.
        /// </summary>
        internal ApiEndpoint? RedactorEndpoint;

        #endregion

        #region Private-Members

        private string _Method = "GET";
        private string _Path = "/";
        private string? _Host = null;
        private string _Scheme = "http";
        private NameValueCollection _Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        private NameValueCollection _Query = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        private NameValueCollection _RouteParameters = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        private Dictionary<string, string>? _Cookies = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RequestFacts()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Normalize a host value: strip any port and IPv6 brackets' port, trim a trailing dot, lower-case.
        /// </summary>
        /// <param name="host">Host, possibly with a port; may be null.</param>
        /// <returns>Normalized host, or null when empty.</returns>
        public static string? NormalizeHost(string? host)
        {
            if (String.IsNullOrWhiteSpace(host)) return null;
            string h = host.Trim();

            if (h.StartsWith("[", StringComparison.Ordinal))
            {
                int close = h.IndexOf(']');
                h = close > 0 ? h.Substring(0, close + 1) : h;
            }
            else
            {
                int firstColon = h.IndexOf(':');
                int lastColon = h.LastIndexOf(':');
                // Only strip a port when there is exactly one colon (an unbracketed IPv6 literal has several).
                if (firstColon > 0 && firstColon == lastColon) h = h.Substring(0, firstColon);
            }

            h = h.TrimEnd('.').ToLowerInvariant();
            return h.Length == 0 ? null : h;
        }

        /// <summary>
        /// Parse <c>Cookie</c> header values into a dictionary.
        /// </summary>
        /// <param name="headerValues">Header values; may be null.</param>
        /// <returns>Cookies by name; never null.</returns>
        public static Dictionary<string, string> ParseCookies(IEnumerable<string>? headerValues)
        {
            Dictionary<string, string> ret = new Dictionary<string, string>(StringComparer.Ordinal);
            if (headerValues == null) return ret;

            foreach (string headerValue in headerValues)
            {
                if (String.IsNullOrEmpty(headerValue)) continue;
                foreach (string part in headerValue.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    string name = part.Substring(0, eq).Trim();
                    string value = part.Substring(eq + 1).Trim();
                    if (value.Length >= 2 && value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal))
                        value = value.Substring(1, value.Length - 2);
                    if (name.Length == 0) continue;
                    if (!ret.ContainsKey(name)) ret[name] = value;
                }
            }

            return ret;
        }

        #endregion
    }
}
