#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// DNS-01 challenges (7.4.0), used when <see cref="AcmeSettings.ChallengeType"/> is
    /// <see cref="AcmeChallengeTypeEnum.Dns01"/>: the provider that publishes <c>_acme-challenge</c> TXT records, and how
    /// Switchboard waits for them to be visible before it asks the ACME service to validate.
    /// </summary>
    public class AcmeDnsSettings
    {
        #region Public-Members

        /// <summary>
        /// The DNS provider. Default is <see cref="AcmeDnsProviderEnum.None"/>, which needs a provider supplied in code
        /// (<c>SwitchboardHostOptions.DnsProvider</c>) for DNS-01.
        /// </summary>
        public AcmeDnsProviderEnum Provider { get; set; } = AcmeDnsProviderEnum.None;

        /// <summary>
        /// Cloudflare settings, used with <see cref="AcmeDnsProviderEnum.Cloudflare"/>. Never null.
        /// </summary>
        public AcmeCloudflareSettings Cloudflare
        {
            get => _Cloudflare;
            set => _Cloudflare = value ?? new AcmeCloudflareSettings();
        }

        /// <summary>
        /// Route 53 settings, used with <see cref="AcmeDnsProviderEnum.Route53"/>. Never null.
        /// </summary>
        public AcmeRoute53Settings Route53
        {
            get => _Route53;
            set => _Route53 = value ?? new AcmeRoute53Settings();
        }

        /// <summary>
        /// RFC 2136 settings, used with <see cref="AcmeDnsProviderEnum.Rfc2136"/>. Never null.
        /// </summary>
        public AcmeRfc2136Settings Rfc2136
        {
            get => _Rfc2136;
            set => _Rfc2136 = value ?? new AcmeRfc2136Settings();
        }

        /// <summary>
        /// Webhook settings, used with <see cref="AcmeDnsProviderEnum.Webhook"/>. Never null.
        /// </summary>
        public AcmeWebhookSettings Webhook
        {
            get => _Webhook;
            set => _Webhook = value ?? new AcmeWebhookSettings();
        }

        /// <summary>
        /// TTL of the challenge records, in seconds. Default is 60. Minimum is 1. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int RecordTtlSeconds
        {
            get => _RecordTtlSeconds;
            set => _RecordTtlSeconds = Math.Clamp(value, 1, 86400);
        }

        /// <summary>
        /// Longest wait for the records to be visible on every name server checked, in seconds. When it passes, the ACME
        /// service is asked to validate anyway (and a warning is logged). Default is 120. Minimum is 0 (do not wait).
        /// Maximum is 3,600. Values are clamped. A DNS-01 order may take this much longer than
        /// <see cref="AcmeSettings.OrderTimeoutSeconds"/>.
        /// </summary>
        public int PropagationTimeoutSeconds
        {
            get => _PropagationTimeoutSeconds;
            set => _PropagationTimeoutSeconds = Math.Clamp(value, 0, 3600);
        }

        /// <summary>
        /// How often the name servers are asked again while waiting, in seconds. Default is 5. Minimum is 1. Maximum is
        /// 300. Values are clamped.
        /// </summary>
        public int PropagationPollSeconds
        {
            get => _PropagationPollSeconds;
            set => _PropagationPollSeconds = Math.Clamp(value, 1, 300);
        }

        /// <summary>
        /// Skip the propagation check and ask the ACME service to validate as soon as the provider accepted the records.
        /// Default is false.
        /// </summary>
        public bool SkipPropagationCheck { get; set; } = false;

        /// <summary>
        /// Name servers to check the records on, as <c>host</c> or <c>host:port</c> (port 53 by default; IPv6 in
        /// brackets). Each is asked with recursion desired, and every one must answer with the values. Empty (the
        /// default): the zone's authoritative name servers are found through the system's resolvers and asked directly.
        /// At most 10 entries. Never null.
        /// </summary>
        public List<string> Resolvers
        {
            get => _Resolvers;
            set => _Resolvers = value ?? new List<string>();
        }

        /// <summary>
        /// Follow a CNAME at <c>_acme-challenge.{name}</c> and publish the TXT record at its target, so the challenge
        /// can be delegated to another zone (for example one the provider's credentials are limited to). Default is true.
        /// </summary>
        public bool FollowCname { get; set; } = true;

        /// <summary>
        /// Timeout for each request to the DNS provider's API, and for each DNS query, in milliseconds. Default is
        /// 15,000. Minimum is 1,000. Maximum is 120,000. Values are clamped.
        /// </summary>
        public int RequestTimeoutMs
        {
            get => _RequestTimeoutMs;
            set => _RequestTimeoutMs = Math.Clamp(value, 1000, 120000);
        }

        /// <summary>
        /// The most entries <see cref="Resolvers"/> holds.
        /// </summary>
        public const int MaxResolvers = 10;

        #endregion

        #region Private-Members

        private AcmeCloudflareSettings _Cloudflare = new AcmeCloudflareSettings();
        private AcmeRoute53Settings _Route53 = new AcmeRoute53Settings();
        private AcmeRfc2136Settings _Rfc2136 = new AcmeRfc2136Settings();
        private AcmeWebhookSettings _Webhook = new AcmeWebhookSettings();
        private int _RecordTtlSeconds = 60;
        private int _PropagationTimeoutSeconds = 120;
        private int _PropagationPollSeconds = 5;
        private List<string> _Resolvers = new List<string>();
        private int _RequestTimeoutMs = 15000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeDnsSettings()
        {
        }

        #endregion
    }
}
