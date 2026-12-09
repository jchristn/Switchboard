#nullable enable

namespace Switchboard.Core.Services
{
    using System;

    /// <summary>
    /// One queued completion summary with the callback it goes to (the delegate current when the request or connection
    /// ended). Exactly one of the two pairs is set. A struct, so queueing it allocates nothing beyond the summary.
    /// </summary>
    internal readonly struct CompletionWorkItem
    {
        #region Internal-Members

        /// <summary>Request callback; null for a TCP session item.</summary>
        internal readonly Action<GatewayRequestSummary>? RequestCallback;

        /// <summary>Request summary; null for a TCP session item.</summary>
        internal readonly GatewayRequestSummary? Request;

        /// <summary>TCP session callback; null for a request item.</summary>
        internal readonly Action<TcpSessionSummary>? TcpCallback;

        /// <summary>TCP session summary; null for a request item.</summary>
        internal readonly TcpSessionSummary? TcpSession;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A request item.
        /// </summary>
        /// <param name="callback">Callback.</param>
        /// <param name="summary">Summary.</param>
        internal CompletionWorkItem(Action<GatewayRequestSummary> callback, GatewayRequestSummary summary)
        {
            RequestCallback = callback;
            Request = summary;
            TcpCallback = null;
            TcpSession = null;
        }

        /// <summary>
        /// A TCP session item.
        /// </summary>
        /// <param name="callback">Callback.</param>
        /// <param name="summary">Summary.</param>
        internal CompletionWorkItem(Action<TcpSessionSummary> callback, TcpSessionSummary summary)
        {
            RequestCallback = null;
            Request = null;
            TcpCallback = callback;
            TcpSession = summary;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The <c>kind</c> label of the item (<see cref="Telemetry.HookTelemetry.CompletionKind"/>).
        /// </summary>
        internal string Kind => Request != null ? Telemetry.HookTelemetry.CompletionKind.Request : Telemetry.HookTelemetry.CompletionKind.TcpSession;

        #endregion
    }
}
