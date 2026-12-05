#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Encodes and verifies session-affinity cookie values. A value is
    /// <c>base64url(endpoint + "\n" + origin) + "." + base64url(HMAC-SHA256)</c>, binding the origin to the
    /// endpoint so a cookie issued for one endpoint is not honored by another. Thread-safe.
    /// </summary>
    public class AffinityCookieCodec
    {
        #region Private-Members

        private readonly byte[] _Key;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with a secret. A null or empty secret generates a random per-process key.
        /// </summary>
        /// <param name="secret">Secret; may be null.</param>
        public AffinityCookieCodec(string? secret)
        {
            _Key = String.IsNullOrEmpty(secret)
                ? RandomNumberGenerator.GetBytes(32)
                : SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a cookie value.
        /// </summary>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="originId">Origin identifier.</param>
        /// <returns>Cookie value.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null or empty.</exception>
        public string Encode(string endpointId, string originId)
        {
            if (String.IsNullOrEmpty(endpointId)) throw new ArgumentNullException(nameof(endpointId));
            if (String.IsNullOrEmpty(originId)) throw new ArgumentNullException(nameof(originId));

            byte[] payload = Encoding.UTF8.GetBytes(endpointId + "\n" + originId);
            byte[] mac = HMACSHA256.HashData(_Key, payload);
            return Base64Url(payload) + "." + Base64Url(mac);
        }

        /// <summary>
        /// Verify a cookie value and extract the origin identifier.
        /// </summary>
        /// <param name="value">Cookie value; may be null.</param>
        /// <param name="endpointId">Endpoint the cookie must belong to.</param>
        /// <param name="originId">Origin identifier when valid.</param>
        /// <returns>True when the signature is valid and the endpoint matches.</returns>
        public bool TryDecode(string? value, string endpointId, out string? originId)
        {
            originId = null;
            if (String.IsNullOrEmpty(value) || String.IsNullOrEmpty(endpointId)) return false;

            int dot = value.IndexOf('.');
            if (dot <= 0 || dot == value.Length - 1) return false;

            byte[]? payload = FromBase64Url(value.Substring(0, dot));
            byte[]? mac = FromBase64Url(value.Substring(dot + 1));
            if (payload == null || mac == null) return false;

            byte[] expected = HMACSHA256.HashData(_Key, payload);
            if (!CryptographicOperations.FixedTimeEquals(expected, mac)) return false;

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(payload);
            }
            catch (DecoderFallbackException)
            {
                return false;
            }

            int nl = text.IndexOf('\n');
            if (nl <= 0 || nl == text.Length - 1) return false;
            if (!String.Equals(text.Substring(0, nl), endpointId, StringComparison.Ordinal)) return false;

            originId = text.Substring(nl + 1);
            return true;
        }

        /// <summary>
        /// Build a <c>Set-Cookie</c> header value.
        /// </summary>
        /// <param name="settings">Cookie settings.</param>
        /// <param name="value">Cookie value.</param>
        /// <param name="requestIsHttps">True when the client-facing request used HTTPS; forces <c>Secure</c>
        /// when <c>SameSite=None</c>.</param>
        /// <returns>Header value.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public static string BuildSetCookie(AffinityCookieSettings settings, string value, bool requestIsHttps)
        {
            ArgumentNullException.ThrowIfNull(settings);
            StringBuilder sb = new StringBuilder();
            sb.Append(settings.Name).Append('=').Append(value ?? "");
            sb.Append("; Path=").Append(settings.Path);
            if (settings.TtlSeconds > 0) sb.Append("; Max-Age=").Append(settings.TtlSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (settings.HttpOnly) sb.Append("; HttpOnly");
            // Secure when configured, when SameSite=None requires it, or when the client reached Switchboard over HTTPS.
            bool secure = settings.Secure || (settings.SameSite == "None") || requestIsHttps;
            if (secure) sb.Append("; Secure");
            sb.Append("; SameSite=").Append(settings.SameSite);
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static byte[]? FromBase64Url(string text)
        {
            string s = text.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
                case 1: return null;
            }
            try
            {
                return Convert.FromBase64String(s);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        #endregion
    }
}
