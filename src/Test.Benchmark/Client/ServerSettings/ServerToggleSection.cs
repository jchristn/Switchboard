namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// A settings section the harness only switches on or off (<c>RequestHistory</c>, <c>Analytics</c>, <c>Telemetry</c>).
    /// </summary>
    public class ServerToggleSection
    {
        /// <summary>
        /// Enable the feature.
        /// </summary>
        public bool Enable { get; set; } = false;
    }
}
