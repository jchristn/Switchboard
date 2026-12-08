#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The sockets that carry proxied traffic: HTTP listeners (one web server each) and TCP listeners. The management API
    /// has a listener of its own, configured in the <c>Management</c> section. Listeners are read at startup; changes
    /// need a restart.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class ListenersSettings
    {
        #region Public-Members

        /// <summary>
        /// HTTP listeners. Endpoints with an empty <c>Listeners</c> list serve on every one of them. When endpoints are
        /// configured and this list is empty, startup fails (see <c>docs/V6_TO_V7_MIGRATION.md</c>). Default is empty.
        /// Null sets an empty list. Never null.
        /// </summary>
        public List<HttpListenerSettings> Http
        {
            get => _Http;
            set => _Http = value ?? new List<HttpListenerSettings>();
        }

        /// <summary>
        /// TCP listeners. Default is empty. Null sets an empty list. Never null.
        /// </summary>
        public List<TcpListenerSettings> Tcp
        {
            get => _Tcp;
            set => _Tcp = value ?? new List<TcpListenerSettings>();
        }

        /// <summary>
        /// Deprecated: use <c>Shutdown.DrainTimeoutMs</c>. Kept so settings files written during v7 development still
        /// work: when set and <c>Shutdown.DrainTimeoutMs</c> is not, it becomes the drain timeout at startup, with a
        /// warning (<c>SwitchboardSettings.ApplyLegacyShutdownTimeout</c>). Default is null (absent; not written).
        /// Minimum is 0, maximum is 300000 (5 minutes). Values are clamped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ShutdownTimeoutMs
        {
            get => _ShutdownTimeoutMs;
            set => _ShutdownTimeoutMs = value.HasValue ? Math.Clamp(value.Value, 0, 300000) : null;
        }

        #endregion

        #region Private-Members

        private List<HttpListenerSettings> _Http = new List<HttpListenerSettings>();
        private List<TcpListenerSettings> _Tcp = new List<TcpListenerSettings>();
        private int? _ShutdownTimeoutMs = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with no listeners.
        /// </summary>
        public ListenersSettings()
        {
        }

        #endregion
    }
}
