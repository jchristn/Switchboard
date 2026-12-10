#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Models;

    /// <summary>
    /// Management API: origin draining (O3). <c>POST /origins/{id}/drain</c> and <c>/undrain</c> are admin-only;
    /// <c>GET /origins/{id}/drain</c> is readable by any authenticated caller. <c>{id}</c> is the origin's GUID or
    /// its identifier; an instance expanded from DNS (<c>origin@address</c>) can be drained too, on this Switchboard
    /// instance only, since instances are never stored. Since 7.2.0 the drain route takes an optional
    /// <see cref="OriginDrainOptions"/> body (a deadline, and whether WebSockets close at it); no body is the 7.1.0 drain.
    /// The work is done by <see cref="SwitchboardOrigins"/> (7.1.0), which
    /// embedding hosts call in process, so the two cannot diverge.
    /// </summary>
    public partial class ManagementService
    {
        #region Private-Methods-Drain

        private void InitializeDrainRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/origins/{guid}/drain", GetOriginDrainAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.POST, basePath + "/origins/{guid}/drain", DrainOriginAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.POST, basePath + "/origins/{guid}/undrain", UndrainOriginAsync);
        }

        private async Task GetOriginDrainAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                DrainTarget? target = await FindDrainTargetAsync(ctx).ConfigureAwait(false);
                if (target == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }

                await SendOk(ctx, BuildDrainStatus(target)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private Task DrainOriginAsync(HttpContextBase ctx)
        {
            return SetDrainAsync(ctx, true);
        }

        private Task UndrainOriginAsync(HttpContextBase ctx)
        {
            return SetDrainAsync(ctx, false);
        }

        private async Task SetDrainAsync(HttpContextBase ctx, bool draining)
        {
            try
            {
                if (await RequireAdminAsync(ctx, draining ? "drain origins" : "undrain origins").ConfigureAwait(false) == null) return;

                // 7.2.0: a drain may carry OriginDrainOptions as its body; no body is the 7.1.0 drain.
                OriginDrainOptions? options = null;
                if (draining && (ctx.Request.ContentLength > 0 || !String.IsNullOrWhiteSpace(ctx.Request.DataAsString)))
                {
                    options = await ReadBody<OriginDrainOptions>(ctx).ConfigureAwait(false);
                    if (options == null) { await SendBadRequest(ctx, "Invalid drain options").ConfigureAwait(false); return; }
                    string? problem = SwitchboardOrigins.OptionsProblem(options);
                    if (problem != null) { await SendBadRequest(ctx, problem).ConfigureAwait(false); return; }
                }

                DrainTarget? target = await FindDrainTargetAsync(ctx).ConfigureAwait(false);
                if (target == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }

                OriginDrainStatus status = await Origins.SetDrainAsync(target, draining, "management API", ctx.Token, options).ConfigureAwait(false);
                await SendOk(ctx, status).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private OriginDrainStatus BuildDrainStatus(DrainTarget target)
        {
            return Origins.Describe(target);
        }

        // Resolve {guid} as a GUID or an identifier (SwitchboardOrigins.FindTargetAsync, shared with the in-process API).
        private async Task<DrainTarget?> FindDrainTargetAsync(HttpContextBase ctx)
        {
            string? raw = ctx.Request.Url.Parameters["guid"];
            if (String.IsNullOrWhiteSpace(raw)) return null;
            string value = Uri.UnescapeDataString(raw);
            return await Origins.FindTargetAsync(value, ctx.Token).ConfigureAwait(false);
        }

        #endregion
    }
}
