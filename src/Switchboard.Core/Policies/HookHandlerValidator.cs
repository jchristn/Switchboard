#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Warnings about endpoints that name a hook key this process cannot resolve (plan D2), one code
    /// (<see cref="WarningCode"/>) for every hook. Such an endpoint fails closed: an HTTP endpoint whose
    /// <c>Hooks.DecisionHandler</c> is unresolved answers its requests with 503, one whose <c>Hooks.WebSocketInterceptor</c>
    /// is unresolved answers its WebSocket upgrades with 503, and a TCP endpoint whose <c>Handler</c> is unresolved closes
    /// each connection at accept. Used at startup, when <c>SwitchboardDaemon.Callbacks</c> is assigned, and by
    /// <c>POST /config/validate</c>, whose warnings carry <c>endpoint</c>, <c>handler</c>, and <c>hook</c>
    /// (<see cref="DecisionHook"/>, <see cref="WebSocketHook"/>, <see cref="TcpSessionHook"/>, or
    /// <see cref="RequestBodyFilterHook"/>). Since 7.1.0 the decision handler, the WebSocket interceptor, and TCP session
    /// handlers are checked; since 7.3.0 the request body filter of an endpoint with <c>Hooks.RequestBodyFilter</c> too. Stateless and thread-safe.
    /// </summary>
    public static class HookHandlerValidator
    {
        #region Public-Members

        /// <summary>
        /// Warning code used by <c>/config/validate</c>.
        /// </summary>
        public const string WarningCode = "HookHandlerNotRegistered";

        /// <summary>
        /// Value of the warning's <c>hook</c> field for the decision handler.
        /// </summary>
        public const string DecisionHook = "Decision";

        /// <summary>
        /// Value of the warning's <c>hook</c> field for a TCP endpoint's session handler.
        /// </summary>
        public const string TcpSessionHook = "TcpSession";

        /// <summary>
        /// Value of the warning's <c>hook</c> field for the WebSocket interceptor.
        /// </summary>
        public const string WebSocketHook = "WebSocket";

        /// <summary>
        /// Value of the warning's <c>hook</c> field for the request body filter (7.3.0).
        /// </summary>
        public const string RequestBodyFilterHook = "RequestBodyFilter";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The decision handler key of an endpoint that this process cannot resolve: the endpoint names
        /// <c>Hooks.DecisionHandler</c>, <see cref="SwitchboardCallbacks.DecisionHandlers"/> has no delegate under that key
        /// (keys are compared ordinally), and <see cref="SwitchboardCallbacks.DecideRequest"/> is not assigned. Transforms
        /// are not checked: a decision may never ask for one.
        /// </summary>
        /// <param name="callbacks">The process's callbacks; null counts as none assigned.</param>
        /// <param name="policies">The endpoint's policies; null returns null.</param>
        /// <returns>The unresolved key, or null when there is nothing to warn about.</returns>
        public static string? UnresolvedDecisionHandler(SwitchboardCallbacks? callbacks, IEndpointPolicies? policies)
        {
            string? key = policies?.Hooks?.DecisionHandler;
            if (String.IsNullOrEmpty(key)) return null;
            return callbacks?.ResolveDecision(key) == null ? key : null;
        }

        /// <summary>
        /// The warning message for an unresolved decision handler.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="key">The unresolved key.</param>
        /// <returns>Message.</returns>
        public static string DecisionMessage(string? endpoint, string key)
        {
            return "Endpoint '" + endpoint + "' names decision handler '" + key + "', but this process has no delegate "
                + "registered under that key in Callbacks.DecisionHandlers and no Callbacks.DecideRequest assigned; its requests "
                + "are answered with 503 until the embedding application registers one.";
        }

        /// <summary>
        /// The session handler key of a TCP endpoint that this process cannot resolve: the endpoint names
        /// <c>Handler</c> and <see cref="SwitchboardCallbacks.TcpSessionHandlers"/> has no factory under that key (keys are
        /// compared ordinally).
        /// </summary>
        /// <param name="callbacks">The process's callbacks; null counts as none registered.</param>
        /// <param name="endpoint">The TCP endpoint; null returns null.</param>
        /// <returns>The unresolved key, or null when there is nothing to warn about.</returns>
        public static string? UnresolvedTcpSessionHandler(SwitchboardCallbacks? callbacks, TcpEndpoint? endpoint)
        {
            string? key = endpoint?.Handler;
            if (String.IsNullOrEmpty(key)) return null;
            if (callbacks == null) return key;
            return callbacks.TcpSessionHandlers.ContainsKey(key) ? null : key;
        }

        /// <summary>
        /// The warning message for an unresolved TCP session handler.
        /// </summary>
        /// <param name="endpoint">TCP endpoint identifier.</param>
        /// <param name="key">The unresolved key.</param>
        /// <returns>Message.</returns>
        public static string TcpSessionMessage(string? endpoint, string key)
        {
            return "TCP endpoint '" + endpoint + "' names TCP session handler '" + key + "', but this process has no factory "
                + "registered under that key in Callbacks.TcpSessionHandlers; its connections are closed at accept until the embedding application registers one.";
        }

        /// <summary>
        /// The WebSocket interceptor key of an endpoint that this process cannot resolve: the endpoint names
        /// <c>Hooks.WebSocketInterceptor</c> and <see cref="SwitchboardCallbacks.WebSocketInterceptors"/> has no factory
        /// under that key.
        /// </summary>
        /// <param name="callbacks">The process's callbacks; null counts as none registered.</param>
        /// <param name="policies">The endpoint's policies; null returns null.</param>
        /// <returns>The unresolved key, or null when there is nothing to warn about.</returns>
        public static string? UnresolvedWebSocketInterceptor(SwitchboardCallbacks? callbacks, IEndpointPolicies? policies)
        {
            string? key = policies?.Hooks?.WebSocketInterceptor;
            if (String.IsNullOrEmpty(key)) return null;
            if (callbacks != null && callbacks.WebSocketInterceptors.TryGetValue(key, out IWebSocketInterceptorFactory? factory) && factory != null) return null;
            return key;
        }

        /// <summary>
        /// The request body filter key of an endpoint that this process cannot resolve (7.3.0): the endpoint sets
        /// <c>Hooks.RequestBodyFilter</c> and names <c>Hooks.DecisionHandler</c>, <see cref="SwitchboardCallbacks.RequestBodyFilters"/>
        /// has no delegate under that key, and <see cref="SwitchboardCallbacks.FilterRequestBody"/> is not assigned. A decision
        /// that asks for a filter there fails closed with 500.
        /// </summary>
        /// <param name="callbacks">The process's callbacks; null counts as none assigned.</param>
        /// <param name="policies">The endpoint's policies; null returns null.</param>
        /// <returns>The unresolved key, or null when there is nothing to warn about.</returns>
        public static string? UnresolvedRequestBodyFilter(SwitchboardCallbacks? callbacks, IEndpointPolicies? policies)
        {
            EndpointHooksPolicy? hooks = policies?.Hooks;
            if (hooks == null || !hooks.RequestBodyFilter) return null;
            string? key = hooks.DecisionHandler;
            if (String.IsNullOrEmpty(key)) return null;
            return callbacks?.ResolveRequestBodyFilter(key) == null ? key : null;
        }

        /// <summary>
        /// The warning message for an unresolved request body filter.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="key">The unresolved key.</param>
        /// <returns>Message.</returns>
        public static string RequestBodyFilterMessage(string? endpoint, string key)
        {
            return "Endpoint '" + endpoint + "' sets Hooks.RequestBodyFilter with handler key '" + key + "', but this process has no "
                + "delegate registered under that key in Callbacks.RequestBodyFilters and no Callbacks.FilterRequestBody assigned; "
                + "a decision that asks for a request body filter there is answered with 500 until the embedding application registers one.";
        }

        /// <summary>
        /// The warning message for an unresolved WebSocket interceptor.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="key">The unresolved key.</param>
        /// <returns>Message.</returns>
        public static string WebSocketMessage(string? endpoint, string key)
        {
            return "Endpoint '" + endpoint + "' names WebSocket interceptor '" + key + "', but this process has no factory "
                + "registered under that key in Callbacks.WebSocketInterceptors; its WebSocket upgrades are answered with 503 until the embedding application registers one.";
        }

        #endregion
    }
}
