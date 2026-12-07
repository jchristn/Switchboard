#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Buffers.Text;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// JSON Web Signature helpers for ACME (RFC 8555 section 6.2): ES256 signatures with the account key, the account
    /// key's JWK and thumbprint (RFC 7638), and HS256 external account binding.
    /// </summary>
    public static class AcmeJws
    {
        #region Public-Methods

        /// <summary>
        /// Base64url without padding.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <returns>Encoded text.</returns>
        public static string Encode(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            return Base64Url.EncodeToString(data);
        }

        /// <summary>
        /// Base64url (UTF-8) of a string.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Encoded text.</returns>
        public static string Encode(string text)
        {
            return Encode(Encoding.UTF8.GetBytes(text ?? ""));
        }

        /// <summary>
        /// Decode base64url, with or without padding.
        /// </summary>
        /// <param name="text">Encoded text.</param>
        /// <returns>Bytes.</returns>
        /// <exception cref="FormatException">Thrown when the text is not base64url.</exception>
        public static byte[] Decode(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return Base64Url.DecodeFromChars(text.Trim().TrimEnd('=').AsSpan());
        }

        /// <summary>
        /// The public JWK of a P-256 account key, members in the order RFC 7638 requires for the thumbprint.
        /// </summary>
        /// <param name="key">Account key.</param>
        /// <returns>JWK.</returns>
        public static JsonObject Jwk(ECDsa key)
        {
            ArgumentNullException.ThrowIfNull(key);
            ECParameters p = key.ExportParameters(false);
            if (key.KeySize != 256 || p.Q.X == null || p.Q.Y == null || p.Q.X.Length != 32)
                throw new ArgumentException("The account key must be on the P-256 curve.", nameof(key));
            return new JsonObject
            {
                ["crv"] = "P-256",
                ["kty"] = "EC",
                ["x"] = Encode(p.Q.X),
                ["y"] = Encode(p.Q.Y)
            };
        }

        /// <summary>
        /// The JWK thumbprint (RFC 7638): base64url of the SHA-256 of the JWK's required members, compact and in
        /// lexicographic order.
        /// </summary>
        /// <param name="key">Account key.</param>
        /// <returns>Thumbprint.</returns>
        public static string Thumbprint(ECDsa key)
        {
            string canonical = Jwk(key).ToJsonString(new JsonSerializerOptions { WriteIndented = false });
            return Encode(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        }

        /// <summary>
        /// The key authorization for a challenge token: <c>{token}.{thumbprint}</c>.
        /// </summary>
        /// <param name="token">Challenge token.</param>
        /// <param name="key">Account key.</param>
        /// <returns>Key authorization.</returns>
        public static string KeyAuthorization(string token, ECDsa key)
        {
            if (String.IsNullOrEmpty(token)) throw new ArgumentNullException(nameof(token));
            return token + "." + Thumbprint(key);
        }

        /// <summary>
        /// Sign a request with the account key (ES256), as a flattened JWS. The protected header carries either the
        /// JWK (new account) or the account URL (<c>kid</c>, every other request).
        /// </summary>
        /// <param name="key">Account key.</param>
        /// <param name="url">Request URL.</param>
        /// <param name="nonce">Replay nonce.</param>
        /// <param name="accountUrl">Account URL, or null to send the JWK instead.</param>
        /// <param name="payload">Payload JSON; null for POST-as-GET (an empty payload).</param>
        /// <returns>The flattened JWS.</returns>
        public static JsonObject Sign(ECDsa key, string url, string nonce, string? accountUrl, JsonNode? payload)
        {
            ArgumentNullException.ThrowIfNull(key);
            JsonObject header = new JsonObject
            {
                ["alg"] = "ES256",
                ["nonce"] = nonce,
                ["url"] = url
            };
            if (accountUrl != null) header["kid"] = accountUrl;
            else header["jwk"] = Jwk(key);

            string protectedPart = Encode(header.ToJsonString());
            string payloadPart = payload == null ? "" : Encode(payload.ToJsonString());
            byte[] signature = key.SignData(Encoding.ASCII.GetBytes(protectedPart + "." + payloadPart), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new JsonObject
            {
                ["protected"] = protectedPart,
                ["payload"] = payloadPart,
                ["signature"] = Encode(signature)
            };
        }

        /// <summary>
        /// The external account binding for a new-account request (RFC 8555 section 7.3.4): the account JWK, signed
        /// with the service's HMAC key (HS256).
        /// </summary>
        /// <param name="key">Account key.</param>
        /// <param name="keyId">External account key identifier.</param>
        /// <param name="hmacKey">External account HMAC key (base64url).</param>
        /// <param name="newAccountUrl">The directory's newAccount URL.</param>
        /// <returns>The flattened JWS.</returns>
        public static JsonObject ExternalAccountBinding(ECDsa key, string keyId, string hmacKey, string newAccountUrl)
        {
            if (String.IsNullOrEmpty(keyId)) throw new ArgumentNullException(nameof(keyId));
            if (String.IsNullOrEmpty(hmacKey)) throw new ArgumentNullException(nameof(hmacKey));
            JsonObject header = new JsonObject
            {
                ["alg"] = "HS256",
                ["kid"] = keyId,
                ["url"] = newAccountUrl
            };
            string protectedPart = Encode(header.ToJsonString());
            string payloadPart = Encode(Jwk(key).ToJsonString());
            byte[] mac = HMACSHA256.HashData(Decode(hmacKey), Encoding.ASCII.GetBytes(protectedPart + "." + payloadPart));
            return new JsonObject
            {
                ["protected"] = protectedPart,
                ["payload"] = payloadPart,
                ["signature"] = Encode(mac)
            };
        }

        #endregion
    }
}
