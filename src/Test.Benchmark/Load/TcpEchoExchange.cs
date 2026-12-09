namespace Test.Benchmark.Load
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// The TCP connection exchange for the connect scenarios: read the stub's greeting (the right group must answer),
    /// write seeded bytes, read them back, and compare. A connection that stays open (held-connection measurement) is
    /// put in <c>ECHO</c> mode and left idle; otherwise <c>ONCE</c> makes the stub close first, so TIME_WAIT stays off
    /// the client's ephemeral ports. Thread safe.
    /// </summary>
    public class TcpEchoExchange : IConnectionExchange
    {
        #region Private-Members

        private readonly string _ExpectedGroup;
        private readonly byte[] _Payload;
        private readonly byte[] _OnceMessage;
        private readonly byte[] _EchoMessage;
        private readonly byte[]? _Preamble;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create the exchange.
        /// </summary>
        /// <param name="expectedGroup">Group that must greet.</param>
        /// <param name="size">Bytes echoed. Minimum 1.</param>
        /// <param name="preamble">Bytes written before the greeting is read, for example an inbound PROXY v2 header for a
        /// listener that requires one. Null for none.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="expectedGroup"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="size"/> is below 1.</exception>
        public TcpEchoExchange(string expectedGroup, int size, byte[]? preamble = null)
        {
            _Preamble = preamble;
            _ExpectedGroup = expectedGroup ?? throw new ArgumentNullException(nameof(expectedGroup));
            if (size < 1) throw new ArgumentOutOfRangeException(nameof(size));
            _Payload = PayloadGenerator.Generate(size, PayloadGenerator.Fnv1a("tcp-connect"));
            _OnceMessage = Concat(TcpStubProtocol.Command(TcpStubProtocol.CommandOnce, size), _Payload);
            _EchoMessage = Concat(TcpStubProtocol.Command(TcpStubProtocol.CommandEcho), _Payload);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<string?> ExchangeAsync(Stream stream, bool keepOpen, CancellationToken token)
        {
            if (_Preamble != null) await stream.WriteAsync(_Preamble, token).ConfigureAwait(false);
            TcpLineReader reader = new TcpLineReader(TcpStubProtocol.MaxLineBytes, TcpStubProtocol.MaxLineBytes);
            string? line = await reader.ReadLineAsync(stream, token).ConfigureAwait(false);
            if (line == null) return "closed-before-greeting";
            TcpGreeting? greeting = TcpGreeting.Parse(line);
            if (greeting == null) return "bad-greeting";
            if (!String.Equals(greeting.GroupId, _ExpectedGroup, StringComparison.Ordinal)) return "misroute";

            await stream.WriteAsync(keepOpen ? _EchoMessage : _OnceMessage, token).ConfigureAwait(false);
            byte[] scratch = new byte[_Payload.Length];
            if (!await TcpStubConnection.ReadExactAsync(stream, scratch, scratch.Length, token).ConfigureAwait(false)) return "short-body";
            if (!scratch.AsSpan().SequenceEqual(_Payload)) return "corrupt";
            return null;
        }

        #endregion

        #region Private-Methods

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }

        #endregion
    }
}
