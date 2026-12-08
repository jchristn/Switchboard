namespace Test.Benchmark.Probes
{
    /// <summary>
    /// What a probe does.
    /// </summary>
    public enum ProbeKindEnum
    {
        /// <summary>
        /// Small GET; checks which group answered.
        /// </summary>
        Route,

        /// <summary>
        /// GET that no endpoint on the listener serves; correct when Switchboard answers itself and no stub is reached.
        /// </summary>
        Negative,

        /// <summary>
        /// GET of a deterministic payload; checks route and the SHA-256 of the body received.
        /// </summary>
        Download,

        /// <summary>
        /// POST of a deterministic payload; checks route and the length and SHA-256 the stub received.
        /// </summary>
        Upload,

        /// <summary>
        /// POST that the stub echoes back; checks route and that the body came back unchanged.
        /// </summary>
        Echo,

        /// <summary>
        /// TCP only: checks the PROXY protocol header the origin received (or that it received none).
        /// </summary>
        ProxyHeader
    }
}
