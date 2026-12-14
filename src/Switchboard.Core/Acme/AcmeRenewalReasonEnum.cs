namespace Switchboard.Core.Acme
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Why the next certificate will be obtained when it is (7.4.0; <see cref="AcmeStatus.NextRenewalReason"/>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AcmeRenewalReasonEnum
    {
        /// <summary>
        /// No certificate has been issued yet (the placeholder is served): one is obtained at the next check.
        /// </summary>
        [EnumMember(Value = "NoCertificate")]
        NoCertificate,
        /// <summary>
        /// Renewal at <c>Acme.RenewBeforeDays</c> before expiry (or with a third of the lifetime left).
        /// </summary>
        [EnumMember(Value = "RenewBeforeDays")]
        RenewBeforeDays,
        /// <summary>
        /// Renewal at the time chosen in the window the ACME service suggested (ARI).
        /// </summary>
        [EnumMember(Value = "RenewalInfo")]
        RenewalInfo,
        /// <summary>
        /// The ACME service's renewal window is in the past: renew now. Services announce a revoked certificate (or one
        /// about to be revoked) this way.
        /// </summary>
        [EnumMember(Value = "RenewalInfoImmediate")]
        RenewalInfoImmediate,
        /// <summary>
        /// The certificate does not cover the host names wanted now: it is reissued at the next check.
        /// </summary>
        [EnumMember(Value = "HostNamesChanged")]
        HostNamesChanged
    }
}
