#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// The one grammar for hook keys (7.1.0): the HTTP decision handler (<c>Hooks.DecisionHandler</c>), the WebSocket
    /// interceptor (<c>Hooks.WebSocketInterceptor</c>), and the TCP session handler (<c>TcpEndpoint.Handler</c>). A key is
    /// 1 to <see cref="MaxLength"/> characters of ASCII letters, digits, <c>_</c>, <c>-</c>, <c>.</c>, and <c>:</c>, and is
    /// case-sensitive. Stateless and thread-safe.
    /// </summary>
    public static class HookKeyRules
    {
        #region Public-Members

        /// <summary>
        /// Longest hook key, in characters. Value is 64.
        /// </summary>
        public const int MaxLength = 64;

        /// <summary>
        /// The rule in words, for validation messages: <c>use 1 to 64 letters, digits, '_', '-', '.', or ':'</c>.
        /// </summary>
        public const string Description = "use 1 to 64 letters, digits, '_', '-', '.', or ':'";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check whether a hook key is well formed: 1 to <see cref="MaxLength"/> characters of ASCII letters, digits,
        /// <c>_</c>, <c>-</c>, <c>.</c>, and <c>:</c>.
        /// </summary>
        /// <param name="key">Key; null returns false.</param>
        /// <returns>True when the key is well formed.</returns>
        public static bool IsValid(string? key)
        {
            if (String.IsNullOrEmpty(key) || key.Length > MaxLength) return false;
            foreach (char c in key)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '_' || c == '-' || c == '.' || c == ':';
                if (!ok) return false;
            }
            return true;
        }

        #endregion
    }
}
