namespace Switchboard.Server
{
    /// <summary>
    /// What the standalone server was asked to do on its command line (7.4.0).
    /// </summary>
    public enum ServerCommandEnum
    {
        /// <summary>
        /// Run from the settings file (<c>sb.json</c>, or <c>--settings=&lt;path&gt;</c>). The behavior with no arguments.
        /// </summary>
        Run,
        /// <summary>
        /// <c>proxy</c>: run a quick reverse proxy built in memory from <c>--from</c> and <c>--to</c>, with no settings file.
        /// </summary>
        Proxy,
        /// <summary>
        /// <c>validate</c>: check a settings file without starting, and exit.
        /// </summary>
        Validate,
        /// <summary>
        /// <c>help</c>, <c>--help</c>, or <c>-h</c>: print usage and exit.
        /// </summary>
        Help,
        /// <summary>
        /// <c>version</c> or <c>--version</c>: print the version and exit.
        /// </summary>
        Version
    }
}
