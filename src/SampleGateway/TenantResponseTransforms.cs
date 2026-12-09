namespace SampleGateway
{
    using System;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// The sample's response transforms, registered in <see cref="SwitchboardCallbacks.ResponseTransforms"/> and
    /// <see cref="SwitchboardCallbacks.EventTransforms"/> under <see cref="TenantGate.HandlerKey"/>: every internal project name in a JSON body or in the JSON
    /// data of a server-sent event goes back to the tenant's public name, and <c>ping</c> events are dropped. Thread
    /// safe (no state).
    /// </summary>
    public static class TenantResponseTransforms
    {
        #region Public-Methods

        /// <summary>
        /// Map internal project names back to public names in a buffered JSON response.
        /// </summary>
        /// <param name="ctx">The origin's response, changed in place.</param>
        /// <param name="token">Cancellation token, linked to <see cref="SwitchboardCallbacks.HookTimeoutMs"/>.</param>
        /// <returns>A completed task.</returns>
        // guide:begin transform-response
        public static Task TransformResponseAsync(GatewayResponseContext ctx, CancellationToken token)
        {
            if (ctx.State is not Tenant tenant || ctx.Mode != GatewayResponseModeEnum.Buffered) return Task.CompletedTask;
            if (ctx.ContentType == null || !ctx.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;

            JsonNode? body = JsonNames.TryParse(ctx.GetBodyText());
            if (body != null && JsonNames.RenameValues(body, tenant.ToPublic) > 0)
            {
                ctx.ReplaceBodyText(body.ToJsonString());
                ctx.Headers.Remove("ETag");   // the origin's ETag described the old body
            }
            return Task.CompletedTask;
        }
        // guide:end transform-response

        /// <summary>
        /// Drop <c>ping</c> events and map internal project names back in the JSON data of every other event.
        /// </summary>
        /// <param name="ctx">One complete event, changed in place.</param>
        /// <param name="token">Cancellation token, linked to <see cref="SwitchboardCallbacks.HookTimeoutMs"/>.</param>
        /// <returns>A completed task.</returns>
        // guide:begin transform-event
        public static Task TransformEventAsync(GatewayEventStreamContext ctx, CancellationToken token)
        {
            if (ctx.Event.EventType == "ping")
            {
                ctx.Drop();
                return Task.CompletedTask;
            }

            if (ctx.State is Tenant tenant)
            {
                JsonNode? data = JsonNames.TryParse(ctx.Event.Data);
                if (data != null && JsonNames.RenameValues(data, tenant.ToPublic) > 0) ctx.Event.Data = data.ToJsonString();
            }
            return Task.CompletedTask;
        }
        // guide:end transform-event

        #endregion
    }
}
