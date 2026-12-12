#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Specialized;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a request body filter (<see cref="SwitchboardCallbacks.RequestBodyFilters"/>,
    /// <see cref="SwitchboardCallbacks.FilterRequestBody"/>, added in 7.3.0) is told about the request whose body it filters.
    /// Built once per filtered body, when the body is first needed. The init-only properties let a host build a context in
    /// its own tests. <see cref="State"/> is never serialized. Not thread-safe; the filter owns the instance.
    /// </summary>
    public class GatewayRequestBodyContext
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
        /// The endpoint's <c>Hooks.DecisionHandler</c> key, so one delegate can serve several endpoints.
        /// </summary>
        public string? HandlerKey { get; init; } = null;

        /// <summary>
        /// HTTP method of the request, upper case. Never null.
        /// </summary>
        public string Method { get; init; } = "PUT";

        /// <summary>
        /// The request path as the client sent it, without the query and before any rewrite. Never null.
        /// </summary>
        public string Path { get; init; } = "/";

        /// <summary>
        /// A copy of the request headers as the client sent them (case-insensitive names). Changing it changes nothing.
        /// Never null.
        /// </summary>
        public NameValueCollection Headers { get; init; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// The resolved client address (after <c>Forwarding.TrustedProxies</c>), or null when unknown.
        /// </summary>
        public string? ClientIp { get; init; } = null;

        /// <summary>
        /// The client's HTTP version, for example <c>HTTP/1.1</c> or <c>HTTP/2</c>.
        /// </summary>
        public string HttpVersion { get; init; } = "HTTP/1.1";

        /// <summary>
        /// The opaque <see cref="GatewayDecision.State"/> of the request's decision, unchanged: how the decision hands the
        /// filter what it established (a caller, a key, a signature to chain from). Null when the decision set none. Never
        /// serialized.
        /// </summary>
        [JsonIgnore]
        public object? State { get; init; } = null;

        /// <summary>
        /// The mode the decision asked for: <see cref="GatewayRequestBodyFilterModeEnum.Inspect"/> or
        /// <see cref="GatewayRequestBodyFilterModeEnum.Transform"/>.
        /// </summary>
        public GatewayRequestBodyFilterModeEnum Mode { get; init; } = GatewayRequestBodyFilterModeEnum.Inspect;

        /// <summary>
        /// The body's length when known: the client's declared <c>Content-Length</c>, or the length of a body already in
        /// memory (after request decompression, when it applies). -1 when unknown (a chunked upload, or a body decoded as it
        /// streams).
        /// </summary>
        public long ContentLength { get; init; } = -1;

        /// <summary>
        /// True when the whole body is already in memory and the filter runs to completion before any origin is contacted
        /// (a body of up to 1 MiB, or one the decision hook buffered): a rejection then means the origin never sees the
        /// request, and the filtered bytes are what every attempt sends, so the request may be retried. False when the body
        /// streams to the origin as the filter returns it.
        /// </summary>
        public bool IsBuffered { get; init; } = false;

        #endregion

        #region Private-Members

        private readonly Func<long, IDisposable?>? _ReserveBuffer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with no hook buffer budget: <see cref="TryReserveBuffer"/> always grants (for tests).
        /// </summary>
        public GatewayRequestBodyContext()
        {
        }

        /// <summary>
        /// Instantiate with a reservation delegate.
        /// </summary>
        /// <param name="reserveBuffer">Reserves bytes from the hook buffer budget; returns a lease, or null when refused.</param>
        internal GatewayRequestBodyContext(Func<long, IDisposable?> reserveBuffer)
        {
            _ReserveBuffer = reserveBuffer;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Reserve <paramref name="bytes"/> in the instance's hook buffer budget (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>)
        /// for bytes the filter holds in memory, so many concurrent filters cannot exhaust memory together. Dispose the
        /// returned lease when the bytes are released; every lease is released at the latest when the request ends. A filter
        /// that holds more than a few KiB at a time should reserve it and reject the body (or fail) when the reservation is
        /// refused. A refusal is counted on <c>switchboard_hook_buffer_rejections_total{kind="request_filter"}</c>. With no
        /// budget configured (<c>MaxTotalBytes</c> 0) every reservation is granted.
        /// </summary>
        /// <param name="bytes">Bytes to reserve; 0 or less is granted without reserving anything.</param>
        /// <returns>A lease to dispose when the bytes are released, or null when the budget cannot hold them now.</returns>
        public IDisposable? TryReserveBuffer(long bytes)
        {
            if (bytes <= 0 || _ReserveBuffer == null) return NoLease.Instance;
            return _ReserveBuffer(bytes);
        }

        #endregion

        #region Private-Classes

        private sealed class NoLease : IDisposable
        {
            internal static readonly NoLease Instance = new NoLease();

            public void Dispose()
            {
            }
        }

        #endregion
    }
}
