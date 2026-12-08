#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A way to reduce storage in <c>GET /analytics/storage</c>, with its estimated saving at steady state.
    /// </summary>
    public class AnalyticsStorageTip
    {
        #region Public-Members

        /// <summary>
        /// Tip.
        /// </summary>
        public StorageTipEnum Tip { get; set; } = StorageTipEnum.CaptureClients;

        /// <summary>
        /// The setting to change, as its path in <c>sb.json</c>.
        /// </summary>
        public string Setting { get; set; } = "";

        /// <summary>
        /// The value now, as written in <c>sb.json</c>; null when the setting is set per policy.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? CurrentValue { get; set; } = null;

        /// <summary>
        /// The suggested value, as written in <c>sb.json</c>.
        /// </summary>
        public string SuggestedValue { get; set; } = "";

        /// <summary>
        /// Estimated bytes saved at steady state.
        /// </summary>
        public long SavingsBytes { get; set; } = 0;

        /// <summary>
        /// The saving as a percentage of the projected database size, one decimal.
        /// </summary>
        public double SavingsPercent { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageTip()
        {
        }

        #endregion
    }
}
