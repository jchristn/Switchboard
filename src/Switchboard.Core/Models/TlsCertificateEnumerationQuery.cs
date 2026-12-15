#nullable enable

namespace Switchboard.Core.Models
{
    using Switchboard.Core.Settings;

    /// <summary>
    /// Query for stored per-name certificates (7.4.0, <c>GET /tls/certificates</c>): the base paging, ordering, and
    /// search (over the name and its host names), plus filters by issuer and source. Name orderings sort by the name;
    /// created orderings and filters use the time the name was first stored.
    /// </summary>
    public class TlsCertificateEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only certificates from this issuer. Null for every issuer. Query-string name: <c>issuer</c>
        /// (<c>Acme</c> or <c>Internal</c>, case-insensitive).
        /// </summary>
        public CertificateIssuerEnum? Issuer { get; set; } = null;

        /// <summary>
        /// Only certificates with this source. Null for every source. Query-string name: <c>source</c>
        /// (<c>Configured</c> or <c>OnDemand</c>, case-insensitive).
        /// </summary>
        public CertificateSourceEnum? Source { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public TlsCertificateEnumerationQuery()
        {
        }

        #endregion
    }
}
