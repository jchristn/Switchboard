namespace Switchboard.Core.Settings
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The DNS provider that publishes ACME DNS-01 challenge records (7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AcmeDnsProviderEnum
    {
        /// <summary>
        /// None configured. DNS-01 then needs a provider supplied in code (<c>SwitchboardHostOptions.DnsProvider</c>).
        /// The default.
        /// </summary>
        [EnumMember(Value = "None")]
        None,
        /// <summary>
        /// Cloudflare DNS, through its API with an API token (<c>Acme.Dns.Cloudflare</c>).
        /// </summary>
        [EnumMember(Value = "Cloudflare")]
        Cloudflare,
        /// <summary>
        /// Amazon Route 53, through its API with an access key (<c>Acme.Dns.Route53</c>).
        /// </summary>
        [EnumMember(Value = "Route53")]
        Route53,
        /// <summary>
        /// RFC 2136 dynamic DNS update, optionally signed with TSIG (<c>Acme.Dns.Rfc2136</c>): BIND, Knot, PowerDNS,
        /// Windows DNS, and other servers that accept updates.
        /// </summary>
        [EnumMember(Value = "Rfc2136")]
        Rfc2136,
        /// <summary>
        /// An HTTP service of your own that changes the records (<c>Acme.Dns.Webhook</c>): Switchboard POSTs the record
        /// name and value to <c>{Url}/present</c> and <c>{Url}/cleanup</c>.
        /// </summary>
        [EnumMember(Value = "Webhook")]
        Webhook
    }
}
