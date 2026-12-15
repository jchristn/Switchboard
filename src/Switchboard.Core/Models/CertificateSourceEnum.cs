namespace Switchboard.Core.Models
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Why a stored per-name certificate exists (7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum CertificateSourceEnum
    {
        /// <summary>
        /// A name in <c>Certificates.HostNames</c>. Never deleted to make room under <c>Certificates.MaxCertificates</c>.
        /// </summary>
        [EnumMember(Value = "Configured")]
        Configured,
        /// <summary>
        /// Obtained during a TLS handshake by on-demand TLS (<c>Certificates.OnDemand</c>).
        /// </summary>
        [EnumMember(Value = "OnDemand")]
        OnDemand
    }
}
