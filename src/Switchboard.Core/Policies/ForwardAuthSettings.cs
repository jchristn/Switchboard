#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Forward authentication: before a request to an authenticated route is proxied, Switchboard sends a subrequest to
    /// an external authentication service at <see cref="Url"/> with the client headers named in
    /// <see cref="RequestHeaders"/> and <c>X-Forwarded-Method</c>, <c>X-Forwarded-Proto</c>, <c>X-Forwarded-Host</c>,
    /// <c>X-Forwarded-Uri</c>, and <c>X-Forwarded-For</c>. A <c>2xx</c> answer authenticates the request and the headers
    /// named in <see cref="ResponseHeaders"/> are copied from that answer onto the origin request (client-supplied copies
    /// of those headers are always removed first, so they cannot be forged). Any other status is returned to the client
    /// as the service sent it: status, body (up to 64 KiB), and the <c>Content-Type</c>, <c>Location</c>,
    /// <c>WWW-Authenticate</c>, <c>Set-Cookie</c>, and <c>Retry-After</c> headers. Fails closed: an unreachable service
    /// is answered with 503 and a subrequest that does not finish within <see cref="TimeoutMs"/> with 504.
    /// </summary>
    public class ForwardAuthSettings
    {
        #region Public-Members

        /// <summary>
        /// True to authenticate requests with the forward authentication service. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Absolute http or https URL of the authentication service, for example
        /// <c>http://authelia:9091/api/verify</c>. Required when enabled. Default is null.
        /// </summary>
        public string? Url
        {
            get => _Url;
            set => _Url = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// HTTP method of the subrequest: <c>GET</c>, <c>HEAD</c>, or <c>POST</c> (sent without a body). Default is
        /// <c>GET</c>. Null or whitespace restores the default; the value is upper-cased.
        /// </summary>
        public string Method
        {
            get => _Method;
            set => _Method = String.IsNullOrWhiteSpace(value) ? "GET" : value.Trim().ToUpperInvariant();
        }

        /// <summary>
        /// Client request headers sent to the authentication service (allow-list, case-insensitive). Default is
        /// <c>Authorization</c> and <c>Cookie</c>. At most 64 entries. The <c>X-Forwarded-*</c> headers above are always
        /// set by Switchboard and replace any of the same name.
        /// </summary>
        public List<string> RequestHeaders
        {
            get => _RequestHeaders;
            set => _RequestHeaders = value ?? new List<string>();
        }

        /// <summary>
        /// Headers copied from a <c>2xx</c> answer of the authentication service onto the origin request (allow-list,
        /// case-insensitive), for example <c>Remote-User</c>, <c>Remote-Groups</c>, <c>X-Forwarded-User</c>. Client-supplied
        /// copies of these headers are removed from every request to the endpoint. Hop-by-hop and framing headers and
        /// <c>Host</c> are not allowed. Default is empty. At most 64 entries.
        /// </summary>
        public List<string> ResponseHeaders
        {
            get => _ResponseHeaders;
            set => _ResponseHeaders = value ?? new List<string>();
        }

        /// <summary>
        /// Header of a <c>2xx</c> answer whose value becomes the authenticated identity (<c>AuthContext.Identity</c>), so
        /// rate limit and affinity key source <c>Identity</c>, request history, and the auth context header see the user.
        /// A client-supplied copy is removed before the request is forwarded. Null (the default) leaves the identity unset.
        /// </summary>
        public string? IdentityHeader
        {
            get => _IdentityHeader;
            set => _IdentityHeader = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Time allowed for the whole subrequest (connect, answer, and the body of a denial), in milliseconds. Default is
        /// 5,000. Minimum is 100. Maximum is 60,000. Values are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 100, 60000);
        }

        /// <summary>
        /// Seconds a <c>2xx</c> answer is reused for later requests carrying the same credential (the value of
        /// <see cref="CacheKeyHeader"/> or <see cref="CacheKeyCookie"/>), per instance and per endpoint. 0 (the default)
        /// sends a subrequest for every request. Minimum is 0. Maximum is 3,600. Values are clamped. Denials are never
        /// cached. A revoked session stays accepted until its entry expires, so keep this short.
        /// </summary>
        public int CacheTtlSeconds
        {
            get => _CacheTtlSeconds;
            set => _CacheTtlSeconds = Math.Clamp(value, 0, 3600);
        }

        /// <summary>
        /// Request header whose value keys the success cache, for example <c>Authorization</c>. Checked before
        /// <see cref="CacheKeyCookie"/>. A request without the header or the cookie is never served from the cache.
        /// Default is null.
        /// </summary>
        public string? CacheKeyHeader
        {
            get => _CacheKeyHeader;
            set => _CacheKeyHeader = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Request cookie whose value keys the success cache, for example <c>authelia_session</c>. Default is null.
        /// </summary>
        public string? CacheKeyCookie
        {
            get => _CacheKeyCookie;
            set => _CacheKeyCookie = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Most entries the success cache keeps per instance (over every endpoint); when full, the cache is emptied.
        /// Default is 10,000. Minimum is 1. Maximum is 1,000,000. Values are clamped.
        /// </summary>
        public int CacheMaxEntries
        {
            get => _CacheMaxEntries;
            set => _CacheMaxEntries = Math.Clamp(value, 1, 1000000);
        }

        /// <summary>
        /// TLS settings for an https <see cref="Url"/>: certificate validation, a private CA, the server name, and a
        /// client certificate, as for an origin's <c>Connection.Tls</c>. Never null; the defaults validate against the
        /// system's roots.
        /// </summary>
        public OriginTlsSettings Tls
        {
            get => _Tls;
            set => _Tls = value ?? new OriginTlsSettings();
        }

        #endregion

        #region Private-Members

        private string? _Url = null;
        private string _Method = "GET";
        private List<string> _RequestHeaders = new List<string> { "Authorization", "Cookie" };
        private List<string> _ResponseHeaders = new List<string>();
        private string? _IdentityHeader = null;
        private int _TimeoutMs = 5000;
        private int _CacheTtlSeconds = 0;
        private string? _CacheKeyHeader = null;
        private string? _CacheKeyCookie = null;
        private int _CacheMaxEntries = 10000;
        private OriginTlsSettings _Tls = new OriginTlsSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ForwardAuthSettings()
        {
        }

        #endregion
    }
}
