#nullable enable

namespace Switchboard.Core
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What the event transform (<see cref="SwitchboardCallbacks.TransformEvent"/>) is told about one server-sent event of
    /// a response, for a request whose decision set <see cref="GatewayDecision.ResponseMode"/> to
    /// <see cref="GatewayResponseModeEnum.EventStream"/>. The transform forwards the event (the default), changes it in
    /// <see cref="Event"/> (a changed event is checked with <see cref="GatewayServerSentEvent.Validate"/>), or calls
    /// <see cref="Drop"/>. Events of one stream are handed over one at a time, in order. The init-only properties let a
    /// host build a context in its own tests. <see cref="State"/> is never serialized. Not thread-safe; the transform owns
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
        /// Position of the event in the origin's stream, from 0. Dropped events count.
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

        #endregion
    }
}
