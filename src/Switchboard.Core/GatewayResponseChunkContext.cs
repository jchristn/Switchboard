#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What the chunk transform (<see cref="SwitchboardCallbacks.TransformChunk"/>) is told about one chunk or line of a
    /// response body, for a request whose decision resolved to <see cref="GatewayResponseModeEnum.Stream"/> (added in
    /// 7.2.0). The transform forwards the chunk (the default), replaces it (<see cref="Replace"/>), drops it
    /// (<see cref="Drop"/>), and may add data before or after it (<see cref="EmitBefore"/>, <see cref="EmitAfter"/>), sent
    /// in call order in the same write. Chunks of one stream are handed over one at a time, in order. With
    /// <see cref="GatewayDecision.NotifyStreamEnd"/> one more call arrives with <see cref="IsEndOfStream"/> true and empty
    /// <see cref="Data"/>, where only the emitted data counts. The init-only properties let a host build a context in its
    /// own tests. <see cref="State"/> is never serialized. Not thread-safe; the transform owns the instance for the
    /// duration of the call, and <see cref="Data"/> is valid only during the call (copy it to keep it).
    /// </summary>
    public class GatewayResponseChunkContext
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
        /// Identifier of the origin that sent the body.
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
        /// chunk of the stream. Null when the decision set none. Never serialized.
        /// </summary>
        [JsonIgnore]
        public object? State { get; init; } = null;

        /// <summary>
        /// The status code sent to the client (after the response transform, when one ran on the head).
        /// </summary>
        public int StatusCode { get; init; } = 200;

        /// <summary>
        /// The content type sent to the client, or null when there is none.
        /// </summary>
        public string? ContentType { get; init; } = null;

        /// <summary>
        /// Position of the chunk in the body, from 0. Dropped chunks count; emitted data does not. The end-of-stream call
        /// is one past the last chunk.
        /// </summary>
        public long Sequence { get; init; } = 0;

        /// <summary>
        /// The chunk's bytes, as the origin sent them (one read of up to 16 KiB for
        /// <see cref="GatewayChunkFramingEnum.Raw"/>, one line including its LF for
        /// <see cref="GatewayChunkFramingEnum.Lines"/>). Empty when <see cref="IsEndOfStream"/> is true. Valid only during
        /// the call. Never log it.
        /// </summary>
        [JsonIgnore]
        public ReadOnlyMemory<byte> Data { get; init; } = ReadOnlyMemory<byte>.Empty;

        /// <summary>
        /// True for the extra call after the origin's body ended normally (<see cref="GatewayDecision.NotifyStreamEnd"/>).
        /// <see cref="Drop"/> and <see cref="Replace"/> are ignored then; emitted data is sent before the end of the body.
        /// </summary>
        public bool IsEndOfStream { get; init; } = false;

        /// <summary>
        /// True when the chunk is not sent to the client (see <see cref="Drop"/>).
        /// </summary>
        public bool Dropped { get; private set; } = false;

        /// <summary>
        /// True when <see cref="Replace"/> set a replacement.
        /// </summary>
        public bool Replaced => _Replacement.HasValue;

        #endregion

        #region Private-Members

        private ReadOnlyMemory<byte>? _Replacement = null;
        private List<ReadOnlyMemory<byte>>? _Before = null;
        private List<ReadOnlyMemory<byte>>? _After = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty context. Switchboard fills every property; hosts use this in their own tests.
        /// </summary>
        public GatewayResponseChunkContext()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send this chunk as it arrived (or as replaced), undoing <see cref="Drop"/>. The default.
        /// </summary>
        public void Forward()
        {
            Dropped = false;
        }

        /// <summary>
        /// Do not send this chunk. Emitted data is still sent.
        /// </summary>
        public void Drop()
        {
            Dropped = true;
        }

        /// <summary>
        /// Send these bytes instead of the chunk, undoing <see cref="Drop"/>. The bytes are copied; empty sends nothing for
        /// the chunk.
        /// </summary>
        /// <param name="data">Replacement bytes.</param>
        public void Replace(ReadOnlyMemory<byte> data)
        {
            _Replacement = data.ToArray();
            Dropped = false;
        }

        /// <summary>
        /// Send these bytes before this chunk (or, at the end of the stream, before the body ends). Several calls are sent
        /// in call order. The bytes are copied. Each item must be no larger than the stream item limit
        /// (<see cref="GatewayDecision.StreamItemLimitBytes"/>, else <see cref="GatewayDecision.ResponseBufferLimitBytes"/>),
        /// or the stream fails.
        /// </summary>
        /// <param name="data">Bytes to send.</param>
        public void EmitBefore(ReadOnlyMemory<byte> data)
        {
            (_Before ??= new List<ReadOnlyMemory<byte>>()).Add(data.ToArray());
        }

        /// <summary>
        /// Send these bytes after this chunk. Several calls are sent in call order. The bytes are copied. The item limit of
        /// <see cref="EmitBefore"/> applies. At the end of the stream they are sent after the <see cref="EmitBefore"/> data.
        /// </summary>
        /// <param name="data">Bytes to send.</param>
        public void EmitAfter(ReadOnlyMemory<byte> data)
        {
            (_After ??= new List<ReadOnlyMemory<byte>>()).Add(data.ToArray());
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The replacement bytes, or null when the chunk was not replaced.
        /// </summary>
        internal ReadOnlyMemory<byte>? Replacement => _Replacement;

        /// <summary>
        /// Data emitted before the chunk, in call order; null when none.
        /// </summary>
        internal IReadOnlyList<ReadOnlyMemory<byte>>? Before => _Before;

        /// <summary>
        /// Data emitted after the chunk, in call order; null when none.
        /// </summary>
        internal IReadOnlyList<ReadOnlyMemory<byte>>? After => _After;

        #endregion
    }
}
