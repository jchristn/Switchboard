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
    /// instance only, since instances are never stored.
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

                DrainTarget? target = await FindDrainTargetAsync(ctx).ConfigureAwait(false);
                if (target == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }

                DateTime? startedUtc = null;
                if (target.Config != null)
                {
                    // Persist first, so every instance sharing the database applies it on its next reload.
                    OriginServerConfig config = target.Config;
                    if (config.Draining != draining)
                    {
                        config.Draining = draining;
                        config.DrainStartedUtc = draining ? DateTime.UtcNow : null;
                        target.Config = await _Client.OriginServers.UpdateAsync(config, ctx.Token).ConfigureAwait(false);
                    }
                    startedUtc = target.Config.DrainStartedUtc;
                }

                if (target.Runtime != null && target.Runtime.ApplyDrain(draining, draining ? startedUtc : null))
                    ConfigurationReloadService.LogDrainChange(_Logging, _Header, target.Runtime, "management API");
                else if (target.Runtime == null)
                    _Logging.Info(_Header + "origin " + target.Identifier + (draining ? " is draining" : " drain ended") + " (management API); applied on the next configuration reload");

                await SendOk(ctx, BuildDrainStatus(target)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private OriginDrainStatus BuildDrainStatus(DrainTarget target)
        {
            if (target.Runtime != null)
            {
                List<OriginServer> origins = _SwitchboardSettings?.Origins != null ? _SwitchboardSettings.Origins.ToList() : new List<OriginServer>();
                List<ApiEndpoint> endpoints = _SwitchboardSettings?.Endpoints != null ? _SwitchboardSettings.Endpoints.ToList() : new List<ApiEndpoint>();
                return OriginDrainStatus.FromOrigin(target.Runtime, origins, endpoints, DateTime.UtcNow);
            }

            // Stored but not running here (for example a management service hosted without live settings).
            OriginServerConfig config = target.Config!;
            return new OriginDrainStatus
            {
                Identifier = config.Identifier,
                GUID = DeterministicGuid.FromString(config.Identifier),
                Draining = config.Draining,
                DrainedDirectly = config.Draining,
                DrainStartedUtc = config.Draining ? config.DrainStartedUtc : null
            };
        }

        // Resolve {guid} as a GUID or an identifier: a stored origin first, then a live instance expanded from DNS.
        private async Task<DrainTarget?> FindDrainTargetAsync(HttpContextBase ctx)
        {
            string? raw = ctx.Request.Url.Parameters["guid"];
            if (String.IsNullOrWhiteSpace(raw)) return null;
            string value = Uri.UnescapeDataString(raw);

            OriginServerConfig? config;
            Guid guid;
            bool isGuid = Guid.TryParse(value, out guid);
            if (isGuid) config = await _Client.OriginServers.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
            else config = await _Client.OriginServers.GetByIdentifierAsync(value, ctx.Token).ConfigureAwait(false);

            List<OriginServer> origins = _SwitchboardSettings?.Origins != null ? _SwitchboardSettings.Origins.ToList() : new List<OriginServer>();
            OriginServer? runtime = null;
            foreach (OriginServer origin in origins)
            {
                if (origin == null) continue;
                if (Matches(origin, config, isGuid, guid, value)) { runtime = origin; break; }
            }

            if (config != null) return new DrainTarget { Identifier = config.Identifier, Config = config, Runtime = runtime };
            if (runtime != null) return new DrainTarget { Identifier = runtime.Identifier, Runtime = runtime };

            foreach (OriginServer origin in origins)
            {
                if (origin == null) continue;
                foreach (OriginServer instance in origin.Instances)
                {
                    if (Matches(instance, null, isGuid, guid, value))
                        return new DrainTarget { Identifier = instance.Identifier, Runtime = instance };
                }
            }

            return null;
        }

        private static bool Matches(OriginServer origin, OriginServerConfig? config, bool isGuid, Guid guid, string value)
        {
            if (String.IsNullOrEmpty(origin.Identifier)) return false;
            if (config != null) return String.Equals(origin.Identifier, config.Identifier, StringComparison.Ordinal);
            if (isGuid) return DeterministicGuid.FromString(origin.Identifier) == guid;
            return String.Equals(origin.Identifier, value, StringComparison.Ordinal);
        }

        #endregion
    }
}
