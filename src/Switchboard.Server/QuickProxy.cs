namespace Switchboard.Server
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Builds the settings of the <c>proxy</c> command (7.4.0): one plain-HTTP gateway listener, one endpoint that
    /// forwards every path and method (<c>/{*path}</c>) to the origins, health checks on, the database in memory, no
    /// settings file, no log file, and the management API only when asked. Stateless; thread safe.
    /// </summary>
    public static class QuickProxy
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the quick proxy's endpoint: <c>quick-proxy</c>.
        /// </summary>
        public const string EndpointIdentifier = "quick-proxy";

        /// <summary>
        /// Route pattern of the quick proxy's endpoint: every path.
        /// </summary>
        public const string CatchAllRoute = "/{*path}";

        /// <summary>
        /// Methods the quick proxy's endpoint serves.
        /// </summary>
        public static readonly IReadOnlyList<string> Methods = new List<string> { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" };

        /// <summary>
        /// Status codes a health check counts as up: any answer below 500, so an origin with no page at <c>/</c> still
        /// takes traffic.
        /// </summary>
        public const string HealthyStatusCodes = "200-499";

        /// <summary>
        /// Health check interval of the quick proxy's origins: 5000 ms.
        /// </summary>
        public const int HealthCheckIntervalMs = 5000;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the settings for a quick proxy.
        /// </summary>
        /// <param name="options">Options. Cannot be null; needs at least one origin.</param>
        /// <returns>Settings. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="options"/> has no origin.</exception>
        public static SwitchboardSettings BuildSettings(QuickProxyOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.Origins.Count == 0) throw new ArgumentException("At least one origin is required.", nameof(options));

            SwitchboardSettings settings = new SwitchboardSettings();

            // Console logging only, from Info up: nothing is written next to wherever the command was run.
            settings.Logging.LogDirectory = null;
            settings.Logging.LogFilename = null;
            settings.Logging.MinimumSeverity = 1;

            settings.Database.Type = DatabaseTypeEnum.Sqlite;
            settings.Database.Filename = DatabaseSettings.InMemoryFilename;

            settings.Listeners.Http.Add(new HttpListenerSettings("default", options.ListenHostname, options.ListenPort));

            settings.Management.Enable = options.ManagementEnabled;
            settings.Management.Hostname = "localhost";
            settings.Management.Port = options.ManagementPort;

            ApiEndpoint endpoint = new ApiEndpoint
            {
                Identifier = EndpointIdentifier,
                Name = "Quick proxy",
                LoadBalancing = options.LoadBalancing
            };
            endpoint.Unauthenticated.ParameterizedUrls = Methods.ToDictionary(m => m, m => new List<string> { CatchAllRoute });

            int index = 0;
            foreach (Uri uri in options.Origins)
            {
                index++;
                string identifier = "origin-" + index;
                OriginServer origin = new OriginServer
                {
                    Identifier = identifier,
                    Name = uri.GetLeftPart(UriPartial.Authority),
                    Hostname = uri.Host.Trim('[', ']'),
                    Port = uri.Port,
                    Ssl = uri.Scheme == Uri.UriSchemeHttps,
                    HealthCheckIntervalMs = HealthCheckIntervalMs,
                    HealthCheckUrl = "/",
                    HealthyThreshold = 1,
                    UnhealthyThreshold = 2
                };
                origin.HealthCheckRules.ExpectedStatusCodes = HealthyStatusCodes;
                settings.Origins.Add(origin);
                endpoint.OriginServers.Add(identifier);
            }

            settings.Endpoints.Add(endpoint);
            return settings;
        }

        /// <summary>
        /// Host options for a quick proxy: no settings file (so <c>PUT /settings</c> answers <c>409 SettingsFileDisabled</c>)
        /// and generated secrets kept in memory only.
        /// </summary>
        /// <returns>Host options. Never null.</returns>
        public static SwitchboardHostOptions BuildHostOptions()
        {
            return new SwitchboardHostOptions
            {
                SettingsFilePath = null,
                PersistGeneratedSecrets = false
            };
        }

        /// <summary>
        /// One line per origin and the URLs the quick proxy serves, for the console.
        /// </summary>
        /// <param name="options">Options. Cannot be null.</param>
        /// <returns>Lines. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is null.</exception>
        public static List<string> Describe(QuickProxyOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            List<string> lines = new List<string>();
            string shownHost = options.ListenHostname == "*" ? "localhost" : (options.ListenHostname.Contains(':') ? "[" + options.ListenHostname + "]" : options.ListenHostname);
            lines.Add("Quick proxy on http://" + shownHost + ":" + options.ListenPort + "/"
                + (options.ListenHostname == "*" ? " (every interface)" : "")
                + ", load balancing " + options.LoadBalancing);
            foreach (Uri origin in options.Origins) lines.Add("  -> " + origin.GetLeftPart(UriPartial.Authority));
            if (options.ManagementEnabled)
                lines.Add("Management API on http://localhost:" + options.ManagementPort + "/ (bearer token: the default admin token, '"
                    + Constants.DefaultAdminToken + "'); the configuration is in memory and is lost when the process exits");
            else
                lines.Add("Management API off (add --management to turn it on); the configuration is in memory");
            return lines;
        }

        #endregion
    }
}
