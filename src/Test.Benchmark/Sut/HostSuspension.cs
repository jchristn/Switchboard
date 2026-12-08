namespace Test.Benchmark.Sut
{
    using System;

    /// <summary>
    /// One window in which the harness did not run: the machine slept, or the harness process was frozen.
    /// </summary>
    public class HostSuspension
    {
        #region Public-Members

        /// <summary>
        /// Wall-clock time the window began (UTC).
        /// </summary>
        public DateTime StartUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Length of the window in seconds.
        /// </summary>
        public double Seconds { get; set; } = 0;

        /// <summary>
        /// <c>sleep</c> when the wall clock moved and the monotonic clock did not (system sleep); <c>freeze</c> when both
        /// moved but the harness's watch thread did not run (process stopped or starved).
        /// </summary>
        public string Kind { get; set; } = "sleep";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Describe the window for a report.
        /// </summary>
        /// <returns>Text. Never null.</returns>
        public string Describe()
        {
            return Kind + " of " + Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s from "
                + StartUtc.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " UTC";
        }

        #endregion
    }
}
