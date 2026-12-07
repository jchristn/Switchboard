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
    /// attempt can be retried on another origin.
    /// </summary>
    public sealed class ClientBodyContent : HttpContent
    {
        #region Public-Members

        /// <summary>
        /// True once the content began reading the client's body. After that the body cannot be sent again.
        /// </summary>
        public bool Started => Volatile.Read(ref _Started) != 0;

        #endregion

        #region Private-Members

        private readonly Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> _ReadChunk;
        private int _Started = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a chunk reader.
        /// </summary>
        /// <param name="readChunk">Returns the client's next chunk and whether it is the last one.</param>
        /// <exception cref="ArgumentNullException">Thrown when readChunk is null.</exception>
        public ClientBodyContent(Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> readChunk)
        {
            _ReadChunk = readChunk ?? throw new ArgumentNullException(nameof(readChunk));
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
                (byte[]? data, bool isFinal) = await _ReadChunk(cancellationToken).ConfigureAwait(false);
                if (data != null && data.Length > 0)
                {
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
