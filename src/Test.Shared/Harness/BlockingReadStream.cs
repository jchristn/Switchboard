#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A stream whose reads wait until their token is cancelled and whose writes are discarded, for relay tests that check
    /// the other direction is stopped. Thread-safe.
    /// </summary>
    public sealed class BlockingReadStream : Stream
    {
        private int _Disposed = 0;
        private int _ReadsEnded = 0;

        /// <summary>
        /// True once disposed.
        /// </summary>
        public bool Disposed => Volatile.Read(ref _Disposed) == 1;

        /// <summary>
        /// Reads that ended (their token was cancelled).
        /// </summary>
        public int ReadsEnded => Volatile.Read(ref _ReadsEnded);

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => true;

        /// <inheritdoc />
        public override long Length => 0;

        /// <inheritdoc />
        public override long Position { get; set; }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return 0;
            }
            finally
            {
                Interlocked.Increment(ref _ReadsEnded);
            }
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            return 0;
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            Interlocked.Exchange(ref _Disposed, 1);
            base.Dispose(disposing);
        }
    }
}
