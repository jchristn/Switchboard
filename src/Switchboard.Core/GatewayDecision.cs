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
    /// What the decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/>) tells the gateway to do with one request:
    /// answer it now (<see cref="Respond(int, string, byte[], NameValueCollection)"/>), or proxy it
    /// (<see cref="Continue"/>), optionally with a rewritten path, query, and headers, an identity for rate limits and
    /// affinity, an opaque <see cref="State"/> for later hooks, and request history tags. A decision that rewrites the
    /// request bypasses the response cache unless it sets <see cref="CacheVaryKey"/>.
    /// <para>
    /// The gateway checks the decision with <see cref="Validate(bool)"/> before using it; a decision with problems fails closed
    /// with 500, as a hook exception does. Messages never contain the values that failed, so they are safe to log.
    /// </para>
    /// <para>
    /// <see cref="ResponseMode"/>, <see cref="ResponseBufferLimitBytes"/>, and <see cref="OnUnbufferableResponse"/> ask for
    /// the response transforms (<see cref="SwitchboardCallbacks.TransformResponse"/>,
    /// <see cref="SwitchboardCallbacks.TransformEvent"/>, and <see cref="SwitchboardCallbacks.TransformChunk"/>) on a
    /// <see cref="GatewayDecisionKindEnum.Continue"/> decision; <see cref="ResponseModeRules"/>,
    /// <see cref="StreamItemLimitBytes"/>, <see cref="ChunkFraming"/>, <see cref="NotifyStreamEnd"/>, and
    /// <see cref="BufferUnknownLength"/> (7.2.0) refine them.
    /// <see cref="ReplaceBody"/> needs a buffered request body (<see cref="GatewayBodyStateEnum.Buffered"/>); without one
    /// it fails closed.
    /// </para>
    /// Serializes to and from JSON except <see cref="State"/>, which is never serialized. Not thread-safe; build one per
    /// request.
    /// </summary>
    public class GatewayDecision
    {
        #region Public-Members

        /// <summary>
        /// Most entries in <see cref="HistoryTags"/>.
        /// </summary>
        public const int MaxHistoryTags = 8;

        /// <summary>
        /// Longest <see cref="HistoryTags"/> key, in characters.
        /// </summary>
        public const int MaxHistoryTagKeyLength = 32;

        /// <summary>
        /// Longest <see cref="HistoryTags"/> value, in characters.
        /// </summary>
        public const int MaxHistoryTagValueLength = 128;

        /// <summary>
        /// Longest <see cref="Identity"/>, in characters.
        /// </summary>
        public const int MaxIdentityLength = 1024;

        /// <summary>
        /// Longest <see cref="CacheVaryKey"/>, in characters.
        /// </summary>
        public const int MaxCacheVaryKeyLength = 256;

        /// <summary>
        /// Default <see cref="ResponseBufferLimitBytes"/>: 1 MiB.
        /// </summary>
        public const long DefaultResponseBufferLimitBytes = 1024L * 1024;

        /// <summary>
        /// Largest <see cref="ResponseBufferLimitBytes"/> and <see cref="StreamItemLimitBytes"/>: 256 MiB (64 MiB before
        /// 7.2.0). A <c>const</c>, so its value is compiled into callers: code that reads it sees the new value only once
        /// recompiled against 7.2.0.
        /// </summary>
        public const long MaxResponseBufferLimitBytes = 256L * 1024 * 1024;

        /// <summary>
        /// Whether to proxy the request or answer it. Default is <see cref="GatewayDecisionKindEnum.Continue"/>.
        /// </summary>
        public GatewayDecisionKindEnum Kind { get; set; } = GatewayDecisionKindEnum.Continue;

        /// <summary>
        /// Status code of a <see cref="GatewayDecisionKindEnum.Respond"/> answer, 200 to 599. Ignored for
        /// <see cref="GatewayDecisionKindEnum.Continue"/>. Default is 200.
        /// </summary>
        public int ResponseStatusCode { get; set; } = 200;

        /// <summary>
        /// Content type of a <see cref="GatewayDecisionKindEnum.Respond"/> answer. Null sends
        /// <c>application/octet-stream</c> when there is a body and no content type when there is none.
        /// </summary>
        public string? ResponseContentType { get; set; } = null;

        /// <summary>
        /// Body of a <see cref="GatewayDecisionKindEnum.Respond"/> answer. Null or empty sends no body. Compressed by the
        /// endpoint's compression policy like an origin response.
        /// </summary>
        public byte[]? ResponseBody { get; set; } = null;

        /// <summary>
        /// Extra headers on a <see cref="GatewayDecisionKindEnum.Respond"/> answer. <c>x-sb-request-id</c>, the endpoint's
        /// CORS headers, and its response <c>HeaderRules</c> are added after these. Framing and hop-by-hop headers
        /// (<c>Content-Length</c>, <c>Transfer-Encoding</c>, <c>Connection</c>, ...) and <c>Content-Type</c> (use
        /// <see cref="ResponseContentType"/>) are not allowed. Null for none.
        /// </summary>
        [JsonConverter(typeof(NameValueCollectionJsonConverter))]
        public NameValueCollection? ResponseHeaders { get; set; } = null;

        /// <summary>
        /// Path sent to the origin instead of the received one, applied after the endpoint's static <c>RewriteUrls</c> and
        /// on every retry. Must be absolute (start with <c>/</c>), contain no query, fragment, or control characters, and
        /// have no <c>.</c> or <c>..</c> segment once percent-decoded, unless the endpoint sets
        /// <see cref="ApiEndpoint.PreservePathDotSegments"/> (7.2.0; <see cref="GatewayDecisionContext.PreservePathDotSegments"/>
        /// tells the hook), in which case dot segments are allowed and sent as written. The origin's URL prefix is still
        /// put in front. Null (the default) keeps the path.
        /// </summary>
        public string? RewritePath { get; set; } = null;

        /// <summary>
        /// Query string sent to the origin instead of the received one, without the leading <c>?</c> (a leading
        /// <c>?</c> is removed). Empty sends no query. Must contain no fragment or control characters. API keys that the
        /// endpoint strips from the query are still stripped. Null (the default) keeps the query.
        /// </summary>
        public string? RewriteQuery
        {
            get => _RewriteQuery;
            set => _RewriteQuery = value != null && value.StartsWith("?", StringComparison.Ordinal) ? value.Substring(1) : value;
        }

        /// <summary>
        /// Request headers to set on the request to the origin (replacing any of the same name), applied after the
        /// endpoint's request <c>HeaderRules</c> and on every retry. The endpoint's and the global blocked headers still
        /// win: a blocked name is not sent. <c>Host</c>, framing, and hop-by-hop headers are not allowed. Null for none.
        /// </summary>
        [JsonConverter(typeof(NameValueCollectionJsonConverter))]
        public NameValueCollection? SetHeaders { get; set; } = null;

        /// <summary>
        /// Names of request headers to remove from the request to the origin, applied before <see cref="SetHeaders"/>.
        /// Null for none.
        /// </summary>
        public List<string>? RemoveHeaders { get; set; } = null;

        /// <summary>
        /// Replacement request body set by <see cref="ReplaceBody"/>; null keeps the body. Only a body the hook saw
        /// (<see cref="GatewayBodyStateEnum.Buffered"/>) can be replaced; otherwise the request fails closed with 500.
        /// </summary>
        public byte[]? ReplacementBody { get; set; } = null;

        /// <summary>
        /// Content type sent with <see cref="ReplacementBody"/>; null keeps the request's content type.
        /// </summary>
        public string? ReplacementContentType { get; set; } = null;

        /// <summary>
        /// The caller's identity. Sets the request's identity for rate limits (<c>KeySource</c> <c>AuthIdentity</c>),
        /// session affinity, pinning rules, the <c>{identity}</c> header template, and the identity in the
        /// <c>AuthContextHeader</c> sent to the origin; replaces the identity from built-in authentication or the legacy
        /// callback. At most 1024 characters, no control characters. Null (the default) keeps the current identity.
        /// </summary>
        public string? Identity { get; set; } = null;

        /// <summary>
        /// Claims added to the request's authentication context (sent in the <c>AuthContextHeader</c>), replacing claims
        /// of the same name. Values must contain no line breaks. Null for none.
        /// </summary>
        public Dictionary<string, string>? Claims { get; set; } = null;

        /// <summary>
        /// Opaque host state carried from this decision to the later hooks of the same request (response transforms,
        /// completion callbacks, WebSocket interceptors). Switchboard never reads, logs, serializes, or stores it. Null
        /// for none.
        /// </summary>
        [JsonIgnore]
        public object? State { get; set; } = null;

        /// <summary>
        /// How the response transforms see the origin's response (see <see cref="GatewayResponseModeEnum"/>). Default is
        /// <see cref="GatewayResponseModeEnum.None"/>, which runs no transform. Any other value on a
        /// <see cref="GatewayDecisionKindEnum.Continue"/> decision also bypasses the response cache for this request
        /// (lookup and store, whatever <see cref="CacheVaryKey"/> says), and needs the matching delegate (the entry under
        /// the endpoint's key, else the single delegate): <see cref="SwitchboardCallbacks.TransformResponse"/> for
        /// <c>HeadersOnly</c> and <c>Buffered</c>, <see cref="SwitchboardCallbacks.TransformEvent"/> for
        /// <c>EventStream</c>, <see cref="SwitchboardCallbacks.TransformChunk"/> for <c>Stream</c>, and for
        /// <c>ByContentType</c> every delegate one of its rules (<see cref="ResponseModeRules"/>) could need; a decision
        /// without it fails closed with 500 before the origin is contacted. Ignored on a
        /// <see cref="GatewayDecisionKindEnum.Respond"/> decision, a WebSocket upgrade, and a gRPC call.
        /// </summary>
        public GatewayResponseModeEnum ResponseMode { get; set; } = GatewayResponseModeEnum.None;

        /// <summary>
        /// Largest response body (<see cref="GatewayResponseModeEnum.Buffered"/>), or single server-sent event or line
        /// (<see cref="GatewayResponseModeEnum.EventStream"/>, <see cref="GatewayResponseModeEnum.Stream"/>; unless
        /// <see cref="StreamItemLimitBytes"/> is set), held in memory for a response transform, in bytes. A
        /// response body with a <c>Content-Length</c> up to this size is read into memory even when it is larger than the
        /// 1 MiB above which responses are otherwise relayed as they arrive. Default is 1 MiB. Minimum is 1 KiB. Maximum is
        /// 256 MiB (<see cref="MaxResponseBufferLimitBytes"/>; 64 MiB before 7.2.0). Values are clamped. A body that fits
        /// this limit but not the instance's hook buffer budget (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>) is
        /// not read and is handled as one that cannot be buffered (<see cref="OnUnbufferableResponse"/>); a single event or
        /// line that does not fit the budget fails the stream as one over the item limit does.
        /// </summary>
        public long ResponseBufferLimitBytes
        {
            get => _ResponseBufferLimitBytes;
            set => _ResponseBufferLimitBytes = Math.Clamp(value, 1024, MaxResponseBufferLimitBytes);
        }

        /// <summary>
        /// What happens when a response cannot be buffered for a <see cref="GatewayResponseModeEnum.Buffered"/> transform
        /// (no <c>Content-Length</c>, larger than <see cref="ResponseBufferLimitBytes"/>, or compressed with a coding
        /// Switchboard cannot decode), or an <see cref="GatewayResponseModeEnum.EventStream"/> stream cannot be parsed
        /// (compressed). Default is <see cref="UnbufferableResponseEnum.PassThrough"/>.
        /// </summary>
        public UnbufferableResponseEnum OnUnbufferableResponse { get; set; } = UnbufferableResponseEnum.PassThrough;

        /// <summary>
        /// Rules for <see cref="GatewayResponseModeEnum.ByContentType"/>, first match wins. Null (the default) uses the
        /// endpoint's <c>Hooks.ResponseModeRules</c>, or <see cref="GatewayResponseModeRule.Defaults"/> when that is
        /// empty. At most 32 rules (<see cref="GatewayResponseModeRule.MaxRules"/>); each rule's mode must be
        /// <c>HeadersOnly</c>, <c>Buffered</c>, <c>EventStream</c>, or <c>Stream</c>, and its content type well formed, or
        /// the decision is invalid. Ignored for other modes. Added in 7.2.0.
        /// </summary>
        public List<GatewayResponseModeRule>? ResponseModeRules { get; set; } = null;

        /// <summary>
        /// Largest single server-sent event (<see cref="GatewayResponseModeEnum.EventStream"/>) or line
        /// (<see cref="GatewayResponseModeEnum.Stream"/> with <see cref="GatewayChunkFramingEnum.Lines"/>) held for a
        /// transform, in bytes; also the largest item a transform may emit. Null (the default) uses
        /// <see cref="ResponseBufferLimitBytes"/> (the 7.1.0 behavior). Minimum is 1 KiB. Maximum is
        /// <see cref="MaxResponseBufferLimitBytes"/>. Values are clamped. Added in 7.2.0.
        /// </summary>
        public long? StreamItemLimitBytes
        {
            get => _StreamItemLimitBytes;
            set => _StreamItemLimitBytes = value.HasValue ? Math.Clamp(value.Value, 1024, MaxResponseBufferLimitBytes) : null;
        }

        /// <summary>
        /// How a <see cref="GatewayResponseModeEnum.Stream"/> body is cut for the chunk transform. Default is
        /// <see cref="GatewayChunkFramingEnum.Raw"/>. Added in 7.2.0.
        /// </summary>
        public GatewayChunkFramingEnum ChunkFraming { get; set; } = GatewayChunkFramingEnum.Raw;

        /// <summary>
        /// True to call the event or chunk transform once more when the origin's body ends normally, with
        /// <c>IsEndOfStream</c> true, so it can emit trailing data (<c>EmitBefore</c>) before the stream ends. Not called
        /// when the client left, the origin failed, or the stream failed. Default is false. Added in 7.2.0.
        /// </summary>
        public bool NotifyStreamEnd { get; set; } = false;

        /// <summary>
        /// True to read a <see cref="GatewayResponseModeEnum.Buffered"/> body that has no <c>Content-Length</c> (chunked,
        /// or ended by closing the connection) into memory when it ends within <see cref="ResponseBufferLimitBytes"/>; it
        /// is read under the response timeout, up to the limit plus one byte. A longer one follows
        /// <see cref="OnUnbufferableResponse"/>, with the bytes already read sent first, byte for byte, unchanged
        /// (<c>PassThrough</c>) or through the chunk transform (<c>Stream</c>); <c>Fail502</c> answers 502. A
        /// <c>text/event-stream</c> response is never read this way. The bytes are reserved from the hook buffer budget
        /// (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>) before each read; a body that passes the budget while it
        /// is read follows <see cref="OnUnbufferableResponse"/> the same way. Default is false (7.1.0: such a body cannot
        /// be buffered). Added in 7.2.0.
        /// </summary>
        public bool BufferUnknownLength { get; set; } = false;

        /// <summary>
        /// Key and value pairs stored with the request's history record (table <c>request_history_tags</c>) and
        /// filterable in request history. At most 8; keys 1 to 32 characters of letters, digits, <c>_</c>, <c>.</c>, and
        /// <c>-</c>; values at most 128 characters, no control characters. Stored only when request history records the
        /// request. Null for none.
        /// </summary>
        public Dictionary<string, string>? HistoryTags { get; set; } = null;

        /// <summary>
        /// False to keep this request's request and response bodies out of request history whatever the capture
        /// settings; true or null (the default) keeps the endpoint's capture settings.
        /// </summary>
        public bool? CaptureBodies { get; set; } = null;

        /// <summary>
        /// The response cache partition for this request, on an endpoint whose <c>Cache</c> policy is enabled. The
        /// response cache is keyed by the URL the client sent, so a <see cref="GatewayDecisionKindEnum.Continue"/> decision
        /// that changes what the origin is sent (<see cref="RewritePath"/>, <see cref="RewriteQuery"/>,
        /// <see cref="SetHeaders"/>, <see cref="RemoveHeaders"/>, or <see cref="ReplaceBody"/>) bypasses the cache for that
        /// request (lookup and store, <c>X-Cache: BYPASS</c>, no stale-while-revalidate refresh), because one caller's
        /// answer could otherwise be served to another. Setting this key opts such a request back in: it is looked up
        /// and stored under the URL plus this key, so only requests whose decision gives the same key share entries. Use
        /// a key that determines everything the rewrite depends on (for example the tenant), because a request with the
        /// same URL and key may be answered from an entry another caller's request filled, and a stale-while-revalidate
        /// refresh sends that later request's rewritten form. Also partitions a request that rewrites nothing. A decision
        /// that asks for a response transform (<see cref="ResponseMode"/>) still bypasses the cache. The endpoint's other
        /// cache rules still apply (for example authenticated requests are cached only with <c>CacheAuthenticated</c>).
        /// 1 to 256 characters with no control characters; it is part of a cache key and is never logged. Null (the
        /// default) for none.
        /// </summary>
        public string? CacheVaryKey { get; set; } = null;

        /// <summary>
        /// Ask for the request body to pass through the application's request body filter on its way to the origin
        /// (added in 7.3.0): the entry under the endpoint's key in <see cref="SwitchboardCallbacks.RequestBodyFilters"/>, else
        /// <see cref="SwitchboardCallbacks.FilterRequestBody"/>. <see cref="GatewayRequestBodyFilterModeEnum.Inspect"/> lets
        /// the filter hold back and reject but not change the bytes; <see cref="GatewayRequestBodyFilterModeEnum.Transform"/>
        /// lets it change them. The filter runs after request decompression and the size limit, and its output is what the
        /// origin receives; it gets this decision's <see cref="State"/>. A body already in memory (up to 1 MiB, or one the
        /// hook buffered) is filtered in full before any origin is contacted; a larger or chunked one is filtered as it
        /// streams, and a rejection then aborts the upstream request so the origin never receives a complete body. Default
        /// <see cref="GatewayRequestBodyFilterModeEnum.None"/>. A decision that sets another value is invalid (500, before the
        /// origin is contacted) on an endpoint without <c>Hooks.RequestBodyFilter</c>, on a route outside
        /// <c>Hooks.RequestBodyFilterRoutes</c>, together with <see cref="ReplaceBody"/>, on a gRPC call, on a WebSocket
        /// upgrade, or when no filter delegate is registered for the key. Like <see cref="ReplaceBody"/>, it bypasses the
        /// response cache unless <see cref="CacheVaryKey"/> is set. Ignored on a <see cref="GatewayDecisionKindEnum.Respond"/>
        /// decision and on a request without a body.
        /// </summary>
        public GatewayRequestBodyFilterModeEnum RequestBodyFilterMode { get; set; } = GatewayRequestBodyFilterModeEnum.None;

        /// <summary>
        /// True when the decision changes what the origin is sent: <see cref="RewritePath"/>, <see cref="RewriteQuery"/>,
        /// <see cref="SetHeaders"/>, <see cref="RemoveHeaders"/>, or <see cref="ReplacementBody"/> is set (a non-empty
        /// collection for the headers), or a request body filter is asked for (<see cref="RequestBodyFilterMode"/>).
        /// </summary>
        internal bool RewritesRequest =>
            RewritePath != null
            || RewriteQuery != null
            || (SetHeaders != null && SetHeaders.Count > 0)
            || (RemoveHeaders != null && RemoveHeaders.Count > 0)
            || ReplacementBody != null
            || RequestBodyFilterMode != GatewayRequestBodyFilterModeEnum.None;

        #endregion

        #region Private-Members

        private string? _RewriteQuery = null;
        private long _ResponseBufferLimitBytes = DefaultResponseBufferLimitBytes;
        private long? _StreamItemLimitBytes = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a <see cref="GatewayDecisionKindEnum.Continue"/> decision that changes nothing.
        /// </summary>
        public GatewayDecision()
        {
        }

        /// <summary>
        /// A decision to proxy the request. Set rewrites, identity, state, or tags on the returned instance as needed.
        /// </summary>
        /// <returns>A new decision.</returns>
        public static GatewayDecision Continue()
        {
            return new GatewayDecision();
        }

        /// <summary>
        /// A decision to answer the request without contacting an origin.
        /// </summary>
        /// <param name="status">Status code, 200 to 599.</param>
        /// <param name="contentType">Content type; null sends <c>application/octet-stream</c> when there is a body.</param>
        /// <param name="body">Body; null or empty for none.</param>
        /// <param name="headers">Extra response headers; null for none. See <see cref="ResponseHeaders"/>.</param>
        /// <returns>A new decision.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when status is not between 200 and 599.</exception>
        public static GatewayDecision Respond(int status, string contentType, byte[] body, NameValueCollection? headers = null)
        {
            if (status < 200 || status > 599) throw new ArgumentOutOfRangeException(nameof(status), "The status code must be between 200 and 599.");
            return new GatewayDecision
            {
                Kind = GatewayDecisionKindEnum.Respond,
                ResponseStatusCode = status,
                ResponseContentType = contentType,
                ResponseBody = body,
                ResponseHeaders = headers
            };
        }

        /// <summary>
        /// A decision to answer the request with a UTF-8 text body without contacting an origin.
        /// </summary>
        /// <param name="status">Status code, 200 to 599.</param>
        /// <param name="contentType">Content type, for example <c>application/json</c>.</param>
        /// <param name="body">Body text; null for none.</param>
        /// <param name="headers">Extra response headers; null for none.</param>
        /// <returns>A new decision.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when status is not between 200 and 599.</exception>
        public static GatewayDecision Respond(int status, string contentType, string body, NameValueCollection? headers = null)
        {
            return Respond(status, contentType, body == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body), headers);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Replace the request body sent to the origin. Only a body the hook saw (<see cref="GatewayBodyStateEnum.Buffered"/>)
        /// can be replaced; replacing any other body fails the request closed with 500. The new body is sent on every
        /// attempt with its own <c>Content-Length</c>. When the endpoint decoded the body for the hook
        /// (<c>Compression.DecompressRequests</c>), it is sent without the client's <c>Content-Encoding</c>; otherwise the
        /// client's <c>Content-Encoding</c> is kept, and a hook that replaces an encoded body with plain bytes removes it
        /// with <see cref="RemoveHeader"/>. Request history records the body as received, not the replacement.
        /// </summary>
        /// <param name="body">New body; null sends an empty body.</param>
        /// <param name="contentType">Content type to send; null keeps the request's.</param>
        /// <returns>This decision.</returns>
        public GatewayDecision ReplaceBody(byte[] body, string? contentType = null)
        {
            ReplacementBody = body ?? Array.Empty<byte>();
            ReplacementContentType = contentType;
            return this;
        }

        /// <summary>
        /// Set one request header sent to the origin (see <see cref="SetHeaders"/>).
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <param name="value">Header value.</param>
        /// <returns>This decision.</returns>
        /// <exception cref="ArgumentNullException">Thrown when name is null or empty.</exception>
        public GatewayDecision SetHeader(string name, string value)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            SetHeaders ??= new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            SetHeaders.Set(name, value ?? "");
            return this;
        }

        /// <summary>
        /// Remove one request header before the request goes to the origin (see <see cref="RemoveHeaders"/>).
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>This decision.</returns>
        /// <exception cref="ArgumentNullException">Thrown when name is null or empty.</exception>
        public GatewayDecision RemoveHeader(string name)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            RemoveHeaders ??= new List<string>();
            RemoveHeaders.Add(name);
            return this;
        }

        /// <summary>
        /// Add or replace one request history tag (see <see cref="HistoryTags"/>).
        /// </summary>
        /// <param name="key">Tag key.</param>
        /// <param name="value">Tag value.</param>
        /// <returns>This decision.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null or empty.</exception>
        public GatewayDecision AddHistoryTag(string key, string value)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            HistoryTags ??= new Dictionary<string, string>(StringComparer.Ordinal);
            HistoryTags[key] = value ?? "";
            return this;
        }

        /// <summary>
        /// Check the decision. The gateway calls this before using a decision and fails the request closed (500) when it
        /// returns any problem. Messages name the field and the rule, never the value.
        /// </summary>
        /// <returns>Problems; empty when the decision is valid. Never null.</returns>
        public List<string> Validate()
        {
            return Validate(false);
        }

        /// <summary>
        /// Check the decision for an endpoint. The gateway calls this with the endpoint's
        /// <see cref="ApiEndpoint.PreservePathDotSegments"/> before using a decision and fails the request closed (500)
        /// when it returns any problem. With <paramref name="preservePathDotSegments"/> true, <see cref="RewritePath"/> may
        /// contain <c>.</c> and <c>..</c> segments; every other rule (a leading <c>/</c>, no query, fragment, or control
        /// characters) still applies. Messages name the field and the rule, never the value. 7.2.0.
        /// </summary>
        /// <param name="preservePathDotSegments">True when the endpoint preserves dot segments; false applies the 7.1.0 rules
        /// (the same as <see cref="Validate()"/>).</param>
        /// <returns>Problems; empty when the decision is valid. Never null.</returns>
        public List<string> Validate(bool preservePathDotSegments)
        {
            List<string> problems = new List<string>();

            if (!Enum.IsDefined(typeof(GatewayDecisionKindEnum), Kind)) problems.Add("Kind is not a defined value.");
            if (!Enum.IsDefined(typeof(GatewayResponseModeEnum), ResponseMode)) problems.Add("ResponseMode is not a defined value.");
            if (!Enum.IsDefined(typeof(UnbufferableResponseEnum), OnUnbufferableResponse)) problems.Add("OnUnbufferableResponse is not a defined value.");
            if (!Enum.IsDefined(typeof(GatewayChunkFramingEnum), ChunkFraming)) problems.Add("ChunkFraming is not a defined value.");
            if (!Enum.IsDefined(typeof(GatewayRequestBodyFilterModeEnum), RequestBodyFilterMode)) problems.Add("RequestBodyFilterMode is not a defined value.");
            if (Kind == GatewayDecisionKindEnum.Continue && RequestBodyFilterMode != GatewayRequestBodyFilterModeEnum.None && ReplacementBody != null)
                problems.Add("RequestBodyFilterMode cannot be combined with ReplaceBody.");
            problems.AddRange(GatewayResponseModeRule.Validate(ResponseModeRules, "ResponseModeRules"));

            if (Kind == GatewayDecisionKindEnum.Respond)
            {
                if (ResponseStatusCode < 200 || ResponseStatusCode > 599) problems.Add("ResponseStatusCode must be between 200 and 599.");
                if (ResponseContentType != null && HasControlCharacters(ResponseContentType)) problems.Add("ResponseContentType must not contain control characters.");
                CheckHeaders(problems, "ResponseHeaders", ResponseHeaders, true);
            }

            if (RewritePath != null && !IsValidRewritePath(RewritePath, preservePathDotSegments))
            {
                problems.Add(preservePathDotSegments
                    ? "RewritePath must start with '/' and contain no query, fragment, or control characters."
                    : "RewritePath must start with '/', contain no query, fragment, or control characters, and no '.' or '..' segments.");
            }
            if (RewriteQuery != null && (HasControlCharacters(RewriteQuery) || RewriteQuery.Contains('#')))
                problems.Add("RewriteQuery must contain no fragment or control characters.");

            CheckHeaders(problems, "SetHeaders", SetHeaders, false);
            if (RemoveHeaders != null)
            {
                foreach (string name in RemoveHeaders)
                {
                    if (!PolicyValidator.IsToken(name)) problems.Add("RemoveHeaders contains an invalid header name.");
                }
            }

            if (ReplacementContentType != null && HasControlCharacters(ReplacementContentType))
                problems.Add("ReplacementContentType must not contain control characters.");

            if (CacheVaryKey != null && (CacheVaryKey.Length == 0 || CacheVaryKey.Length > MaxCacheVaryKeyLength || HasControlCharacters(CacheVaryKey)))
                problems.Add("CacheVaryKey must be 1 to " + MaxCacheVaryKeyLength + " characters with no control characters.");

            if (Identity != null && (Identity.Length > MaxIdentityLength || HasControlCharacters(Identity)))
                problems.Add("Identity must be at most " + MaxIdentityLength + " characters with no control characters.");

            if (Claims != null)
            {
                foreach (KeyValuePair<string, string> claim in Claims)
                {
                    if (String.IsNullOrEmpty(claim.Key) || HasControlCharacters(claim.Key)) problems.Add("Claims contains an empty or invalid claim name.");
                    if (claim.Value == null || HasControlCharacters(claim.Value)) problems.Add("Claims contains a null value or a value with control characters.");
                }
            }

            if (HistoryTags != null)
            {
                if (HistoryTags.Count > MaxHistoryTags) problems.Add("HistoryTags has more than " + MaxHistoryTags + " entries.");
                foreach (KeyValuePair<string, string> tag in HistoryTags)
                {
                    if (!IsValidHistoryTagKey(tag.Key)) problems.Add("HistoryTags contains a key that is not 1 to " + MaxHistoryTagKeyLength + " letters, digits, '_', '.', or '-'.");
                    if (!IsValidHistoryTagValue(tag.Value)) problems.Add("HistoryTags contains a null value, a value over " + MaxHistoryTagValueLength + " characters, or one with control characters.");
                }
            }

            return problems;
        }

        /// <summary>
        /// Check a history tag key: 1 to 32 ASCII letters, digits, <c>_</c>, <c>.</c>, or <c>-</c>.
        /// </summary>
        /// <param name="key">Key; may be null.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidHistoryTagKey(string? key)
        {
            if (String.IsNullOrEmpty(key) || key.Length > MaxHistoryTagKeyLength) return false;
            foreach (char c in key)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>
        /// Check a history tag value: not null, at most 128 characters, no control characters.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidHistoryTagValue(string? value)
        {
            return value != null && value.Length <= MaxHistoryTagValueLength && !HasControlCharacters(value);
        }

        #endregion

        #region Private-Methods

        private static void CheckHeaders(List<string> problems, string field, NameValueCollection? headers, bool response)
        {
            if (headers == null) return;
            foreach (string? name in headers.AllKeys)
            {
                if (!PolicyValidator.IsToken(name))
                {
                    problems.Add(field + " contains an invalid header name.");
                    continue;
                }
                if (HeaderRuleApplier.IsProtected(name!))
                    problems.Add(field + " contains a framing or hop-by-hop header, which cannot be set.");
                if (response && String.Equals(name, "content-type", StringComparison.OrdinalIgnoreCase))
                    problems.Add(field + " contains Content-Type; use ResponseContentType.");
                if (!response && String.Equals(name, "host", StringComparison.OrdinalIgnoreCase))
                    problems.Add(field + " contains Host, which cannot be set.");
                string[]? values = headers.GetValues(name);
                if (values == null) continue;
                foreach (string value in values)
                {
                    if (value == null || HasControlCharacters(value)) problems.Add(field + " contains a value with control characters.");
                }
            }
        }

        private static bool IsValidRewritePath(string path, bool allowDotSegments)
        {
            if (path.Length == 0 || path[0] != '/') return false;
            if (path.IndexOf('?') >= 0 || path.IndexOf('#') >= 0 || HasControlCharacters(path)) return false;

            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(path);
            }
            catch (UriFormatException)
            {
                return false;
            }

            if (HasControlCharacters(decoded)) return false;
            if (allowDotSegments) return true;
            foreach (string segment in decoded.Split('/', '\\'))
            {
                if (segment == "." || segment == "..") return false;
            }
            return true;
        }

        private static bool HasControlCharacters(string value)
        {
            foreach (char c in value)
            {
                if (c < 0x20 || c == 0x7F) return true;
            }
            return false;
        }

        #endregion
    }
}
