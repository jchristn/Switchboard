namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a series measures (<c>metric</c> of <c>GET /analytics/series</c>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsMetricEnum
    {
        /// <summary>
        /// Requests or connections ended.
        /// </summary>
        [EnumMember(Value = "Requests")]
        Requests,

        /// <summary>
        /// Requests or connections that ended in a client or server error.
        /// </summary>
        [EnumMember(Value = "Errors")]
        Errors,

        /// <summary>
        /// Request body bytes (TCP: client to origin).
        /// </summary>
        [EnumMember(Value = "BytesIn")]
        BytesIn,

        /// <summary>
        /// Response body bytes (TCP: origin to client).
        /// </summary>
        [EnumMember(Value = "BytesOut")]
        BytesOut,

        /// <summary>
        /// A latency kind's percentiles.
        /// </summary>
        [EnumMember(Value = "Latency")]
        Latency,

        /// <summary>
        /// Requests in flight and open TCP connections.
        /// </summary>
        [EnumMember(Value = "Concurrency")]
        Concurrency,

        /// <summary>
        /// A named event counter.
        /// </summary>
        [EnumMember(Value = "Counter")]
        Counter
    }
}
