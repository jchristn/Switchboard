namespace Test.Benchmark.Stub
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Every stub origin of a topology, started and stopped together. Individual stubs can be stopped and restarted
    /// (failover scenarios). Not thread safe for concurrent start and stop of the farm itself.
    /// </summary>
    public sealed class StubFarm : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The stubs, in topology order. Never null.
        /// </summary>
        public IReadOnlyList<IStubOrigin> Stubs
        {
            get { return _Stubs; }
        }

        #endregion

        #region Private-Members

        private readonly List<IStubOrigin> _Stubs = new List<IStubOrigin>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create one HTTP stub per HTTP origin and one TCP stub per TCP origin in the topology (the stubs of a PROXY v2
        /// listener's group expect the header). Nothing is bound until <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="topology"/> is null.</exception>
        public StubFarm(BenchTopology topology)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            foreach (TopologyOrigin origin in topology.AllOrigins())
                _Stubs.Add(new HttpStubOrigin(origin.Id, origin.GroupId, origin.Port));
            foreach (TopologyTcpListener listener in topology.TcpListeners.Where(l => l.HasEndpoint))
            {
                foreach (TopologyOrigin origin in topology.TcpGroup(listener.GroupId).Origins)
                    _Stubs.Add(new TcpStubOrigin(origin.Id, origin.GroupId, origin.Port, listener.ProxyProtocolV2));
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start every stub.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token)
        {
            foreach (IStubOrigin stub in _Stubs) await stub.StartAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Find a stub by origin identifier.
        /// </summary>
        /// <param name="id">Origin identifier.</param>
        /// <returns>The stub.</returns>
        /// <exception cref="KeyNotFoundException">Thrown when there is no such stub.</exception>
        public IStubOrigin Get(string id)
        {
            IStubOrigin? stub = _Stubs.FirstOrDefault(s => s.Id == id);
            if (stub == null) throw new KeyNotFoundException("No stub origin '" + id + "'.");
            return stub;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            foreach (IStubOrigin stub in _Stubs) await stub.DisposeAsync().ConfigureAwait(false);
        }

        #endregion
    }
}
