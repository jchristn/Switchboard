#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An optional base class for request body filters (<see cref="SwitchboardCallbacks.RequestBodyFilters"/>, added in
    /// 7.3.0): a read-only, forward-only stream over <see cref="Inner"/>, the client's body. A subclass overrides
    /// <see cref="ReadAsync(Memory{byte}, CancellationToken)"/> only: read from <see cref="Inner"/>, check or change the
    /// bytes, and return what the origin should get; return 0 at the end. To hold bytes back, keep them and return them from a
    /// later read; to refuse the body, throw <see cref="GatewayRequestBodyRejectedException"/>. Switchboard reads
    /// asynchronously, once at a time, and never seeks or writes. A filter does not have to derive from this class: any
    /// readable <see cref="Stream"/> works. Not thread-safe, like any stream.
    /// </summary>
    public abstract class GatewayRequestBodyFilterStream : Stream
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

        #region Protected-Members

        /// <summary>
        /// The stream the filter reads the client's body from. Never null.
        /// </summary>
        protected Stream Inner { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over the client's body.
        /// </summary>
        /// <param name="inner">The stream Switchboard handed the filter delegate.</param>
        /// <exception cref="ArgumentNullException">Thrown when inner is null.</exception>
        protected GatewayRequestBodyFilterStream(Stream inner)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the next bytes the origin should get. Return 0 at the end of the body.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="cancellationToken">Cancellation token; pass it to the reads of <see cref="Inner"/>.</param>
        /// <returns>Bytes written to <paramref name="buffer"/>; 0 at the end.</returns>
        public abstract override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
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

        #region Protected-Methods

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing) Inner.Dispose();
            base.Dispose(disposing);
        }

        #endregion
    }
}
