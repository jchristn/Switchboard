#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;

    /// <summary>
    /// Thrown by a request body filter (<see cref="SwitchboardCallbacks.RequestBodyFilters"/>,
    /// <see cref="SwitchboardCallbacks.FilterRequestBody"/>, added in 7.3.0) from a read of the stream it returned, to refuse
    /// the body. Switchboard then aborts the upstream request, so the origin never receives the end of the body, never
    /// retries or fails over, and answers the client with this status, content type, body, and headers, decorated as a
    /// decision's <c>Respond</c> is (<c>x-sb-request-id</c>, CORS, the endpoint's response header rules). When the response
    /// to the client has already started (an origin that answered early), the client connection is aborted instead. Over
    /// HTTP/1.1 the connection is closed after the response when the client had not finished sending the body; over HTTP/2
    /// the stream is reset with <c>NO_ERROR</c>. The response follows the rules of
    /// <see cref="GatewayDecision.Respond(int, string, byte[], NameValueCollection)"/> and <see cref="Validate"/>; one that
    /// breaks them fails the request with 500 (hook error reason <c>invalid_response</c>). Switchboard never logs the message,
    /// the body, or the headers.
    /// </summary>
    public class GatewayRequestBodyRejectedException : Exception
    {
        #region Public-Members

        /// <summary>
        /// Status code sent to the client, 400 to 599.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Content type of <see cref="ResponseBody"/>; null sends <c>application/octet-stream</c> when there is a body.
        /// </summary>
        public string? ResponseContentType { get; }

        /// <summary>
        /// Response body; empty for none. Never null.
        /// </summary>
        public byte[] ResponseBody { get; }

        /// <summary>
        /// Extra response headers, or null for none. No <c>Content-Type</c> (use <see cref="ResponseContentType"/>), framing,
        /// or hop-by-hop headers.
        /// </summary>
        public NameValueCollection? ResponseHeaders { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Reject the body with a response.
        /// </summary>
        /// <param name="statusCode">Status code, 400 to 599.</param>
        /// <param name="contentType">Content type of the body; null for <c>application/octet-stream</c> when there is a body.</param>
        /// <param name="body">Response body; null for none.</param>
        /// <param name="headers">Extra response headers; null for none.</param>
        public GatewayRequestBodyRejectedException(int statusCode, string? contentType, byte[]? body, NameValueCollection? headers = null)
            : base("The request body was rejected by a request body filter.")
        {
            StatusCode = statusCode;
            ResponseContentType = contentType;
            ResponseBody = body ?? Array.Empty<byte>();
            ResponseHeaders = headers;
        }

        /// <summary>
        /// Reject the body with a UTF-8 text response.
        /// </summary>
        /// <param name="statusCode">Status code, 400 to 599.</param>
        /// <param name="contentType">Content type of the body, for example <c>application/json</c>.</param>
        /// <param name="body">Body text; null for none.</param>
        /// <param name="headers">Extra response headers; null for none.</param>
        public GatewayRequestBodyRejectedException(int statusCode, string? contentType, string? body, NameValueCollection? headers = null)
            : this(statusCode, contentType, body == null ? null : Encoding.UTF8.GetBytes(body), headers)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check the response this rejection describes: a status from 400 to 599, a content type without control
        /// characters, and headers as <see cref="GatewayDecision.ResponseHeaders"/> allows them. Switchboard calls this before
        /// answering and fails the request with 500 when it returns any problem. Messages name the field and the rule, never
        /// the value.
        /// </summary>
        /// <returns>Problems; empty when the response is valid. Never null.</returns>
        public List<string> Validate()
        {
            List<string> problems = new List<string>();
            if (StatusCode < 400 || StatusCode > 599) problems.Add("StatusCode must be between 400 and 599.");
            else problems.AddRange(ToDecision().Validate());
            return problems;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The rejection as a <see cref="GatewayDecisionKindEnum.Respond"/> decision.
        /// </summary>
        internal GatewayDecision ToDecision()
        {
            return new GatewayDecision
            {
                Kind = GatewayDecisionKindEnum.Respond,
                ResponseStatusCode = StatusCode,
                ResponseContentType = ResponseContentType,
                ResponseBody = ResponseBody,
                ResponseHeaders = ResponseHeaders
            };
        }

        #endregion
    }
}
