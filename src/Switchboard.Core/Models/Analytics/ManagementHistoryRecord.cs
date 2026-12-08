#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// One management API call received on the management listener: who called which route, from where, and the
    /// outcome. Kept apart from gateway request history. Never holds a token, password, key, cookie, or header: the
    /// caller is recorded by name (<see cref="Principal"/>), and a request body (only with
    /// <c>ManagementHistory.CaptureWriteRequestBodies</c>) has its secret fields masked.
    /// </summary>
    public class ManagementHistoryRecord
    {
        #region Public-Members

        /// <summary>
        /// Value of <see cref="RouteTemplate"/> when no management route matched the request (a 404).
        /// </summary>
        public const string UnmatchedRoute = "(unmatched)";

        /// <summary>
        /// Value of <see cref="Principal"/> for the static admin token.
        /// </summary>
        public const string AdminTokenPrincipal = "AdminToken";

        /// <summary>
        /// Primary key, assigned by the database.
        /// </summary>
        public long Id { get; set; } = 0;

        /// <summary>
        /// Stable identifier of the record.
        /// </summary>
        public Guid GUID
        {
            get => _GUID;
            set
            {
                if (value == Guid.Empty) throw new ArgumentException("GUID cannot be empty.", nameof(GUID));
                _GUID = value;
            }
        }

        /// <summary>
        /// When the request arrived (UTC).
        /// </summary>
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The Switchboard instance that served the request.
        /// </summary>
        public string? InstanceId { get; set; } = null;

        /// <summary>
        /// HTTP method, upper case.
        /// </summary>
        public string HttpMethod
        {
            get => _HttpMethod;
            set
            {
                if (String.IsNullOrEmpty(value)) value = "GET";
                _HttpMethod = value.ToUpperInvariant();
            }
        }

        /// <summary>
        /// The registered management route that handled the request, with its parameters (for example
        /// <c>/_sb/v1.0/origins/{guid}</c>); <see cref="UnmatchedRoute"/> when no route matched.
        /// </summary>
        public string RouteTemplate
        {
            get => _RouteTemplate;
            set => _RouteTemplate = String.IsNullOrEmpty(value) ? UnmatchedRoute : value;
        }

        /// <summary>
        /// Request path, without the query string.
        /// </summary>
        public string RequestPath
        {
            get => _RequestPath;
            set
            {
                if (String.IsNullOrEmpty(value)) value = "/";
                _RequestPath = value;
            }
        }

        /// <summary>
        /// HTTP status code returned.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// True when <see cref="StatusCode"/> is below 400.
        /// </summary>
        public bool Success { get; set; } = false;

        /// <summary>
        /// Time from receiving the request to sending the response, in milliseconds.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        /// <summary>
        /// Who called: the user name of a session, the credential name of a credential, <see cref="AdminTokenPrincipal"/>
        /// for the static admin token, or null when the caller did not authenticate.
        /// </summary>
        public string? Principal { get; set; } = null;

        /// <summary>
        /// How the caller authenticated: <c>Session</c>, <c>Credential</c>, <c>AdminToken</c>, or <c>None</c>.
        /// </summary>
        public string AuthMethod { get; set; } = "None";

        /// <summary>
        /// Client address, after <c>Forwarding</c> rules for trusted proxies.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        /// <summary>
        /// Request body size in bytes.
        /// </summary>
        public long RequestBodySize { get; set; } = 0;

        /// <summary>
        /// Request body with secret fields masked; only with <c>ManagementHistory.CaptureWriteRequestBodies</c>, for
        /// JSON bodies of <c>POST</c>, <c>PUT</c>, and <c>DELETE</c> requests within
        /// <c>ManagementHistory.MaxRequestBodySize</c>. Null otherwise.
        /// </summary>
        public string? RequestBody { get; set; } = null;

        #endregion

        #region Private-Members

        private Guid _GUID = Guid.NewGuid();
        private string _HttpMethod = "GET";
        private string _RouteTemplate = UnmatchedRoute;
        private string _RequestPath = "/";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementHistoryRecord()
        {
        }

        #endregion
    }
}
