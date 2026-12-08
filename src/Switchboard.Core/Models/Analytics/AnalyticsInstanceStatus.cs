#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// An instance in a windowed analytics response (<c>Instances[]</c>).
    /// </summary>
    public class AnalyticsInstanceStatus
    {
        #region Public-Members

        /// <summary>
        /// Instance identifier.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// Newest flush by that instance, UTC; null before its first flush.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? LastFlushUtc { get; set; } = null;

        /// <summary>
        /// Flushed within the last two flush intervals (always true for the answering instance).
        /// </summary>
        public bool IsAlive { get; set; } = false;

        /// <summary>
        /// Switchboard version at its last flush.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Version { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsInstanceStatus()
        {
        }

        #endregion
    }
}
