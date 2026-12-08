#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Connection setup timing of one origin (ANALYTICS.md, Connection setup), fed by the origin handler's
    /// <c>ConnectCallback</c>: name resolution, TCP connect, and for https the TLS handshake (the callback makes every
    /// HTTP/1.1 and HTTP/2 TLS connection), each once per new connection. It also counts new connections not yet claimed by a request, so a
    /// request can tell whether it opened a connection (<c>OriginConnectionsNew</c>) or reused one
    /// (<c>OriginConnectionsReused</c>). DNS instances share their origin's observer. Thread-safe.
    /// </summary>
    public sealed class OriginConnectObserver
    {
        #region Public-Members

        /// <summary>
        /// Origin identifier the setups are recorded under.
        /// </summary>
        public string Origin { get; }

        #endregion

        #region Private-Members

        private readonly Func<AnalyticsRecorder?> _Recorder;
        private int _UnclaimedNew = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="origin">Origin identifier (the parent of a DNS instance).</param>
        /// <param name="recorder">Returns the recorder in use, or null when there is none.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public OriginConnectObserver(string origin, Func<AnalyticsRecorder?> recorder)
        {
            Origin = origin ?? throw new ArgumentNullException(nameof(origin));
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record the name resolution of a new connection.
        /// </summary>
        /// <param name="startTicks">Stopwatch timestamp when resolution started.</param>
        /// <param name="endTicks">Stopwatch timestamp when it ended (equal to the start for a literal or pinned address).</param>
        public void Dns(long startTicks, long endTicks)
        {
            AnalyticsRecorder? recorder = _Recorder();
            if (recorder == null || !recorder.Enabled) return;
            recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.OriginDns, null, null, Origin, null, null, null), AnalyticsRecorder.TicksToMicroseconds(endTicks - startTicks));
        }

        /// <summary>
        /// Record the TCP connect of a new connection, and count the connection as new and unclaimed.
        /// </summary>
        /// <param name="startTicks">Stopwatch timestamp when the connect started.</param>
        /// <param name="endTicks">Stopwatch timestamp when the socket connected.</param>
        public void Connect(long startTicks, long endTicks)
        {
            Interlocked.Increment(ref _UnclaimedNew);
            AnalyticsRecorder? recorder = _Recorder();
            if (recorder == null || !recorder.Enabled) return;
            recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.OriginConnect, null, null, Origin, null, null, null), AnalyticsRecorder.TicksToMicroseconds(endTicks - startTicks));
        }

        /// <summary>
        /// Record the TLS handshake of a new connection made by the callback.
        /// </summary>
        /// <param name="startTicks">Stopwatch timestamp when the handshake started.</param>
        /// <param name="endTicks">Stopwatch timestamp when it completed.</param>
        /// <param name="http2">True when the handshake negotiated HTTP/2 (ALPN h2).</param>
        public void Tls(long startTicks, long endTicks, bool http2)
        {
            AnalyticsRecorder? recorder = _Recorder();
            if (recorder == null || !recorder.Enabled) return;
            string protocol = http2 ? nameof(ClientHttpVersionEnum.Http2) : nameof(ClientHttpVersionEnum.Http11);
            recorder.RecordSetup(new AnalyticsSetupKey(LatencyKindEnum.OriginTls, null, null, Origin, protocol, null, null), AnalyticsRecorder.TicksToMicroseconds(endTicks - startTicks));
        }

        /// <summary>
        /// Claim one new connection for a request that has just received its response headers.
        /// </summary>
        /// <returns>True when a new connection was unclaimed (the request opened it); false when the request reused one.</returns>
        public bool ClaimNew()
        {
            while (true)
            {
                int current = Volatile.Read(ref _UnclaimedNew);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _UnclaimedNew, current - 1, current) == current) return true;
            }
        }

        /// <summary>
        /// A Stopwatch timestamp.
        /// </summary>
        /// <returns>Timestamp.</returns>
        public static long Now()
        {
            return Stopwatch.GetTimestamp();
        }

        #endregion
    }
}
