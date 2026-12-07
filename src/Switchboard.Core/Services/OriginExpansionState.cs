#nullable enable

namespace Switchboard.Core.Services
{
    using System;

    /// <summary>
    /// Refresh bookkeeping for one origin expanded from DNS, kept by <see cref="OriginAddressExpansionService"/>.
    /// Not thread-safe; used under the service's lock.
    /// </summary>
    internal sealed class OriginExpansionState
    {
        #region Internal-Members

        /// <summary>
        /// Hostname resolved last; a change forces a refresh.
        /// </summary>
        internal string? Hostname { get; set; } = null;

        /// <summary>
        /// When the next resolution is due (UTC); null when it is due now.
        /// </summary>
        internal DateTime? NextRefreshUtc { get; set; } = null;

        /// <summary>
        /// True when the last resolution failed (logged once until it succeeds again).
        /// </summary>
        internal bool LastFailed { get; set; } = false;

        #endregion
    }
}
