#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Security.Cryptography;

    /// <summary>
    /// Generates random temporary passwords from an alphabet without look-alike characters (no 0/O, 1/l/I).
    /// Every password contains at least one upper-case letter, one lower-case letter, one digit, and one symbol.
    /// Thread-safe.
    /// </summary>
    public static class PasswordGenerator
    {
        #region Public-Members

        /// <summary>
        /// Upper-case letters used.
        /// </summary>
        public static readonly string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";

        /// <summary>
        /// Lower-case letters used.
        /// </summary>
        public static readonly string Lower = "abcdefghijkmnopqrstuvwxyz";

        /// <summary>
        /// Digits used.
        /// </summary>
        public static readonly string Digits = "23456789";

        /// <summary>
        /// Symbols used.
        /// </summary>
        public static readonly string Symbols = "!@#$%*-_=+?";

        /// <summary>
        /// Default length of a generated password: 16.
        /// </summary>
        public static readonly int DefaultLength = 16;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Generate a password of <see cref="DefaultLength"/> characters.
        /// </summary>
        /// <returns>Password.</returns>
        public static string Generate()
        {
            return Generate(DefaultLength);
        }

        /// <summary>
        /// Generate a password.
        /// </summary>
        /// <param name="length">Length; minimum 4, maximum 256.</param>
        /// <returns>Password.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when length is outside 4 to 256.</exception>
        public static string Generate(int length)
        {
            if (length < 4 || length > 256) throw new ArgumentOutOfRangeException(nameof(length), "Length must be between 4 and 256.");

            string all = Upper + Lower + Digits + Symbols;
            char[] chars = new char[length];
            chars[0] = Pick(Upper);
            chars[1] = Pick(Lower);
            chars[2] = Pick(Digits);
            chars[3] = Pick(Symbols);
            for (int i = 4; i < length; i++) chars[i] = Pick(all);

            for (int i = length - 1; i > 0; i--)
            {
                int j = RandomNumberGenerator.GetInt32(i + 1);
                char tmp = chars[i];
                chars[i] = chars[j];
                chars[j] = tmp;
            }

            return new string(chars);
        }

        #endregion

        #region Private-Methods

        private static char Pick(string alphabet)
        {
            return alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        #endregion
    }
}
