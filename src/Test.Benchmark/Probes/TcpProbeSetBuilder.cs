namespace Test.Benchmark.Probes
{
    using System;
    using System.Collections.Generic;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Builds the TCP routing and integrity probe set. Deterministic: the same topology always gives the same probes,
    /// ids, and seeds.
    /// </summary>
    /// <remarks>
    /// Per TCP listener with an endpoint:
    /// <list type="bullet">
    /// <item><c>route-greeting</c> (Route): the greeting comes from the listener's own group.</item>
    /// <item><c>proxy-v2-header</c> or <c>proxy-none</c> (ProxyHeader): the origin received a PROXY v2 header naming
    /// the client's address and port, the listener's address and port, and the listener identifier, or no header.</item>
    /// <item><c>echo</c> and <c>echo-large</c> (Echo): seeded bytes sent, the client half-closes, every byte comes back
    /// and then the stub's FIN. Checks both directions and half-close in each.</item>
    /// <item><c>upload</c> and <c>upload-large</c> (Upload): seeded bytes sent, the client half-closes, the stub answers
    /// with the length and SHA-256 it received (the origin keeps sending after the client's FIN).</item>
    /// <item><c>download</c> and <c>download-large</c> (Download): the stub sends seeded bytes and closes.</item>
    /// </list>
    /// Plus <c>negative-no-endpoint</c> on the listener with no endpoint: Switchboard must close the connection with no
    /// stub reached.
    /// </remarks>
    public static class TcpProbeSetBuilder
    {
        #region Public-Members

        /// <summary>
        /// Sizes at or above this are typed <c>-large</c>.
        /// </summary>
        public const long LargeSize = 1048576;

        #endregion

        #region Private-Members

        private static readonly long[] _EchoSizes = new long[] { 1, 1024, 65536, LargeSize, 64 * LargeSize };
        private static readonly long[] _UploadSizes = new long[] { 1024, 4 * LargeSize };
        private static readonly long[] _DownloadSizes = new long[] { 0, 1, 65536, 4 * LargeSize };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the probe set.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <returns>Probes; empty when the topology has no TCP listeners. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="topology"/> is null.</exception>
        public static List<Probe> Build(BenchTopology topology)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            List<Probe> probes = new List<Probe>();

            foreach (TopologyTcpListener listener in topology.TcpListeners)
            {
                string l = listener.Id;
                if (!listener.HasEndpoint)
                {
                    probes.Add(Make(l, "negative-no-endpoint", ProbeKindEnum.Negative, null, 0));
                    continue;
                }

                probes.Add(Make(l, "route-greeting", ProbeKindEnum.Route, listener.GroupId, 0));
                probes.Add(Make(l, listener.ProxyProtocolV2 ? "proxy-v2-header" : "proxy-none", ProbeKindEnum.ProxyHeader, listener.GroupId, 0));
                foreach (long size in _EchoSizes)
                    probes.Add(Make(l, size >= LargeSize ? "echo-large" : "echo", ProbeKindEnum.Echo, listener.GroupId, size));
                foreach (long size in _UploadSizes)
                    probes.Add(Make(l, size >= LargeSize ? "upload-large" : "upload", ProbeKindEnum.Upload, listener.GroupId, size));
                foreach (long size in _DownloadSizes)
                    probes.Add(Make(l, size >= LargeSize ? "download-large" : "download", ProbeKindEnum.Download, listener.GroupId, size));
            }

            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (Probe p in probes)
            {
                if (!ids.Add(p.Id)) throw new InvalidOperationException("Duplicate probe id " + p.Id + ".");
                p.Seed = PayloadGenerator.Fnv1a(p.Id);
            }
            return probes;
        }

        #endregion

        #region Private-Methods

        private static Probe Make(string listenerId, string type, ProbeKindEnum kind, string? expectedGroup, long size)
        {
            bool payload = kind == ProbeKindEnum.Echo || kind == ProbeKindEnum.Upload || kind == ProbeKindEnum.Download;
            return new Probe
            {
                Id = "tcp/" + listenerId + "/" + (payload ? kind.ToString().ToLowerInvariant() + "-" + size : type),
                Type = type,
                Category = listenerId,
                Kind = kind,
                ListenerId = listenerId,
                Prefix = "",
                ExpectedGroup = expectedGroup,
                Negative = kind == ProbeKindEnum.Negative,
                Size = size
            };
        }

        #endregion
    }
}
