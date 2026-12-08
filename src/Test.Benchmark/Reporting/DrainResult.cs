namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One TCP drain scenario: connections held open on both origins of a TCP endpoint, one origin drained through the
    /// management API, then undrained. Times are milliseconds after the drain call returned, unless stated.
    /// </summary>
    public class DrainResult
    {
        /// <summary>
        /// Scenario name. Never null.
        /// </summary>
        public string Scenario { get; set; } = "";

        /// <summary>
        /// TCP listener. Never null.
        /// </summary>
        public string Listener { get; set; } = "";

        /// <summary>
        /// Origin that was drained. Never null.
        /// </summary>
        public string DrainedOrigin { get; set; } = "";

        /// <summary>
        /// The endpoint's <c>DrainTimeoutMs</c>.
        /// </summary>
        public int DrainTimeoutMs { get; set; } = 0;

        /// <summary>
        /// HTTP status of the drain call (200 expected).
        /// </summary>
        public int DrainStatus { get; set; } = 0;

        /// <summary>
        /// HTTP status of the undrain call (200 expected).
        /// </summary>
        public int UndrainStatus { get; set; } = 0;

        /// <summary>
        /// Milliseconds the drain call took.
        /// </summary>
        public double DrainCallMs { get; set; } = 0;

        /// <summary>
        /// Held connections on the drained origin.
        /// </summary>
        public int HeldOnDrained { get; set; } = 0;

        /// <summary>
        /// Held connections on the other origins.
        /// </summary>
        public int HeldOnOthers { get; set; } = 0;

        /// <summary>
        /// Echo round trips that succeeded on the drained origin's held connections after the drain started: they keep
        /// working until the deadline.
        /// </summary>
        public long DrainedRoundTripsDuringDrain { get; set; } = 0;

        /// <summary>
        /// Held connections on the drained origin that closed before <c>DrainTimeoutMs</c> (minus 50 ms of clock
        /// tolerance). Should be 0.
        /// </summary>
        public int DrainedClosedEarly { get; set; } = 0;

        /// <summary>
        /// Held connections on the drained origin still open when the scenario stopped waiting
        /// (<c>DrainTimeoutMs</c> plus the grace). Should be 0.
        /// </summary>
        public int DrainedStillOpen { get; set; } = 0;

        /// <summary>
        /// First close of a held connection on the drained origin; -1 when none closed.
        /// </summary>
        public double DrainedFirstCloseMs { get; set; } = -1;

        /// <summary>
        /// Last close of a held connection on the drained origin; -1 when none closed. Minus
        /// <see cref="DrainTimeoutMs"/>, it is how late the drain deadline was enforced.
        /// </summary>
        public double DrainedLastCloseMs { get; set; } = -1;

        /// <summary>
        /// Held connections on the other origins that closed or failed during the scenario. Should be 0.
        /// </summary>
        public int OthersClosed { get; set; } = 0;

        /// <summary>
        /// New connections opened by the prober while the origin was draining.
        /// </summary>
        public long NewConnectionsDuringDrain { get; set; } = 0;

        /// <summary>
        /// New connections that reached the drained origin when started more than 100 ms after the drain call returned.
        /// Should be 0.
        /// </summary>
        public long NewConnectionsToDrained { get; set; } = 0;

        /// <summary>
        /// New connections that failed while the origin was draining. Should be 0: the other origin takes them.
        /// </summary>
        public long NewConnectionErrors { get; set; } = 0;

        /// <summary>
        /// Milliseconds from the undrain call to the first new connection greeted by the drained origin; -1 when not
        /// observed within the recovery timeout.
        /// </summary>
        public double UndrainRecoveryMs { get; set; } = -1;

        /// <summary>
        /// How each held connection on the drained origin ended, by failure kind. Never null.
        /// </summary>
        public SortedDictionary<string, long> DrainedCloseKinds { get; set; } = new SortedDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// True when every gated check held.
        /// </summary>
        public bool Passed
        {
            get
            {
                return DrainStatus == 200 && UndrainStatus == 200 && HeldOnDrained > 0 && HeldOnOthers > 0 && DrainedClosedEarly == 0 && DrainedStillOpen == 0
                    && OthersClosed == 0 && NewConnectionsToDrained == 0 && NewConnectionErrors == 0 && UndrainRecoveryMs >= 0;
            }
        }
    }
}
