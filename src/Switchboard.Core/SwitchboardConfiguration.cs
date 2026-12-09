#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The resources an embedding host defines in code and hands to <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/>
    /// (7.1.0): origins, HTTP endpoints (with their routes, origin mappings, and URL rewrites), TCP endpoints, and the
    /// global blocked headers. The same types as the matching <see cref="SwitchboardSettings"/> lists, so a host builds
    /// them the way it builds settings. An apply replaces every resource of these four kinds, so the configuration is
    /// always the whole set, never a change list. Not thread safe; the daemon copies what it needs during the call, so
    /// the host may reuse or change the instance afterwards.
    /// </summary>
    public class SwitchboardConfiguration
    {
        #region Public-Members

        /// <summary>
        /// Origin servers. Default empty; assigning null stores an empty list. Null entries are ignored.
        /// </summary>
        public List<OriginServer> Origins
        {
            get => _Origins;
            set => _Origins = value ?? new List<OriginServer>();
        }

        /// <summary>
        /// HTTP endpoints, in the order the gateway evaluates them. Default empty; assigning null stores an empty list.
        /// Null entries are ignored.
        /// </summary>
        public List<ApiEndpoint> Endpoints
        {
            get => _Endpoints;
            set => _Endpoints = value ?? new List<ApiEndpoint>();
        }

        /// <summary>
        /// TCP endpoints, at most one per TCP listener. Default empty; assigning null stores an empty list. Null entries
        /// are ignored.
        /// </summary>
        public List<TcpEndpoint> TcpEndpoints
        {
            get => _TcpEndpoints;
            set => _TcpEndpoints = value ?? new List<TcpEndpoint>();
        }

        /// <summary>
        /// Header names removed from every proxied request (compared without regard to case). Default empty; assigning
        /// null stores an empty list. Null, empty, and repeated names are ignored.
        /// </summary>
        public List<string> BlockedHeaders
        {
            get => _BlockedHeaders;
            set => _BlockedHeaders = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private List<OriginServer> _Origins = new List<OriginServer>();
        private List<ApiEndpoint> _Endpoints = new List<ApiEndpoint>();
        private List<TcpEndpoint> _TcpEndpoints = new List<TcpEndpoint>();
        private List<string> _BlockedHeaders = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty configuration. Applying it as is removes every origin, endpoint, TCP endpoint, and blocked
        /// header.
        /// </summary>
        public SwitchboardConfiguration()
        {
        }

        /// <summary>
        /// Build a configuration from the origins, endpoints, TCP endpoints, and blocked headers of a settings object. The
        /// lists are copied; their entries are shared with the settings object.
        /// </summary>
        /// <param name="settings">Settings. Cannot be null.</param>
        /// <returns>Configuration. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public static SwitchboardConfiguration FromSettings(SwitchboardSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return new SwitchboardConfiguration
            {
                Origins = settings.Origins != null ? settings.Origins.ToList() : new List<OriginServer>(),
                Endpoints = settings.Endpoints != null ? settings.Endpoints.ToList() : new List<ApiEndpoint>(),
                TcpEndpoints = settings.TcpEndpoints != null ? settings.TcpEndpoints.ToList() : new List<TcpEndpoint>(),
                BlockedHeaders = settings.BlockedHeaders != null ? settings.BlockedHeaders.ToList() : new List<string>()
            };
        }

        #endregion
    }
}
