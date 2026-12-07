#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Request content that streams a client's chunked upload to an origin as it arrives, without buffering it.
    /// The length is unknown, so HTTP/1.1 sends it chunked and HTTP/2 and HTTP/3 send it as DATA frames.
    /// <see cref="Started"/> tells whether any of the client's body was read, which decides whether a failed
    /// attempt can be retried on another origin. With a size limit, the upload stops with a
    /// <see cref="RequestBodyTooLargeException"/> as soon as the bytes read pass it, so a streamed body (which has no
    /// declared length to check up front) is held to the endpoint's limit too.
    /// </summary>
    public sealed class ClientBodyContent : HttpContent
    {
        #region Public-Members

        /// <summary>
        /// True once the content began reading the client's body. After that the body cannot be sent again.
        /// </summary>
        public bool Started => Volatile.Read(ref _Started) != 0;

        /// <summary>
        /// True once the client's body passed the size limit and the upload was stopped.
        /// </summary>
        public bool LimitExceeded => Volatile.Read(ref _LimitExceeded) != 0;

        /// <summary>
        /// Bytes of the client's body read so far.
        /// </summary>
        public long BytesRead => Interlocked.Read(ref _BytesRead);

        /// <summary>
        /// True when the body could not be decoded (see <see cref="RequestDecompressor.Streamed"/>); nothing after
        /// the bad data reached the origin.
        /// </summary>
        public bool Malformed => Volatile.Read(ref _Malformed) != 0;

        #endregion

        #region Private-Members

        private readonly Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> _ReadChunk;
        private readonly long _MaxBytes;
        private int _Started = 0;
        private int _LimitExceeded = 0;
        private int _Malformed = 0;
        private long _BytesRead = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a chunk reader.
        /// </summary>
        /// <param name="readChunk">Returns the client's next chunk and whether it is the last one.</param>
        /// <param name="maxBytes">Most bytes the body may have; 0 or less is no limit.</param>
        /// <exception cref="ArgumentNullException">Thrown when readChunk is null.</exception>
        public ClientBodyContent(Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> readChunk, long maxBytes = 0)
        {
            _ReadChunk = readChunk ?? throw new ArgumentNullException(nameof(readChunk));
            _MaxBytes = maxBytes;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            return SerializeToStreamAsync(stream, context, CancellationToken.None);
        }

        /// <inheritdoc />
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _Started, 1) != 0)
                throw new InvalidOperationException("The client's request body was already sent and cannot be sent again.");

            while (true)
            {
                byte[]? data;
                bool isFinal;
                try
                {
                    (data, isFinal) = await _ReadChunk(cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidDataException)
                {
                    Volatile.Write(ref _Malformed, 1);
                    throw;
                }
                if (data != null && data.Length > 0)
                {
                    long total = Interlocked.Add(ref _BytesRead, data.Length);
                    if (_MaxBytes > 0 && total > _MaxBytes)
                    {
                        // Nothing past the limit reaches the origin.
                        Volatile.Write(ref _LimitExceeded, 1);
                        throw new RequestBodyTooLargeException(_MaxBytes, total);
                    }

                    await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                if (isFinal || data == null) break;
            }
        }

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }

        #endregion
    }
}
