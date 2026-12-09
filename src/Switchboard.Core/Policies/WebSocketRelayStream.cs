#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One side of an intercepted WebSocket connection, as the message relay reads and writes it: bytes the upgrade
    /// handshake already read past the response head are returned first, then the inner stream's. Every read is reported
    /// to a callback (byte counts and idle tracking). Writes go straight to the inner stream and are flushed. Disposing does not dispose
    /// the inner stream; its owner does. One reader and one writer at a time, as <c>WebSocket.CreateFromStream</c> uses it.
    /// </summary>
    internal sealed class WebSocketRelayStream : Stream
    {
        #region Public-Members

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        #endregion

        #region Private-Members

        private readonly Stream _Inner;
        private readonly byte[]? _Prefix;
        private int _PrefixOffset = 0;
        private readonly Action<int>? _OnRead;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">Inner stream.</param>
        /// <param name="prefix">Bytes to return before the inner stream's; null or empty for none.</param>
        /// <param name="onRead">Called with the byte count of every read that returned data; must not throw. May be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when inner is null.</exception>
        internal WebSocketRelayStream(Stream inner, byte[]? prefix, Action<int>? onRead)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _Prefix = prefix != null && prefix.Length > 0 ? prefix : null;
            _OnRead = onRead;
        }

        #endregion

        #region Public-Methods

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read;
            if (_Prefix != null && _PrefixOffset < _Prefix.Length)
            {
                read = Math.Min(buffer.Length, _Prefix.Length - _PrefixOffset);
                _Prefix.AsMemory(_PrefixOffset, read).CopyTo(buffer);
                _PrefixOffset += read;
            }
            else
            {
                read = await _Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            if (read > 0) _OnRead?.Invoke(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        // Every write is flushed: the connection stream may buffer, and a WebSocket frame must leave at once.
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _Inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            await _Inner.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _Inner.Write(buffer, offset, count);
            _Inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return _Inner.FlushAsync(cancellationToken);
        }

        public override void Flush()
        {
            _Inner.Flush();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        #endregion
    }
}
