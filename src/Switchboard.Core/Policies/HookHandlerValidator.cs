#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Warnings about endpoints whose <c>Hooks</c> policy names a hook key that this process cannot resolve (plan D2). Such
    /// an endpoint fails closed: its requests are answered with 503. Used at startup, when
    /// <c>SwitchboardDaemon.Callbacks</c> is assigned, and by <c>POST /config/validate</c> (code
    /// <see cref="WarningCode"/>). Since 7.1.0 the decision handler is checked; WebSocket interceptor keys are checked
    /// from plan item E7. Stateless and thread-safe.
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

        #endregion

        #region Public-Methods

        /// <summary>
        /// The decision handler key of an endpoint that this process cannot resolve: the endpoint names
        /// <c>Hooks.DecisionHandler</c> and <see cref="SwitchboardCallbacks.DecideRequest"/> is not assigned.
        /// </summary>
        /// <param name="callbacks">The process's callbacks; null counts as none assigned.</param>
        /// <param name="policies">The endpoint's policies; null returns null.</param>
        /// <returns>The unresolved key, or null when there is nothing to warn about.</returns>
        public static string? UnresolvedDecisionHandler(SwitchboardCallbacks? callbacks, IEndpointPolicies? policies)
        {
            string? key = policies?.Hooks?.DecisionHandler;
            if (String.IsNullOrEmpty(key)) return null;
            return callbacks?.DecideRequest == null ? key : null;
        }

        /// <summary>
        /// The warning message for an unresolved decision handler.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="key">The unresolved key.</param>
        /// <returns>Message.</returns>
        public static string DecisionMessage(string? endpoint, string key)
        {
            return "Endpoint '" + endpoint + "' names decision handler '" + key + "', but this process has no "
                + "Callbacks.DecideRequest assigned; its requests are answered with 503 until the embedding application assigns one.";
        }

        #endregion
    }
}
