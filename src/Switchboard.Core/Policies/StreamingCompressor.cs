#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.IO;

    /// <summary>
    /// Compresses a streamed response one chunk at a time. Each <see cref="Write"/> flushes the compressor, so
    /// every chunk reaches the client as soon as it arrives from the origin; <see cref="Finish"/> writes the end
    /// of the stream. One instance per response; not thread-safe.
    /// </summary>
    public sealed class StreamingCompressor : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Uncompressed bytes written so far.
        /// </summary>
        public long BytesIn { get; private set; } = 0;

        /// <summary>
        /// Compressed bytes produced so far.
        /// </summary>
        public long BytesOut { get; private set; } = 0;

        #endregion

        #region Private-Members

        private readonly MemoryStream _Buffer = new MemoryStream();
        private Stream? _Compressor;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="encoding">Encoding.</param>
        /// <param name="level">Level.</param>
        public StreamingCompressor(CompressionEncodingEnum encoding, CompressionLevelEnum level)
        {
            _Compressor = ResponseCompressor.CreateStream(_Buffer, encoding, level);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compress a chunk and return the bytes to send now. The result may be empty when the compressor has
        /// nothing to emit yet.
        /// </summary>
        /// <param name="data">Chunk; may be null or empty.</param>
        /// <returns>Compressed bytes for this chunk.</returns>
        /// <exception cref="ObjectDisposedException">Thrown after <see cref="Finish"/> or disposal.</exception>
        public byte[] Write(byte[]? data)
        {
            if (_Compressor == null) throw new ObjectDisposedException(nameof(StreamingCompressor));
            if (data != null && data.Length > 0)
            {
                _Compressor.Write(data, 0, data.Length);
                BytesIn += data.Length;
            }
            _Compressor.Flush();
            return Drain();
        }

        /// <summary>
        /// End the compressed stream and return its final bytes.
        /// </summary>
        /// <returns>The remaining compressed bytes.</returns>
        /// <exception cref="ObjectDisposedException">Thrown when already finished or disposed.</exception>
        public byte[] Finish()
        {
            if (_Compressor == null) throw new ObjectDisposedException(nameof(StreamingCompressor));
            _Compressor.Dispose();
            _Compressor = null;
            return Drain();
        }

        /// <summary>
        /// Release the compressor.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Compressor?.Dispose();
            _Compressor = null;
            _Buffer.Dispose();
        }

        #endregion

        #region Private-Methods

        private byte[] Drain()
        {
            byte[] bytes = _Buffer.ToArray();
            _Buffer.SetLength(0);
            BytesOut += bytes.Length;
            return bytes;
        }

        #endregion
    }
}
