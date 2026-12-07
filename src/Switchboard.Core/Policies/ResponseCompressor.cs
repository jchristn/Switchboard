#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Response compression: content negotiation (<c>Accept-Encoding</c>, RFC 9110 section 12.5.3), the
    /// eligibility rules of <see cref="CompressionPolicy"/>, header adjustments, and buffered compression.
    /// Streamed bodies use <see cref="StreamingCompressor"/>. Thread-safe; holds no state.
    /// </summary>
    public static class ResponseCompressor
    {
        #region Public-Methods

        /// <summary>
        /// The content-coding token for an encoding (<c>br</c>, <c>gzip</c>, <c>deflate</c>).
        /// </summary>
        /// <param name="encoding">Encoding.</param>
        /// <returns>Token.</returns>
        public static string Token(CompressionEncodingEnum encoding)
        {
            switch (encoding)
            {
                case CompressionEncodingEnum.Brotli: return "br";
                case CompressionEncodingEnum.Deflate: return "deflate";
                default: return "gzip";
            }
        }

        /// <summary>
        /// Choose the encoding to use from the client's <c>Accept-Encoding</c> header. The highest quality wins;
        /// ties go to the earlier entry in <paramref name="offered"/>. A <c>*</c> entry covers encodings not
        /// named. A missing or empty header, or a quality of zero, means no encoding.
        /// </summary>
        /// <param name="acceptEncoding">The request's Accept-Encoding header; may be null.</param>
        /// <param name="offered">Encodings the endpoint offers, in order of preference.</param>
        /// <returns>The chosen encoding, or null.</returns>
        public static CompressionEncodingEnum? Negotiate(string? acceptEncoding, IReadOnlyList<CompressionEncodingEnum> offered)
        {
            if (String.IsNullOrWhiteSpace(acceptEncoding) || offered == null || offered.Count == 0) return null;

            Dictionary<string, double> q = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in acceptEncoding.Split(','))
            {
                string[] pieces = part.Split(';');
                string coding = pieces[0].Trim();
                if (coding.Length == 0) continue;
                if (String.Equals(coding, "x-gzip", StringComparison.OrdinalIgnoreCase)) coding = "gzip";
                double quality = 1.0;
                for (int i = 1; i < pieces.Length; i++)
                {
                    string p = pieces[i].Trim();
                    if (p.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                        && Double.TryParse(p.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                    {
                        quality = Math.Clamp(parsed, 0.0, 1.0);
                    }
                }
                if (!q.TryGetValue(coding, out double existing) || quality > existing) q[coding] = quality;
            }

            bool hasStar = q.TryGetValue("*", out double starQuality);
            CompressionEncodingEnum? best = null;
            double bestQuality = 0;
            foreach (CompressionEncodingEnum e in offered)
            {
                double quality = q.TryGetValue(Token(e), out double named) ? named : (hasStar ? starQuality : 0);
                if (quality > bestQuality)
                {
                    best = e;
                    bestQuality = quality;
                }
            }
            return best;
        }

        /// <summary>
        /// Whether a content type matches any pattern: exact, <c>type/*</c>, or <c>type/*+suffix</c>.
        /// Parameters such as <c>charset</c> are ignored; comparison is case-insensitive.
        /// </summary>
        /// <param name="contentType">Response content type; may be null.</param>
        /// <param name="patterns">Patterns.</param>
        /// <returns>True when the content type matches.</returns>
        public static bool MatchesContentType(string? contentType, IEnumerable<string> patterns)
        {
            string mediaType = MediaType(contentType);
            if (mediaType.Length == 0 || patterns == null) return false;
            int slash = mediaType.IndexOf('/');
            if (slash <= 0) return false;
            string type = mediaType.Substring(0, slash);
            string subtype = mediaType.Substring(slash + 1);
            int plus = subtype.LastIndexOf('+');
            string? suffix = plus >= 0 ? subtype.Substring(plus) : null;

            foreach (string raw in patterns)
            {
                string pattern = (raw ?? "").Trim().ToLowerInvariant();
                if (pattern.Length == 0) continue;
                if (pattern == mediaType) return true;
                if (pattern == "*/*") return true;
                int ps = pattern.IndexOf('/');
                if (ps <= 0) continue;
                string pType = pattern.Substring(0, ps);
                string pSub = pattern.Substring(ps + 1);
                if (pType != type) continue;
                if (pSub == "*") return true;
                if (pSub.StartsWith("*+", StringComparison.Ordinal) && suffix != null && pSub.Substring(1) == suffix) return true;
            }
            return false;
        }

        /// <summary>
        /// Decide whether and how to compress a response.
        /// </summary>
        /// <param name="policy">The endpoint's compression policy; may be null.</param>
        /// <param name="method">Request method.</param>
        /// <param name="statusCode">Response status code.</param>
        /// <param name="contentType">Response content type; may be null.</param>
        /// <param name="responseHeaders">Response headers as they will be sent.</param>
        /// <param name="acceptEncoding">Request Accept-Encoding header; may be null.</param>
        /// <param name="serverSentEvents">True for a server-sent events response.</param>
        /// <param name="streaming">True for a chunked (streamed) response.</param>
        /// <param name="bodyLength">Body length for a buffered response; ignored when streaming.</param>
        /// <returns>Decision; never null.</returns>
        public static CompressionDecision Decide(
            CompressionPolicy? policy,
            string? method,
            int statusCode,
            string? contentType,
            NameValueCollection? responseHeaders,
            string? acceptEncoding,
            bool serverSentEvents,
            bool streaming,
            long bodyLength)
        {
            CompressionDecision decision = new CompressionDecision();
            if (policy == null || !policy.Enabled) return decision;

            if (String.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)
                || statusCode < 200 || statusCode == 204 || statusCode == 304)
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.NoBody;
                return decision;
            }
            if (serverSentEvents || MediaType(contentType) == "text/event-stream")
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.EventStream;
                return decision;
            }
            if (GrpcProtocol.IsGrpcContentType(contentType))
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.Grpc;
                return decision;
            }
            if (statusCode == 206 || !String.IsNullOrEmpty(responseHeaders?.Get("Content-Range")))
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.Range;
                return decision;
            }
            string? existing = responseHeaders?.Get("Content-Encoding");
            if (!String.IsNullOrWhiteSpace(existing) && !String.Equals(existing.Trim(), "identity", StringComparison.OrdinalIgnoreCase))
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.AlreadyEncoded;
                return decision;
            }
            string? cacheControl = responseHeaders?.Get("Cache-Control");
            if (cacheControl != null && cacheControl.IndexOf("no-transform", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.NoTransform;
                return decision;
            }
            if (!MatchesContentType(contentType, policy.ContentTypes))
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.ContentType;
                return decision;
            }

            // From here the representation depends on Accept-Encoding, whatever this client sent.
            decision.AddVary = true;

            if (streaming && !policy.CompressStreaming)
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.Streaming;
                return decision;
            }
            if (!streaming && bodyLength < policy.MinSizeBytes)
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.TooSmall;
                return decision;
            }
            CompressionEncodingEnum? chosen = Negotiate(acceptEncoding, policy.Encodings);
            if (chosen == null)
            {
                decision.SkipReason = TelemetryLabels.CompressionSkip.NotAccepted;
                return decision;
            }

            decision.Encoding = chosen;
            return decision;
        }

        /// <summary>
        /// Add <c>Accept-Encoding</c> to the <c>Vary</c> header, keeping existing values. A <c>Vary: *</c>
        /// header is left alone.
        /// </summary>
        /// <param name="headers">Response headers.</param>
        public static void AddVary(NameValueCollection headers)
        {
            if (headers == null) return;
            string? vary = headers.Get("Vary");
            if (String.IsNullOrWhiteSpace(vary))
            {
                headers.Set("Vary", "Accept-Encoding");
                return;
            }
            foreach (string part in vary.Split(','))
            {
                string v = part.Trim();
                if (v == "*" || String.Equals(v, "Accept-Encoding", StringComparison.OrdinalIgnoreCase)) return;
            }
            headers.Set("Vary", vary.TrimEnd() + ", Accept-Encoding");
        }

        /// <summary>
        /// Adjust response headers for a compressed body: set <c>Content-Encoding</c>, remove
        /// <c>Content-Length</c> (the server sets the compressed length), and weaken a strong <c>ETag</c>,
        /// since the compressed bytes differ from the origin's.
        /// </summary>
        /// <param name="headers">Response headers.</param>
        /// <param name="encoding">Applied encoding.</param>
        public static void ApplyEncodingHeaders(NameValueCollection headers, CompressionEncodingEnum encoding)
        {
            if (headers == null) return;
            headers.Set("Content-Encoding", Token(encoding));
            headers.Remove("Content-Length");
            string? etag = headers.Get("ETag");
            if (!String.IsNullOrEmpty(etag) && etag.StartsWith("\"", StringComparison.Ordinal))
                headers.Set("ETag", "W/" + etag);
        }

        /// <summary>
        /// Compress a buffered body.
        /// </summary>
        /// <param name="data">Body; may be null or empty.</param>
        /// <param name="encoding">Encoding.</param>
        /// <param name="level">Level.</param>
        /// <returns>Compressed bytes.</returns>
        public static byte[] Compress(byte[]? data, CompressionEncodingEnum encoding, CompressionLevelEnum level)
        {
            using (MemoryStream output = new MemoryStream())
            {
                using (Stream compressor = CreateStream(output, encoding, level))
                {
                    if (data != null && data.Length > 0) compressor.Write(data, 0, data.Length);
                }
                return output.ToArray();
            }
        }

        /// <summary>
        /// Create a compressing stream over an output stream, leaving the output open.
        /// </summary>
        /// <param name="output">Output stream.</param>
        /// <param name="encoding">Encoding.</param>
        /// <param name="level">Level.</param>
        /// <returns>Compressing stream.</returns>
        /// <exception cref="ArgumentNullException">Thrown when output is null.</exception>
        public static Stream CreateStream(Stream output, CompressionEncodingEnum encoding, CompressionLevelEnum level)
        {
            ArgumentNullException.ThrowIfNull(output);
            CompressionLevel l = ToLevel(level);
            switch (encoding)
            {
                case CompressionEncodingEnum.Brotli: return new BrotliStream(output, l, leaveOpen: true);
                case CompressionEncodingEnum.Deflate: return new ZLibStream(output, l, leaveOpen: true);
                default: return new GZipStream(output, l, leaveOpen: true);
            }
        }

        #endregion

        #region Private-Methods

        private static CompressionLevel ToLevel(CompressionLevelEnum level)
        {
            switch (level)
            {
                case CompressionLevelEnum.Optimal: return CompressionLevel.Optimal;
                case CompressionLevelEnum.SmallestSize: return CompressionLevel.SmallestSize;
                default: return CompressionLevel.Fastest;
            }
        }

        private static string MediaType(string? contentType)
        {
            if (String.IsNullOrWhiteSpace(contentType)) return "";
            int semi = contentType.IndexOf(';');
            return (semi >= 0 ? contentType.Substring(0, semi) : contentType).Trim().ToLowerInvariant();
        }

        #endregion
    }
}
