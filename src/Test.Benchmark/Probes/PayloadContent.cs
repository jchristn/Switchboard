namespace Test.Benchmark.Probes
{
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// Request content that generates a deterministic payload while it is sent, so a multi-megabyte upload is streamed
    /// rather than held in memory. With <c>chunked</c> the length is not declared and the request goes out chunked.
    /// </summary>
    public class PayloadContent : HttpContent
    {
        #region Private-Members

        private readonly long _Size;
        private readonly ulong _Seed;
        private readonly bool _Chunked;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create the content.
        /// </summary>
        /// <param name="size">Payload size in bytes. Minimum 0.</param>
        /// <param name="seed">Payload seed.</param>
        /// <param name="chunked">True to omit Content-Length.</param>
        public PayloadContent(long size, ulong seed, bool chunked)
        {
            _Size = size;
            _Seed = seed;
            _Chunked = chunked;
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            return PayloadGenerator.WriteAsync(stream, _Size, _Seed, CancellationToken.None);
        }

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            return PayloadGenerator.WriteAsync(stream, _Size, _Seed, cancellationToken);
        }

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = _Size;
            return !_Chunked;
        }

        #endregion
    }
}
