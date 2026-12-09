namespace Test.Benchmark.Sut
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Load;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Topology;

    /// <summary>
    /// The isolated stack for one run: the stub origins (in this process) and Switchboard (a child process) on the
    /// configured port block. <see cref="StartAsync"/> returns false, with <see cref="IncompleteReason"/> set, when the
    /// server never becomes ready or an origin is never reached through it; callers then exit with
    /// <see cref="ExitCodes.Incomplete"/>. Not thread safe for start and dispose.
    /// </summary>
    public sealed class BenchStack : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Topology. Never null.
        /// </summary>
        public BenchTopology Topology { get; }

        /// <summary>
        /// Options. Never null.
        /// </summary>
        public StackOptions Options { get; }

        /// <summary>
        /// Stub origins. Never null.
        /// </summary>
        public StubFarm Stubs { get; }

        /// <summary>
        /// The server process, or null when the run uses only the reference arm.
        /// </summary>
        public ServerProcess? Server { get; private set; } = null;

        /// <summary>
        /// Why the stack did not come up, or null.
        /// </summary>
        public string? IncompleteReason { get; private set; } = null;

        /// <summary>
        /// Milliseconds from starting the server process to every listener answering readiness.
        /// </summary>
        public double ServerReadyMs { get; private set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a stack definition.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is null.</exception>
        public BenchStack(StackOptions options)
        {
            Options = options ?? throw new ArgumentNullException(nameof(options));
            Topology = BenchTopology.Build(options.Listeners, options.OriginsPerGroup, options.PortBase, options.TcpListeners);
            Stubs = new StubFarm(Topology);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the stubs and, unless <paramref name="withServer"/> is false, the server; wait until every listener is
        /// ready and every origin has answered through Switchboard.
        /// </summary>
        /// <param name="context">Context (for the run directory).</param>
        /// <param name="client">HTTP client used for readiness checks.</param>
        /// <param name="withServer">False to start only the stubs.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the stack is complete.</returns>
        public async Task<bool> StartAsync(BenchmarkContext context, HttpClient client, bool withServer, CancellationToken token)
        {
            try
            {
                await Stubs.StartAsync(token).ConfigureAwait(false);
            }
            catch (IOException e)
            {
                IncompleteReason = "A stub origin could not bind its port in the block from " + Options.PortBase
                    + " (is another run, or a leftover Switchboard.Server, still holding it?): " + e.Message;
                return false;
            }
            if (!withServer) return true;

            List<string> serverArguments = new List<string>();
            if (Options.UsesBenchmarkHost) serverArguments.Add("--hooks=" + Options.Hooks);
            Server = new ServerProcess(Options.ServerAssembly, Path.Combine(context.RunDirectory, "server"), serverArguments);
            Stopwatch sw = Stopwatch.StartNew();
            await Server.StartAsync(SwitchboardSettingsBuilder.Build(Topology, Options), token).ConfigureAwait(false);

            DateTime deadline = DateTime.UtcNow.AddSeconds(Options.StartupTimeoutSeconds);
            foreach (TopologyListener listener in Topology.HttpListeners)
            {
                if (!await WaitForStatusAsync(client, SwitchboardClient.ReadyUrl(listener), deadline, token).ConfigureAwait(false))
                {
                    IncompleteReason = "Listener " + listener.Id + " (" + listener.BaseUrl + ") never answered " + SwitchboardClient.ReadyPath
                        + " with 200. Server output:\n" + Server.Tail(20);
                    return false;
                }
            }
            ServerReadyMs = sw.Elapsed.TotalMilliseconds;

            foreach (TopologyListener listener in Topology.HttpListeners)
            {
                string? missing = await WaitForOriginsAsync(client, listener, SwitchboardClient.ApiPrefix, Topology.Group(listener.GroupId), deadline, token).ConfigureAwait(false);
                if (missing != null)
                {
                    IncompleteReason = missing;
                    return false;
                }
            }

            string? sharedMissing = await WaitForOriginsAsync(client, Topology.HttpListeners[0], BenchTopology.SharedGroupId,
                Topology.Group(BenchTopology.SharedGroupId), deadline, token).ConfigureAwait(false);
            if (sharedMissing != null)
            {
                IncompleteReason = sharedMissing;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Wait until every origin of a group has answered through a listener route.
        /// </summary>
        /// <param name="client">HTTP client.</param>
        /// <param name="listener">Listener.</param>
        /// <param name="prefix">Route prefix.</param>
        /// <param name="group">Group expected to answer.</param>
        /// <param name="deadline">Give up at this time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when every origin answered, else a message naming the ones that did not.</returns>
        public static async Task<string?> WaitForOriginsAsync(HttpClient client, TopologyListener listener, string prefix, TopologyGroup group, DateTime deadline, CancellationToken token)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string url = SwitchboardClient.ListenerUrl(listener, prefix, "warmup", StubProtocol.Query(StubProtocol.OpSmall, 0, 0, false));
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using (HttpResponseMessage response = await client.GetAsync(url, token).ConfigureAwait(false))
                    {
                        if (response.IsSuccessStatusCode && response.Headers.TryGetValues(StubProtocol.StubIdHeader, out IEnumerable<string>? ids))
                            seen.Add(ids.First());
                    }
                }
                catch (HttpRequestException)
                {
                }
                catch (TaskCanceledException) when (!token.IsCancellationRequested)
                {
                }

                if (group.Origins.All(o => seen.Contains(o.Id))) return null;
                await Task.Delay(100, token).ConfigureAwait(false);
            }

            List<string> missing = group.Origins.Where(o => !seen.Contains(o.Id)).Select(o => o.Id).ToList();
            return "Origins never reached through listener " + listener.Id + " /" + prefix + "/: " + String.Join(", ", missing);
        }

        /// <summary>
        /// Wait until every TCP listener is usable: each one with an endpoint has relayed a connection to every origin of
        /// its group, and the one with no endpoint accepts connections. Call after <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when every TCP listener is usable, else a message naming what is not.</returns>
        public async Task<string?> WaitForTcpAsync(CancellationToken token)
        {
            if (Topology.TcpListeners.Count == 0) return "The topology has no TCP listeners (--tcp-listeners 0).";
            DateTime deadline = DateTime.UtcNow.AddSeconds(Options.StartupTimeoutSeconds);
            foreach (TopologyTcpListener listener in Topology.TcpListeners)
            {
                string? missing;
                if (listener.HasEndpoint)
                {
                    string? header = Options.InboundProxyV2 && !listener.ProxyProtocolV2 ? listener.Id : null;
                    missing = await WaitForTcpOriginsAsync(listener, Topology.TcpGroup(listener.GroupId), deadline, token, header).ConfigureAwait(false);
                }
                else
                {
                    missing = "TCP listener " + listener.Id + " (port " + listener.Port + ") never accepted a connection.";
                    while (DateTime.UtcNow < deadline)
                    {
                        using (TcpStubConnection c = await TcpStubConnection.OpenAsync(new IPEndPoint(IPAddress.Loopback, listener.Port), null, 2000, token).ConfigureAwait(false))
                        {
                            if (c.ConnectMs > 0 && c.Error != "socket-ConnectionRefused")
                            {
                                missing = null;
                                break;
                            }
                        }
                        await Task.Delay(100, token).ConfigureAwait(false);
                    }
                }
                if (missing != null) return missing + (Server != null ? " Server output:\n" + Server.Tail(20) : "");
            }
            return null;
        }

        /// <summary>
        /// Wait until every origin of a TCP group has greeted a connection made through a TCP listener.
        /// </summary>
        /// <param name="listener">TCP listener.</param>
        /// <param name="group">Group expected to answer.</param>
        /// <param name="deadline">Give up at this time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="inboundProxyV2ListenerId">When not null, write a PROXY v2 header (with this listener TLV) on each
        /// connection, for a listener that requires one (<see cref="StackOptions.InboundProxyV2"/>).</param>
        /// <returns>Null when every origin greeted, else a message naming the ones that did not.</returns>
        public static async Task<string?> WaitForTcpOriginsAsync(TopologyTcpListener listener, TopologyGroup group, DateTime deadline, CancellationToken token,
            string? inboundProxyV2ListenerId = null)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            IPEndPoint endpoint = new IPEndPoint(IPAddress.Loopback, listener.Port);
            while (DateTime.UtcNow < deadline)
            {
                using (TcpStubConnection c = await TcpStubConnection.OpenAsync(endpoint, inboundProxyV2ListenerId, 5000, token).ConfigureAwait(false))
                {
                    if (c.Error == null && String.Equals(c.Greeting!.GroupId, group.Id, StringComparison.Ordinal))
                    {
                        seen.Add(c.Greeting.OriginId);
                        await c.OnceAsync(Array.Empty<byte>(), 5000).ConfigureAwait(false);
                    }
                }

                if (group.Origins.All(o => seen.Contains(o.Id))) return null;
                await Task.Delay(50, token).ConfigureAwait(false);
            }

            List<string> missing = group.Origins.Where(o => !seen.Contains(o.Id)).Select(o => o.Id).ToList();
            return "TCP origins never reached through listener " + listener.Id + " (port " + listener.Port + "): " + String.Join(", ", missing) + ".";
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Server != null) await Server.DisposeAsync().ConfigureAwait(false);
            await Stubs.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static async Task<bool> WaitForStatusAsync(HttpClient client, string url, DateTime deadline, CancellationToken token)
        {
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using (HttpResponseMessage response = await client.GetAsync(url, token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode == 200) return true;
                    }
                }
                catch (HttpRequestException)
                {
                }
                catch (TaskCanceledException) when (!token.IsCancellationRequested)
                {
                }
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            return false;
        }

        #endregion
    }
}
