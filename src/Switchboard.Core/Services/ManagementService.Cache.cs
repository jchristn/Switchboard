#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Models;

    /// <summary>
    /// Management API for the response cache: statistics and purging.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// The response cache, for statistics and purging. Null when there is none; the cache routes then answer 404.
        /// </summary>
        public ResponseCacheService? ResponseCache { get; set; } = null;

        /// <summary>
        /// The most endpoint identifiers listed in the <c>endpoints</c> field of <c>GET /cache</c>; its
        /// <c>endpointCount</c> field is the full count.
        /// </summary>
        public const int MaxCacheEndpointsListed = 100;

        #endregion

        #region Private-Methods-CacheRoutes

        private void InitializeCacheRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/cache", GetCacheStatsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/cache/purge", PurgeCacheAsync);
        }

        private async Task GetCacheStatsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                ResponseCacheService? cache = ResponseCache;
                if (cache == null) { await SendNotFound(ctx, "The response cache is not available").ConfigureAwait(false); return; }

                // The endpoint list is capped (MaxCacheEndpointsListed); endpointCount is the full count.
                List<string> enabledEndpoints = new List<string>();
                int enabledCount = 0;
                foreach (ApiEndpoint e in GatewayEndpoints())
                {
                    if (e == null || !e.Cache.Enabled) continue;
                    enabledCount++;
                    if (enabledEndpoints.Count < MaxCacheEndpointsListed) enabledEndpoints.Add(e.Identifier);
                }

                await SendOk(ctx, new
                {
                    store = cache.Store.Name,
                    entries = cache.Store.EntryCount,
                    bytes = cache.Store.ByteCount,
                    hits = cache.Hits,
                    misses = cache.Misses,
                    revalidations = cache.Revalidations,
                    stale = cache.StaleServed,
                    bypasses = cache.Bypasses,
                    stores = cache.Stores,
                    endpointCount = enabledCount,
                    endpoints = enabledEndpoints
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task PurgeCacheAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot purge the cache").ConfigureAwait(false); return; }
                ResponseCacheService? cache = ResponseCache;
                if (cache == null) { await SendNotFound(ctx, "The response cache is not available").ConfigureAwait(false); return; }

                CachePurgeRequest request = new CachePurgeRequest();
                if (ctx.Request.ContentLength > 0 || !String.IsNullOrEmpty(ctx.Request.DataAsString))
                {
                    CachePurgeRequest? parsed = await ReadBody<CachePurgeRequest>(ctx).ConfigureAwait(false);
                    if (parsed == null) { await SendBadRequest(ctx, "Invalid purge request").ConfigureAwait(false); return; }
                    request = parsed;
                }

                if (!String.IsNullOrEmpty(request.Path) && !String.IsNullOrEmpty(request.Prefix))
                {
                    await SendBadRequest(ctx, "Give Path or Prefix, not both").ConfigureAwait(false);
                    return;
                }

                List<string> endpoints = new List<string>();
                if (!String.IsNullOrEmpty(request.EndpointIdentifier))
                {
                    if (!GatewayEndpoints().Exists(e => e != null && String.Equals(e.Identifier, request.EndpointIdentifier, StringComparison.Ordinal)))
                    {
                        await SendNotFound(ctx, "Endpoint not found").ConfigureAwait(false);
                        return;
                    }
                    endpoints.Add(request.EndpointIdentifier);
                }
                else
                {
                    foreach (ApiEndpoint e in GatewayEndpoints())
                    {
                        if (e != null) endpoints.Add(e.Identifier);
                    }
                }

                int deleted = 0;
                if (String.IsNullOrEmpty(request.EndpointIdentifier) && String.IsNullOrEmpty(request.Path) && String.IsNullOrEmpty(request.Prefix))
                {
                    deleted = await cache.PurgeAsync("", "purge", ctx.Token).ConfigureAwait(false);
                    CountPurged(null, deleted);
                }
                else
                {
                    foreach (string endpoint in endpoints)
                    {
                        string prefix;
                        if (!String.IsNullOrEmpty(request.Path)) prefix = HttpCacheRules.UrlPrefix(endpoint, request.Path);
                        else prefix = HttpCacheRules.PathPrefix(endpoint, request.Prefix);
                        int purged = await cache.PurgeAsync(prefix, "purge", ctx.Token).ConfigureAwait(false);
                        CountPurged(endpoint, purged);
                        deleted += purged;
                    }
                }

                _Logging.Info(_Header + "cache purge: endpoint " + (request.EndpointIdentifier ?? "(all)")
                    + (request.Path != null ? ", path " + request.Path : "")
                    + (request.Prefix != null ? ", prefix " + request.Prefix : "")
                    + ", " + deleted + " keys deleted");
                await SendOk(ctx, new { deletedKeys = deleted }).ConfigureAwait(false);
            }
            catch (ResponseCacheStoreException ex)
            {
                // Not purged (or only partly): say so, so nobody assumes the content is gone.
                _Logging.Warn(_Header + "cache purge failed after " + ex.DeletedBeforeFailure + " keys: " + ex.Message);
                Switchboard.Core.ApiErrorResponse error = new Switchboard.Core.ApiErrorResponse(ApiErrorEnum.ServiceUnavailable,
                    description: "The cache was not purged: " + ex.Message + " (" + ex.DeletedBeforeFailure + " keys deleted before the failure)");
                ctx.Response.StatusCode = error.StatusCode;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Send(JsonSerializer.Serialize(error, _JsonOptions)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // The CacheKeysPurged analytics counter of a purge: no listener; the endpoint, or none for a purge of everything.
        private void CountPurged(string? endpoint, int deleted)
        {
            if (deleted <= 0) return;
            AnalyticsRecorder?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheKeysPurged, null, endpoint, null, null), deleted);
        }

        private List<ApiEndpoint> GatewayEndpoints()
        {
            return _SwitchboardSettings?.Endpoints ?? new List<ApiEndpoint>();
        }

        #endregion
    }
}
