#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.IO;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A response body without a <c>Content-Length</c> read into memory for a <see cref="GatewayResponseModeEnum.Buffered"/>
    /// transform (<see cref="GatewayDecision.BufferUnknownLength"/>, plan item SB-2): up to the limit plus one byte, each read
    /// reserved from the hook buffer budget first (plan item SB-5). When the
    /// body ended within the limit, <see cref="Complete"/> is true and <see cref="Body"/> is all of it. Otherwise
    /// <see cref="Replay"/> returns a stream that yields the bytes already read, byte for byte, and then the rest of the
    /// origin's body. <see cref="ReadAsync(HttpContent, long, HookBufferLease, CancellationToken)"/> is the one place such a body is allocated. Not thread-safe; one per response.
    /// </summary>
    internal sealed class UnknownLengthBody
    {
        #region Internal-Members

        /// <summary>
        /// True when the whole body was read (it ended within the limit).
        /// </summary>
        internal bool Complete { get; private set; } = false;

        /// <summary>
        /// The bytes read: the whole body when <see cref="Complete"/>, else the first limit plus one bytes (or fewer, when
        /// <see cref="OverBudget"/>).
        /// </summary>
        internal byte[] Body { get; private set; } = Array.Empty<byte>();

        /// <summary>
        /// True when the reading stopped because the hook buffer budget could not hold the next read (plan item SB-5).
        /// </summary>
        internal bool OverBudget { get; private set; } = false;

        #endregion

        #region Private-Members

        private Stream? _Rest = null;

        #endregion

        #region Constructors-and-Factories

        private UnknownLengthBody()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read a body of unknown length, up to <paramref name="limit"/> plus one byte, reserving nothing.
        /// </summary>
        /// <param name="content">The origin response's content.</param>
        /// <param name="limit">Largest body that counts as complete, in bytes.</param>
        /// <param name="token">Token; the response timeout.</param>
        /// <returns>What was read.</returns>
        internal static Task<UnknownLengthBody> ReadAsync(HttpContent content, long limit, CancellationToken token)
        {
            return ReadAsync(content, limit, null, token);
        }

        /// <summary>
        /// Read a body of unknown length, up to <paramref name="limit"/> plus one byte.
        /// </summary>
        /// <param name="content">The origin response's content.</param>
        /// <param name="limit">Largest body that counts as complete, in bytes.</param>
        /// <param name="lease">Hook buffer reservation (plan item SB-5): grown by the size of each read before it is made,
        /// and set to the bytes held after it. A refused growth stops the reading as the limit does (<see cref="OverBudget"/>);
        /// null reserves nothing.</param>
        /// <param name="token">Token; the response timeout.</param>
        /// <returns>What was read.</returns>
        internal static async Task<UnknownLengthBody> ReadAsync(HttpContent content, long limit, HookBufferLease? lease, CancellationToken token)
        {
            UnknownLengthBody result = new UnknownLengthBody();
            Stream stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            long cap = limit + 1;
            using (MemoryStream held = new MemoryStream((int)Math.Min(cap, 65536)))
            {
                byte[] buffer = new byte[16384];
                bool ended = false;
                while (held.Length < cap)
                {
                    int want = (int)Math.Min(buffer.Length, cap - held.Length);
                    if (lease != null && !lease.TryResize(held.Length + want))
                    {
                        result.OverBudget = true;
                        break;
                    }
                    int read = await stream.ReadAsync(buffer.AsMemory(0, want), token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        ended = true;
                        lease?.TryResize(held.Length);
                        break;
                    }
                    held.Write(buffer, 0, read);
                    lease?.TryResize(held.Length);
                }

                result.Body = held.ToArray();
                result.Complete = ended;
            }
            result._Rest = result.Complete ? null : stream;
            return result;
        }

        /// <summary>
        /// A stream of the whole body: the bytes already read, then the rest from the origin. Only for a body that was
        /// not <see cref="Complete"/>.
        /// </summary>
        /// <returns>The stream; disposing it does not dispose the origin's stream.</returns>
        internal Stream Replay()
        {
            return new PrefixedReadStream(Body, _Rest ?? Stream.Null);
        }

        #endregion
    }

    /// <summary>
    /// A read-only stream that yields a prefix and then another stream's bytes. Not thread-safe.
    /// </summary>
    internal sealed class PrefixedReadStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        #endregion

        #region Private-Members

        private readonly byte[] _Prefix;
        private readonly Stream _Inner;
        private int _Offset = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="prefix">Bytes yielded first.</param>
        /// <param name="inner">Stream read after the prefix; not disposed by this stream.</param>
        internal PrefixedReadStream(byte[] prefix, Stream inner)
        {
            _Prefix = prefix ?? Array.Empty<byte>();
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_Offset < _Prefix.Length) return TakePrefix(buffer.AsSpan(offset, count));
            return _Inner.Read(buffer, offset, count);
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_Offset < _Prefix.Length) return new ValueTask<int>(TakePrefix(buffer.Span));
            return _Inner.ReadAsync(buffer, cancellationToken);
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        #endregion

        #region Private-Methods

        private int TakePrefix(Span<byte> destination)
        {
            int n = Math.Min(destination.Length, _Prefix.Length - _Offset);
            _Prefix.AsSpan(_Offset, n).CopyTo(destination);
            _Offset += n;
            return n;
        }

        #endregion
    }
}
