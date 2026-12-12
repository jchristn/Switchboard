namespace SampleGateway
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// The sample's request body filter, registered in <see cref="SwitchboardCallbacks.RequestBodyFilters"/> under
    /// <see cref="TenantGate.HandlerKey"/>. A blob upload declares its SHA-256 in <c>X-Content-SHA256</c>; the filter hashes
    /// the body as it is forwarded and holds back its last <see cref="HoldBackBytes"/> bytes until the body ends. When the
    /// digest matches, the held bytes go to the origin; when it does not, the filter rejects the upload with 400 and the
    /// origin never receives a complete body. Not thread safe (one instance per request, read by one reader).
    /// </summary>
    public sealed class BlobDigestFilter : GatewayRequestBodyFilterStream
    {
        #region Public-Members

        /// <summary>
        /// The request header that carries the expected digest, 64 hexadecimal characters.
        /// </summary>
        public const string DigestHeader = "X-Content-SHA256";

        /// <summary>
        /// How many bytes at the end of the body are held until the digest is known.
        /// </summary>
        public const int HoldBackBytes = 16 * 1024;

        #endregion

        #region Private-Members

        private readonly IncrementalHash _Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly string _Expected;
        private readonly IDisposable _Lease;
        private const int BufferBytes = HoldBackBytes + 64 * 1024;
        private readonly byte[] _Buffer = new byte[BufferBytes];   // the held tail, then room for one read
        private int _Count = 0;
        private int _ReleaseOffset = 0;
        private bool _Verified = false;

        #endregion

        #region Constructors-and-Factories

        private BlobDigestFilter(Stream inner, string expected, IDisposable lease) : base(inner)
        {
            _Expected = expected;
            _Lease = lease;
        }

        // guide:begin body-filter-create
        /// <summary>
        /// The filter delegate: wrap the client's body for one request.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="inner">The client's body.</param>
        /// <returns>The filtered body.</returns>
        public static Stream Create(GatewayRequestBodyContext ctx, Stream inner)
        {
            // The decision hook already checked the header; the filter's buffer counts against the hook buffer budget.
            string expected = ctx.Headers[DigestHeader]!.ToLowerInvariant();
            IDisposable? lease = ctx.TryReserveBuffer(BufferBytes);
            if (lease == null) throw new GatewayRequestBodyRejectedException(503, "application/json", "{\"error\":\"busy, retry\"}");
            return new BlobDigestFilter(inner, expected, lease);
        }
        // guide:end body-filter-create

        #endregion

        #region Public-Methods

        // guide:begin body-filter-read
        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_Verified) return Release(buffer);

                // Hand on everything but the last HoldBackBytes seen so far.
                if (_Count > HoldBackBytes) return Shift(buffer, _Count - HoldBackBytes);

                int n = await Inner.ReadAsync(_Buffer.AsMemory(_Count), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    string actual = Convert.ToHexString(_Hash.GetHashAndReset()).ToLowerInvariant();
                    if (actual != _Expected)
                        throw new GatewayRequestBodyRejectedException(400, "application/json", "{\"error\":\"the body does not match X-Content-SHA256\"}");
                    _Verified = true;   // the held tail may go now
                    continue;
                }

                _Hash.AppendData(_Buffer, _Count, n);
                _Count += n;
            }
        }
        // guide:end body-filter-read

        #endregion

        #region Private-Methods

        // Copy the oldest bytes out to the caller and move the rest to the front of the buffer.
        private int Shift(Memory<byte> buffer, int available)
        {
            int give = Math.Min(available, buffer.Length);
            _Buffer.AsSpan(0, give).CopyTo(buffer.Span);
            Buffer.BlockCopy(_Buffer, give, _Buffer, 0, _Count - give);
            _Count -= give;
            return give;
        }

        private int Release(Memory<byte> buffer)
        {
            int left = _Count - _ReleaseOffset;
            if (left <= 0) return 0;
            int take = Math.Min(left, buffer.Length);
            _Buffer.AsSpan(_ReleaseOffset, take).CopyTo(buffer.Span);
            _ReleaseOffset += take;
            return take;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _Hash.Dispose();
                _Lease.Dispose();
            }
            base.Dispose(disposing);
        }

        #endregion
    }
}
