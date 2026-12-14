#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Request history record.
    /// Stores information about processed requests for monitoring and debugging.
    /// </summary>
    public class RequestHistory
    {
        #region Public-Members

        /// <summary>
        /// Auto-increment ID.
        /// </summary>
        public long Id { get; set; } = 0;

        /// <summary>
        /// Unique GUID for this request.
        /// </summary>
        public Guid GUID { get; set; } = Guid.NewGuid();

        /// <summary>
        /// Unique identifier for this request.
        /// Primary key.
        /// </summary>
        public Guid RequestId
        {
            get => _RequestId;
            set
            {
                if (value == Guid.Empty) throw new ArgumentException("RequestId cannot be empty.", nameof(RequestId));
                _RequestId = value;
            }
        }

        /// <summary>
        /// Timestamp when the request was received.
        /// </summary>
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// HTTP method of the request.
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
        /// Request path (without query string).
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
        /// Query string (without leading ?).
        /// </summary>
        public string? QueryString { get; set; } = null;

        /// <summary>
        /// Matched endpoint identifier.
        /// </summary>
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Matched endpoint GUID.
        /// </summary>
        public Guid? EndpointGUID { get; set; } = null;

        /// <summary>
        /// Selected origin server identifier.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// Selected origin server GUID.
        /// </summary>
        public Guid? OriginGUID { get; set; } = null;

        /// <summary>
        /// Client IP address.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        /// <summary>
        /// Identifier of the HTTP listener (<c>Listeners.Http[].Id</c>) that received the request. Null for records
        /// written before v7, or when the request did not arrive through a configured listener.
        /// </summary>
        public string? ListenerId { get; set; } = null;

        /// <summary>
        /// Size of the request body in bytes.
        /// </summary>
        public long RequestBodySize { get; set; } = 0;

        /// <summary>
        /// Request body content (if captured).
        /// </summary>
        public string? RequestBody { get; set; } = null;

        /// <summary>
        /// Request headers as JSON.
        /// </summary>
        public string? RequestHeaders { get; set; } = null;

        /// <summary>
        /// Response status code.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Size of the response body in bytes.
        /// </summary>
        public long ResponseBodySize { get; set; } = 0;

        /// <summary>
        /// Response body content (if captured).
        /// </summary>
        public string? ResponseBody { get; set; } = null;

        /// <summary>
        /// Response headers as JSON.
        /// </summary>
        public string? ResponseHeaders { get; set; } = null;

        /// <summary>
        /// Total request duration in milliseconds.
        /// </summary>
        public long DurationMs { get; set; } = 0;

        /// <summary>
        /// True if the request was authenticated.
        /// </summary>
        public bool WasAuthenticated { get; set; } = false;

        /// <summary>
        /// Error message if the request failed.
        /// </summary>
        public string? ErrorMessage { get; set; } = null;

        /// <summary>
        /// True if the request was successful (2xx or 3xx status code).
        /// </summary>
        public bool Success { get; set; } = false;

        /// <summary>
        /// Tags the embedding application's decision hook attached to the request (<see cref="GatewayDecision.HistoryTags"/>),
        /// stored in the <c>request_history_tags</c> table. At most 8; keys are 1 to 32 characters of letters, digits,
        /// <c>_</c>, <c>.</c>, and <c>-</c>; values are at most 128 characters. Empty when there are none. Null sets an
        /// empty dictionary. Never null.
        /// </summary>
        public Dictionary<string, string> Tags
        {
            get => _Tags;
            set => _Tags = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }

        /// <summary>
        /// Values that redaction rules changed or removed (v7.4.0; <c>RequestHistory.Redaction</c> and
        /// <c>History.Redaction</c>), one entry per target, name, and action. Null when no rule changed anything,
        /// including records stored before v7.4.0. The built-in credential redaction (values stored as
        /// <c>[redacted]</c>) is not listed.
        /// </summary>
        public List<HistoryRedactionMark>? Redactions { get; set; } = null;

        #endregion

        #region Private-Members

        private Guid _RequestId = Guid.NewGuid();
        private string _HttpMethod = "GET";
        private string _RequestPath = "/";
        private Dictionary<string, string> _Tags = new Dictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RequestHistory()
        {
        }

        /// <summary>
        /// Instantiate with request ID.
        /// </summary>
        /// <param name="requestId">Request ID.</param>
        public RequestHistory(Guid requestId)
        {
            RequestId = requestId;
        }

        #endregion
    }
}
