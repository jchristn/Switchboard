#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Text;
    using Switchboard.Core;

    /// <summary>
    /// Encodes and decodes enumeration continuation tokens. A token is an opaque, URL-safe encoding of the primary
    /// key of the last record on a page; the server resolves it to that record's sort key. Thread-safe.
    /// </summary>
    public static class ContinuationTokenCodec
    {
        #region Private-Members

        private const string _Prefix = "sb1:";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a primary key as a continuation token.
        /// </summary>
        /// <param name="primaryKey">Primary key of the last record on the page.</param>
        /// <returns>URL-safe token (base64url, no padding).</returns>
        /// <exception cref="ArgumentNullException">Thrown when primaryKey is null or empty.</exception>
        public static string Encode(string primaryKey)
        {
            if (String.IsNullOrEmpty(primaryKey)) throw new ArgumentNullException(nameof(primaryKey));
            string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(_Prefix + primaryKey));
            return base64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>
        /// Decode a continuation token into the primary key it carries.
        /// </summary>
        /// <param name="token">Token from a previous result.</param>
        /// <returns>Primary key.</returns>
        /// <exception cref="EnumerationQueryException">Thrown when the token is malformed.</exception>
        public static string Decode(string token)
        {
            if (String.IsNullOrWhiteSpace(token)) throw Malformed();

            string base64 = token.Trim().Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2: base64 += "=="; break;
                case 3: base64 += "="; break;
                case 1: throw Malformed();
            }

            string decoded;
            try
            {
                decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            }
            catch (FormatException)
            {
                throw Malformed();
            }

            if (!decoded.StartsWith(_Prefix, StringComparison.Ordinal) || decoded.Length == _Prefix.Length) throw Malformed();
            return decoded.Substring(_Prefix.Length);
        }

        #endregion

        #region Private-Methods

        private static EnumerationQueryException Malformed()
        {
            return new EnumerationQueryException("continuationToken", "Invalid 'continuationToken': the token is malformed; copy it unchanged from the previous result.");
        }

        #endregion
    }
}
