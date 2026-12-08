#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A value seen in the catalog window, with its record count.
    /// </summary>
    public class AnalyticsCatalogValue
    {
        #region Public-Members

        /// <summary>
        /// The value.
        /// </summary>
        public string Value { get; set; } = "";

        /// <summary>
        /// Requests or connections in the window.
        /// </summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCatalogValue()
        {
        }

        #endregion
    }
}
