namespace Test.Benchmark.Topology
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;

    /// <summary>
    /// The synthetic topology every scenario runs against: N HTTP listeners modeled on PepperX's layout (rest, s3, ws,
    /// mcp, ...), one origin group per listener bound to that listener, and one shared group that serves every listener.
    /// Each group has two stub origins. TCP listeners follow PepperX's <c>resp</c> and <c>mcp-tcp</c> listeners, each with
    /// a TCP endpoint and its own group of TCP stub origins, plus <c>resp-pp2</c> (the same with a PROXY protocol v2
    /// header) and <c>tcp-none</c> (no endpoint: a negative probe). Fully determined by the listener counts, the port
    /// base, and the origins per group, so the topology hash in a report identifies it.
    /// </summary>
    public class BenchTopology
    {
        #region Public-Members

        /// <summary>
        /// Topology name, used as the report's dataset name. Never null.
        /// </summary>
        public string Name { get; set; } = "multilistener";

        /// <summary>
        /// Gateway HTTP listeners. Never null.
        /// </summary>
        public List<TopologyListener> HttpListeners { get; set; } = new List<TopologyListener>();

        /// <summary>
        /// Origin groups (one per listener, then the shared group). Never null.
        /// </summary>
        public List<TopologyGroup> Groups { get; set; } = new List<TopologyGroup>();

        /// <summary>
        /// Gateway TCP listeners: the plain ones, then the PROXY v2 one, then the one with no endpoint. Empty when the
        /// topology has no TCP listeners. Never null.
        /// </summary>
        public List<TopologyTcpListener> TcpListeners { get; set; } = new List<TopologyTcpListener>();

        /// <summary>
        /// TCP origin groups, one per TCP listener that has an endpoint. Kept apart from <see cref="Groups"/>, so the
        /// HTTP scenarios and their origin counts never see TCP origins. Never null.
        /// </summary>
        public List<TopologyGroup> TcpGroups { get; set; } = new List<TopologyGroup>();

        /// <summary>
        /// Port of Switchboard's management listener.
        /// </summary>
        public int ManagementPort { get; set; } = 0;

        /// <summary>
        /// Identifier of the group that serves every listener.
        /// </summary>
        public const string SharedGroupId = "shared";

        /// <summary>
        /// Identifier of the TCP listener whose endpoint sends a PROXY protocol v2 header.
        /// </summary>
        public const string ProxyV2ListenerId = "resp-pp2";

        /// <summary>
        /// Identifier of the TCP listener with no TCP endpoint.
        /// </summary>
        public const string NoEndpointListenerId = "tcp-none";

        #endregion

        #region Private-Members

        private static readonly string[] _ListenerNames = new string[] { "rest", "s3", "ws", "mcp" };
        private static readonly string[] _TcpListenerNames = new string[] { "resp", "mcp-tcp" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the topology.
        /// </summary>
        /// <param name="listenerCount">Number of HTTP listeners. Minimum 1, maximum 16.</param>
        /// <param name="originsPerGroup">Stub origins per group. Minimum 1, maximum 8.</param>
        /// <param name="portBase">First port of the block. HTTP listeners use <c>portBase</c> onward, TCP listeners
        /// <c>portBase + 50</c> onward (the one with no endpoint <c>portBase + 59</c>), the management API
        /// <c>portBase + 90</c>, HTTP stubs <c>portBase + 100</c> onward, TCP stubs <c>portBase + 250</c> onward. Keep the
        /// block below the OS ephemeral range.</param>
        /// <param name="tcpListenerCount">Plain TCP listeners (<c>resp</c>, <c>mcp-tcp</c>, then <c>tcp2</c> onward).
        /// Minimum 0 (no TCP listeners at all), maximum 8. When above 0, the PROXY v2 listener and the listener with no
        /// endpoint are added too.</param>
        /// <returns>The topology. Never null.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when a count or the port base is out of range.</exception>
        public static BenchTopology Build(int listenerCount, int originsPerGroup, int portBase, int tcpListenerCount)
        {
            if (listenerCount < 1 || listenerCount > 16) throw new ArgumentOutOfRangeException(nameof(listenerCount));
            if (originsPerGroup < 1 || originsPerGroup > 8) throw new ArgumentOutOfRangeException(nameof(originsPerGroup));
            if (portBase < 1024 || portBase > 65000) throw new ArgumentOutOfRangeException(nameof(portBase));
            if (tcpListenerCount < 0 || tcpListenerCount > 8) throw new ArgumentOutOfRangeException(nameof(tcpListenerCount));

            BenchTopology topology = new BenchTopology();
            topology.ManagementPort = portBase + 90;
            int nextOriginPort = portBase + 100;

            for (int i = 0; i < listenerCount; i++)
            {
                string id = i < _ListenerNames.Length ? _ListenerNames[i] : "http" + i;
                topology.HttpListeners.Add(new TopologyListener { Id = id, Port = portBase + i, GroupId = id });

                TopologyGroup group = new TopologyGroup { Id = id };
                group.ListenerIds.Add(id);
                for (int o = 0; o < originsPerGroup; o++)
                    group.Origins.Add(new TopologyOrigin { Id = id + "-" + (char)('a' + o), GroupId = id, Port = nextOriginPort++ });
                topology.Groups.Add(group);
            }

            TopologyGroup shared = new TopologyGroup { Id = SharedGroupId };
            for (int o = 0; o < originsPerGroup; o++)
                shared.Origins.Add(new TopologyOrigin { Id = SharedGroupId + "-" + (char)('a' + o), GroupId = SharedGroupId, Port = nextOriginPort++ });
            topology.Groups.Add(shared);

            if (tcpListenerCount > 0)
            {
                int nextTcpOriginPort = portBase + 250;
                for (int i = 0; i <= tcpListenerCount; i++)
                {
                    bool proxyV2 = i == tcpListenerCount;
                    string id = proxyV2 ? ProxyV2ListenerId : (i < _TcpListenerNames.Length ? _TcpListenerNames[i] : "tcp" + i);
                    topology.TcpListeners.Add(new TopologyTcpListener { Id = id, Port = portBase + 50 + i, GroupId = id, ProxyProtocolV2 = proxyV2 });

                    TopologyGroup group = new TopologyGroup { Id = id };
                    group.ListenerIds.Add(id);
                    for (int o = 0; o < originsPerGroup; o++)
                        group.Origins.Add(new TopologyOrigin { Id = id + "-" + (char)('a' + o), GroupId = id, Port = nextTcpOriginPort++ });
                    topology.TcpGroups.Add(group);
                }
                topology.TcpListeners.Add(new TopologyTcpListener { Id = NoEndpointListenerId, Port = portBase + 59, GroupId = "" });
            }

            return topology;
        }

        /// <summary>
        /// Find a group.
        /// </summary>
        /// <param name="groupId">Group identifier.</param>
        /// <returns>The group.</returns>
        /// <exception cref="KeyNotFoundException">Thrown when there is no such group.</exception>
        public TopologyGroup Group(string groupId)
        {
            TopologyGroup? group = Groups.FirstOrDefault(g => g.Id == groupId);
            if (group == null) throw new KeyNotFoundException("No topology group '" + groupId + "'.");
            return group;
        }

        /// <summary>
        /// Find a TCP group.
        /// </summary>
        /// <param name="groupId">Group identifier.</param>
        /// <returns>The group.</returns>
        /// <exception cref="KeyNotFoundException">Thrown when there is no such group.</exception>
        public TopologyGroup TcpGroup(string groupId)
        {
            TopologyGroup? group = TcpGroups.FirstOrDefault(g => g.Id == groupId);
            if (group == null) throw new KeyNotFoundException("No TCP topology group '" + groupId + "'.");
            return group;
        }

        /// <summary>
        /// Every HTTP origin in every HTTP group.
        /// </summary>
        /// <returns>Origins. Never null.</returns>
        public List<TopologyOrigin> AllOrigins()
        {
            return Groups.SelectMany(g => g.Origins).ToList();
        }

        /// <summary>
        /// Every TCP origin in every TCP group.
        /// </summary>
        /// <returns>Origins. Never null.</returns>
        public List<TopologyOrigin> AllTcpOrigins()
        {
            return TcpGroups.SelectMany(g => g.Origins).ToList();
        }

        /// <summary>
        /// The plain TCP listeners: those with an endpoint and no PROXY protocol header.
        /// </summary>
        /// <returns>Listeners. Never null.</returns>
        public List<TopologyTcpListener> PlainTcpListeners()
        {
            return TcpListeners.Where(l => l.HasEndpoint && !l.ProxyProtocolV2).ToList();
        }

        /// <summary>
        /// The TCP listeners whose endpoint sends a PROXY protocol v2 header.
        /// </summary>
        /// <returns>Listeners. Never null.</returns>
        public List<TopologyTcpListener> ProxyV2TcpListeners()
        {
            return TcpListeners.Where(l => l.HasEndpoint && l.ProxyProtocolV2).ToList();
        }

        /// <summary>
        /// SHA-256 (lower-case hex) of the topology's canonical JSON, recorded in reports as the dataset hash.
        /// </summary>
        /// <returns>Hex digest. Never null.</returns>
        public string Sha256()
        {
            string json = JsonSerializer.Serialize(this);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        }

        #endregion
    }
}
