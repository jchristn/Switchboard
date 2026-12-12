namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core;

    /// <summary>
    /// Request completion summaries (<see cref="SwitchboardCallbacks.RequestCompleted"/>, plan item E6): built when a request
    /// ends and handed to the completion queue, which calls the application's callback off the request path.
    /// </summary>
    public partial class GatewayService
    {
        #region Internal-Members

        /// <summary>
        /// The completion queue shared with the TCP proxy. The daemon replaces the gateway's own instance with the one it
        /// owns and drains at shutdown. Never null.
        /// </summary>
        internal CompletionDispatcher Completion
        {
            get => _Completion;
            set => _Completion = value ?? _Completion;
        }

        #endregion

        #region Private-Members

        private CompletionDispatcher _Completion = new CompletionDispatcher();

        #endregion

        #region Private-Methods

        /// <summary>
        /// Build the request's summary and queue it for <paramref name="callback"/>. Called once per request, only when a
        /// callback is assigned. Never throws: a summary that cannot be built is counted as dropped.
        /// </summary>
        /// <param name="callback">The callback current when the request ended.</param>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="facts">Request facts.</param>
        /// <param name="endpoint">Matched endpoint, or null.</param>
        /// <param name="sourceOverride">Response source to report instead of the analytics source (CORS preflights and
        /// OPTIONS answers Switchboard produced itself), or null.</param>
        private void ReportCompletion(Action<GatewayRequestSummary> callback, HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ResponseSourceEnum? sourceOverride)
        {
            CompletionDispatcher dispatcher = _Completion;
            int capacity = _Callbacks?.CompletionQueueCapacity ?? SwitchboardCallbacks.DefaultCompletionQueueCapacity;
            GatewayRequestSummary summary;
            try
            {
                summary = BuildRequestSummary(ctx, facts, endpoint, sourceOverride);
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "completion summary for request " + facts?.RequestId + " could not be built: " + e.GetType().Name);
                HookTelemetry.RecordCompletionDropped(HookTelemetry.CompletionKind.Request);
                return;
            }

            dispatcher.Enqueue(callback, summary, capacity);
        }

        private static GatewayRequestSummary BuildRequestSummary(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ResponseSourceEnum? sourceOverride)
        {
            long end = Stopwatch.GetTimestamp();
            Switchboard.Core.Analytics.AnalyticsRequestMarks m = facts.AnalyticsMarks;
            double durationMs = m.StartTicks != 0 ? Stopwatch.GetElapsedTime(m.StartTicks, end).TotalMilliseconds : 0;
            double ttfbMs = m.StartTicks != 0 && m.FirstByteTicks != 0 ? Stopwatch.GetElapsedTime(m.StartTicks, m.FirstByteTicks).TotalMilliseconds : durationMs;
            double? tunnelMs = m.UpgradedTicks != 0 ? Stopwatch.GetElapsedTime(m.UpgradedTicks, end).TotalMilliseconds : null;

            int status = ctx.Response.StatusCode;
            string errorCategory = m.Policy;
            if (m.ClientAbortStatus != 0)
            {
                status = m.ClientAbortStatus;
                errorCategory = GatewayRequestSummary.ClientDisconnectedCategory;
            }
            if (errorCategory == TelemetryLabels.Policy.HookRespond) errorCategory = null;

            ResponseSourceEnum source = sourceOverride ?? ResolveResponseSource(m);

            string traceId = null;
            if (m.TraceId != default(ActivityTraceId)) traceId = m.TraceId.ToHexString();
            else if (Activity.Current != null && Activity.Current.TraceId != default(ActivityTraceId)) traceId = Activity.Current.TraceId.ToHexString();

            GatewayDecision decision = facts.Decision ?? facts.RespondDecision;
            IReadOnlyDictionary<string, string> tags = null;
            if (decision?.HistoryTags != null && decision.HistoryTags.Count > 0)
                tags = new Dictionary<string, string>(decision.HistoryTags, StringComparer.Ordinal);

            return new GatewayRequestSummary
            {
                RequestId = facts.RequestId ?? "",
                TraceId = traceId,
                ListenerId = facts.ListenerId,
                EndpointId = endpoint?.Identifier,
                OriginId = m.Origin ?? facts.OriginId,
                Method = ctx.Request.Method.ToString(),
                Path = ctx.Request.Url?.RawWithoutQuery ?? "/",
                OriginPath = PathOf(facts.OriginTarget),
                StatusCode = status,
                StartedUtc = DateTime.UtcNow.AddTicks(-TimeSpan.FromMilliseconds(durationMs).Ticks),
                DurationMs = durationMs,
                TimeToFirstByteMs = ttfbMs,
                BytesIn = m.BytesIn >= 0 ? m.BytesIn : Math.Max(0, ctx.Request.ContentLength),
                BytesOut = m.BytesOut >= 0 ? m.BytesOut : Math.Max(0, ctx.Response.ContentLength),
                ClientIp = facts.ClientIp,
                Identity = facts.Identity,
                ResponseSource = source,
                ErrorCategory = errorCategory,
                IsWebSocket = UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers),
                TunnelDurationMs = tunnelMs,
                HistoryTags = tags,
                RequestBodyBytesForwarded = RequestBodyBytesForwarded(facts),
                State = decision?.State
            };
        }

        // SB-12: the filter's output that reached the origin; null when no filter ran. A body in memory counts once the
        // request was sent (its output is handed to an origin whole).
        private static long? RequestBodyBytesForwarded(RequestFacts facts)
        {
            RequestBodyFilterRun run = facts.RequestBodyFilter?.Run;
            if (run == null) return null;
            if (run.InMemory) return facts.OriginTarget != null ? run.BytesOut : 0;
            return run.BytesOut;
        }

        // Who produced the response, as analytics records it: the noted source, else the origin when one answered, else
        // NoOrigin; a disallowed CORS Origin on an origin or cache answer makes it Cors.
        private static ResponseSourceEnum ResolveResponseSource(Switchboard.Core.Analytics.AnalyticsRequestMarks m)
        {
            ResponseSourceEnum source = m.Source ?? (m.Origin != null ? ResponseSourceEnum.Origin : ResponseSourceEnum.NoOrigin);
            if (m.CorsRejected && (source == ResponseSourceEnum.Origin || source == ResponseSourceEnum.Cache))
                source = ResponseSourceEnum.Cors;
            return source;
        }

        // The path of an origin request target (an absolute URL, or a path and query), without the query; null for none.
        internal static string PathOf(string target)
        {
            if (String.IsNullOrEmpty(target)) return null;
            int start = 0;
            if (target[0] != '/')
            {
                int scheme = target.IndexOf("://", StringComparison.Ordinal);
                if (scheme < 0) return null;
                start = target.IndexOf('/', scheme + 3);
                if (start < 0) return "/";
            }
            int query = target.IndexOf('?', start);
            int fragment = target.IndexOf('#', start);
            int stop = query >= 0 ? query : target.Length;
            if (fragment >= 0 && fragment < stop) stop = fragment;
            return target.Substring(start, stop - start);
        }

        #endregion
    }
}
