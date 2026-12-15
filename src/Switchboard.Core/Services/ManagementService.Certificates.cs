#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Certificates;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Management API for per-name certificates (7.4.0): status, the stored certificates (list, read, renew, delete), and
    /// the internal CA's root certificate. Reads need any valid credential; renew and delete need an administrator.
    /// Responses never carry private keys.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// The per-name certificate manager. Null when <c>Certificates</c> is not active; the status route then reports it
        /// inactive, the list routes still read the database, and renew, delete, and the root download answer 409.
        /// </summary>
        public CertificateManager? Certificates { get; set; } = null;

        /// <summary>
        /// True when the host supplies <c>SwitchboardHostOptions.OnDemandTlsAllowed</c>, which counts as an on-demand gate
        /// in <c>PUT /settings</c> validation (7.4.0).
        /// </summary>
        internal bool HostOnDemandGate { get; set; } = false;

        #endregion

        #region Private-Methods-CertificateRoutes

        private void InitializeCertificateRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tls", GetTlsStatusAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tls/root-ca", GetRootCaAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tls/certificates", GetTlsCertificatesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tls/certificates/enumerate", GetTlsCertificatesAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/tls/certificates/{name}", GetTlsCertificateAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/tls/certificates/{name}", DeleteTlsCertificateAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.POST, basePath + "/tls/certificates/{name}/renew", RenewTlsCertificateAsync);
        }

        private async Task GetTlsStatusAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                CertificateManager? manager = Certificates;
                if (manager != null)
                {
                    await SendOk(ctx, manager.Status()).ConfigureAwait(false);
                    return;
                }
                TlsStatus inactive = new TlsStatus();
                if (_SwitchboardSettings != null)
                {
                    inactive.ConfiguredHostNames = _SwitchboardSettings.Certificates.HostNames.Count;
                    inactive.OnDemand.Enabled = _SwitchboardSettings.Certificates.OnDemand.Enable;
                    inactive.InternalCa.Enabled = _SwitchboardSettings.Certificates.InternalCa.Enable;
                }
                await SendOk(ctx, inactive).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetRootCaAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                string? pem = Certificates?.RootCertificatePem();
                if (pem == null)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "The internal CA is not enabled: set Certificates.InternalCa.Enable and restart").ConfigureAwait(false);
                    return;
                }
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/x-pem-file";
                ctx.Response.Headers.Add("Content-Disposition", "attachment; filename=\"switchboard-root-ca.pem\"");
                ctx.Response.Headers.Add("Cache-Control", "no-store");
                await ctx.Response.Send(pem).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetTlsCertificatesAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<TlsCertificateEnumerationQuery, TlsCertificateRecord>(ctx, async (query, token) =>
            {
                EnumerationResult<TlsCertificateRecord> result = await _Client.TlsCertificates.EnumerateAsync(query, token).ConfigureAwait(false);
                if (result.Objects != null) foreach (TlsCertificateRecord record in result.Objects) FillRenewalDue(record);
                return result;
            }).ConfigureAwait(false);
        }

        private void FillRenewalDue(TlsCertificateRecord? record)
        {
            CertificateManager? manager = Certificates;
            if (record != null && manager != null) record.RenewalDueUtc = manager.RenewalDueFor(record);
        }

        private async Task GetTlsCertificateAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                string name = CertificateNameParameter(ctx);
                if (name.Length == 0) { await SendBadRequest(ctx, "Name the certificate: a host name, a wildcard name, or an IP address.").ConfigureAwait(false); return; }
                TlsCertificateRecord? record = await _Client.TlsCertificates.GetAsync(name, ctx.Token).ConfigureAwait(false);
                if (record == null) { await SendNotFound(ctx, "No certificate is stored for " + name).ConfigureAwait(false); return; }
                FillRenewalDue(record);
                await SendOk(ctx, record).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteTlsCertificateAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await RequireAdminAsync(ctx, "delete certificates").ConfigureAwait(false);
                if (principal == null) return;
                string name = CertificateNameParameter(ctx);
                if (name.Length == 0) { await SendBadRequest(ctx, "Name the certificate: a host name, a wildcard name, or an IP address.").ConfigureAwait(false); return; }
                CertificateManager? manager = Certificates;
                bool deleted = manager != null
                    ? await manager.DeleteAsync(name, ctx.Token).ConfigureAwait(false)
                    : await _Client.TlsCertificates.DeleteAsync(name, ctx.Token).ConfigureAwait(false);
                if (!deleted) { await SendNotFound(ctx, "No certificate is stored for " + name).ConfigureAwait(false); return; }
                _Logging.Info(_Header + "certificate for " + name + " deleted by " + principal.Describe);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task RenewTlsCertificateAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await RequireAdminAsync(ctx, "renew certificates").ConfigureAwait(false);
                if (principal == null) return;
                string name = CertificateNameParameter(ctx);
                if (name.Length == 0) { await SendBadRequest(ctx, "Name the certificate: a host name, a wildcard name, or an IP address.").ConfigureAwait(false); return; }
                CertificateManager? manager = Certificates;
                if (manager == null)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "Per-name certificates are not active: configure Certificates (HostNames, OnDemand, or InternalCa) and restart").ConfigureAwait(false);
                    return;
                }
                _Logging.Info(_Header + "renewal of the certificate for " + name + " requested by " + principal.Describe);
                TlsCertificateRecord? record;
                try
                {
                    record = await manager.RenewAsync(name, ctx.Token).ConfigureAwait(false);
                }
                catch (CertificateIssuanceException cie)
                {
                    await SendError(ctx, 502, ApiErrorEnum.BadGateway, cie.Message).ConfigureAwait(false);
                    return;
                }
                if (record == null) { await SendNotFound(ctx, "No certificate is stored for " + name).ConfigureAwait(false); return; }
                FillRenewalDue(record);
                await SendOk(ctx, record).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private static string CertificateNameParameter(HttpContextBase ctx)
        {
            string? raw = ctx.Request.Url.Parameters["name"];
            if (String.IsNullOrWhiteSpace(raw)) return "";
            try
            {
                raw = Uri.UnescapeDataString(raw);
            }
            catch (UriFormatException)
            {
                return "";
            }
            return CertificateNames.Normalize(raw);
        }

        #endregion
    }
}
