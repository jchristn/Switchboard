#nullable enable

namespace Switchboard.Core.Database
{
    /// <summary>
    /// Configuration tables whose rows can come from the settings file. Each has a <c>settings_file</c> column that
    /// marks the rows the last settings import wrote from a settings file (<see cref="IDatabaseDriver.MarkSettingsFileRowsAsync"/>).
    /// </summary>
    public enum SettingsFileTableEnum
    {
        /// <summary>
        /// <c>origin_servers</c>, keyed by <c>identifier</c>.
        /// </summary>
        Origins = 0,

        /// <summary>
        /// <c>api_endpoints</c>, keyed by <c>identifier</c>.
        /// </summary>
        Endpoints = 1,

        /// <summary>
        /// <c>tcp_endpoints</c>, keyed by <c>identifier</c>.
        /// </summary>
        TcpEndpoints = 2,

        /// <summary>
        /// <c>blocked_headers</c>, keyed by <c>header_name</c> (compared without regard to case).
        /// </summary>
        BlockedHeaders = 3
    }
}
