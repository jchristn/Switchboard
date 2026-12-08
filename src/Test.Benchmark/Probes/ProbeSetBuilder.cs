namespace Test.Benchmark.Probes
{
    using System;
    using System.Collections.Generic;
    using Test.Benchmark.Client;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Builds the routing and integrity probe set for a topology. Deterministic: the same topology always gives the
    /// same probes, ids, and seeds.
    /// </summary>
    public static class ProbeSetBuilder
    {
        #region Public-Members

        /// <summary>
        /// Payloads at or below this size are buffered by Switchboard; larger ones are streamed (v6.0.1,
        /// <c>Constants.BufferedBodyLimit</c>).
        /// </summary>
        public const long BufferedBodyLimit = 1048576;

        #endregion

        #region Private-Members

        private static readonly long[] _DownloadSizes = new long[] { 0, 1, 1024, 65536, BufferedBodyLimit - 1, BufferedBodyLimit + 1, 4 * BufferedBodyLimit };
        private static readonly long[] _UploadSizes = new long[] { 1024, 65536, 4 * BufferedBodyLimit };
        private static readonly long[] _EchoSizes = new long[] { 1, 1024, 65536, BufferedBodyLimit - 1 };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the probe set.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <returns>Probes. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="topology"/> is null.</exception>
        public static List<Probe> Build(BenchTopology topology)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            List<Probe> probes = new List<Probe>();

            foreach (TopologyListener listener in topology.HttpListeners)
            {
                string l = listener.Id;
                probes.Add(Make(l, "route-api", ProbeKindEnum.Route, SwitchboardClient.ApiPrefix, listener.GroupId, 0, false));
                probes.Add(Make(l, "route-own-prefix", ProbeKindEnum.Route, listener.GroupId, listener.GroupId, 0, false));
                probes.Add(Make(l, "route-shared", ProbeKindEnum.Route, BenchTopology.SharedGroupId, BenchTopology.SharedGroupId, 0, false));
                probes.Add(Make(l, "route-noretry", ProbeKindEnum.Route, SwitchboardClient.NoRetryPrefix, listener.GroupId, 0, false));

                foreach (TopologyListener other in topology.HttpListeners)
                {
                    if (other.Id == listener.Id) continue;
                    Probe negative = Make(l, "negative-other-listener-prefix", ProbeKindEnum.Negative, other.GroupId, null, 0, false);
                    negative.Id = l + "/negative-prefix-" + other.GroupId;
                    probes.Add(negative);
                }
                probes.Add(Make(l, "negative-unknown-prefix", ProbeKindEnum.Negative, "nowhere", null, 0, false));

                foreach (long size in _DownloadSizes)
                {
                    string type = size > BufferedBodyLimit ? "download-large-streamed" : "download-buffered";
                    probes.Add(Make(l, type, ProbeKindEnum.Download, SwitchboardClient.ApiPrefix, listener.GroupId, size, false));
                }
                probes.Add(Make(l, "download-large-chunked", ProbeKindEnum.Download, SwitchboardClient.ApiPrefix, listener.GroupId, 4 * BufferedBodyLimit, true));
                probes.Add(Make(l, "download-shared", ProbeKindEnum.Download, BenchTopology.SharedGroupId, BenchTopology.SharedGroupId, 65536, false));

                foreach (long size in _UploadSizes)
                {
                    string type = size > BufferedBodyLimit ? "upload-large-streamed" : "upload-buffered";
                    probes.Add(Make(l, type, ProbeKindEnum.Upload, SwitchboardClient.ApiPrefix, listener.GroupId, size, false));
                }
                probes.Add(Make(l, "upload-large-chunked", ProbeKindEnum.Upload, SwitchboardClient.ApiPrefix, listener.GroupId, 4 * BufferedBodyLimit, true));
                probes.Add(Make(l, "upload-small-chunked", ProbeKindEnum.Upload, SwitchboardClient.ApiPrefix, listener.GroupId, 1024, true));

                foreach (long size in _EchoSizes)
                    probes.Add(Make(l, "echo", ProbeKindEnum.Echo, SwitchboardClient.ApiPrefix, listener.GroupId, size, false));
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

        private static Probe Make(string listenerId, string type, ProbeKindEnum kind, string prefix, string? expectedGroup, long size, bool chunked)
        {
            string id = listenerId + "/" + type + (kind == ProbeKindEnum.Route || kind == ProbeKindEnum.Negative ? "" : "-" + size + (chunked ? "-chunked" : ""));
            return new Probe
            {
                Id = id,
                Type = type,
                Category = listenerId,
                Kind = kind,
                ListenerId = listenerId,
                Prefix = prefix,
                ExpectedGroup = expectedGroup,
                Negative = kind == ProbeKindEnum.Negative,
                Size = size,
                Chunked = chunked
            };
        }

        #endregion
    }
}
