#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Per-endpoint hook settings (the endpoint's <c>Hooks</c> policy). Hooks are code registered by the application
    /// that embeds Switchboard (<see cref="SwitchboardCallbacks"/>); this policy only names them by key and bounds what
    /// they see. A key that the running process cannot resolve fails closed: the endpoint's requests are answered with
    /// 503 and <c>/config/validate</c> reports <c>HookHandlerNotRegistered</c>. Stored with the endpoint's other policies
    /// in <c>policies_json</c>. Every field has a default that changes nothing, so an endpoint without hooks behaves as in
    /// 7.0. Not thread-safe for writes; treat an instance as read-only once it is in use.
    /// </summary>
    public class EndpointHooksPolicy
    {
        #region Public-Members

        /// <summary>
        /// Default <see cref="WebSocketMaxMessageBytes"/>: 1 MiB.
        /// </summary>
        public const int DefaultWebSocketMaxMessageBytes = 1024 * 1024;

        /// <summary>
        /// Largest <see cref="DecisionBodyLimitBytes"/>: 256 MiB (16 MiB before 7.2.0). A <c>const</c>, so its value is
        /// compiled into callers: code that reads it sees the new value only once recompiled against 7.2.0.
        /// </summary>
        public const long MaxDecisionBodyLimitBytes = 256L * 1024 * 1024;

        /// <summary>
        /// Smallest <see cref="WebSocketMaxMessageBytes"/>: 1 KiB.
        /// </summary>
        public const int MinWebSocketMaxMessageBytes = 1024;

        /// <summary>
        /// Largest <see cref="WebSocketMaxMessageBytes"/>: 256 MiB (64 MiB before 7.2.0). A <c>const</c>, so its value is
        /// compiled into callers: code that reads it sees the new value only once recompiled against 7.2.0.
        /// </summary>
        public const int MaxWebSocketMaxMessageBytes = 256 * 1024 * 1024;

        /// <summary>
        /// Smallest <see cref="DecisionTimeoutMs"/>, in milliseconds.
        /// </summary>
        public const int MinDecisionTimeoutMs = 100;

        /// <summary>
        /// Largest <see cref="DecisionTimeoutMs"/>, in milliseconds.
        /// </summary>
        public const int MaxDecisionTimeoutMs = 60000;

        /// <summary>
        /// Key of the decision handler for this endpoint's requests. When set and the application registered a delegate
        /// under this key in <see cref="SwitchboardCallbacks.DecisionHandlers"/> or assigned
        /// <see cref="SwitchboardCallbacks.DecideRequest"/>, the decision hook (the keyed entry first) runs for every route
        /// of the endpoint (authenticated and unauthenticated groups alike) and receives this key in
        /// <see cref="GatewayDecisionContext.HandlerKey"/>; the same key selects the endpoint's entries in
        /// <see cref="SwitchboardCallbacks.ResponseTransforms"/>, <see cref="SwitchboardCallbacks.EventTransforms"/>,
        /// <see cref="SwitchboardCallbacks.ChunkTransforms"/>, and <see cref="SwitchboardCallbacks.RequestBodyFilters"/>.
        /// When set and neither is registered, the endpoint's requests are answered with 503 (fail closed). Null (the
        /// default) runs no decision hook. Keys follow <see cref="HookKeyRules"/> (1 to 64 characters of letters, digits,
        /// <c>_</c>, <c>-</c>, <c>.</c>, and <c>:</c>, the same rule as TCP session handler keys);
        /// <see cref="PolicyValidator"/> rejects others. Leading and trailing white space is removed, and
        /// an empty value is stored as null.
        /// </summary>
        public string? DecisionHandler
        {
            get => _DecisionHandler;
            set => _DecisionHandler = NormalizeKey(value);
        }

        /// <summary>
        /// Time the decision hook may take for one request, in milliseconds, after which the request fails closed with
        /// 504. Null (the default) uses <see cref="SwitchboardCallbacks.HookTimeoutMs"/>. Minimum is 100. Maximum is
        /// 60,000. Values are clamped.
        /// </summary>
        public int? DecisionTimeoutMs
        {
            get => _DecisionTimeoutMs;
            set => _DecisionTimeoutMs = value.HasValue ? Math.Clamp(value.Value, MinDecisionTimeoutMs, MaxDecisionTimeoutMs) : null;
        }

        /// <summary>
        /// Largest request body, in bytes, that is read into memory before the decision hook runs so the hook can see
        /// it (<see cref="GatewayDecisionContext.Body"/>, <see cref="GatewayBodyStateEnum.Buffered"/>) and replace it
        /// (<see cref="GatewayDecision.ReplaceBody"/>). Only bodies with a declared <c>Content-Length</c> (or, on HTTP/2 and
        /// HTTP/3, a body already read) no larger than this and no larger than the endpoint's <c>MaxRequestBodySize</c>
        /// are read; larger ones are <see cref="GatewayBodyStateEnum.TooLarge"/>, and chunked and gRPC bodies are
        /// <see cref="GatewayBodyStateEnum.Streamed"/> (a chunked body is read too with
        /// <see cref="DecisionBodyBufferUnknownLength"/>). Both keep streaming to the origin. A body that fits this limit
        /// but not the instance's hook buffer budget (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>) is
        /// <see cref="GatewayBodyStateEnum.OverBudget"/> and is not read. A body read for the hook is sent from memory and
        /// may be retried. 0 (the default) buffers nothing for the hook. Minimum is 0. Maximum is 256 MiB
        /// (<see cref="MaxDecisionBodyLimitBytes"/>; 16 MiB before 7.2.0). Values are clamped. A limit above 64 MiB
        /// while <c>HookBuffers.MaxTotalBytes</c> is 0 draws the <c>LargeHookBuffer</c> validation warning.
        /// </summary>
        public long DecisionBodyLimitBytes
        {
            get => _DecisionBodyLimitBytes;
            set => _DecisionBodyLimitBytes = Math.Clamp(value, 0, MaxDecisionBodyLimitBytes);
        }

        /// <summary>
        /// True to read a request body without a <c>Content-Length</c> (an HTTP/1.1 chunked upload) for the decision hook
        /// too, up to <see cref="DecisionBodyLimitBytes"/> (or the endpoint's <c>MaxRequestBodySize</c>, when smaller) plus
        /// one byte. A body that ends within the limit is <see cref="GatewayBodyStateEnum.Buffered"/>: the hook sees it and
        /// may replace it, and it is sent from memory with a <c>Content-Length</c> and may be retried. A longer one is
        /// <see cref="GatewayBodyStateEnum.TooLarge"/>, and one that passes the hook buffer budget while it is read is
        /// <see cref="GatewayBodyStateEnum.OverBudget"/>; both are forwarded with the bytes already read sent first, byte
        /// for byte, followed by the rest of the client's body as it arrives (never retried once sent). Applies only when
        /// <see cref="DecisionBodyLimitBytes"/> is above 0 and the route matches <see cref="DecisionBodyRoutes"/>. gRPC
        /// bodies are never read. Default false (7.1.0 behavior: such bodies are <see cref="GatewayBodyStateEnum.Streamed"/>).
        /// Added in 7.2.0.
        /// </summary>
        public bool DecisionBodyBufferUnknownLength { get; set; } = false;

        /// <summary>
        /// Routes whose request bodies are buffered for the decision hook, keyed by HTTP method, with patterns in the
        /// syntax of endpoint routes (for example <c>{"POST": ["/rpc", "/v1/{*rest}"]}</c>). Empty (the default) means
        /// every route of the endpoint when <see cref="DecisionBodyLimitBytes"/> is above 0. Requests on other routes report
        /// <see cref="GatewayBodyStateEnum.Streamed"/> and keep streaming. Methods compare without regard to case. At most
        /// 64 patterns in all (<see cref="PolicyValidator.MaxDecisionBodyRoutes"/>). Null sets an empty dictionary. Never
        /// null.
        /// </summary>
        public Dictionary<string, List<string>> DecisionBodyRoutes
        {
            get => _DecisionBodyRoutes;
            set => _DecisionBodyRoutes = value ?? new Dictionary<string, List<string>>();
        }

        /// <summary>
        /// Key of the WebSocket interceptor factory for this endpoint's WebSocket upgrades, registered in
        /// <see cref="SwitchboardCallbacks.WebSocketInterceptors"/>. When set, each upgraded connection is relayed message by
        /// message: the factory creates an <see cref="IWebSocketInterceptor"/> per connection, which sees every complete
        /// text and binary message and forwards, replaces, drops, answers, or closes. The upgrade request goes to the origin
        /// without <c>Sec-WebSocket-Extensions</c>, so no compressed frames arrive. When set and no factory is registered
        /// under the key, upgrades are answered with 503 before anything reaches the origin (fail closed). Null (the
        /// default) relays WebSocket bytes unchanged. Same key rules as <see cref="DecisionHandler"/>.
        /// </summary>
        public string? WebSocketInterceptor
        {
            get => _WebSocketInterceptor;
            set => _WebSocketInterceptor = NormalizeKey(value);
        }

        /// <summary>
        /// Largest WebSocket message, in bytes, an interceptor is handed, after its fragments are reassembled; a larger
        /// message closes both sides of the connection with 1009. A message that fits this limit but not the instance's
        /// hook buffer budget (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>) closes both sides with 1013 (try
        /// again later). Used only with <see cref="WebSocketInterceptor"/>. Default is 1 MiB. Minimum is 1 KiB. Maximum
        /// is 256 MiB (<see cref="MaxWebSocketMaxMessageBytes"/>; 64 MiB before 7.2.0). Values are clamped. A limit above
        /// 64 MiB while <c>HookBuffers.MaxTotalBytes</c> is 0 draws the <c>LargeHookBuffer</c> validation warning.
        /// </summary>
        public int WebSocketMaxMessageBytes
        {
            get => _WebSocketMaxMessageBytes;
            set => _WebSocketMaxMessageBytes = Math.Clamp(value, MinWebSocketMaxMessageBytes, MaxWebSocketMaxMessageBytes);
        }

        /// <summary>
        /// Default rules for decisions on this endpoint that ask for <see cref="GatewayResponseModeEnum.ByContentType"/>
        /// without rules of their own (<see cref="GatewayDecision.ResponseModeRules"/> null); first match wins. Empty (the
        /// default) means <see cref="GatewayResponseModeRule.Defaults"/>. At most 32 rules
        /// (<see cref="GatewayResponseModeRule.MaxRules"/>); each content type must be <c>type/subtype</c>,
        /// <c>type/*</c>, or <c>*/*</c>, and each mode <c>HeadersOnly</c>, <c>Buffered</c>, <c>EventStream</c>, or
        /// <c>Stream</c> (<see cref="PolicyValidator"/>, and <c>InvalidResponseModeRule</c> in <c>/config/validate</c>).
        /// Null sets an empty list. Never null. Added in 7.2.0.
        /// </summary>
        public List<GatewayResponseModeRule> ResponseModeRules
        {
            get => _ResponseModeRules;
            set => _ResponseModeRules = value ?? new List<GatewayResponseModeRule>();
        }

        /// <summary>
        /// True to let decisions on this endpoint ask for a request body filter (<see cref="GatewayDecision.RequestBodyFilterMode"/>,
        /// added in 7.3.0): application code that sees, and may hold back, change, or reject, the request body as it is
        /// forwarded to the origin (<see cref="SwitchboardCallbacks.RequestBodyFilters"/> under <see cref="DecisionHandler"/>,
        /// else <see cref="SwitchboardCallbacks.FilterRequestBody"/>). Needs <see cref="DecisionHandler"/>
        /// (<see cref="PolicyValidator"/> rejects it without one). Costs nothing per request: a filter exists only when a
        /// decision asks for one. A decision that asks for a filter on an endpoint without this, or on a route outside
        /// <see cref="RequestBodyFilterRoutes"/>, fails closed with 500. Default false.
        /// </summary>
        public bool RequestBodyFilter { get; set; } = false;

        /// <summary>
        /// Routes where decisions may ask for a request body filter, keyed by HTTP method, with patterns in the syntax of
        /// endpoint routes (for example <c>{"PUT": ["/v1/{bucket}/{*key}"]}</c>). Empty (the default) means every route of the
        /// endpoint when <see cref="RequestBodyFilter"/> is true. Methods compare without regard to case. At most 64 patterns
        /// in all (<see cref="PolicyValidator.MaxDecisionBodyRoutes"/>). Null sets an empty dictionary. Never null. Added in
        /// 7.3.0.
        /// </summary>
        public Dictionary<string, List<string>> RequestBodyFilterRoutes
        {
            get => _RequestBodyFilterRoutes;
            set => _RequestBodyFilterRoutes = value ?? new Dictionary<string, List<string>>();
        }

        #endregion

        #region Private-Members

        private string? _DecisionHandler = null;
        private int? _DecisionTimeoutMs = null;
        private long _DecisionBodyLimitBytes = 0;
        private Dictionary<string, List<string>> _DecisionBodyRoutes = new Dictionary<string, List<string>>();
        private string? _WebSocketInterceptor = null;
        private int _WebSocketMaxMessageBytes = DefaultWebSocketMaxMessageBytes;
        private List<GatewayResponseModeRule> _ResponseModeRules = new List<GatewayResponseModeRule>();
        private Dictionary<string, List<string>> _RequestBodyFilterRoutes = new Dictionary<string, List<string>>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: no decision handler, no body buffering, no WebSocket interceptor.
        /// </summary>
        public EndpointHooksPolicy()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check whether a hook key is well formed (<see cref="HookKeyRules.IsValid"/>): 1 to 64 characters of ASCII
        /// letters, digits, <c>_</c>, <c>-</c>, <c>.</c>, and <c>:</c>.
        /// </summary>
        /// <param name="key">Key; may be null.</param>
        /// <returns>True when the key is well formed.</returns>
        public static bool IsValidKey(string? key)
        {
            return HookKeyRules.IsValid(key);
        }

        #endregion

        #region Private-Methods

        private static string? NormalizeKey(string? value)
        {
            if (value == null) return null;
            string trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        #endregion
    }
}
