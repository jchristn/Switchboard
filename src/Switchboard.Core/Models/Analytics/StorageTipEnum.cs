namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A way to reduce storage in <c>GET /analytics/storage</c>; each names the setting it changes.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StorageTipEnum
    {
        /// <summary>
        /// Turn <c>Analytics.CaptureClients</c> off.
        /// </summary>
        [EnumMember(Value = "CaptureClients")]
        CaptureClients,

        /// <summary>
        /// Shorten <c>Analytics.MinuteRetentionHours</c>.
        /// </summary>
        [EnumMember(Value = "MinuteRetentionHours")]
        MinuteRetentionHours,

        /// <summary>
        /// Shorten <c>Analytics.QuarterHourRetentionDays</c>.
        /// </summary>
        [EnumMember(Value = "QuarterHourRetentionDays")]
        QuarterHourRetentionDays,

        /// <summary>
        /// Shorten <c>Analytics.HourRetentionDays</c>.
        /// </summary>
        [EnumMember(Value = "HourRetentionDays")]
        HourRetentionDays,

        /// <summary>
        /// Shorten <c>Analytics.SixHourRetentionDays</c>.
        /// </summary>
        [EnumMember(Value = "SixHourRetentionDays")]
        SixHourRetentionDays,

        /// <summary>
        /// Record a sample of requests with the history policy's <c>SampleRate</c>.
        /// </summary>
        [EnumMember(Value = "RequestHistorySampleRate")]
        RequestHistorySampleRate,

        /// <summary>
        /// Shorten <c>RequestHistory.RetentionDays</c>.
        /// </summary>
        [EnumMember(Value = "RequestHistoryRetentionDays")]
        RequestHistoryRetentionDays,

        /// <summary>
        /// Shorten <c>TcpSessionHistory.RetentionDays</c>.
        /// </summary>
        [EnumMember(Value = "TcpSessionHistoryRetentionDays")]
        TcpSessionHistoryRetentionDays,

        /// <summary>
        /// Shorten <c>ManagementHistory.RetentionDays</c>.
        /// </summary>
        [EnumMember(Value = "ManagementHistoryRetentionDays")]
        ManagementHistoryRetentionDays,

        /// <summary>
        /// Lower <c>Analytics.MaxSeries</c>.
        /// </summary>
        [EnumMember(Value = "MaxSeries")]
        MaxSeries
    }
}
