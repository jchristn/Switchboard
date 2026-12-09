#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A stream whose reads throw <see cref="InvalidOperationException"/> (not an I/O error), for relay tests of a stream
    /// that fails in an unexpected way. Writes are discarded. Not thread-safe.
    /// </summary>
    public sealed class ThrowingReadStream : Stream
    {
        /// <summary>
        /// True once disposed.
        /// </summary>
        public bool Disposed { get; private set; } = false;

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
            throw new InvalidOperationException("read failed");
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("read failed");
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
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
