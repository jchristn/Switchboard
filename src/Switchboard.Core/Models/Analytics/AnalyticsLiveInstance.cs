#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Services;

    /// <summary>
    /// Another instance sharing the database, from what it last wrote (no call is made to it).
    /// </summary>
    public class AnalyticsLiveInstance
    {
        #region Public-Members

        /// <summary>
        /// Instance identifier.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// Flushed within the last two flush intervals.
        /// </summary>
        public bool IsAlive { get; set; } = false;

        /// <summary>
        /// Its latest sample or flush.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? LastSampleUtc { get; set; } = null;

        /// <summary>
        /// From the Instance* gauges; null when unknown.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public InstanceStateEnum? State { get; set; } = null;

        /// <summary>
        /// From its latest complete minute; null when unknown.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? RequestsPerSecond { get; set; } = null;

        /// <summary>
        /// From its latest ConnectionsOpen samples; null when unknown.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? OpenConnections { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveInstance()
        {
        }

        #endregion
    }
}
