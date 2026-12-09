namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Specialized;

    /// <summary>
    /// An origin response as the response transform step sees and changes it (plan item E5): <see cref="GatewayService"/>
    /// fills it from the origin's response, the transform step updates it, and the relay sends what it holds. Not
    /// thread-safe; one per response.
    /// </summary>
    internal sealed class OriginResponseView
    {
        #region Internal-Members

        /// <summary>
        /// The status code the origin sent.
        /// </summary>
        internal int OriginStatusCode { get; set; } = 200;

        /// <summary>
        /// The status code to send.
        /// </summary>
        internal int StatusCode { get; set; } = 200;

        /// <summary>
        /// The content type to send; may be null.
        /// </summary>
        internal string ContentType { get; set; } = null;

        /// <summary>
        /// The end-to-end response headers to send (without Content-Type and Content-Length).
        /// </summary>
        internal NameValueCollection Headers { get; set; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// The body, when it is in memory; empty otherwise.
        /// </summary>
        internal byte[] Body { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// True when the response has a body (not HEAD, 1xx, 204, or 304).
        /// </summary>
        internal bool HasBody { get; set; } = false;

        /// <summary>
        /// True when the whole body was read into <see cref="Body"/>.
        /// </summary>
        internal bool BodyInMemory { get; set; } = false;

        /// <summary>
        /// The origin's Content-Length, or -1.
        /// </summary>
        internal long ContentLength { get; set; } = -1;

        /// <summary>
        /// True for a <c>text/event-stream</c> response.
        /// </summary>
        internal bool IsEventStream { get; set; } = false;

        /// <summary>
        /// Set by the transform step: <see cref="Body"/> is the body to send (a buffered transform ran).
        /// </summary>
        internal bool BodyReplaced { get; set; } = false;

        /// <summary>
        /// Set by the transform step: the event stream is relayed through the event transform.
        /// </summary>
        internal bool TransformEvents { get; set; } = false;

        /// <summary>
        /// Set by the transform step: the body is relayed through the chunk transform (plan item SB-2).
        /// </summary>
        internal bool TransformChunks { get; set; } = false;

        #endregion
    }
}
