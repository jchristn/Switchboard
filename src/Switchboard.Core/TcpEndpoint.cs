#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.Json.Serialization;
    using System.Threading;
    using Switchboard.Core.Policies;

    /// <summary>
    /// A TCP endpoint: where the connections accepted on one TCP listener (<c>Listeners.Tcp[].Id</c>) are relayed. At
    /// most one TCP endpoint serves a listener. Each accepted connection is relayed byte for byte to one origin of type
    /// <c>Tcp</c>, chosen once when the connection opens. Read from the settings file (<c>TcpEndpoints</c>) or the
    /// database (<c>tcp_endpoints</c>); see <see cref="Models.TcpEndpointConfig"/> for the stored form.
    /// </summary>
    /// <remarks>Treat as read-only once the daemon serves it; the round-robin cursor is thread-safe.</remarks>
    public class TcpEndpoint
    {
        #region Public-Members

        /// <summary>
        /// Most origins one TCP endpoint may name. Value is 64.
        /// </summary>
        public const int MaxOriginServers = 64;

        /// <summary>
        /// Unique identifier. Required. Leading and trailing white space is removed; null sets an empty string.
        /// </summary>
        public string Identifier
        {
            get => _Identifier;
            set => _Identifier = value?.Trim() ?? "";
        }

        /// <summary>
        /// Display name. Default is null.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Identifier of the TCP listener (<c>Listeners.Tcp[].Id</c>) whose connections this endpoint relays.
        /// Required. A listener this instance does not run leaves the endpoint inactive here. Default is null.
        /// </summary>
        public string? Listener
        {
            get => _Listener;
            set => _Listener = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Identifiers of the origins (of type <c>Tcp</c>) connections are relayed to. At most
        /// <see cref="MaxOriginServers"/> (64) entries. Default is empty. Null sets an empty list. Never null.
        /// </summary>
        public List<string> OriginServers
        {
            get => _OriginServers;
            set => _OriginServers = value ?? new List<string>();
        }

        /// <summary>
        /// How an origin is chosen for each new connection: <c>RoundRobin</c> (default), <c>Random</c>, or
        /// <c>LeastConnections</c> (fewest open TCP connections), and since 7.4.0 <c>FirstAvailable</c> (the first available origin in list
        /// order) or <c>Hash</c> (weighted rendezvous hashing of the client address). Other modes are rejected by validation.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public LoadBalancingMode LoadBalancing { get; set; } = LoadBalancingMode.RoundRobin;

        /// <summary>
        /// Milliseconds to wait for the connection to one origin before trying the next. Default is 5000. Minimum is
        /// 100, maximum is 300000. Values are clamped.
        /// </summary>
        public int ConnectTimeoutMs
        {
            get => _ConnectTimeoutMs;
            set => _ConnectTimeoutMs = Math.Clamp(value, 100, 300000);
        }

        /// <summary>
        /// Close a connection after this many milliseconds without a byte in either direction. Default is 0, which
        /// means never (pub/sub subscribers and blocking commands can be idle for a long time). Minimum is 0, maximum
        /// is 86400000 (24 hours). Values are clamped.
        /// </summary>
        public int IdleTimeoutMs
        {
            get => _IdleTimeoutMs;
            set => _IdleTimeoutMs = Math.Clamp(value, 0, 86400000);
        }

        /// <summary>
        /// Close a connection this many milliseconds after it opened, whatever it is doing. Default is 0, which means
        /// no limit. Minimum is 0, maximum is 604800000 (7 days). Values are clamped.
        /// </summary>
        public long MaxConnectionLifetimeMs
        {
            get => _MaxConnectionLifetimeMs;
            set => _MaxConnectionLifetimeMs = Math.Clamp(value, 0L, 604800000L);
        }

        /// <summary>
        /// When this endpoint is deleted, the daemon stops, or the origin of a connection starts draining, open
        /// connections are left to finish for this many milliseconds and then closed. Default is 30000. Minimum is 0
        /// (close at once), maximum is 3600000 (1 hour). Values are clamped.
        /// </summary>
        public int DrainTimeoutMs
        {
            get => _DrainTimeoutMs;
            set => _DrainTimeoutMs = Math.Clamp(value, 0, 3600000);
        }

        /// <summary>
        /// Client address filter, checked when a connection is accepted and before an origin is chosen. A rejected
        /// connection is closed at once. The client address is the socket's peer address (forwarding headers do not
        /// exist at this layer). Default is disabled. Null sets the default. Never null.
        /// </summary>
        public IpFilterPolicy IpFilter
        {
            get => _IpFilter;
            set => _IpFilter = value ?? new IpFilterPolicy();
        }

        /// <summary>
        /// What is sent to the origin before the first relayed byte. Default is <see cref="TcpProxyProtocolEnum.None"/>.
        /// </summary>
        public TcpProxyProtocolEnum ProxyProtocol { get; set; } = TcpProxyProtocolEnum.None;

        /// <summary>
        /// Volume controls for this endpoint's TCP session history records and connection log lines (the open and
        /// close lines written at Info), the same policy that governs request history on HTTP endpoints: <c>Enabled</c>
        /// false writes no record and neither line, <c>SampleRate</c> keeps that fraction of connections (decided once
        /// per connection, so a connection gets its record and both lines or none of them), and
        /// <c>AlwaysRecordErrors</c> keeps the record and the close line of a connection whose outcome is not
        /// <see cref="Models.Analytics.TcpOutcomeEnum.Clean"/> even when the connection was sampled out. This does not change metrics,
        /// spans, or the rejection and failure lines. Default is null: inherit the listener's <c>History</c>
        /// (<c>Listeners.Tcp[].History</c>), else record and log every connection (see
        /// <see cref="HistoryPolicyResolver"/>).
        /// </summary>
        public HistoryPolicy? History { get; set; } = null;

        /// <summary>
        /// Key of the TCP session handler that serves this endpoint's connections instead of the byte relay (v7.1, E8),
        /// or null to relay bytes. The embedding application registers a factory under the key in
        /// <c>SwitchboardCallbacks.TcpSessionHandlers</c>; configuration only names it. A key with no registered
        /// factory closes each connection at accept (close reason <c>HandlerError</c>) and is reported by
        /// <c>/config/validate</c> as <c>HookHandlerNotRegistered</c>. Follows <see cref="Policies.HookKeyRules"/>, as
        /// HTTP hook keys do: 1 to <see cref="MaxHandlerLength"/> (64) characters of letters, digits, <c>_</c>, <c>-</c>,
        /// <c>.</c>, and <c>:</c>. Leading and trailing white space is removed; null, empty, or white space sets null.
        /// Default is null.
        /// </summary>
        public string? Handler
        {
            get => _Handler;
            set => _Handler = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Longest <see cref="Handler"/> key, in characters. Value is 64.
        /// </summary>
        public const int MaxHandlerLength = Policies.HookKeyRules.MaxLength;

        #endregion

        #region Private-Members

        private string _Identifier = "";
        private string? _Listener = null;
        private List<string> _OriginServers = new List<string>();
        private int _ConnectTimeoutMs = 5000;
        private int _IdleTimeoutMs = 0;
        private long _MaxConnectionLifetimeMs = 0;
        private int _DrainTimeoutMs = 30000;
        private IpFilterPolicy _IpFilter = new IpFilterPolicy();
        private string? _Handler = null;
        private int _RoundRobinCursor = -1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public TcpEndpoint()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A copy of the configuration fields (not the round-robin cursor). The origin list and the IP filter are
        /// copied, not shared.
        /// </summary>
        /// <returns>Copy. Never null.</returns>
        public TcpEndpoint Clone()
        {
            return new TcpEndpoint
            {
                Identifier = Identifier,
                Name = Name,
                Listener = Listener,
                OriginServers = new List<string>(OriginServers),
                LoadBalancing = LoadBalancing,
                ConnectTimeoutMs = ConnectTimeoutMs,
                IdleTimeoutMs = IdleTimeoutMs,
                MaxConnectionLifetimeMs = MaxConnectionLifetimeMs,
                DrainTimeoutMs = DrainTimeoutMs,
                IpFilter = CloneFilter(IpFilter),
                ProxyProtocol = ProxyProtocol,
                History = CloneHistory(History),
                Handler = Handler
            };
        }

        /// <summary>
        /// A string that changes whenever a configuration field changes, used to detect edits on reload.
        /// </summary>
        /// <returns>Signature. Never null.</returns>
        public string Signature()
        {
            return Identifier + "|" + Name + "|" + Listener + "|" + String.Join(",", OriginServers) + "|" + LoadBalancing + "|"
                + ConnectTimeoutMs + "|" + IdleTimeoutMs + "|" + MaxConnectionLifetimeMs + "|" + DrainTimeoutMs + "|"
                + IpFilter.Enabled + "|" + IpFilter.Mode + "|" + String.Join(",", IpFilter.Cidrs) + "|" + ProxyProtocol + "|"
                + (History == null ? "inherit" : History.Enabled + "," + History.SampleRate.ToString("R", CultureInfo.InvariantCulture) + "," + History.AlwaysRecordErrors)
                + "|" + Handler;
        }

        /// <summary>
        /// A deep copy of an IP filter.
        /// </summary>
        /// <param name="filter">Filter; null gives a new default filter.</param>
        /// <returns>Copy. Never null.</returns>
        public static IpFilterPolicy CloneFilter(IpFilterPolicy? filter)
        {
            if (filter == null) return new IpFilterPolicy();
            return new IpFilterPolicy
            {
                Enabled = filter.Enabled,
                Mode = filter.Mode,
                Cidrs = filter.Cidrs.Where(c => c != null).ToList()
            };
        }

        /// <summary>
        /// A copy of a connection log policy.
        /// </summary>
        /// <param name="policy">Policy; null gives null (inherit).</param>
        /// <returns>Copy, or null.</returns>
        public static HistoryPolicy? CloneHistory(HistoryPolicy? policy)
        {
            if (policy == null) return null;
            return new HistoryPolicy
            {
                Enabled = policy.Enabled,
                SampleRate = policy.SampleRate,
                AlwaysRecordErrors = policy.AlwaysRecordErrors
            };
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Advance the round-robin cursor and return its new value (non-negative). Thread-safe.
        /// </summary>
        /// <returns>Cursor value.</returns>
        internal int NextRoundRobin()
        {
            return Interlocked.Increment(ref _RoundRobinCursor) & Int32.MaxValue;
        }

        #endregion
    }
}
