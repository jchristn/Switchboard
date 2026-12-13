namespace Test.BenchmarkHost
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// The hook arms of the benchmark (docs/BENCHMARKING.md, "Hook overhead"). Each arm assigns hooks that do nothing
    /// but are fully wired, so a run measures what Switchboard spends calling them. The harness adds the matching
    /// settings (handler keys, body limit) to <c>sb.json</c>; every key is <see cref="Key"/>.
    /// </summary>
    public static class HookArms
    {
        #region Public-Members

        /// <summary>
        /// The key every handler, interceptor, and TCP session handler is registered under.
        /// </summary>
        public const string Key = "bench";

        /// <summary>
        /// Nothing assigned: the embedded daemon as a server runs it.
        /// </summary>
        public const string None = "none";

        /// <summary>
        /// <see cref="SwitchboardCallbacks.DecideRequest"/> returns <see cref="GatewayDecision.Continue"/>.
        /// </summary>
        public const string Decision = "decision";

        /// <summary>
        /// <see cref="SwitchboardCallbacks.DecideRequest"/> returns <see cref="GatewayDecision.Continue"/> with
        /// <see cref="GatewayResponseModeEnum.Buffered"/>, and <see cref="SwitchboardCallbacks.TransformResponse"/> returns
        /// without changing the response. With the endpoint's <c>DecisionBodyLimitBytes</c>, the request body is
        /// buffered for the hook too.
        /// </summary>
        public const string BodyTransform = "body-transform";

        /// <summary>
        /// <see cref="SwitchboardCallbacks.DecideRequest"/> returns <see cref="GatewayDecision.Continue"/> with
        /// <see cref="GatewayRequestBodyFilterModeEnum.Inspect"/>, and <see cref="SwitchboardCallbacks.FilterRequestBody"/>
        /// returns a stream that passes every read through (7.3.0). A body in memory is filtered before the origin is
        /// contacted; a larger one as it streams.
        /// </summary>
        public const string BodyFilter = "body-filter";

        /// <summary>
        /// A WebSocket interceptor that forwards every message unchanged.
        /// </summary>
        public const string WebSocket = "websocket";

        /// <summary>
        /// A TCP session handler that dials an origin and relays with <c>TcpRelay.PumpAsync</c>.
        /// </summary>
        public const string TcpHandler = "tcp-handler";

        /// <summary>
        /// <see cref="SwitchboardCallbacks.RequestCompleted"/> and <see cref="SwitchboardCallbacks.TcpSessionCompleted"/>
        /// that return at once.
        /// </summary>
        public const string Completion = "completion";

        /// <summary>
        /// Every arm name. Never null.
        /// </summary>
        public static IReadOnlyList<string> All { get; } = new string[] { None, Decision, BodyTransform, BodyFilter, WebSocket, TcpHandler, Completion };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Assign the hooks of an arm.
        /// </summary>
        /// <param name="arm">Arm name (case-sensitive).</param>
        /// <param name="callbacks">Callbacks to fill.</param>
        /// <returns>False when the arm is unknown.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="callbacks"/> is null.</exception>
        public static bool Apply(string arm, SwitchboardCallbacks callbacks)
        {
            ArgumentNullException.ThrowIfNull(callbacks);
            switch (arm)
            {
                case None:
                    return true;
                case Decision:
                    callbacks.DecideRequest = DecideContinueAsync;
                    return true;
                case BodyTransform:
                    callbacks.DecideRequest = DecideBufferedAsync;
                    callbacks.TransformResponse = TransformNothingAsync;
                    return true;
                case BodyFilter:
                    callbacks.DecideRequest = DecideFilterAsync;
                    callbacks.FilterRequestBody = (context, inner) => new PassThroughFilter(inner);
                    return true;
                case WebSocket:
                    callbacks.WebSocketInterceptors[Key] = new ForwardingInterceptorFactory();
                    return true;
                case TcpHandler:
                    callbacks.TcpSessionHandlers[Key] = new RelayHandlerFactory();
                    return true;
                case Completion:
                    callbacks.RequestCompleted = IgnoreRequest;
                    callbacks.TcpSessionCompleted = IgnoreSession;
                    return true;
                default:
                    return false;
            }
        }

        #endregion

        #region Private-Methods

        private static Task<GatewayDecision> DecideContinueAsync(GatewayDecisionContext context, CancellationToken token)
        {
            return Task.FromResult(GatewayDecision.Continue());
        }

        private static Task<GatewayDecision> DecideBufferedAsync(GatewayDecisionContext context, CancellationToken token)
        {
            GatewayDecision decision = GatewayDecision.Continue();
            decision.ResponseMode = GatewayResponseModeEnum.Buffered;
            return Task.FromResult(decision);
        }

        private static Task<GatewayDecision> DecideFilterAsync(GatewayDecisionContext context, CancellationToken token)
        {
            GatewayDecision decision = GatewayDecision.Continue();
            decision.RequestBodyFilterMode = GatewayRequestBodyFilterModeEnum.Inspect;
            return Task.FromResult(decision);
        }

        private static Task TransformNothingAsync(GatewayResponseContext context, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        private static void IgnoreRequest(GatewayRequestSummary summary)
        {
        }

        private static void IgnoreSession(TcpSessionSummary summary)
        {
        }

        #endregion

        #region Private-Classes

        private sealed class PassThroughFilter : GatewayRequestBodyFilterStream
        {
            public PassThroughFilter(System.IO.Stream inner) : base(inner)
            {
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return Inner.ReadAsync(buffer, cancellationToken);
            }
        }

        #endregion
    }
}
