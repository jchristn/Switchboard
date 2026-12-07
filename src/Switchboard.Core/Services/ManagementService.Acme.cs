#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading.Tasks;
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
                        RenewBeforeDays = _SwitchboardSettings?.Acme.RenewBeforeDays ?? 30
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
