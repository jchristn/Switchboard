#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Reads the time each proxied request waits in the origin handler's queue for a connection (ANALYTICS.md,
    /// Connection setup, <c>originPoolWait</c>). .NET reports that wait in the <c>System.Net.Http</c> meter's
    /// <c>http.client.request.time_in_queue</c> histogram, recorded on the request's own execution flow, so the
    /// gateway names the request in <see cref="Request"/> around <c>SendAsync</c> and this listener adds the wait to
    /// that request's marks. Measurements from requests the gateway did not name (health checks, other clients) are
    /// ignored. A request that finds an idle connection records no wait. The callback allocates nothing.
    /// Thread-safe.
    /// </summary>
    public sealed class OriginQueueTimeListener : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Name of the .NET meter read.
        /// </summary>
        public const string MeterName = "System.Net.Http";

        /// <summary>
        /// Name of the instrument read, in seconds.
        /// </summary>
        public const string InstrumentName = "http.client.request.time_in_queue";

        #endregion

        #region Internal-Members

        /// <summary>
        /// The request whose origin attempt is being sent on this execution flow; null outside one.
        /// </summary>
        internal static readonly AsyncLocal<RequestFacts?> Request = new AsyncLocal<RequestFacts?>();

        #endregion

        #region Private-Members

        private readonly MeterListener _Listener = new MeterListener();
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start listening.
        /// </summary>
        public OriginQueueTimeListener()
        {
            _Listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MeterName && instrument.Name == InstrumentName) listener.EnableMeasurementEvents(instrument);
            };
            _Listener.SetMeasurementEventCallback<double>(OnMeasurement);
            _Listener.Start();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Listener.Dispose();
        }

        #endregion

        #region Private-Methods

        private static void OnMeasurement(Instrument instrument, double seconds, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            RequestFacts? facts = Request.Value;
            if (facts == null || seconds <= 0) return;
            // The handler may queue one request more than once (a pooled connection found closed), so waits add up.
            facts.AnalyticsMarks.OriginQueueMicros += (long)(seconds * 1000000.0);
        }

        #endregion
    }
}
