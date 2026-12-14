namespace Switchboard.Core.Settings
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How Switchboard proves control of host names to the ACME service (7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AcmeChallengeTypeEnum
    {
        /// <summary>
        /// HTTP-01: the ACME service fetches a token over plain HTTP on port 80. Exact host names only. The default.
        /// </summary>
        [EnumMember(Value = "Http01")]
        Http01,
        /// <summary>
        /// DNS-01: a TXT record at <c>_acme-challenge.{name}</c> is published through a DNS provider
        /// (<c>Acme.Dns</c>). Allows wildcard names (<c>*.example.com</c>) and hosts not reachable on port 80.
        /// </summary>
        [EnumMember(Value = "Dns01")]
        Dns01
    }
}
