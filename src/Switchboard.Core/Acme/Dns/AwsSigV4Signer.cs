#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// AWS Signature Version 4 (header signing), implemented in house so Route 53 needs no AWS SDK. Follows the
    /// published algorithm: canonical request, string to sign, derived signing key, HMAC-SHA256 signature.
    /// </summary>
    internal static class AwsSigV4Signer
    {
        #region Public-Members

        /// <summary>
        /// SHA-256 of an empty body (hex).
        /// </summary>
        public const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute a signature.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">Absolute path, not yet encoded (each segment is encoded here).</param>
        /// <param name="query">Query parameters (names and values not yet encoded), or null.</param>
        /// <param name="headers">Headers to sign, with <c>host</c> and <c>x-amz-date</c> (and <c>x-amz-security-token</c>
        /// for temporary credentials). Names are lowercased and values trimmed here.</param>
        /// <param name="payloadHash">Hex SHA-256 of the body.</param>
        /// <param name="accessKeyId">Access key ID.</param>
        /// <param name="secretAccessKey">Secret access key.</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service (for example <c>route53</c>).</param>
        /// <param name="timestampUtc">Signing time (UTC; must match <c>x-amz-date</c>).</param>
        /// <returns>The signature and its pieces.</returns>
        public static AwsSigV4Signature Compute(
            string method,
            string path,
            IEnumerable<KeyValuePair<string, string>>? query,
            IEnumerable<KeyValuePair<string, string>> headers,
            string payloadHash,
            string accessKeyId,
            string secretAccessKey,
            string region,
            string service,
            DateTime timestampUtc)
        {
            ArgumentNullException.ThrowIfNull(headers);
            string amzDate = timestampUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string date = amzDate.Substring(0, 8);

            SortedDictionary<string, string> canonicalHeaders = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> h in headers)
            {
                string name = h.Key.Trim().ToLowerInvariant();
                string value = CollapseSpaces(h.Value ?? "");
                canonicalHeaders[name] = canonicalHeaders.TryGetValue(name, out string? existing) ? existing + "," + value : value;
            }
            string signedHeaders = String.Join(";", canonicalHeaders.Keys);

            StringBuilder canonical = new StringBuilder();
            canonical.Append(method.ToUpperInvariant()).Append('\n');
            canonical.Append(CanonicalPath(path)).Append('\n');
            canonical.Append(CanonicalQuery(query)).Append('\n');
            foreach (KeyValuePair<string, string> h in canonicalHeaders) canonical.Append(h.Key).Append(':').Append(h.Value).Append('\n');
            canonical.Append('\n');
            canonical.Append(signedHeaders).Append('\n');
            canonical.Append(payloadHash);
            string canonicalRequest = canonical.ToString();

            string scope = date + "/" + region + "/" + service + "/aws4_request";
            string stringToSign = "AWS4-HMAC-SHA256\n" + amzDate + "\n" + scope + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));

            byte[] key = SigningKey(secretAccessKey, date, region, service);
            string signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(stringToSign)));
            string authorization = "AWS4-HMAC-SHA256 Credential=" + accessKeyId + "/" + scope + ", SignedHeaders=" + signedHeaders + ", Signature=" + signature;
            return new AwsSigV4Signature(canonicalRequest, stringToSign, signedHeaders, signature, authorization);
        }

        /// <summary>
        /// The signing key: HMAC chain of the date, region, service, and <c>aws4_request</c> under <c>AWS4{secret}</c>.
        /// </summary>
        /// <param name="secretAccessKey">Secret access key.</param>
        /// <param name="date">Date (<c>yyyyMMdd</c>).</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service.</param>
        /// <returns>Key.</returns>
        public static byte[] SigningKey(string secretAccessKey, string date, string region, string service)
        {
            byte[] kDate = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretAccessKey), Encoding.UTF8.GetBytes(date));
            byte[] kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(region));
            byte[] kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes(service));
            return HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
        }

        /// <summary>
        /// Sign a request in place: sets <c>x-amz-date</c>, <c>x-amz-security-token</c> when a session token is given,
        /// and <c>Authorization</c>. The request URI must be absolute.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="body">Body bytes (empty for none).</param>
        /// <param name="accessKeyId">Access key ID.</param>
        /// <param name="secretAccessKey">Secret access key.</param>
        /// <param name="sessionToken">Session token, or null.</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service.</param>
        /// <param name="timestampUtc">Signing time (UTC).</param>
        public static void Sign(HttpRequestMessage request, byte[] body, string accessKeyId, string secretAccessKey, string? sessionToken, string region, string service, DateTime timestampUtc)
        {
            ArgumentNullException.ThrowIfNull(request);
            Uri uri = request.RequestUri ?? throw new ArgumentException("The request has no URI.", nameof(request));
            string amzDate = timestampUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            List<KeyValuePair<string, string>> headers = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("host", uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("x-amz-date", amzDate)
            };
            if (!String.IsNullOrEmpty(sessionToken)) headers.Add(new KeyValuePair<string, string>("x-amz-security-token", sessionToken));

            AwsSigV4Signature signature = Compute(
                request.Method.Method,
                Uri.UnescapeDataString(uri.AbsolutePath),
                ParseQuery(uri.Query),
                headers,
                Hex(SHA256.HashData(body ?? Array.Empty<byte>())),
                accessKeyId,
                secretAccessKey,
                region,
                service,
                timestampUtc);

            request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
            if (!String.IsNullOrEmpty(sessionToken)) request.Headers.TryAddWithoutValidation("x-amz-security-token", sessionToken);
            request.Headers.TryAddWithoutValidation("Authorization", signature.Authorization);
        }

        /// <summary>
        /// Percent-encode per RFC 3986: unreserved characters stay, everything else is <c>%XX</c> of its UTF-8 bytes.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Encoded value.</returns>
        public static string Encode(string value)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(value ?? ""))
            {
                char c = (char)b;
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~') sb.Append(c);
                else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static string CanonicalPath(string path)
        {
            if (String.IsNullOrEmpty(path)) return "/";
            return String.Join("/", path.Split('/').Select(Encode));
        }

        private static string CanonicalQuery(IEnumerable<KeyValuePair<string, string>>? query)
        {
            if (query == null) return "";
            return String.Join("&", query
                .Select(p => new KeyValuePair<string, string>(Encode(p.Key), Encode(p.Value ?? "")))
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .ThenBy(p => p.Value, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + p.Value));
        }

        private static List<KeyValuePair<string, string>> ParseQuery(string query)
        {
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            string q = (query ?? "").TrimStart('?');
            if (q.Length == 0) return result;
            foreach (string part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                string name = eq < 0 ? part : part.Substring(0, eq);
                string value = eq < 0 ? "" : part.Substring(eq + 1);
                result.Add(new KeyValuePair<string, string>(Uri.UnescapeDataString(name), Uri.UnescapeDataString(value)));
            }
            return result;
        }

        private static string CollapseSpaces(string value)
        {
            StringBuilder sb = new StringBuilder();
            bool space = false;
            foreach (char c in value.Trim())
            {
                if (c == ' ')
                {
                    if (!space) sb.Append(c);
                    space = true;
                }
                else
                {
                    sb.Append(c);
                    space = false;
                }
            }
            return sb.ToString();
        }

        private static string Hex(byte[] data)
        {
            return Convert.ToHexString(data).ToLowerInvariant();
        }

        #endregion
    }
}
