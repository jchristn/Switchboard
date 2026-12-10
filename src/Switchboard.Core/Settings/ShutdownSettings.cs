#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Graceful shutdown. On <c>SIGTERM</c> (or <c>SwitchboardDaemon.StopAsync</c>) the instance reports not ready on
    /// the readiness path (<c>/_sb/ready</c>), keeps serving for <see cref="ReadinessGraceMs"/> so load balancers take it
    /// out of rotation, stops accepting on every listener, and then waits up to <see cref="DrainTimeoutMs"/> for HTTP
    /// requests and TCP connections in flight to finish. Read when the shutdown starts.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class ShutdownSettings
    {
        #region Public-Members

        /// <summary>
        /// How long the instance keeps serving after it starts reporting not ready, before it stops accepting
        /// connections. Set it to at least the load balancer's readiness check interval times its failure threshold.
        /// Default is 0 (stop accepting at once). Minimum is 0, maximum is 300000 (5 minutes). Values are clamped.
        /// Not applied by <c>SwitchboardDaemon.Dispose</c>, which stops at once.
        /// </summary>
        public int ReadinessGraceMs
        {
            get => _ReadinessGraceMs;
            set => _ReadinessGraceMs = Math.Clamp(value, 0, 300000);
        }

        /// <summary>
        /// How long shutdown waits, after every listener has stopped accepting connections, for HTTP requests and TCP
        /// connections in flight to finish before the listeners are closed. Default is 10000 (10 seconds). Minimum is 0
        /// (do not wait), maximum is 3600000 (1 hour). Values are clamped. Replaces <c>Listeners.ShutdownTimeoutMs</c>,
        /// which is still read when this value is not set.
        /// </summary>
        public int DrainTimeoutMs
        {
            get => _DrainTimeoutMs;
            set
            {
                _DrainTimeoutMs = Math.Clamp(value, 0, 3600000);
                _DrainTimeoutMsSpecified = true;
            }
        }

        /// <summary>
        /// True to close open WebSockets with 1001 when <see cref="DrainTimeoutMs"/> ends (7.2.0), instead of leaving them
        /// to the end of the process (without it, a byte-relayed tunnel outlives <c>SwitchboardDaemon.StopAsync</c> and ends
        /// only when the daemon is disposed or the process exits): intercepted connections (endpoints with a <c>Hooks.WebSocketInterceptor</c>, which
        /// are already told 1001 when the shutdown starts) are sent a close frame again and aborted if they do not finish,
        /// and byte-relayed tunnels are closed on both sides, then shutdown waits up to
        /// <see cref="WebSocketCloseGraceMs"/> for them to end. Default false (7.1.0 behavior).
        /// </summary>
        public bool CloseWebSocketsAtDrainTimeout { get; set; } = false;

        /// <summary>
        /// How long shutdown waits for the WebSockets <see cref="CloseWebSocketsAtDrainTimeout"/> closed to end, in
        /// milliseconds.
        /// </summary>
        public const int WebSocketCloseGraceMs = 2000;

        /// <summary>
        /// True when <see cref="DrainTimeoutMs"/> was set (for example by the settings file) rather than left at its
        /// default. Used to decide whether the deprecated <c>Listeners.ShutdownTimeoutMs</c> supplies the value. Not
        /// serialized.
        /// </summary>
        [JsonIgnore]
        public bool DrainTimeoutMsSpecified
        {
            get => _DrainTimeoutMsSpecified;
        }

        #endregion

        #region Private-Members

        private int _ReadinessGraceMs = 0;
        private int _DrainTimeoutMs = 10000;
        private bool _DrainTimeoutMsSpecified = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public ShutdownSettings()
        {
        }

        #endregion
    }
}
