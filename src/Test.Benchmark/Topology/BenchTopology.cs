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
    /// Each group has two stub origins. Fully determined by the listener count, the port base, and the origins per group,
    /// so the topology hash in a report identifies it.
    /// </summary>
    /// <remarks>
    /// TODO (TCP, V7_PLAN.md T1 to T3): add <c>TcpListeners</c> and TCP groups here when the TCP proxy lands. The
    /// settings writer and the stub farm take their lists from this class, so a TCP scenario only adds data here, a
    /// TCP stub in <c>Stub/</c>, and a runner.
    /// </remarks>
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
        /// Port of Switchboard's management listener.
        /// </summary>
        public int ManagementPort { get; set; } = 0;

        /// <summary>
        /// Identifier of the group that serves every listener.
        /// </summary>
        public const string SharedGroupId = "shared";

        #endregion

        #region Private-Members

        private static readonly string[] _ListenerNames = new string[] { "rest", "s3", "ws", "mcp" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the topology.
        /// </summary>
        /// <param name="listenerCount">Number of HTTP listeners. Minimum 1, maximum 16.</param>
        /// <param name="originsPerGroup">Stub origins per group. Minimum 1, maximum 8.</param>
        /// <param name="portBase">First port of the block. Listeners use <c>portBase</c> onward, the management API
        /// <c>portBase + 90</c>, stubs <c>portBase + 100</c> onward. Keep the block below the OS ephemeral range.</param>
        /// <returns>The topology. Never null.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when a count or the port base is out of range.</exception>
        public static BenchTopology Build(int listenerCount, int originsPerGroup, int portBase)
        {
            if (listenerCount < 1 || listenerCount > 16) throw new ArgumentOutOfRangeException(nameof(listenerCount));
            if (originsPerGroup < 1 || originsPerGroup > 8) throw new ArgumentOutOfRangeException(nameof(originsPerGroup));
            if (portBase < 1024 || portBase > 65000) throw new ArgumentOutOfRangeException(nameof(portBase));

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
        /// Every origin in every group.
        /// </summary>
        /// <returns>Origins. Never null.</returns>
        public List<TopologyOrigin> AllOrigins()
        {
            return Groups.SelectMany(g => g.Origins).ToList();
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
