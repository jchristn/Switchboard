#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Authenticated encryption of credential bearer tokens at rest: AES-256-GCM with a random 12-byte nonce per value
    /// and a 16-byte tag. The data key is derived from the configured secret encryption key with HKDF-SHA256, and the
    /// credential GUID is bound as associated data, so a ciphertext copied to another row does not decrypt.
    /// Frame, base64 encoded: [1 byte format version][12 byte nonce][16 byte tag][ciphertext]. Thread-safe.
    /// </summary>
    public class TokenCipher
    {
        #region Public-Members

        /// <summary>
        /// Frame format version written by this build.
        /// </summary>
        public static readonly byte FormatVersion = 1;

        /// <summary>
        /// Minimum key length in bytes: 32.
        /// </summary>
        public static readonly int MinimumKeyBytes = 32;

        #endregion

        #region Private-Members

        private static readonly int _NonceBytes = 12;
        private static readonly int _TagBytes = 16;
        private static readonly int _HeaderBytes = 1 + 12 + 16;
        private static readonly byte[] _Purpose = Encoding.UTF8.GetBytes("switchboard-credential-token-v1");
        private readonly byte[] _Key;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with a master key.
        /// </summary>
        /// <param name="masterKey">Master key, at least 32 bytes.</param>
        /// <exception cref="ArgumentNullException">Thrown when masterKey is null.</exception>
        /// <exception cref="ArgumentException">Thrown when masterKey is shorter than 32 bytes.</exception>
        public TokenCipher(byte[] masterKey)
        {
            ArgumentNullException.ThrowIfNull(masterKey);
            if (masterKey.Length < MinimumKeyBytes) throw new ArgumentException("The secret encryption key must be at least " + MinimumKeyBytes + " bytes.", nameof(masterKey));
            _Key = HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, Array.Empty<byte>(), _Purpose);
        }

        /// <summary>
        /// Generate a new random key, base64 encoded (32 bytes).
        /// </summary>
        /// <returns>Base64 key.</returns>
        public static string GenerateKey()
        {
            return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        }

        /// <summary>
        /// Try to build a cipher from a base64 key.
        /// </summary>
        /// <param name="base64Key">Base64 key; may be null.</param>
        /// <param name="cipher">Cipher, or null when the key is missing or invalid.</param>
        /// <returns>True when the key is valid base64 of at least 32 bytes.</returns>
        public static bool TryCreate(string? base64Key, out TokenCipher? cipher)
        {
            cipher = null;
            if (String.IsNullOrWhiteSpace(base64Key)) return false;
            try
            {
                byte[] raw = Convert.FromBase64String(base64Key.Trim());
                if (raw.Length < MinimumKeyBytes) return false;
                cipher = new TokenCipher(raw);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encrypt a bearer token for a credential.
        /// </summary>
        /// <param name="plaintext">Bearer token.</param>
        /// <param name="credentialGuid">Credential GUID, bound as associated data.</param>
        /// <returns>Base64 frame.</returns>
        /// <exception cref="ArgumentNullException">Thrown when plaintext is null.</exception>
        public string Encrypt(string plaintext, Guid credentialGuid)
        {
            ArgumentNullException.ThrowIfNull(plaintext);
            byte[] data = Encoding.UTF8.GetBytes(plaintext);
            byte[] nonce = RandomNumberGenerator.GetBytes(_NonceBytes);
            byte[] tag = new byte[_TagBytes];
            byte[] cipher = new byte[data.Length];
            using (AesGcm gcm = new AesGcm(_Key, _TagBytes))
            {
                gcm.Encrypt(nonce, data, cipher, tag, AssociatedData(credentialGuid));
            }

            byte[] output = new byte[_HeaderBytes + cipher.Length];
            output[0] = FormatVersion;
            Buffer.BlockCopy(nonce, 0, output, 1, _NonceBytes);
            Buffer.BlockCopy(tag, 0, output, 1 + _NonceBytes, _TagBytes);
            Buffer.BlockCopy(cipher, 0, output, _HeaderBytes, cipher.Length);
            return Convert.ToBase64String(output);
        }

        /// <summary>
        /// Decrypt a bearer token.
        /// </summary>
        /// <param name="encoded">Base64 frame.</param>
        /// <param name="credentialGuid">Credential GUID the value was encrypted for.</param>
        /// <returns>Bearer token.</returns>
        /// <exception cref="ArgumentNullException">Thrown when encoded is null or empty.</exception>
        /// <exception cref="CryptographicException">Thrown when the frame is malformed or authentication fails (a different key, a different credential, or tampering).</exception>
        public string Decrypt(string encoded, Guid credentialGuid)
        {
            if (String.IsNullOrEmpty(encoded)) throw new ArgumentNullException(nameof(encoded));

            byte[] raw;
            try
            {
                raw = Convert.FromBase64String(encoded);
            }
            catch (FormatException e)
            {
                throw new CryptographicException("The encrypted token is not valid base64.", e);
            }

            if (raw.Length < _HeaderBytes) throw new CryptographicException("The encrypted token is truncated.");
            if (raw[0] != FormatVersion) throw new CryptographicException("Unsupported encrypted token format version " + raw[0] + ".");

            byte[] nonce = new byte[_NonceBytes];
            byte[] tag = new byte[_TagBytes];
            byte[] cipher = new byte[raw.Length - _HeaderBytes];
            Buffer.BlockCopy(raw, 1, nonce, 0, _NonceBytes);
            Buffer.BlockCopy(raw, 1 + _NonceBytes, tag, 0, _TagBytes);
            Buffer.BlockCopy(raw, _HeaderBytes, cipher, 0, cipher.Length);

            byte[] data = new byte[cipher.Length];
            using (AesGcm gcm = new AesGcm(_Key, _TagBytes))
            {
                gcm.Decrypt(nonce, cipher, tag, data, AssociatedData(credentialGuid));
            }

            return Encoding.UTF8.GetString(data);
        }

        #endregion

        #region Private-Methods

        private static byte[] AssociatedData(Guid credentialGuid)
        {
            return Encoding.UTF8.GetBytes("credential|" + credentialGuid.ToString("D"));
        }

        #endregion
    }
}
