#nullable enable

namespace Switchboard.Core.Models
{
    /// <summary>
    /// On-demand TLS counters of this instance since it started (7.4.0, part of <c>GET /tls</c>).
    /// </summary>
    public class TlsOnDemandStatus
    {
        /// <summary>
        /// True when <c>Certificates.OnDemand.Enable</c> is set.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// True when a gate (allow-list, ask URL, or host hook) is configured. Without one, only names an issuer rule sends
        /// to the internal CA are issued.
        /// </summary>
        public bool HasGate { get; set; } = false;

        /// <summary>
        /// Certificates issued on demand.
        /// </summary>
        public long Issued { get; set; } = 0;

        /// <summary>
        /// Names a gate refused.
        /// </summary>
        public long Refused { get; set; } = 0;

        /// <summary>
        /// Handshakes for names in the negative cache (refused or failed recently).
        /// </summary>
        public long NegativeCacheHits { get; set; } = 0;

        /// <summary>
        /// Names not issued because this minute's allowance (<c>MaxIssuancesPerMinute</c>) was used up.
        /// </summary>
        public long RateLimited { get; set; } = 0;

        /// <summary>
        /// Issuances that failed.
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// Handshakes that stopped waiting after <c>HandshakeTimeoutMs</c> and got the default certificate.
        /// </summary>
        public long TimedOut { get; set; } = 0;

        /// <summary>
        /// Names refused because <c>Certificates.MaxCertificates</c> was reached with nothing to evict.
        /// </summary>
        public long LimitReached { get; set; } = 0;

        /// <summary>
        /// Names in the negative cache now.
        /// </summary>
        public int NegativeCacheEntries { get; set; } = 0;

        /// <summary>
        /// Issuances running now.
        /// </summary>
        public int InFlight { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TlsOnDemandStatus()
        {
        }
    }
}
