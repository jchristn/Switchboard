#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A slow request or TCP connection (ANALYTICS.md, Slow requests; ../../../../archive/V7_ANALYTICS_PLAN.md F8), stored in
    /// <c>analytics_slow_requests</c>. An HTTP request is slow when its total time reaches
    /// <c>Analytics.SlowRequestThresholdMs</c>; a TCP connection when its time to origin connected does (a session's
    /// duration is not latency). Kept apart from request history, so it includes requests history sampled out. Nullable
    /// fields are always present in the JSON. Not thread-safe.
    /// </summary>
    public class SlowRequest
    {
        #region Public-Members

        /// <summary>
        /// Primary key, a GUID.
        /// </summary>
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The instance that served it (<c>Analytics.InstanceId</c>).
        /// </summary>
        public string InstanceId
        {
            get => _InstanceId;
            set => _InstanceId = value ?? "";
        }

        /// <summary>
        /// Start (request headers parsed, or connection accepted), UTC. Created orderings and the created filters of
        /// <see cref="SlowRequestEnumerationQuery"/> use this time.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string ListenerId
        {
            get => _ListenerId;
            set => _ListenerId = value ?? "";
        }

        /// <summary>
        /// Protocol (ANALYTICS.md, Protocols).
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; set; } = AnalyticsProtocolEnum.Http11;

        /// <summary>
        /// Client HTTP version; null for TCP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ClientHttpVersionEnum? ClientHttpVersion { get; set; } = null;

        /// <summary>
        /// HTTP endpoint identifier; null for TCP and when no endpoint matched.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// TCP endpoint identifier; null for HTTP and when the listener has none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? TcpEndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Origin identifier (a DNS instance rolls up to its origin); null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// Origin protocol as negotiated; null for TCP and when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ClientHttpVersionEnum? OriginProtocol { get; set; } = null;

        /// <summary>
        /// HTTP method; null for TCP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? HttpMethod { get; set; } = null;

        /// <summary>
        /// Request path without the query string; null for TCP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Path { get; set; } = null;

        /// <summary>
        /// HTTP status sent to the client; null for TCP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Status class; always set.
        /// </summary>
        public StatusClassEnum StatusClass { get; set; } = StatusClassEnum.Success;

        /// <summary>
        /// Response source; null for TCP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ResponseSourceEnum? Source { get; set; } = null;

        /// <summary>
        /// gRPC status name (<c>OK</c>, <c>UNAVAILABLE</c>, ...) for gRPC calls; null otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? GrpcStatus { get; set; } = null;

        /// <summary>
        /// TCP close reason; null for HTTP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public TcpCloseReasonEnum? CloseReason { get; set; } = null;

        /// <summary>
        /// TCP outcome group; null for HTTP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public TcpOutcomeEnum? Outcome { get; set; } = null;

        /// <summary>
        /// Time to first byte, milliseconds (TCP: accept to origin connected).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TtfbMs { get; set; } = null;

        /// <summary>
        /// Origin time, milliseconds; null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? OriginMs { get; set; } = null;

        /// <summary>
        /// Total time, milliseconds (TCP: the session duration). The name orderings sort by it.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalMs { get; set; } = null;

        /// <summary>
        /// Request body bytes (TCP: client to origin).
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response body bytes (TCP: origin to client).
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// The resolved client address; null while <c>Analytics.CaptureClients</c> is off.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ClientIp { get; set; } = null;

        /// <summary>
        /// The request's id (<c>x-sb-request-id</c>); null for TCP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public Guid? RequestId { get; set; } = null;

        /// <summary>
        /// The TCP connection's id, which opens its TCP session when one was stored; null for HTTP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public Guid? ConnectionGUID { get; set; } = null;

        #endregion

        #region Private-Members

        private string _InstanceId = "";
        private string _ListenerId = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SlowRequest()
        {
        }

        #endregion
    }
}
