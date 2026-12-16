#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Read-only view of an origin response body whose length is known, handed to the web server's
    /// <c>Send(contentLength, stream)</c> so a large response is relayed as it arrives and keeps its Content-Length.
    /// <list type="bullet">
    /// <item>Each read is limited by the idle timeout, when one is set.</item>
    /// <item>An origin body that ends before the declared length is an error (<see cref="IOException"/>), so the
    /// client connection is closed instead of waiting for bytes that will never come.</item>
    /// <item>A failure reading the origin is kept in <see cref="OriginFailure"/>: the web server reports only that the
    /// send failed, and the gateway needs to tell an origin failure from a client that went away.</item>
    /// <item>The stream reports itself as seekable, with <see cref="Length"/> equal to the declared length, but seeking
    /// is not supported. The HTTP/2 and HTTP/3 responses stream only a body whose remaining length they can see,
    /// and would otherwise read the whole body into memory first.</item>
    /// </list>
    /// </summary>
    public sealed class KnownLengthRelayStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// Bytes read from the origin so far.
        /// </summary>
        public long BytesRead => Interlocked.Read(ref _BytesRead);

        /// <summary>
        /// The exception that ended a read of the origin's body, or null. A read cancelled because the client went
        /// away is not an origin failure and is not recorded here; an idle timeout is.
        /// </summary>
        public Exception? OriginFailure { get; private set; } = null;

        /// <summary>
        /// Invoked once, at the first read: the web server has written the response head by then.
        /// </summary>
        internal Action? OnFirstRead { get; set; } = null;

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => true;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => _Length;

        /// <inheritdoc />
        public override long Position
        {
            get => Interlocked.Read(ref _BytesRead);
            set
            {
                if (value != Interlocked.Read(ref _BytesRead)) throw new NotSupportedException("The origin body cannot be repositioned.");
            }
        }

        #endregion

        #region Private-Members

        private readonly Stream _Inner;
        private readonly long _Length;
        private readonly CancellationTokenSource? _IdleCts;
        private readonly int _IdleTimeoutMs;
        private readonly CancellationToken _ClientToken;
        private long _BytesRead = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The origin's response body.</param>
        /// <param name="length">Declared length (the origin's Content-Length).</param>
        /// <param name="idleCts">Token source for the idle timeout (linked to the client token), or null for none.</param>
        /// <param name="idleTimeoutMs">Idle timeout in milliseconds; 0 or less for none.</param>
        /// <param name="clientToken">Cancelled when the client goes away.</param>
        public KnownLengthRelayStream(Stream inner, long length, CancellationTokenSource? idleCts, int idleTimeoutMs, CancellationToken clientToken)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            _Length = length;
            _IdleCts = idleTimeoutMs > 0 ? idleCts : null;
            _IdleTimeoutMs = idleTimeoutMs;
            _ClientToken = clientToken;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            long remaining = _Length - Interlocked.Read(ref _BytesRead);
            if (remaining <= 0 || buffer.Length == 0) return 0;
            if (buffer.Length > remaining) buffer = buffer.Slice(0, (int)remaining);

            Action? first = OnFirstRead;
            OnFirstRead = null;
            first?.Invoke();

            CancellationToken token = _IdleCts != null ? _IdleCts.Token : _ClientToken;
            CancellationTokenSource? linked = cancellationToken.CanBeCanceled && cancellationToken != token
                ? CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken)
                : null;
            try
            {
                _IdleCts?.CancelAfter(_IdleTimeoutMs);
                int read = await _Inner.ReadAsync(buffer, linked?.Token ?? token).ConfigureAwait(false);
                if (read <= 0)
                {
                    IOException early = new IOException("The origin closed its response body after "
                        + Interlocked.Read(ref _BytesRead) + " of " + _Length + " bytes.");
                    OriginFailure = early;
                    throw early;
                }

                Interlocked.Add(ref _BytesRead, read);
                return read;
            }
            catch (Exception e) when (OriginFailure == null && !_ClientToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The origin failed or went idle; a client that went away is the caller's to report.
                OriginFailure = e;
                throw;
            }
            finally
            {
                linked?.Dispose();
            }
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("The origin body cannot be repositioned.");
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

        #region Protected-Methods

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Inner.Dispose();
            base.Dispose(disposing);
        }

        #endregion
    }
}
