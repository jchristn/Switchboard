#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Runtime.ExceptionServices;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The read-only, forward-only stream a request body filter reads the client's body from (plan item SB-12): either a
    /// chunk reader over the client's connection (a streamed body) or a body already in memory. Switchboard owns it, so it
    /// records what it threw (<see cref="Failure"/>): an exception that came from here is the client's or the transport's,
    /// never the filter's, whatever the filter does with it. Also counts the bytes delivered and the time spent waiting for
    /// them, so the filter's own time can be measured. Not thread-safe; one reader.
    /// </summary>
    internal sealed class RequestBodyFilterInput : Stream
    {
        #region Internal-Members

        /// <summary>
        /// Bytes handed to the filter.
        /// </summary>
        internal long BytesRead { get; private set; } = 0;

        /// <summary>
        /// True once the end of the body was delivered (or seen).
        /// </summary>
        internal bool Ended { get; private set; } = false;

        /// <summary>
        /// The first exception a read of the client's body threw, or null.
        /// </summary>
        internal ExceptionDispatchInfo? Failure { get; private set; } = null;

        /// <summary>
        /// Stopwatch ticks spent waiting for the client's body.
        /// </summary>
        internal long WaitTicks { get; private set; } = 0;

        #endregion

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

        private readonly Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>>? _ReadChunk;
        private readonly byte[]? _Buffered;
        private byte[]? _Pending = null;
        private int _PendingOffset = 0;
        private int _BufferedOffset = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a chunk reader (a streamed body).
        /// </summary>
        /// <param name="readChunk">Returns the client's next chunk and whether it is the last one; may throw.</param>
        internal RequestBodyFilterInput(Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> readChunk)
        {
            _ReadChunk = readChunk ?? throw new ArgumentNullException(nameof(readChunk));
        }

        /// <summary>
        /// Instantiate over a body already in memory.
        /// </summary>
        /// <param name="body">The body; null is empty.</param>
        internal RequestBodyFilterInput(byte[]? body)
        {
            _Buffered = body ?? Array.Empty<byte>();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Failure != null) Failure.Throw();
            if (buffer.Length == 0) return 0;

            if (_Buffered != null)
            {
                int available = _Buffered.Length - _BufferedOffset;
                if (available <= 0)
                {
                    Ended = true;
                    return 0;
                }
                int count = Math.Min(available, buffer.Length);
                _Buffered.AsMemory(_BufferedOffset, count).CopyTo(buffer);
                _BufferedOffset += count;
                BytesRead += count;
                if (_BufferedOffset >= _Buffered.Length) Ended = true;
                return count;
            }

            while (_Pending == null || _PendingOffset >= _Pending.Length)
            {
                if (Ended) return 0;
                long started = Stopwatch.GetTimestamp();
                byte[]? data;
                bool isFinal;
                try
                {
                    (data, isFinal) = await _ReadChunk!(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    Failure = ExceptionDispatchInfo.Capture(e);
                    throw;
                }
                finally
                {
                    WaitTicks += Stopwatch.GetTimestamp() - started;
                }

                _Pending = data;
                _PendingOffset = 0;
                if (isFinal || data == null) Ended = true;
                if ((data == null || data.Length == 0) && Ended) return 0;
            }

            int take = Math.Min(_Pending.Length - _PendingOffset, buffer.Length);
            _Pending.AsMemory(_PendingOffset, take).CopyTo(buffer);
            _PendingOffset += take;
            BytesRead += take;
            return take;
        }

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
    }
}
