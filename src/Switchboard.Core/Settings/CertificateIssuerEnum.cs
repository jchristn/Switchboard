namespace Switchboard.Core.Settings
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Who issues a per-name certificate (7.4.0, <c>Certificates.Issuer</c> and <c>Certificates.IssuerRules</c>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum CertificateIssuerEnum
    {
        /// <summary>
        /// The ACME service in <c>Acme</c> (Let's Encrypt by default), with the challenge type configured there.
        /// Requires <c>Acme.Enable</c>. The default.
        /// </summary>
        [EnumMember(Value = "Acme")]
        Acme,
        /// <summary>
        /// Switchboard's internal certificate authority (<c>Certificates.InternalCa</c>): certificates for
        /// <c>localhost</c>, IP addresses, and internal names, trusted by clients that trust its root.
        /// </summary>
        [EnumMember(Value = "Internal")]
        Internal
    }
}
