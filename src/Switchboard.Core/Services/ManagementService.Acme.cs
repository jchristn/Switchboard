#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using Switchboard.Core.Settings;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Acme;

    /// <summary>
    /// Management API for automatic TLS (ACME): status and renewing on demand.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// The ACME certificate service. Null when ACME is disabled; the status route then reports it disabled and the
        /// renew route answers 409.
        /// </summary>
        public AcmeCertificateService? Acme { get; set; } = null;

        /// <summary>
        /// True when the host supplies a DNS provider in code (<c>SwitchboardHostOptions.DnsProvider</c>), so
        /// <c>PUT /settings</c> does not require <c>Acme.Dns.Provider</c> for DNS-01 (7.4.0).
        /// </summary>
        internal bool HostDnsProvider { get; set; } = false;

        #endregion

        #region Private-Methods-AcmeSecrets

        // The DNS-01 provider secrets (7.4.0) are masked in GET /settings like the other secrets.
        private static void MaskAcmeDnsSecrets(AcmeSettings? acme)
        {
            if (acme == null) return;
            AcmeDnsSettings dns = acme.Dns;
            if (!String.IsNullOrEmpty(dns.Cloudflare.ApiToken)) dns.Cloudflare.ApiToken = MaskValue;
            if (!String.IsNullOrEmpty(dns.Route53.SecretAccessKey)) dns.Route53.SecretAccessKey = MaskValue;
            if (!String.IsNullOrEmpty(dns.Route53.SessionToken)) dns.Route53.SessionToken = MaskValue;
            if (!String.IsNullOrEmpty(dns.Rfc2136.TsigSecret)) dns.Rfc2136.TsigSecret = MaskValue;
            if (!String.IsNullOrEmpty(dns.Webhook.BearerToken)) dns.Webhook.BearerToken = MaskValue;
        }

        // A masked secret in a PUT /settings body keeps the stored value (before validation, so it validates the real one).
        private static void RestoreAcmeDnsSecrets(AcmeSettings incoming, AcmeSettings live)
        {
            AcmeDnsSettings i = incoming.Dns;
            AcmeDnsSettings l = live.Dns;
            if (String.Equals(i.Cloudflare.ApiToken, MaskValue, StringComparison.Ordinal)) i.Cloudflare.ApiToken = l.Cloudflare.ApiToken;
            if (String.Equals(i.Route53.SecretAccessKey, MaskValue, StringComparison.Ordinal)) i.Route53.SecretAccessKey = l.Route53.SecretAccessKey;
            if (String.Equals(i.Route53.SessionToken, MaskValue, StringComparison.Ordinal)) i.Route53.SessionToken = l.Route53.SessionToken;
            if (String.Equals(i.Rfc2136.TsigSecret, MaskValue, StringComparison.Ordinal)) i.Rfc2136.TsigSecret = l.Rfc2136.TsigSecret;
            if (String.Equals(i.Webhook.BearerToken, MaskValue, StringComparison.Ordinal)) i.Webhook.BearerToken = l.Webhook.BearerToken;
        }

        #endregion

        #region Private-Methods-AcmeRoutes

        private void InitializeAcmeRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/acme", GetAcmeStatusAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/acme/renew", RenewAcmeCertificateAsync);
        }

        private async Task GetAcmeStatusAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                AcmeCertificateService? acme = Acme;
                if (acme == null)
                {
                    await SendOk(ctx, new AcmeStatus
                    {
                        Enabled = false,
                        DirectoryUrl = _SwitchboardSettings?.Acme.DirectoryUrl,
                        RenewBeforeDays = _SwitchboardSettings?.Acme.RenewBeforeDays ?? 30,
                        ChallengeType = _SwitchboardSettings?.Acme.ChallengeType ?? AcmeChallengeTypeEnum.Http01,
                        UseRenewalInfo = _SwitchboardSettings?.Acme.UseRenewalInfo ?? false
                    }).ConfigureAwait(false);
                    return;
                }
                await SendOk(ctx, acme.Status()).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task RenewAcmeCertificateAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot renew the certificate").ConfigureAwait(false); return; }
                AcmeCertificateService? acme = Acme;
                if (acme == null)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "Automatic TLS is not enabled: set Acme.Enable and restart").ConfigureAwait(false);
                    return;
                }

                _Logging.Info(_Header + "certificate renewal requested through the management API");
                AcmeStatus status = await acme.RenewNowAsync(ctx.Token).ConfigureAwait(false);
                if (status.LastError != null)
                {
                    await SendError(ctx, 502, ApiErrorEnum.BadGateway, "The certificate was not renewed: " + status.LastError).ConfigureAwait(false);
                    return;
                }
                await SendOk(ctx, status).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion
    }
}
