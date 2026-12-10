#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What the event transform (<see cref="SwitchboardCallbacks.TransformEvent"/>) is told about one server-sent event of
    /// a response, for a request whose decision set <see cref="GatewayDecision.ResponseMode"/> to
    /// <see cref="GatewayResponseModeEnum.EventStream"/>. The transform forwards the event (the default), changes it in
    /// <see cref="Event"/> (a changed event is checked with <see cref="GatewayServerSentEvent.Validate"/>), or calls
    /// <see cref="Drop"/>. Since 7.2.0 it may also add events before or after it (<see cref="EmitBefore"/>,
    /// <see cref="EmitAfter"/>), and with <see cref="GatewayDecision.NotifyStreamEnd"/> it is called once more when the
    /// stream ends (<see cref="IsEndOfStream"/>). Events of one stream are handed over one at a time, in order. The
    /// init-only properties let a host build a context in its own tests. <see cref="State"/> is never serialized. Not thread-safe; the transform owns
    /// the instance for the duration of the call.
    /// </summary>
    public class GatewayEventStreamContext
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
        /// The endpoint's <c>Hooks.DecisionHandler</c> key.
        /// </summary>
        public string? HandlerKey { get; init; } = null;

        /// <summary>
        /// Identifier of the origin that sent the stream.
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
        /// The opaque <see cref="GatewayDecision.State"/> of the request's decision, unchanged; the same object for every
        /// event of the stream. Null when the decision set none. Never serialized.
        /// </summary>
        [JsonIgnore]
        public object? State { get; init; } = null;

        /// <summary>
        /// The status code sent to the client (after the response transform, when one ran on the head). Added in 7.2.0.
        /// </summary>
        public int StatusCode { get; init; } = 200;

        /// <summary>
        /// The content type sent to the client, or null. Added in 7.2.0.
        /// </summary>
        public string? ContentType { get; init; } = null;

        /// <summary>
        /// True for the extra call after the origin's stream ended normally (<see cref="GatewayDecision.NotifyStreamEnd"/>);
        /// <see cref="Event"/> has no fields then, and only emitted events are sent (<see cref="Drop"/> and changes to
        /// <see cref="Event"/> are ignored). Added in 7.2.0.
        /// </summary>
        public bool IsEndOfStream { get; init; } = false;

        /// <summary>
        /// Position of the event in the origin's stream, from 0. Dropped events count; emitted events do not. The
        /// end-of-stream call is one past the last event.
        /// </summary>
        public long Sequence { get; init; } = 0;

        /// <summary>
        /// The event. Change it to send a different event. Never null.
        /// </summary>
        public GatewayServerSentEvent Event { get; init; } = new GatewayServerSentEvent();

        /// <summary>
        /// True when the event is not sent to the client (see <see cref="Drop"/>).
        /// </summary>
        public bool Dropped { get; private set; } = false;

        #endregion

        #region Private-Members

        private List<GatewayServerSentEvent>? _Before = null;
        private List<GatewayServerSentEvent>? _After = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty context. Switchboard fills every property; hosts use this in their own tests.
        /// </summary>
        public GatewayEventStreamContext()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Do not send this event to the client.
        /// </summary>
        public void Drop()
        {
            Dropped = true;
        }

        /// <summary>
        /// Send this event (as it is now in <see cref="Event"/>), undoing <see cref="Drop"/>. The default.
        /// </summary>
        public void Forward()
        {
            Dropped = false;
        }

        /// <summary>
        /// Send an event before this one (or, at the end of the stream, before the stream ends), for example an answer the
        /// gateway produced itself. Several calls are sent in call order. The event is checked with
        /// <see cref="GatewayServerSentEvent.Validate"/> and must be no larger than the stream item limit
        /// (<see cref="GatewayDecision.StreamItemLimitBytes"/>, else <see cref="GatewayDecision.ResponseBufferLimitBytes"/>);
        /// otherwise the stream fails as for an invalid event. Added in 7.2.0.
        /// </summary>
        /// <param name="ev">The event. Do not change it after the call returns.</param>
        /// <exception cref="ArgumentNullException">Thrown when ev is null.</exception>
        public void EmitBefore(GatewayServerSentEvent ev)
        {
            if (ev == null) throw new ArgumentNullException(nameof(ev));
            (_Before ??= new List<GatewayServerSentEvent>()).Add(ev);
        }

        /// <summary>
        /// Send an event after this one. Several calls are sent in call order. Checked as for <see cref="EmitBefore"/>. At
        /// the end of the stream such events are sent after the <see cref="EmitBefore"/> ones. Added in 7.2.0.
        /// </summary>
        /// <param name="ev">The event. Do not change it after the call returns.</param>
        /// <exception cref="ArgumentNullException">Thrown when ev is null.</exception>
        public void EmitAfter(GatewayServerSentEvent ev)
        {
            if (ev == null) throw new ArgumentNullException(nameof(ev));
            (_After ??= new List<GatewayServerSentEvent>()).Add(ev);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Events emitted before this one, in call order; null when none.
        /// </summary>
        internal IReadOnlyList<GatewayServerSentEvent>? Before => _Before;

        /// <summary>
        /// Events emitted after this one, in call order; null when none.
        /// </summary>
        internal IReadOnlyList<GatewayServerSentEvent>? After => _After;

        #endregion
    }
}
