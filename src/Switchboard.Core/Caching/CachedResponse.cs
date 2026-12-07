#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A stored response: the origin's status, content type, end-to-end headers, and body as received (before the
    /// gateway's own headers and compression), with the times needed to compute its age and freshness.
    /// </summary>
    public sealed class CachedResponse
    {
        #region Public-Members

        /// <summary>
        /// Status code.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Content type, or null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Response headers as name and value pairs, in order; a header sent several times appears several times.
        /// Excludes Content-Type, Content-Length, Transfer-Encoding, hop-by-hop headers, and Age.
        /// </summary>
        public List<KeyValuePair<string, string>> Headers { get; set; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// Identifier of the origin that produced the response.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// When the response was received (UTC).
        /// </summary>
        public DateTime ResponseTimeUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The response's age, in seconds, when it was received (RFC 9111 section 4.2.3, corrected initial age).
        /// </summary>
        public double InitialAgeSeconds { get; set; } = 0;

        /// <summary>
        /// Freshness lifetime in seconds; 0 when the response must be revalidated before every use.
        /// </summary>
        public double FreshnessSeconds { get; set; } = 0;

        /// <summary>
        /// Body. Not part of the serialized header block.
        /// </summary>
        [JsonIgnore]
        public byte[] Body { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// The <c>ETag</c> header, or null.
        /// </summary>
        [JsonIgnore]
        public string? ETag => Header("ETag");

        /// <summary>
        /// The <c>Last-Modified</c> header, or null.
        /// </summary>
        [JsonIgnore]
        public string? LastModified => Header("Last-Modified");

        /// <summary>
        /// True when the response carries a validator, so it can be revalidated with a conditional request.
        /// </summary>
        [JsonIgnore]
        public bool HasValidator => ETag != null || LastModified != null;

        #endregion

        #region Private-Members

        private static readonly byte[] _Magic = Encoding.ASCII.GetBytes("SBC1");

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CachedResponse()
        {
        }

        /// <summary>
        /// Read a serialized entry.
        /// </summary>
        /// <param name="data">Bytes from <see cref="Serialize"/>; may be null.</param>
        /// <returns>The entry, or null when the bytes are not a valid entry.</returns>
        public static CachedResponse? Deserialize(byte[]? data)
        {
            if (data == null || data.Length < 8) return null;
            if (!data.AsSpan(0, 4).SequenceEqual(_Magic)) return null;
            int jsonLength = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4, 4));
            if (jsonLength < 2 || jsonLength > data.Length - 8) return null;

            try
            {
                CachedResponse? entry = JsonSerializer.Deserialize<CachedResponse>(data.AsSpan(8, jsonLength));
                if (entry == null) return null;
                entry.Headers ??= new List<KeyValuePair<string, string>>();
                entry.Body = data.AsSpan(8 + jsonLength).ToArray();
                return entry;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Serialize: a 4-byte marker, the header block's length (4 bytes, big-endian), the header block as JSON, then
        /// the body.
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] Serialize()
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(this);
            byte[] data = new byte[8 + json.Length + Body.Length];
            Buffer.BlockCopy(_Magic, 0, data, 0, 4);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4, 4), json.Length);
            Buffer.BlockCopy(json, 0, data, 8, json.Length);
            Buffer.BlockCopy(Body, 0, data, 8 + json.Length, Body.Length);
            return data;
        }

        /// <summary>
        /// The entry's current age in seconds (RFC 9111 section 4.2.3).
        /// </summary>
        /// <param name="nowUtc">Now (UTC).</param>
        /// <returns>Age in seconds.</returns>
        public double AgeSeconds(DateTime nowUtc)
        {
            return InitialAgeSeconds + Math.Max(0, (nowUtc - ResponseTimeUtc).TotalSeconds);
        }

        /// <summary>
        /// True while the entry may be served without revalidation.
        /// </summary>
        /// <param name="nowUtc">Now (UTC).</param>
        /// <returns>True when fresh.</returns>
        public bool IsFresh(DateTime nowUtc)
        {
            return FreshnessSeconds > AgeSeconds(nowUtc);
        }

        /// <summary>
        /// A header's values joined with commas, or null when absent.
        /// </summary>
        /// <param name="name">Header name (case-insensitive).</param>
        /// <returns>Value or null.</returns>
        public string? Header(string name)
        {
            List<string>? values = null;
            foreach (KeyValuePair<string, string> h in Headers)
            {
                if (String.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)) (values ??= new List<string>()).Add(h.Value);
            }
            return values == null ? null : String.Join(", ", values);
        }

        /// <summary>
        /// Copy the headers into a new collection.
        /// </summary>
        /// <returns>Headers.</returns>
        public NameValueCollection ToHeaderCollection()
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (KeyValuePair<string, string> h in Headers) headers.Add(h.Key, h.Value);
            return headers;
        }

        #endregion
    }
}
