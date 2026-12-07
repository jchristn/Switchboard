#nullable enable

namespace Switchboard.Core.Services
{
    using Switchboard.Core.Models;

    /// <summary>
    /// The origin a drain route addresses: its stored configuration (null for an instance expanded from DNS) and
    /// its live object on this Switchboard instance (null when it is stored but not loaded here). Not thread-safe.
    /// </summary>
    internal sealed class DrainTarget
    {
        #region Internal-Members

        /// <summary>
        /// Identifier.
        /// </summary>
        internal string Identifier { get; set; } = "";

        /// <summary>
        /// Stored configuration, or null.
        /// </summary>
        internal OriginServerConfig? Config { get; set; } = null;

        /// <summary>
        /// Live origin or instance, or null.
        /// </summary>
        internal OriginServer? Runtime { get; set; } = null;

        #endregion
    }
}
