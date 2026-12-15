#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;
    using Touchstone.Core;

    /// <summary>
    /// 7.2.2 SB-11: a read or write on the TCP proxy's socket stream that has to wait no longer allocates its async
    /// state on every call (pooled method builders). Each test forces the waiting path (the read is issued before the
    /// peer sends; the write fills small socket buffers) and counts only calls that did wait, measured on the calling
    /// thread, where the state machine box is allocated. Behavior is pinned alongside: prefix bytes first, FIN noted,
    /// errors as <see cref="IOException"/>, cancellation as <see cref="OperationCanceledException"/>.
    /// </summary>
    public static class V72TcpStreamAllocationSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites (they bind loopback sockets).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntId = "V72Int_TcpStreamAllocation";
        private const int WarmUp = 1000;
        private const int Measured = 5000;

        // Bytes per waiting call allowed on the calling thread: 0 measured in Release, about 180 through 7.2.1. A Debug
        // build compiles async state machines as classes, which always allocate, so the measurement needs Release.
        private const double MaxBytesPerWait = 16;

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.2.2 TCP socket stream allocations (integration)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(suiteId: IntId, caseId: "ReadWaitAllocations",
                    displayName: "A ReadAsync that has to wait allocates nothing on the calling thread (Release build of Switchboard.Core)",
                    executeAsync: ReadWaitAllocationsAsync, tags: null, skipReason: DebugSkipReason()),
                new TestCaseDescriptor(suiteId: IntId, caseId: "WriteWaitAllocations",
                    displayName: "A WriteAsync that has to wait (full socket buffers) allocates nothing on the calling thread (Release build of Switchboard.Core)",
                    executeAsync: WriteWaitAllocationsAsync, tags: null, skipReason: DebugSkipReason()),
                new TestCaseDescriptor(IntId, "Semantics",
                    "Prefix bytes first, a zero-length read returns 0, FIN is a 0-byte read, cancellation and resets surface as before",
                    SemanticsAsync)
            });
        }

        private static string? DebugSkipReason()
        {
            DebuggableAttribute? debuggable = (DebuggableAttribute?)Attribute.GetCustomAttribute(typeof(TcpRelay).Assembly, typeof(DebuggableAttribute));
            if (debuggable != null && debuggable.IsJITOptimizerDisabled)
                return "Switchboard.Core is a Debug build, whose async state machines are classes that always allocate; run with -c Release";
            return null;
        }

        private static async Task ReadWaitAllocationsAsync(CancellationToken token)
        {
            using SocketPair pair = await SocketPair.CreateAsync(token).ConfigureAwait(false);
            using TcpProxyConnection connection = new TcpProxyConnection(1, "test", pair.Accepted, CancellationToken.None);
            using TcpSocketStream stream = new TcpSocketStream(pair.Accepted, connection, true, true, true, default, default, null);
            byte[] buffer = new byte[16];
            byte[] one = new byte[] { 0x2A };
            Memory<byte> memory = buffer;

            double best = Double.MaxValue;
            int waited = 0;
            for (int round = 0; round < 3; round++)
            {
                long bytes = 0;
                waited = 0;
                int total = round == 0 ? WarmUp + Measured : Measured;
                for (int i = 0; i < total; i++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    ValueTask<int> pending = stream.ReadAsync(memory, CancellationToken.None);
                    long after = GC.GetAllocatedBytesForCurrentThread();
                    bool wait = !pending.IsCompleted;
                    pair.Connected.Send(one);
                    int read = await pending.ConfigureAwait(false);
                    if (read != 1) throw new InvalidOperationException("read " + read + " bytes");
                    if (round == 0 && i < WarmUp) continue;
                    if (!wait) continue;
                    waited++;
                    bytes += after - before;
                }
                if (waited > 0) best = Math.Min(best, (double)bytes / waited);
            }
            Console.WriteLine("    waiting reads: " + waited + " of " + Measured + ", " + best.ToString("F1") + " bytes per waiting read");
            Check.True(waited >= Measured * 9 / 10, "at least 90% of reads waited (" + waited + ")");
            Check.True(best <= MaxBytesPerWait, "bytes per waiting read " + best.ToString("F1") + " <= " + MaxBytesPerWait);
        }

        private static async Task WriteWaitAllocationsAsync(CancellationToken token)
        {
            using SocketPair pair = await SocketPair.CreateAsync(token).ConfigureAwait(false);
            // Far smaller than a chunk, so writes wait, but not smaller than a loopback segment (64 KB on Linux): below that,
            // the sender waits for the kernel's persist timer and each chunk takes seconds.
            pair.Accepted.SendBufferSize = 65536;
            pair.Connected.ReceiveBufferSize = 65536;
            using TcpProxyConnection connection = new TcpProxyConnection(1, "test", pair.Accepted, CancellationToken.None);
            using TcpSocketStream stream = new TcpSocketStream(pair.Accepted, connection, true, true, true, default, default, null);
            byte[] chunk = new byte[256 * 1024];
            byte[] sink = new byte[64 * 1024];

            double best = Double.MaxValue;
            int waited = 0;
            int attempts = 0;
            for (int round = 0; round < 4; round++)
            {
                long bytes = 0;
                waited = 0;
                attempts = 0;
                for (int i = 0; i < 200; i++)
                {
                    attempts++;
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    ValueTask pending = stream.WriteAsync(chunk, CancellationToken.None);
                    long after = GC.GetAllocatedBytesForCurrentThread();
                    bool wait = !pending.IsCompleted;
                    int drained = 0;
                    while (drained < chunk.Length)
                    {
                        int n = await pair.Connected.ReceiveAsync(sink, SocketFlags.None, token).ConfigureAwait(false);
                        if (n == 0) throw new InvalidOperationException("peer closed");
                        drained += n;
                    }
                    await pending.ConfigureAwait(false);
                    if (round == 0) continue;
                    if (!wait) continue;
                    waited++;
                    bytes += after - before;
                }
                if (round > 0 && waited > 0) best = Math.Min(best, (double)bytes / waited);
            }
            Console.WriteLine("    waiting writes: " + waited + " of " + attempts + ", " + best.ToString("F1") + " bytes per waiting write");
            Check.True(waited >= attempts * 9 / 10, "at least 90% of writes waited (" + waited + ")");
            Check.True(best <= MaxBytesPerWait, "bytes per waiting write " + best.ToString("F1") + " <= " + MaxBytesPerWait);
        }

        private static async Task SemanticsAsync(CancellationToken token)
        {
            using (SocketPair pair = await SocketPair.CreateAsync(token).ConfigureAwait(false))
            {
                using TcpProxyConnection connection = new TcpProxyConnection(1, "test", pair.Accepted, CancellationToken.None);
                using TcpSocketStream stream = new TcpSocketStream(pair.Accepted, connection, true, true, true, default, default, new byte[] { 1, 2, 3 });
                byte[] buffer = new byte[8];
                Check.Equal(0, await stream.ReadAsync(Memory<byte>.Empty, token).ConfigureAwait(false), "zero-length read");
                Check.Equal(2, await stream.ReadAsync(buffer.AsMemory(0, 2), token).ConfigureAwait(false), "prefix part 1");
                Check.Equal(1, await stream.ReadAsync(buffer, token).ConfigureAwait(false), "prefix part 2");
                Check.Equal(3, (int)buffer[0], "prefix byte order");

                pair.Connected.Send(new byte[] { 9, 9 });
                Check.Equal(2, await stream.ReadAsync(buffer, token).ConfigureAwait(false), "socket bytes after prefix");
                Check.Equal(5L, connection.BytesClientToOrigin, "client bytes counted, prefix included");

                await stream.WriteAsync(new byte[] { 7, 7, 7, 7 }, token).ConfigureAwait(false);
                Check.Equal(4L, connection.BytesOriginToClient, "written bytes counted");

                using CancellationTokenSource cts = new CancellationTokenSource();
                ValueTask<int> pending = stream.ReadAsync(buffer, cts.Token);
                cts.Cancel();
                try
                {
                    await pending.ConfigureAwait(false);
                    Check.True(false, "cancelled read should throw");
                }
                catch (OperationCanceledException e)
                {
                    Check.True(e.CancellationToken == cts.Token, "cancellation carries the token");
                }

                pair.Connected.Shutdown(SocketShutdown.Send);
                Check.Equal(0, await stream.ReadAsync(buffer, token).ConfigureAwait(false), "FIN is a 0-byte read");
            }

            using (SocketPair pair = await SocketPair.CreateAsync(token).ConfigureAwait(false))
            {
                using TcpProxyConnection connection = new TcpProxyConnection(1, "test", pair.Accepted, CancellationToken.None);
                using TcpSocketStream stream = new TcpSocketStream(pair.Accepted, connection, true, true, true, default, default, null);
                ValueTask<int> pending = stream.ReadAsync(new byte[8], token);
                pair.Connected.LingerState = new LingerOption(true, 0);
                pair.Connected.Close();
                try
                {
                    await pending.ConfigureAwait(false);
                    Check.True(false, "reset read should throw");
                }
                catch (IOException)
                {
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class SocketPair : IDisposable
        {
            public Socket Accepted { get; private set; } = null!;

            public Socket Connected { get; private set; } = null!;

            public static async Task<SocketPair> CreateAsync(CancellationToken token)
            {
                using Socket listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                listener.Listen(1);
                Socket connected = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                Task<Socket> accept = listener.AcceptAsync(token).AsTask();
                await connected.ConnectAsync(listener.LocalEndPoint!, token).ConfigureAwait(false);
                Socket accepted = await accept.ConfigureAwait(false);
                accepted.NoDelay = true;
                return new SocketPair { Accepted = accepted, Connected = connected };
            }

            public void Dispose()
            {
                try { Connected.Dispose(); } catch (ObjectDisposedException) { }
                try { Accepted.Dispose(); } catch (ObjectDisposedException) { }
            }
        }

        #endregion
    }
}
