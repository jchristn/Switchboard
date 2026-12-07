#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Response compression for an endpoint. When enabled, Switchboard compresses origin responses whose
    /// content type matches <see cref="ContentTypes"/>, using the first of <see cref="Encodings"/> that the
    /// client accepts (<c>Accept-Encoding</c>). Responses the origin already encoded, server-sent events,
    /// partial content, <c>Cache-Control: no-transform</c>, and responses without a body are relayed unchanged.
    /// Disabled by default.
    /// </summary>
    public class CompressionPolicy
    {
        #region Public-Members

        /// <summary>
        /// Default compressible content types.
        /// </summary>
        public static readonly IReadOnlyList<string> DefaultContentTypes = new List<string>
        {
            "text/*",
            "application/json",
            "application/*+json",
            "application/x-ndjson",
            "application/xml",
            "application/*+xml",
            "application/javascript",
            "application/graphql-response+json",
            "image/svg+xml"
        };

        /// <summary>
        /// True to compress eligible responses. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Encodings offered, in order of preference. When the client accepts several with the same quality,
        /// the earlier one wins. Default is Brotli then gzip. Duplicates are removed. Null or empty restores
        /// the default.
        /// </summary>
        public List<CompressionEncodingEnum> Encodings
        {
            get => _Encodings;
            set
            {
                List<CompressionEncodingEnum> distinct = new List<CompressionEncodingEnum>();
                if (value != null)
                {
                    foreach (CompressionEncodingEnum e in value)
                    {
                        if (!distinct.Contains(e)) distinct.Add(e);
                    }
                }
                _Encodings = distinct.Count > 0 ? distinct : DefaultEncodings();
            }
        }

        /// <summary>
        /// Compression level. Default is <see cref="CompressionLevelEnum.Fastest"/>.
        /// </summary>
        public CompressionLevelEnum Level { get; set; } = CompressionLevelEnum.Fastest;

        /// <summary>
        /// Smallest response body, in bytes, worth compressing; smaller buffered responses are sent as they are.
        /// Streamed (chunked) responses have no known size and are not subject to it. Default is 1,024.
        /// Minimum is 0. Maximum is 10,485,760. Values are clamped.
        /// </summary>
        public int MinSizeBytes
        {
            get => _MinSizeBytes;
            set => _MinSizeBytes = Math.Clamp(value, 0, 10485760);
        }

        /// <summary>
        /// Compressible content types, matched against the response's media type without parameters. Entries
        /// are exact (<c>application/json</c>), a type wildcard (<c>text/*</c>), or a structured-syntax suffix
        /// wildcard (<c>application/*+json</c>). Default is <see cref="DefaultContentTypes"/>. Null restores the
        /// default. At most 64 entries (<see cref="PolicyValidator.MaxCompressionContentTypes"/>); the
        /// management API rejects more with 400.
        /// </summary>
        public List<string> ContentTypes
        {
            get => _ContentTypes;
            set => _ContentTypes = value ?? new List<string>(DefaultContentTypes);
        }

        /// <summary>
        /// True to also compress chunked (streamed) responses. Each chunk is flushed through the compressor as
        /// it arrives, so streaming latency is kept. Default is true.
        /// </summary>
        public bool CompressStreaming { get; set; } = true;

        #endregion

        #region Private-Members

        private List<CompressionEncodingEnum> _Encodings = DefaultEncodings();
        private int _MinSizeBytes = 1024;
        private List<string> _ContentTypes = new List<string>(DefaultContentTypes);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CompressionPolicy()
        {
        }

        #endregion

        #region Private-Methods

        private static List<CompressionEncodingEnum> DefaultEncodings()
        {
            return new List<CompressionEncodingEnum> { CompressionEncodingEnum.Brotli, CompressionEncodingEnum.Gzip };
        }

        #endregion
    }
}
