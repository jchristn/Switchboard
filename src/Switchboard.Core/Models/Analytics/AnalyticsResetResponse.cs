#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Response of <c>DELETE /analytics?confirm=true</c>.
    /// </summary>
    public class AnalyticsResetResponse
    {
        #region Public-Members

        /// <summary>
        /// Rows deleted.
        /// </summary>
        public long DeletedRows { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsResetResponse()
        {
        }

        #endregion
    }
}
