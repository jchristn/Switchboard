#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Builds the DNS provider <c>Acme.Dns.Provider</c> names.
    /// </summary>
    internal static class DnsProviderFactory
    {
        #region Public-Methods

        /// <summary>
        /// Build the configured provider.
        /// </summary>
        /// <param name="settings">DNS-01 settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>The provider, or null for <see cref="AcmeDnsProviderEnum.None"/>.</returns>
        /// <exception cref="DnsProviderException">Thrown when the provider's settings are incomplete.</exception>
        public static IDnsProvider? Create(AcmeDnsSettings settings, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return settings.Provider switch
            {
                AcmeDnsProviderEnum.Cloudflare => new CloudflareDnsProvider(settings.Cloudflare, settings.RecordTtlSeconds, settings.RequestTimeoutMs, logging),
                AcmeDnsProviderEnum.Route53 => new Route53DnsProvider(settings.Route53, settings.RecordTtlSeconds, settings.RequestTimeoutMs, settings.PropagationTimeoutSeconds, logging),
                AcmeDnsProviderEnum.Rfc2136 => new Rfc2136DnsProvider(settings.Rfc2136, settings.RecordTtlSeconds, settings.RequestTimeoutMs, logging),
                AcmeDnsProviderEnum.Webhook => new WebhookDnsProvider(settings.Webhook, settings.RequestTimeoutMs, logging),
                _ => null
            };
        }

        #endregion
    }
}
