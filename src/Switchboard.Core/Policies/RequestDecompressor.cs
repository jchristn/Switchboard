#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Decodes request bodies sent with <c>Content-Encoding</c> (gzip, br, deflate), for
    /// <see cref="CompressionPolicy.DecompressRequests"/>.
    /// </summary>
    public static class RequestDecompressor
    {
        #region Public-Members

        /// <summary>
        /// Size of the pieces a streamed body is decoded into.
        /// </summary>
        public const int ChunkSize = 65536;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a <c>Content-Encoding</c> value into the codings to remove, in the order they were applied.
        /// <c>identity</c> is ignored; <c>x-gzip</c> is gzip.
        /// </summary>
        /// <param name="contentEncoding">Header value.</param>
        /// <param name="codings">The codings, in the order applied.</param>
        /// <returns>True when there is at least one coding and every coding is supported; false otherwise, in which
        /// case the body is forwarded unchanged.</returns>
        public static bool TryParse(string? contentEncoding, out List<CompressionEncodingEnum> codings)
        {
            codings = new List<CompressionEncodingEnum>();
            if (String.IsNullOrWhiteSpace(contentEncoding)) return false;
            foreach (string part in contentEncoding.Split(','))
            {
                string token = part.Trim().ToLowerInvariant();
                switch (token)
                {
                    case "": continue;
                    case "identity": continue;
                    case "gzip":
                    case "x-gzip": codings.Add(CompressionEncodingEnum.Gzip); break;
                    case "br": codings.Add(CompressionEncodingEnum.Brotli); break;
                    case "deflate": codings.Add(CompressionEncodingEnum.Deflate); break;
                    default:
                        codings.Clear();
                        return false;
                }
            }
            return codings.Count > 0;
        }

        /// <summary>
        /// Wrap a compressed stream in decoders, removing the last applied coding first.
        /// </summary>
        /// <param name="compressed">Compressed input; disposed with the returned stream.</param>
        /// <param name="codings">Codings in the order applied.</param>
        /// <returns>A stream of the decoded bytes.</returns>
        public static Stream Wrap(Stream compressed, IReadOnlyList<CompressionEncodingEnum> codings)
        {
            ArgumentNullException.ThrowIfNull(compressed);
            ArgumentNullException.ThrowIfNull(codings);
            Stream current = compressed;
            for (int i = codings.Count - 1; i >= 0; i--)
            {
                switch (codings[i])
                {
                    case CompressionEncodingEnum.Gzip: current = new GZipStream(current, CompressionMode.Decompress); break;
                    case CompressionEncodingEnum.Brotli: current = new BrotliStream(current, CompressionMode.Decompress); break;
                    case CompressionEncodingEnum.Deflate: current = new ZLibStream(current, CompressionMode.Decompress); break;
                    default: throw new ArgumentOutOfRangeException(nameof(codings));
                }
            }
            return current;
        }

        /// <summary>
        /// Decode a buffered body.
        /// </summary>
        /// <param name="data">Compressed bytes.</param>
        /// <param name="codings">Codings in the order applied.</param>
        /// <param name="maxBytes">Largest decoded size; 0 for no limit.</param>
        /// <returns>The decoded bytes.</returns>
        /// <exception cref="InvalidDataException">The body is not valid for its codings.</exception>
        /// <exception cref="RequestBodyTooLargeException">The decoded body is larger than <paramref name="maxBytes"/>.</exception>
        public static byte[] Decompress(byte[] data, IReadOnlyList<CompressionEncodingEnum> codings, long maxBytes)
        {
            ArgumentNullException.ThrowIfNull(data);
            using Stream decoder = Wrap(new MemoryStream(data, writable: false), codings);
            using MemoryStream output = new MemoryStream();
            byte[] buffer = new byte[ChunkSize];
            while (true)
            {
                int read;
                try
                {
                    read = decoder.Read(buffer, 0, buffer.Length);
                }
                catch (InvalidOperationException ex) when (ex is not ObjectDisposedException)
                {
                    // BrotliStream reports bad data as InvalidOperationException; gzip and deflate use
                    // InvalidDataException.
                    throw new InvalidDataException(ex.Message, ex);
                }
                if (read <= 0) break;
                if (maxBytes > 0 && output.Length + read > maxBytes)
                    throw new RequestBodyTooLargeException(maxBytes, output.Length + read);
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }

        /// <summary>
        /// Decode a streamed body: returns a chunk reader, for <see cref="ClientBodyContent"/>, that yields the
        /// decoded bytes of the chunks <paramref name="readChunk"/> returns. Size limits are left to
        /// <see cref="ClientBodyContent"/>.
        /// </summary>
        /// <param name="readChunk">Reads the next compressed chunk.</param>
        /// <param name="codings">Codings in the order applied.</param>
        /// <returns>A reader of decoded chunks; it throws <see cref="InvalidDataException"/> for a body that is
        /// not valid for its codings.</returns>
        public static Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> Streamed(
            Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> readChunk,
            IReadOnlyList<CompressionEncodingEnum> codings)
        {
            ArgumentNullException.ThrowIfNull(readChunk);
            ChunkSourceStream source = new ChunkSourceStream(readChunk);
            Stream? decoder = null;
            byte[] buffer = new byte[ChunkSize];
            return async token =>
            {
                source.Token = token;
                decoder ??= Wrap(source, codings);
                int read;
                try
                {
                    read = await decoder.ReadAsync(buffer, token).ConfigureAwait(false);
                }
                catch (SourceException ex)
                {
                    // A failure reading the client's body (a disconnect, for example) is passed on as it was.
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
                    throw;
                }
                catch (InvalidOperationException ex) when (ex is not ObjectDisposedException)
                {
                    // BrotliStream reports bad data as InvalidOperationException.
                    throw new InvalidDataException(ex.Message, ex);
                }
                if (read <= 0)
                {
                    await decoder.DisposeAsync().ConfigureAwait(false);
                    return (null, true);
                }
                byte[] chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                return (chunk, false);
            };
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Wraps an exception from the chunk reader, so it is not mistaken for a decoder error.
        /// </summary>
        private sealed class SourceException : Exception
        {
            public SourceException(Exception inner) : base(inner.Message, inner)
            {
            }
        }

        /// <summary>
        /// A read-only stream over a chunk reader.
        /// </summary>
        private sealed class ChunkSourceStream : Stream
        {
            public CancellationToken Token { get; set; }

            public bool Ended { get; private set; } = false;

            private readonly Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> _ReadChunk;
            private byte[]? _Pending = null;
            private int _Offset = 0;

            public ChunkSourceStream(Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> readChunk)
            {
                _ReadChunk = readChunk;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
            {
                while (_Pending == null || _Offset >= _Pending.Length)
                {
                    if (Ended) return 0;
                    byte[]? data;
                    bool isFinal;
                    try
                    {
                        (data, isFinal) = await _ReadChunk(cancellationToken.CanBeCanceled ? cancellationToken : Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Kept apart from the decoder's own errors.
                        throw new SourceException(ex);
                    }
                    if (isFinal || data == null) Ended = true;
                    _Pending = data;
                    _Offset = 0;
                }
                int n = Math.Min(destination.Length, _Pending.Length - _Offset);
                _Pending.AsMemory(_Offset, n).CopyTo(destination);
                _Offset += n;
                return n;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        #endregion
    }
}
