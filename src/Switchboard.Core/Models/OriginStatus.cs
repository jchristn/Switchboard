#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// One running origin as <see cref="SwitchboardOrigins.List"/> reports it (7.1.0): its health snapshot (health,
    /// ejection, latency, DNS-expanded instances with their health, open TCP connections) and its drain snapshot (drain
    /// state, HTTP requests in flight, open TCP connections, idle, and per instance for an origin expanded from DNS).
    /// The same two objects <c>GET /origins/health/{id}</c> and <c>GET /origins/{id}/drain</c> return. A snapshot; not
    /// thread safe.
    /// </summary>
    public class OriginStatus
    {
        #region Public-Members

        /// <summary>
        /// Origin identifier. Never null.
        /// </summary>
        public string Identifier { get; set; } = "";

        /// <summary>
        /// Origin GUID, derived from <see cref="Identifier"/>.
        /// </summary>
        public Guid GUID { get; set; } = Guid.Empty;

        /// <summary>
        /// Health snapshot. Never null.
        /// </summary>
        public OriginServerHealthStatus Health { get; set; } = new OriginServerHealthStatus();

        /// <summary>
        /// Drain and activity snapshot. Never null.
        /// </summary>
        public OriginDrainStatus Drain { get; set; } = new OriginDrainStatus();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginStatus()
        {
        }

        #endregion
    }
}
