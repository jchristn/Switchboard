namespace SampleGateway
{
    using System;
    using Switchboard.Core;

    /// <summary>
    /// Creates one <see cref="ProjectSocketInterceptor"/> per intercepted WebSocket connection, registered in
    /// <see cref="SwitchboardCallbacks.WebSocketInterceptors"/> under <see cref="Key"/>. Thread safe.
    /// </summary>
    public sealed class ProjectSocketInterceptorFactory : IWebSocketInterceptorFactory
    {
        #region Public-Members

        /// <summary>
        /// The key the <c>tenant-api</c> endpoint names in <c>Hooks.WebSocketInterceptor</c>.
        /// </summary>
        public const string Key = "project-socket";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the interceptor for one connection, after the origin answered 101.
        /// </summary>
        /// <param name="context">The connection; its <c>State</c> is the tenant the decision hook resolved for the upgrade.</param>
        /// <returns>The interceptor.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the upgrade carries no tenant (the connection closes with 1011).</exception>
        // guide:begin interceptor-factory
        public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
        {
            Tenant tenant = context.State as Tenant
                ?? throw new InvalidOperationException("The upgrade reached the interceptor without a tenant.");
            return new ProjectSocketInterceptor(tenant);
        }
        // guide:end interceptor-factory

        #endregion
    }
}
