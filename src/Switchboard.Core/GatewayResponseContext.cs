#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Policies;

    /// <summary>
    /// What the response transform (<see cref="SwitchboardCallbacks.TransformResponse"/>) is told about, and may change in,
    /// one origin response, for a request whose decision set <see cref="GatewayDecision.ResponseMode"/>. Switchboard builds
    /// one per response after removing hop-by-hop headers and before adding its own headers (<c>x-sb-*</c>, CORS,
    /// <c>RateLimit-*</c>, the affinity cookie), the endpoint's response <c>HeaderRules</c>, and compression, so a transform
    /// cannot remove those. The transform changes the response by changing this object:
    /// <list type="bullet">
    /// <item><see cref="Mode"/> <see cref="GatewayResponseModeEnum.HeadersOnly"/>: <see cref="Headers"/> and
    /// <see cref="ContentType"/>. <see cref="StatusCode"/> and <see cref="Body"/> must not change.</item>
    /// <item><see cref="Mode"/> <see cref="GatewayResponseModeEnum.Buffered"/>: also <see cref="StatusCode"/> and
    /// <see cref="Body"/>; <c>Content-Length</c> is computed from the new body.</item>
    /// </list>
    /// Switchboard checks the result with <see cref="Validate"/> and fails the request closed with 500 when it has problems.
    /// The init-only properties let a host build a context in its own tests. <see cref="State"/> is never serialized. Not
    /// thread-safe; the transform owns the instance for the duration of the call.
    /// </summary>
    public class GatewayResponseContext
    {
        #region Public-Members

        /// <summary>
        /// The request identifier (also sent as <c>x-sb-request-id</c>). Never null.
        /// </summary>
        public string RequestId { get; init; } = "";

        /// <summary>
        /// The W3C trace ID of the request, as 32 hexadecimal characters, or null when tracing is off.
        /// </summary>
        public string? TraceId { get; init; } = null;

        /// <summary>
        /// Identifier of the HTTP listener that received the request, or null.
        /// </summary>
        public string? ListenerId { get; init; } = null;

        /// <summary>
        /// Identifier of the matched endpoint. Never null when Switchboard builds the context.
        /// </summary>
        public string? EndpointId { get; init; } = null;

        /// <summary>
        /// The endpoint's <c>Hooks.DecisionHandler</c> key, so one delegate can serve several endpoints.
        /// </summary>
        public string? HandlerKey { get; init; } = null;

        /// <summary>
        /// Identifier of the origin that sent the response.
        /// </summary>
        public string? OriginId { get; init; } = null;

        /// <summary>
        /// HTTP method of the request, upper case. Never null.
        /// </summary>
        public string Method { get; init; } = "GET";

        /// <summary>
        /// The request path as the client sent it, without the query and before any rewrite. Never null.
        /// </summary>
        public string Path { get; init; } = "/";

        /// <summary>
        /// The opaque <see cref="GatewayDecision.State"/> of the request's decision, unchanged. Null when the decision set
        /// none. Never serialized.
        /// </summary>
        [JsonIgnore]
        public object? State { get; init; } = null;

        /// <summary>
        /// The mode the decision asked for (<see cref="GatewayDecision.ResponseMode"/>), which can be
        /// <see cref="GatewayResponseModeEnum.ByContentType"/>; <see cref="Mode"/> is what this call got.
        /// </summary>
        public GatewayResponseModeEnum RequestedMode { get; init; } = GatewayResponseModeEnum.HeadersOnly;

        /// <summary>
        /// What this call may change: <see cref="GatewayResponseModeEnum.Buffered"/> when the body is in
        /// <see cref="Body"/>, else <see cref="GatewayResponseModeEnum.HeadersOnly"/>: for a <c>HeadersOnly</c> decision, a
        /// response without a body (HEAD, 204, 304), a response that could not be buffered under
        /// <see cref="UnbufferableResponseEnum.PassThrough"/>, and the head of a stream whose body goes through the event
        /// or chunk transform (<see cref="StreamMode"/>).
        /// </summary>
        public GatewayResponseModeEnum Mode { get; init; } = GatewayResponseModeEnum.HeadersOnly;

        /// <summary>
        /// For a head-only call on a stream, which transform the body will go through:
        /// <see cref="GatewayResponseModeEnum.EventStream"/> or <see cref="GatewayResponseModeEnum.Stream"/>;
        /// <see cref="GatewayResponseModeEnum.None"/> otherwise. Added in 7.2.0.
        /// </summary>
        public GatewayResponseModeEnum StreamMode { get; init; } = GatewayResponseModeEnum.None;

        /// <summary>
        /// The status code the origin sent.
        /// </summary>
        public int OriginStatusCode { get; init; } = 200;

        /// <summary>
        /// The status code sent to the client. Starts as <see cref="OriginStatusCode"/>. May change only in
        /// <see cref="GatewayResponseModeEnum.Buffered"/> mode, to a value from 200 to 599; a 204 or 304 is sent without a
        /// body.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// The response's content type, or null when it has none. May change in either mode; must contain no control
        /// characters.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// The response headers the origin sent, without hop-by-hop headers, <c>Content-Type</c> (see
        /// <see cref="ContentType"/>), and <c>Content-Length</c> (computed by Switchboard). Change it freely in either mode:
        /// for example rewrite <c>Location</c> or remove a header the client must not see. Framing and hop-by-hop headers
        /// (<c>Content-Length</c>, <c>Transfer-Encoding</c>, <c>Connection</c>, ...) and <c>Content-Type</c> must not be
        /// added. A body the transform changes no longer matches the origin's <c>ETag</c>, <c>Content-MD5</c>, or
        /// <c>Digest</c>; remove or replace them. When Switchboard decoded a compressed body for the transform, the
        /// <c>Content-Encoding</c> header is already removed. Never null.
        /// </summary>
        [JsonConverter(typeof(NameValueCollectionJsonConverter))]
        public NameValueCollection Headers { get; init; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// The <c>Content-Length</c> the origin sent, or -1 when it sent none.
        /// </summary>
        public long OriginContentLength { get; init; } = -1;

        /// <summary>
        /// In <see cref="GatewayResponseModeEnum.Buffered"/> mode, the response body (decoded when the origin compressed
        /// it). Change it in place, or assign a new array (or use <see cref="ReplaceBody"/>); null sends an empty body.
        /// Null in <see cref="GatewayResponseModeEnum.HeadersOnly"/> mode, where it must stay null. Never log it.
        /// </summary>
        public byte[]? Body { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty context. Switchboard fills every property; hosts use this in their own tests.
        /// </summary>
        public GatewayResponseContext()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The body as UTF-8 text, or null in <see cref="GatewayResponseModeEnum.HeadersOnly"/> mode. Invalid UTF-8 is
        /// replaced with U+FFFD.
        /// </summary>
        /// <returns>Text, or null.</returns>
        public string? GetBodyText()
        {
            return Body == null ? null : Encoding.UTF8.GetString(Body);
        }

        /// <summary>
        /// Replace the body (<see cref="GatewayResponseModeEnum.Buffered"/> mode only).
        /// </summary>
        /// <param name="body">New body; null for empty.</param>
        /// <param name="contentType">New content type; null keeps <see cref="ContentType"/>.</param>
        /// <exception cref="InvalidOperationException">Thrown in <see cref="GatewayResponseModeEnum.HeadersOnly"/> mode.</exception>
        public void ReplaceBody(byte[]? body, string? contentType = null)
        {
            if (Mode != GatewayResponseModeEnum.Buffered) throw new InvalidOperationException("The body can be replaced only in Buffered mode.");
            Body = body ?? Array.Empty<byte>();
            if (contentType != null) ContentType = contentType;
        }

        /// <summary>
        /// Replace the body with UTF-8 text (<see cref="GatewayResponseModeEnum.Buffered"/> mode only).
        /// </summary>
        /// <param name="text">New body text; null for empty.</param>
        /// <param name="contentType">New content type; null keeps <see cref="ContentType"/>.</param>
        /// <exception cref="InvalidOperationException">Thrown in <see cref="GatewayResponseModeEnum.HeadersOnly"/> mode.</exception>
        public void ReplaceBodyText(string? text, string? contentType = null)
        {
            ReplaceBody(text == null ? null : Encoding.UTF8.GetBytes(text), contentType);
        }

        /// <summary>
        /// Check the context after the transform. Switchboard fails the request closed (500) when this returns any problem.
        /// Messages name the field and the rule, never the value.
        /// </summary>
        /// <returns>Problems; empty when valid. Never null.</returns>
        public List<string> Validate()
        {
            List<string> problems = new List<string>();

            if (Mode == GatewayResponseModeEnum.Buffered)
            {
                if (StatusCode < 200 || StatusCode > 599) problems.Add("StatusCode must be between 200 and 599.");
            }
            else
            {
                if (StatusCode != OriginStatusCode) problems.Add("StatusCode can change only in Buffered mode.");
                if (Body != null) problems.Add("Body can be set only in Buffered mode.");
            }

            if (ContentType != null && HasForbiddenCharacters(ContentType, true)) problems.Add("ContentType must not contain control characters.");

            if (Headers == null)
            {
                problems.Add("Headers must not be null.");
                return problems;
            }

            foreach (string? name in Headers.AllKeys)
            {
                if (!PolicyValidator.IsToken(name))
                {
                    problems.Add("Headers contains an invalid header name.");
                    continue;
                }
                if (HeaderRuleApplier.IsProtected(name!)) problems.Add("Headers contains a framing or hop-by-hop header, which cannot be set.");
                if (String.Equals(name, "content-type", StringComparison.OrdinalIgnoreCase)) problems.Add("Headers contains Content-Type; use ContentType.");
                string[]? values = Headers.GetValues(name);
                if (values == null) continue;
                foreach (string value in values)
                {
                    if (value == null || HasForbiddenCharacters(value, false)) problems.Add("Headers contains a value with a line break or NUL.");
                }
            }

            return problems;
        }

        #endregion

        #region Private-Methods

        private static bool HasForbiddenCharacters(string value, bool anyControl)
        {
            foreach (char c in value)
            {
                if (c == '\r' || c == '\n' || c == '\0') return true;
                if (anyControl && (c < 0x20 || c == 0x7F)) return true;
            }
            return false;
        }

        #endregion
    }
}
