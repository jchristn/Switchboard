#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Password hashing with PBKDF2-HMAC-SHA256, a random 16-byte salt per password, and constant-time verification.
    /// Hashes are stored as one string: <c>pbkdf2-sha256$&lt;iterations&gt;$&lt;salt base64&gt;$&lt;hash base64&gt;</c>.
    /// Thread-safe.
    /// </summary>
    public static class PasswordHasher
    {
        #region Public-Members

        /// <summary>
        /// Prefix of the encoded hash format.
        /// </summary>
        public static readonly string FormatPrefix = "pbkdf2-sha256$";

        /// <summary>
        /// Iterations used for new hashes: 210,000.
        /// </summary>
        public static readonly int DefaultIterations = 210000;

        /// <summary>
        /// Most iterations accepted when verifying a stored hash: 10,000,000.
        /// </summary>
        public static readonly int MaximumIterations = 10000000;

        /// <summary>
        /// Salt length in bytes: 16.
        /// </summary>
        public static readonly int SaltBytes = 16;

        /// <summary>
        /// Derived hash length in bytes: 32.
        /// </summary>
        public static readonly int HashBytes = 32;

        /// <summary>
        /// Shortest password accepted by <see cref="ValidatePolicy"/>: 8 characters.
        /// </summary>
        public static readonly int MinimumLength = 8;

        /// <summary>
        /// Longest password accepted by <see cref="ValidatePolicy"/>: 256 characters.
        /// </summary>
        public static readonly int MaximumLength = 256;

        #endregion

        #region Private-Members

        private static readonly Lazy<string> _DummyHash = new Lazy<string>(() => Hash(PasswordGenerator.Generate()));

        #endregion

        #region Public-Methods

        /// <summary>
        /// Hash a password with <see cref="DefaultIterations"/> iterations and a new random salt.
        /// </summary>
        /// <param name="password">Password.</param>
        /// <returns>Encoded hash.</returns>
        /// <exception cref="ArgumentNullException">Thrown when password is null.</exception>
        public static string Hash(string password)
        {
            return Hash(password, DefaultIterations);
        }

        /// <summary>
        /// Hash a password with a given number of iterations and a new random salt (7.4.0).
        /// </summary>
        /// <param name="password">Password.</param>
        /// <param name="iterations">Iterations. Minimum is 1. Maximum is <see cref="MaximumIterations"/>.</param>
        /// <returns>Encoded hash.</returns>
        /// <exception cref="ArgumentNullException">Thrown when password is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when iterations is out of range.</exception>
        public static string Hash(string password, int iterations)
        {
            ArgumentNullException.ThrowIfNull(password);
            if (iterations < 1 || iterations > MaximumIterations) throw new ArgumentOutOfRangeException(nameof(iterations));
            byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
            return FormatPrefix
                + iterations.ToString(CultureInfo.InvariantCulture) + "$"
                + Convert.ToBase64String(salt) + "$"
                + Convert.ToBase64String(hash);
        }

        /// <summary>
        /// Check that an encoded hash is in the format <see cref="Verify"/> reads, without verifying a password (7.4.0):
        /// the prefix, iterations from 1 to <see cref="MaximumIterations"/>, and a non-empty Base64 salt and hash.
        /// </summary>
        /// <param name="encoded">Encoded hash; may be null.</param>
        /// <returns>True when well formed.</returns>
        public static bool IsWellFormed(string? encoded)
        {
            return TryParse(encoded, out _, out _, out _);
        }

        /// <summary>
        /// Verify a password against an encoded hash. The derived bytes are compared in constant time.
        /// </summary>
        /// <param name="password">Candidate password; may be null.</param>
        /// <param name="encoded">Encoded hash; may be null.</param>
        /// <returns>True when the password matches; false for a null password, a missing or malformed hash, or a mismatch.</returns>
        public static bool Verify(string? password, string? encoded)
        {
            if (password == null) return false;
            if (!TryParse(encoded, out int iterations, out byte[] salt, out byte[] expected)) return false;
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        /// <summary>
        /// Spend about as long as one verification, then return false. Call it for an unknown user or a user with no
        /// password so sign-in timing does not reveal which accounts exist.
        /// </summary>
        /// <param name="password">Candidate password; null is treated as empty.</param>
        /// <returns>Always false.</returns>
        public static bool VerifyDummy(string? password)
        {
            Verify(password ?? String.Empty, _DummyHash.Value);
            return false;
        }

        /// <summary>
        /// Check a password against the policy: at least <see cref="MinimumLength"/> and at most
        /// <see cref="MaximumLength"/> characters.
        /// </summary>
        /// <param name="password">Password; may be null.</param>
        /// <returns>A description of the problem, or null when the password is acceptable.</returns>
        public static string? ValidatePolicy(string? password)
        {
            if (String.IsNullOrEmpty(password)) return "A password is required.";
            if (password.Length < MinimumLength) return "The password must be at least " + MinimumLength + " characters.";
            if (password.Length > MaximumLength) return "The password must be at most " + MaximumLength + " characters.";
            return null;
        }

        /// <summary>
        /// Compare two strings in constant time (the time depends only on their lengths).
        /// </summary>
        /// <param name="a">First value; may be null.</param>
        /// <param name="b">Second value; may be null.</param>
        /// <returns>True when both are non-null and equal.</returns>
        public static bool FixedTimeEquals(string? a, string? b)
        {
            if (a == null || b == null) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
        }

        #endregion

        #region Private-Methods

        private static bool TryParse(string? encoded, out int iterations, out byte[] salt, out byte[] expected)
        {
            iterations = 0;
            salt = Array.Empty<byte>();
            expected = Array.Empty<byte>();
            if (String.IsNullOrEmpty(encoded)) return false;
            if (!encoded.StartsWith(FormatPrefix, StringComparison.Ordinal)) return false;

            string[] parts = encoded.Split('$');
            if (parts.Length != 4) return false;
            if (!Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)) return false;
            if (iterations < 1 || iterations > MaximumIterations) return false;

            try
            {
                salt = Convert.FromBase64String(parts[2]);
                expected = Convert.FromBase64String(parts[3]);
            }
            catch (FormatException)
            {
                return false;
            }

            return salt.Length > 0 && expected.Length > 0;
        }

        #endregion
    }
}
