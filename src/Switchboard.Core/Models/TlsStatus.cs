#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Per-name certificates on this instance (7.4.0, <c>GET /tls</c>).
    /// </summary>
    public class TlsStatus
    {
        /// <summary>
        /// True when certificates are chosen per name on this instance (<c>Certificates</c> has host names, on-demand
        /// TLS, or the internal CA). False means TLS listeners serve their own certificate as before.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// TLS listeners (gateway and management) that choose certificates per name.
        /// </summary>
        public int Listeners { get; set; } = 0;

        /// <summary>
        /// Certificates this instance holds in memory (every instance sharing the database converges on the same set
        /// within <c>CheckIntervalSeconds</c>).
        /// </summary>
        public int Certificates { get; set; } = 0;

        /// <summary>
        /// Names in <c>Certificates.HostNames</c>.
        /// </summary>
        public int ConfiguredHostNames { get; set; } = 0;

        /// <summary>
        /// Configured names that have no usable certificate yet (issuance pending or failing). Never null.
        /// </summary>
        public List<string> PendingHostNames { get; set; } = new List<string>();

        /// <summary>
        /// Handshakes served a stored certificate for the exact name.
        /// </summary>
        public long ExactSelections { get; set; } = 0;

        /// <summary>
        /// Handshakes served a stored wildcard certificate.
        /// </summary>
        public long WildcardSelections { get; set; } = 0;

        /// <summary>
        /// Handshakes served a certificate obtained on demand during the handshake.
        /// </summary>
        public long OnDemandSelections { get; set; } = 0;

        /// <summary>
        /// Handshakes served the listener's own certificate.
        /// </summary>
        public long DefaultSelections { get; set; } = 0;

        /// <summary>
        /// On-demand TLS. Never null.
        /// </summary>
        public TlsOnDemandStatus OnDemand { get; set; } = new TlsOnDemandStatus();

        /// <summary>
        /// The internal CA. Never null.
        /// </summary>
        public TlsInternalCaStatus InternalCa { get; set; } = new TlsInternalCaStatus();

        /// <summary>
        /// When the last renewal check finished (UTC). Null before the first.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? LastCheckUtc { get; set; } = null;

        /// <summary>
        /// The last error of the renewal check or of an issuance, cleared by a check without errors. Null when none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? LastError { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TlsStatus()
        {
        }
    }
}
