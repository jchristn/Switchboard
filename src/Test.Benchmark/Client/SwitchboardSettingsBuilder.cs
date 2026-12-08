namespace Test.Benchmark.Client
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Test.Benchmark.Client.ServerSettings;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Turns a <see cref="BenchTopology"/> into Switchboard's <c>sb.json</c>. This class and <see cref="SwitchboardClient"/>
    /// are the only places that know Switchboard's settings shape and route layout.
    /// </summary>
    /// <remarks>
    /// Routes per listener <c>L</c> whose group is <c>G</c>:
    /// <list type="bullet">
    /// <item><c>bench-G</c> (bound to <c>L</c>): <c>/api/{*path}</c> and <c>/G/{*path}</c>, retries per options.</item>
    /// <item><c>bench-G-noretry</c> (bound to <c>L</c>): <c>/noretry/{*path}</c>, no retries, same origins.</item>
    /// </list>
    /// Plus <c>bench-shared</c> with no listener binding: <c>/shared/{*path}</c>.
    /// Each TCP listener with a group gets a TCP endpoint of the same identifier relaying to that group's <c>Tcp</c>
    /// origins round robin (<c>ProxyProtocol</c> <c>V2</c> on the PROXY v2 listener); the listener with no group gets no
    /// endpoint.
    /// </remarks>
    public static class SwitchboardSettingsBuilder
    {
        #region Public-Methods

        /// <summary>
        /// Build the settings document.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <param name="options">Stack options.</param>
        /// <returns>Settings. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static ServerSettingsDocument Build(BenchTopology topology, StackOptions options)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            if (options == null) throw new ArgumentNullException(nameof(options));

            ServerSettingsDocument doc = new ServerSettingsDocument();
            doc.Management.Port = topology.ManagementPort;
            doc.RequestHistory.Enable = options.History;
            doc.Analytics.Enable = options.Analytics;
            doc.Telemetry.Enable = false;
            doc.Logging.MinimumSeverity = options.ServerLogSeverity;

            foreach (TopologyListener listener in topology.HttpListeners)
                doc.Listeners.Http.Add(new ServerHttpListener { Id = listener.Id, Port = listener.Port, IO = new ServerIoSection { EnableKeepAlive = options.KeepAlive } });

            foreach (TopologyListener listener in topology.HttpListeners)
            {
                TopologyGroup group = topology.Group(listener.GroupId);
                List<string> origins = group.Origins.Select(o => o.Id).ToList();

                ServerEndpoint main = NewEndpoint("bench-" + group.Id, group.ListenerIds, origins, options.MaxRetries);
                AddRoutes(main, new string[] { "GET", "HEAD", "POST", "PUT" }, new string[] { "/api/{*path}", "/" + group.Id + "/{*path}" });
                doc.Endpoints.Add(main);

                ServerEndpoint noRetry = NewEndpoint("bench-" + group.Id + "-noretry", group.ListenerIds, origins, 0);
                AddRoutes(noRetry, new string[] { "GET" }, new string[] { "/noretry/{*path}" });
                doc.Endpoints.Add(noRetry);
            }

            TopologyGroup shared = topology.Group(BenchTopology.SharedGroupId);
            ServerEndpoint sharedEndpoint = NewEndpoint("bench-" + shared.Id, shared.ListenerIds, shared.Origins.Select(o => o.Id).ToList(), options.MaxRetries);
            AddRoutes(sharedEndpoint, new string[] { "GET", "HEAD", "POST", "PUT" }, new string[] { "/" + shared.Id + "/{*path}" });
            doc.Endpoints.Add(sharedEndpoint);

            foreach (TopologyOrigin origin in topology.AllOrigins())
            {
                doc.Origins.Add(new ServerOrigin
                {
                    Identifier = origin.Id,
                    Name = origin.Id,
                    Port = origin.Port,
                    MaxParallelRequests = options.MaxParallelRequests,
                    RateLimitRequestsThreshold = options.RateLimitRequestsThreshold
                });
            }

            foreach (TopologyTcpListener listener in topology.TcpListeners)
            {
                doc.Listeners.Tcp.Add(new ServerTcpListener { Id = listener.Id, Port = listener.Port, CaptureSni = options.CaptureSni });
                if (!listener.HasEndpoint) continue;

                TopologyGroup group = topology.TcpGroup(listener.GroupId);
                doc.TcpEndpoints.Add(new ServerTcpEndpoint
                {
                    Identifier = listener.Id,
                    Name = listener.Id,
                    Listener = listener.Id,
                    OriginServers = group.Origins.Select(o => o.Id).ToList(),
                    DrainTimeoutMs = options.TcpDrainTimeoutMs,
                    ProxyProtocol = listener.ProxyProtocolV2 ? "V2" : "None"
                });
                foreach (TopologyOrigin origin in group.Origins)
                {
                    // For a TCP origin, MaxParallelRequests caps open connections; the health check is a TCP connect.
                    doc.Origins.Add(new ServerOrigin
                    {
                        Identifier = origin.Id,
                        Name = origin.Id,
                        Type = "Tcp",
                        Port = origin.Port,
                        HealthCheckUrl = "/",
                        MaxParallelRequests = options.MaxParallelRequests,
                        RateLimitRequestsThreshold = options.RateLimitRequestsThreshold
                    });
                }
            }

            return doc;
        }

        #endregion

        #region Private-Methods

        private static ServerEndpoint NewEndpoint(string id, List<string> listeners, List<string> origins, int maxRetries)
        {
            return new ServerEndpoint
            {
                Identifier = id,
                Name = id,
                Listeners = new List<string>(listeners),
                OriginServers = new List<string>(origins),
                MaxRetries = maxRetries
            };
        }

        private static void AddRoutes(ServerEndpoint endpoint, string[] methods, string[] patterns)
        {
            foreach (string method in methods)
                endpoint.Unauthenticated.ParameterizedUrls[method] = new List<string>(patterns);
        }

        #endregion
    }
}
