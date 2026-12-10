#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Sockets;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// A stream over one socket of a TCP proxy connection (the client's or an origin's). It does the connection's
    /// bookkeeping as bytes move: byte counts and <c>switchboard_tcp_bytes_total</c>, the idle clock, the server name
    /// capture on the client's first reads, and which side ended its stream first. On the client side it returns the
    /// bytes read while looking for an optional PROXY header (<see cref="TcpProxyConnection.ClientPrefix"/>) before the
    /// socket's. Socket errors surface as <see cref="IOException"/>. Disposing the stream leaves the socket open: the
    /// connection (or <see cref="TcpOriginConnection"/>) owns it. One reader and one writer at a time.
    /// </summary>
    internal sealed class TcpSocketStream : Stream
    {
        #region Internal-Members

        internal Socket Socket => _Socket;

        internal TcpProxyConnection Connection => _Connection;

        // True for the client's socket, false for an origin's.
        internal bool IsClient => _IsClient;

        #endregion

        #region Private-Members

        private readonly Socket _Socket;
        private readonly TcpProxyConnection _Connection;
        private readonly bool _IsClient;
        private readonly bool _CountReads;
        private readonly bool _CountWrites;
        private readonly TagList _ReadTags;
        private readonly TagList _WriteTags;
        private byte[]? _Prefix;
        private int _PrefixOffset = 0;

        #endregion

        #region Constructors-and-Factories

        // countReads and countWrites choose which transfers add to the connection's byte counts and the bytes metric. A
        // read from the client and a write to an origin are client-to-origin bytes; a read from an origin and a write to
        // the client are origin-to-client bytes. A stream that counts nothing still resets the idle clock.
        internal TcpSocketStream(
            Socket socket,
            TcpProxyConnection connection,
            bool isClient,
            bool countReads,
            bool countWrites,
            TagList clientToOriginTags,
            TagList originToClientTags,
            byte[]? prefix)
        {
            _Socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _IsClient = isClient;
            _CountReads = countReads;
            _CountWrites = countWrites;
            _ReadTags = isClient ? clientToOriginTags : originToClientTags;
            _WriteTags = isClient ? originToClientTags : clientToOriginTags;
            _Prefix = prefix != null && prefix.Length > 0 ? prefix : null;
        }

        #endregion

        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => true;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException("A socket stream has no length.");

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException("A socket stream has no position.");
            set => throw new NotSupportedException("A socket stream has no position.");
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("A socket stream cannot seek.");
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException("A socket stream has no length.");
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBuffer(buffer, offset, count);
            return Read(new Span<byte>(buffer, offset, count));
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            int fromPrefix = TakePrefix(buffer);
            if (fromPrefix > 0) return fromPrefix;

            int read;
            try
            {
                read = _Socket.Receive(buffer, SocketFlags.None);
            }
            catch (SocketException e)
            {
                throw Fail("read", e);
            }
            AfterRead(buffer.Slice(0, read));
            return read;
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBuffer(buffer, offset, count);
            return ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        // 7.2.2 SB-11: the pooling builder reuses the state machine box, so a read that has to wait does not allocate.
        // The returned ValueTask must be awaited once (the ValueTask contract).
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            int fromPrefix = TakePrefix(buffer.Span);
            if (fromPrefix > 0) return fromPrefix;

            int read;
            try
            {
                read = await _Socket.ReceiveAsync(buffer, SocketFlags.None, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException e)
            {
                if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException("The read was cancelled.", e, cancellationToken);
                throw Fail("read", e);
            }
            AfterRead(buffer.Span.Slice(0, read));
            return read;
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBuffer(buffer, offset, count);
            Write(new ReadOnlySpan<byte>(buffer, offset, count));
        }

        /// <inheritdoc />
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            int sent = 0;
            try
            {
                while (sent < buffer.Length) sent += _Socket.Send(buffer.Slice(sent), SocketFlags.None);
            }
            catch (SocketException e)
            {
                throw Fail("write", e);
            }
            AfterWrite(buffer.Length);
        }

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBuffer(buffer, offset, count);
            return WriteAsync(new ReadOnlyMemory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        // 7.2.2 SB-11: as ReadAsync, a write that has to wait does not allocate.
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int sent = 0;
            try
            {
                while (sent < buffer.Length)
                    sent += await _Socket.SendAsync(buffer.Slice(sent), SocketFlags.None, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException e)
            {
                if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException("The write was cancelled.", e, cancellationToken);
                throw Fail("write", e);
            }
            AfterWrite(buffer.Length);
        }

        #endregion

        #region Internal-Methods

        // End the stream to the peer (FIN) and keep reading; the half-close of the byte relay.
        internal void ShutdownSend()
        {
            try
            {
                _Socket.Shutdown(SocketShutdown.Send);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // Close the socket with a reset (RST).
        internal void Abort()
        {
            TcpProxyConnection.CloseSocket(_Socket, true);
        }

        #endregion

        #region Private-Methods

        private int TakePrefix(Span<byte> buffer)
        {
            byte[]? prefix = _Prefix;
            if (prefix == null) return 0;
            int count = Math.Min(buffer.Length, prefix.Length - _PrefixOffset);
            new ReadOnlySpan<byte>(prefix, _PrefixOffset, count).CopyTo(buffer);
            _PrefixOffset += count;
            if (_PrefixOffset >= prefix.Length) _Prefix = null;
            AfterRead(buffer.Slice(0, count));
            return count;
        }

        private void AfterRead(ReadOnlySpan<byte> data)
        {
            int read = data.Length;
            if (read == 0)
            {
                // The FIN is noted before the caller passes it on, so the side that ended first is known.
                _Connection.NoteFin(_IsClient);
                return;
            }

            if (_IsClient)
            {
                TlsSniCapture? sni = _Connection.Sni;
                if (sni != null && !sni.Done) sni.Inspect(data);
            }

            if (_CountReads)
            {
                if (_IsClient) _Connection.AddClientToOrigin(read);
                else _Connection.AddOriginToClient(read);
                TcpTelemetry.RecordBytes(read, in _ReadTags);
            }
            else if (!_CountWrites)
            {
                _Connection.NoteActivity();
            }
        }

        private void AfterWrite(int written)
        {
            if (written <= 0) return;
            if (_CountWrites)
            {
                if (_IsClient) _Connection.AddOriginToClient(written);
                else _Connection.AddClientToOrigin(written);
                TcpTelemetry.RecordBytes(written, in _WriteTags);
            }
            else if (!_CountReads)
            {
                _Connection.NoteActivity();
            }
        }

        private IOException Fail(string operation, SocketException e)
        {
            IOException error = new IOException("Unable to " + operation + " the " + (_IsClient ? "client" : "origin") + " connection: " + e.SocketErrorCode + ".", e);
            if (_IsClient) _Connection.LastClientStreamError = error;
            else _Connection.LastOriginStreamError = error;
            return error;
        }

        private static void ValidateBuffer(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(nameof(count), "The offset and count do not describe a range of the buffer.");
        }

        #endregion
    }
}
