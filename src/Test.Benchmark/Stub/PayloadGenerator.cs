namespace Test.Benchmark.Stub
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Deterministic payload bytes: a xorshift64* stream from a seed. The stub and the harness generate the same bytes
    /// independently, so the harness's expected checksum never comes from the stub or the proxy. Thread safe.
    /// </summary>
    public static class PayloadGenerator
    {
        #region Public-Members

        /// <summary>
        /// Chunk size used when writing payloads to a stream.
        /// </summary>
        public const int ChunkSize = 65536;

        #endregion

        #region Private-Members

        private static readonly ConcurrentDictionary<string, string> _HashCache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Fill a buffer with the next bytes of the stream.
        /// </summary>
        /// <param name="state">Generator state; advanced in place. Start from <see cref="InitialState"/>.</param>
        /// <param name="buffer">Buffer to fill.</param>
        public static void Fill(ref ulong state, Span<byte> buffer)
        {
            int i = 0;
            while (i < buffer.Length)
            {
                state ^= state >> 12;
                state ^= state << 25;
                state ^= state >> 27;
                ulong value = state * 0x2545F4914F6CDD1DUL;
                for (int b = 0; b < 8 && i < buffer.Length; b++)
                {
                    buffer[i++] = (byte)(value >> (b * 8));
                }
            }
        }

        /// <summary>
        /// Initial generator state for a seed (never zero).
        /// </summary>
        /// <param name="seed">Seed.</param>
        /// <returns>State.</returns>
        public static ulong InitialState(ulong seed)
        {
            ulong state = seed ^ 0x9E3779B97F4A7C15UL;
            return state == 0 ? 0x9E3779B97F4A7C15UL : state;
        }

        /// <summary>
        /// Generate a whole payload in memory. Use for small payloads only.
        /// </summary>
        /// <param name="size">Size in bytes. Minimum 0.</param>
        /// <param name="seed">Seed.</param>
        /// <returns>Bytes. Never null.</returns>
        public static byte[] Generate(int size, ulong seed)
        {
            byte[] data = new byte[size];
            ulong state = InitialState(seed);
            Fill(ref state, data);
            return data;
        }

        /// <summary>
        /// Write a payload to a stream in chunks.
        /// </summary>
        /// <param name="stream">Destination.</param>
        /// <param name="size">Size in bytes. Minimum 0.</param>
        /// <param name="seed">Seed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task WriteAsync(Stream stream, long size, ulong seed, CancellationToken token)
        {
            byte[] buffer = new byte[(int)Math.Min(ChunkSize, Math.Max(1, size))];
            ulong state = InitialState(seed);
            long remaining = size;
            while (remaining > 0)
            {
                int count = (int)Math.Min(buffer.Length, remaining);
                Fill(ref state, buffer.AsSpan(0, count));
                await stream.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                remaining -= count;
            }
        }

        /// <summary>
        /// Lower-case hex SHA-256 of a payload, computed by generating it. Cached per size and seed.
        /// </summary>
        /// <param name="size">Size in bytes. Minimum 0.</param>
        /// <param name="seed">Seed.</param>
        /// <returns>Hex digest. Never null.</returns>
        public static string Sha256(long size, ulong seed)
        {
            string key = size + ":" + seed;
            return _HashCache.GetOrAdd(key, _ =>
            {
                using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[ChunkSize];
                    ulong state = InitialState(seed);
                    long remaining = size;
                    while (remaining > 0)
                    {
                        int count = (int)Math.Min(buffer.Length, remaining);
                        Fill(ref state, buffer.AsSpan(0, count));
                        hash.AppendData(buffer, 0, count);
                        remaining -= count;
                    }
                    return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                }
            });
        }

        /// <summary>
        /// Stable 64-bit FNV-1a hash of a string, for seeds derived from probe identifiers. Unlike
        /// <see cref="string.GetHashCode()"/> it is the same in every process.
        /// </summary>
        /// <param name="text">Text. Null hashes as empty.</param>
        /// <returns>Hash.</returns>
        public static ulong Fnv1a(string? text)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in text ?? "")
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            return hash;
        }

        #endregion
    }
}
