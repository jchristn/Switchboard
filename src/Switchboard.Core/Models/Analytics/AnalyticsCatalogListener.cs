#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Models;

    /// <summary>
    /// A listener in the catalog.
    /// </summary>
    public class AnalyticsCatalogListener
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string Value { get; set; } = "";

        /// <summary>
        /// Http or Tcp.
        /// </summary>
        public ListenerTypeEnum Type { get; set; } = ListenerTypeEnum.Http;

        /// <summary>
        /// Requests or connections in the window.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// The TCP listener's MaxConnections; null for 0 and for HTTP listeners.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? MaxConnections { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCatalogListener()
        {
        }

        #endregion
    }
}
