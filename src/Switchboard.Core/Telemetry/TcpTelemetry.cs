#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Instruments for the TCP proxy. Uses the process-wide <see cref="SwitchboardTelemetry.Meter"/> and
    /// <see cref="SwitchboardTelemetry.ActivitySource"/>. Labels are the listener, endpoint, and origin identifiers
    /// (<c>none</c> when there is none), bounded outcome and reason values, and the origin's own labels on
    /// origin-scoped instruments. Client addresses and connection IDs go on spans only, never on metric labels.
    /// Recording is best-effort and never throws. Thread-safe.
    /// </summary>
    public static class TcpTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Label value used when there is no endpoint or no origin.
        /// </summary>
        public const string None = "none";

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_tcp_connections_total</c>. Each accepted connection is
        /// counted exactly once, when its fate is decided at accept, so the sum over outcomes is the number of
        /// connections accepted.
        /// </summary>
        public static class Outcome
        {
            /// <summary>The connection reached an origin and is relayed. How it later closes is counted only by
            /// <c>switchboard_tcp_connection_duration_seconds</c> (its <c>_count</c> by <c>reason</c>), never here.</summary>
            public const string Relayed = "relayed";
            /// <summary>The listener was at <c>MaxConnections</c>; the connection was closed at once.</summary>
            public const string RejectedLimit = "rejected_limit";
            /// <summary>The endpoint's IP filter rejected the client.</summary>
            public const string RejectedFilter = "rejected_filter";
            /// <summary>No origin was available or reachable: every origin was unhealthy, ejected, draining, or at its
            /// connection cap, every dial failed, or the connection was closed by a drain or shutdown while dialing.</summary>
            public const string NoOrigin = "no_origin";
            /// <summary>No TCP endpoint serves the listener (none configured, or it is being deleted).</summary>
            public const string NoEndpoint = "no_endpoint";
            /// <summary>The listener's <c>AcceptProxyProtocol</c> refused the connection: an untrusted peer while a header
            /// is required, or a missing, malformed, oversized, cut off, or late PROXY header (v7.1, E9).</summary>
            public const string RejectedProxyProtocol = "rejected_proxy_protocol";
            /// <summary>The endpoint's TCP session handler took the connection (v7.1, E8). How the session ends is counted by
            /// <c>switchboard_tcp_handler_sessions_total</c> and <c>switchboard_tcp_connection_duration_seconds</c>.</summary>
            public const string Handled = "handled";
            /// <summary>The endpoint names a session handler key with no registered factory; the connection was closed at
            /// once (v7.1, E8, D2).</summary>
            public const string HandlerNotRegistered = "handler_not_registered";
        }

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_tcp_handler_sessions_total</c> (v7.1, E8): how each
        /// connection given to a TCP session handler ended, counted once per connection.
        /// </summary>
        public static class HandlerOutcome
        {
            /// <summary>The handler returned (close reason <c>HandlerClosed</c>, or the clean end its relay saw).</summary>
            public const string Closed = "closed";
            /// <summary>The handler, or its factory, threw or returned null (close reason <c>HandlerError</c>).</summary>
            public const string Error = "error";
            /// <summary>The client or an origin reset the connection under the handler (<c>ClientRst</c>, <c>OriginRst</c>).</summary>
            public const string Reset = "reset";
            /// <summary>The handler let a failed dial end the session (no origin reachable).</summary>
            public const string NoOrigin = "no_origin";
            /// <summary>The proxy closed the session: idle timeout, lifetime limit, drain, or shutdown.</summary>
            public const string Stopped = "stopped";
            /// <summary>No factory is registered under the endpoint's key; the connection was closed at accept.</summary>
            public const string NotRegistered = "not_registered";
        }

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_tcp_connection_duration_seconds</c>: the close reasons of
        /// relayed connections (<see cref="Models.Analytics.TcpCloseReasons.LabelOf"/>).
        /// </summary>
        public static class CloseReason
        {
            /// <summary>The client closed first, cleanly.</summary>
            public const string ClientFin = "client_fin";
            /// <summary>The origin closed first, cleanly.</summary>
            public const string OriginFin = "origin_fin";
            /// <summary>The client reset the connection.</summary>
            public const string ClientRst = "client_rst";
            /// <summary>The origin reset the connection.</summary>
            public const string OriginRst = "origin_rst";
            /// <summary>No byte in either direction for <c>IdleTimeoutMs</c>.</summary>
            public const string IdleTimeout = "idle_timeout";
            /// <summary>Open for <c>MaxConnectionLifetimeMs</c>.</summary>
            public const string Lifetime = "lifetime";
            /// <summary>Closed by a drain of its endpoint or origin.</summary>
            public const string Drained = "drained";
            /// <summary>Closed because its listener stopped or the instance shut down.</summary>
            public const string ShutDown = "shut_down";
            /// <summary>The TCP session handler returned and ended the session (v7.1, E8).</summary>
            public const string HandlerClosed = "handler_closed";
            /// <summary>The TCP session handler threw, or no handler is registered under the endpoint's key (v7.1, E8).</summary>
            public const string HandlerError = "handler_error";
        }

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_tcp_connect_duration_seconds</c>.
        /// </summary>
        public static class ConnectOutcome
        {
            /// <summary>An origin was connected (and the PROXY v2 header sent).</summary>
            public const string Connected = "connected";
            /// <summary>Every origin tried refused the connection (or failed with another socket error).</summary>
            public const string ConnectRefused = "connect_refused";
            /// <summary>Every origin tried timed out.</summary>
            public const string ConnectTimeout = "connect_timeout";
            /// <summary>The origin host name did not resolve.</summary>
            public const string DnsError = "dns_error";
            /// <summary>No origin was healthy, available, or under its connection cap.</summary>
            public const string NoHealthyOrigin = "no_healthy_origin";
        }

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_tcp_connect_failures_total</c>.
        /// </summary>
        public static class ConnectFailure
        {
            /// <summary>The origin refused the connection.</summary>
            public const string Refused = "refused";
            /// <summary>No answer within <c>ConnectTimeoutMs</c>.</summary>
            public const string Timeout = "timeout";
            /// <summary>The origin's host name could not be resolved.</summary>
            public const string DnsError = "dns_error";
            /// <summary>Any other socket error.</summary>
            public const string Error = "error";
        }

        /// <summary>
        /// Values of the <c>direction</c> label on <c>switchboard_tcp_bytes_total</c>.
        /// </summary>
        public static class Direction
        {
            /// <summary>Bytes read from the client and written to the origin.</summary>
            public const string ClientToOrigin = "client_to_origin";
            /// <summary>Bytes read from the origin and written to the client.</summary>
            public const string OriginToClient = "origin_to_client";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _ConnectionsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_tcp_connections_total", "connections", "TCP connections accepted on TCP listeners, by listener, endpoint, origin, and outcome (relayed, handled, rejected_limit, rejected_filter, rejected_proxy_protocol, handler_not_registered, no_origin, no_endpoint), counted once per connection when its fate is decided at accept. Closes are counted by switchboard_tcp_connection_duration_seconds by reason.");
        private static readonly UpDownCounter<long> _ActiveConnections = SwitchboardTelemetry.Meter.CreateUpDownCounter<long>(
            "switchboard_tcp_active_connections", "connections", "TCP connections being relayed, by listener, endpoint, and origin.");
        private static readonly Histogram<double> _ConnectionDurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_tcp_connection_duration_seconds", "s", "Lifetime of relayed and handler-served TCP connections in seconds, recorded when they close, by listener, endpoint, origin, and reason (client_fin, origin_fin, client_rst, origin_rst, idle_timeout, lifetime, drained, shut_down, handler_closed, handler_error, and the dial failure reasons for a handler session that ended on a failed dial).");
        private static readonly Counter<long> _BytesTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_tcp_bytes_total", "By", "Bytes relayed over TCP connections as they flow, by listener, endpoint, origin, and direction (client_to_origin, origin_to_client).");
        private static readonly Counter<long> _ConnectFailuresTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_tcp_connect_failures_total", "connections", "Failed connection attempts to TCP origins, by listener, endpoint, origin, and reason (refused, timeout, dns_error, error).");
        private static readonly Histogram<double> _ConnectDurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_tcp_connect_duration_seconds", "s", "Time from accept until an origin was connected (and the PROXY v2 header sent), or until the last dial failed, including failover, by listener, endpoint, origin, and outcome (connected, connect_refused, connect_timeout, dns_error, no_healthy_origin).");
        private static readonly Histogram<long> _ConnectionBytes = SwitchboardTelemetry.Meter.CreateHistogram<long>(
            "switchboard_tcp_connection_bytes", "By", "Bytes relayed over one TCP connection in one direction, recorded when it closes, by direction (client_to_origin, origin_to_client).");
        private static readonly Counter<long> _ProxyProtocolInboundTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_proxy_protocol_inbound_total", "connections", "Connections accepted on TCP listeners with AcceptProxyProtocol, by listener and result of the inbound PROXY protocol header (accepted, local, absent, untrusted, invalid, too_large, truncated, timeout), counted once per connection.");
        private static readonly Counter<long> _HandlerSessionsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_tcp_handler_sessions_total", "connections", "TCP connections served by a TCP session handler, by outcome (closed, error, reset, no_origin, stopped, not_registered), counted once per connection when it closes.");
        private static readonly Counter<long> _FailoversTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_tcp_failovers_total", "connections", "TCP connections that connected to another origin after a dial failure, by listener, endpoint, from_origin (the first that failed), and to_origin.");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a connection outcome on <c>switchboard_tcp_connections_total</c>.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier; null records <c>none</c>.</param>
        /// <param name="origin">Origin identifier; null records <c>none</c>.</param>
        /// <param name="outcome">Outcome; see <see cref="Outcome"/>.</param>
        public static void RecordConnection(string? listener, string? endpoint, string? origin, string outcome)
        {
            try
            {
                TagList tags = Tags(listener, endpoint, origin);
                tags.Add("outcome", outcome);
                _ConnectionsTotal.Add(1, in tags);
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Adjust <c>switchboard_tcp_active_connections</c>.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="delta">1 when a relay starts, -1 when it ends.</param>
        public static void RecordActive(string? listener, string? endpoint, string? origin, int delta)
        {
            try
            {
                TagList tags = Tags(listener, endpoint, origin);
                _ActiveConnections.Add(delta, in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record the lifetime of a relayed connection when it closes.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="seconds">Lifetime in seconds.</param>
        /// <param name="reason">Close reason; see <see cref="CloseReason"/>.</param>
        public static void RecordDuration(string? listener, string? endpoint, string? origin, double seconds, string reason)
        {
            try
            {
                TagList tags = Tags(listener, endpoint, origin);
                tags.Add("reason", reason);
                _ConnectionDurationSeconds.Record(seconds, in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Build the tags for <see cref="RecordBytes"/> once per connection and direction, so the relay does not build
        /// them for every read.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="direction">Direction; see <see cref="Direction"/>.</param>
        /// <returns>Tags.</returns>
        public static TagList BytesTags(string? listener, string? endpoint, string? origin, string direction)
        {
            TagList tags = new TagList();
            try
            {
                tags = Tags(listener, endpoint, origin);
                tags.Add("direction", direction);
            }
            catch (Exception)
            {
            }
            return tags;
        }

        /// <summary>
        /// Add relayed bytes to <c>switchboard_tcp_bytes_total</c>.
        /// </summary>
        /// <param name="bytes">Bytes relayed.</param>
        /// <param name="tags">Tags from <see cref="BytesTags"/>.</param>
        public static void RecordBytes(long bytes, in TagList tags)
        {
            if (bytes <= 0) return;
            try
            {
                _BytesTotal.Add(bytes, in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record a failed connection attempt to an origin.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier.</param>
        /// <param name="reason">Reason; see <see cref="ConnectFailure"/>.</param>
        public static void RecordConnectFailure(string? listener, string? endpoint, string? origin, string reason)
        {
            try
            {
                TagList tags = Tags(listener, endpoint, origin);
                tags.Add("reason", reason);
                _ConnectFailuresTotal.Add(1, in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record the connect time of one connection on <c>switchboard_tcp_connect_duration_seconds</c>.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="origin">Origin identifier (the connected one, or the last tried); null records <c>none</c>.</param>
        /// <param name="seconds">Seconds from accept.</param>
        /// <param name="outcome">Outcome; see <see cref="ConnectOutcome"/>.</param>
        public static void RecordConnectDuration(string? listener, string? endpoint, string? origin, double seconds, string outcome)
        {
            try
            {
                TagList tags = Tags(listener, endpoint, origin);
                tags.Add("outcome", outcome);
                _ConnectDurationSeconds.Record(Math.Max(0, seconds), in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record the bytes one closed connection relayed in each direction on <c>switchboard_tcp_connection_bytes</c>.
        /// </summary>
        /// <param name="bytesClientToOrigin">Bytes from the client to the origin.</param>
        /// <param name="bytesOriginToClient">Bytes from the origin to the client.</param>
        public static void RecordConnectionBytes(long bytesClientToOrigin, long bytesOriginToClient)
        {
            try
            {
                _ConnectionBytes.Record(Math.Max(0, bytesClientToOrigin), new KeyValuePair<string, object?>("direction", Direction.ClientToOrigin));
                _ConnectionBytes.Record(Math.Max(0, bytesOriginToClient), new KeyValuePair<string, object?>("direction", Direction.OriginToClient));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Count the inbound PROXY protocol result of one connection on <c>switchboard_proxy_protocol_inbound_total</c>
        /// (v7.1, E9). Labels are the listener and the result only; addresses never become labels.
        /// </summary>
        /// <param name="listener">Listener identifier; null records <c>none</c>.</param>
        /// <param name="result">Result label (<see cref="Tcp.ProxyProtocolV2.LabelOf"/>).</param>
        public static void RecordProxyProtocolInbound(string? listener, string result)
        {
            try
            {
                TagList tags = new TagList
                {
                    { "listener", String.IsNullOrEmpty(listener) ? None : listener },
                    { "result", result }
                };
                _ProxyProtocolInboundTotal.Add(1, in tags);
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Count one connection served (or refused) by a TCP session handler on
        /// <c>switchboard_tcp_handler_sessions_total</c> (v7.1, E8). The only label is the outcome.
        /// </summary>
        /// <param name="outcome">Outcome; see <see cref="HandlerOutcome"/>.</param>
        public static void RecordHandlerSession(string outcome)
        {
            try
            {
                _HandlerSessionsTotal.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Count a connection that connected to an origin after a dial failure on <c>switchboard_tcp_failovers_total</c>.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="fromOrigin">The first origin that failed.</param>
        /// <param name="toOrigin">The origin that was connected.</param>
        public static void RecordFailover(string? listener, string? endpoint, string? fromOrigin, string? toOrigin)
        {
            try
            {
                TagList tags = new TagList
                {
                    { "listener", String.IsNullOrEmpty(listener) ? None : listener },
                    { "endpoint", String.IsNullOrEmpty(endpoint) ? None : endpoint },
                    { "from_origin", String.IsNullOrEmpty(fromOrigin) ? None : fromOrigin },
                    { "to_origin", String.IsNullOrEmpty(toOrigin) ? None : toOrigin }
                };
                _FailoversTotal.Add(1, in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Start a span named <c>tcp {operation}</c> (for example <c>tcp accept</c>, <c>tcp connect</c>, <c>tcp relay</c>).
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="kind">Span kind.</param>
        /// <returns>The span, or null when nobody listens or tracing fails.</returns>
        public static Activity? StartSpan(string operation, ActivityKind kind)
        {
            try
            {
                if (!SwitchboardTelemetry.ActivitySource.HasListeners()) return null;
                return SwitchboardTelemetry.ActivitySource.StartActivity("tcp " + operation, kind);
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion

        #region Private-Methods

        private static TagList Tags(string? listener, string? endpoint, string? origin)
        {
            TagList tags = new TagList
            {
                { "listener", String.IsNullOrEmpty(listener) ? None : listener },
                { "endpoint", String.IsNullOrEmpty(endpoint) ? None : endpoint },
                { "origin", String.IsNullOrEmpty(origin) ? None : origin }
            };
            if (!String.IsNullOrEmpty(origin)) SwitchboardTelemetry.AddOriginLabels(ref tags, origin);
            return tags;
        }

        #endregion
    }
}
