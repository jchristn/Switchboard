namespace SampleGateway
{
    using System;
    using System.Net.WebSockets;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// Intercepts one tenant's WebSocket connection. Clients send <c>{"project":"images", ...}</c>; the origin speaks
    /// <c>{"projectId":"p-7f3a91", ...}</c>. The interceptor renames the field and maps its value both ways, answers
    /// a message about another tenant's project itself, and drops binary messages from the client. The two methods
    /// may run at the same time (one per direction); the class keeps no mutable state.
    /// </summary>
    public sealed class ProjectSocketInterceptor : IWebSocketInterceptor
    {
        #region Private-Members

        private readonly Tenant _Tenant;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenant">The tenant that opened the connection.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="tenant"/> is null.</exception>
        public ProjectSocketInterceptor(Tenant tenant)
        {
            _Tenant = tenant ?? throw new ArgumentNullException(nameof(tenant));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A message from the client: rename <c>project</c> to <c>projectId</c> with the internal name.
        /// </summary>
        /// <param name="message">One complete message; its payload is only valid during the call.</param>
        /// <param name="token">Cancellation token, linked to <see cref="SwitchboardCallbacks.HookTimeoutMs"/>.</param>
        /// <returns>The verdict.</returns>
        // guide:begin interceptor-client
        public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            if (message.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Drop());

            JsonObject? obj = JsonNames.TryParse(message.GetText()) as JsonObject;
            if (obj == null || !JsonNames.RenameProperty(obj, "project", "projectId", _Tenant.ToInternal))
                return Task.FromResult(WebSocketVerdict.Reply("{\"error\":\"unknown project\"}"));   // answered here; the origin never sees it

            return Task.FromResult(WebSocketVerdict.Forward(obj.ToJsonString()));
        }
        // guide:end interceptor-client

        /// <summary>
        /// A message from the origin: rename <c>projectId</c> back to <c>project</c> with the public name.
        /// </summary>
        /// <param name="message">One complete message; its payload is only valid during the call.</param>
        /// <param name="token">Cancellation token, linked to <see cref="SwitchboardCallbacks.HookTimeoutMs"/>.</param>
        /// <returns>The verdict.</returns>
        // guide:begin interceptor-origin
        public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            if (message.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Forward());

            JsonObject? obj = JsonNames.TryParse(message.GetText()) as JsonObject;
            if (obj == null || !JsonNames.RenameProperty(obj, "projectId", "project", _Tenant.ToPublic))
                return Task.FromResult(WebSocketVerdict.Drop());   // never pass on a message that names an internal project

            return Task.FromResult(WebSocketVerdict.Forward(obj.ToJsonString()));
        }
        // guide:end interceptor-origin

        #endregion
    }
}
