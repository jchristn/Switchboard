#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Settings for cookie-based session affinity. When enabled, Switchboard issues a signed cookie naming
    /// the origin that served the client, and routes later requests carrying a valid cookie straight to that
    /// origin while it remains available. If the origin is unavailable, a new origin is selected and the
    /// cookie is reissued. Cookies are signed with HMAC-SHA256 using
    /// <c>SwitchboardSettings.AffinityCookieSecret</c>, so tampered or foreign cookies are ignored.
    /// </summary>
    public class AffinityCookieSettings
    {
        #region Public-Members

        /// <summary>
        /// True to issue and honor the affinity cookie. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Cookie name. Default is <c>sb-affinity</c>.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null or whitespace.</exception>
        public string Name
        {
            get => _Name;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Name));
                _Name = value.Trim();
            }
        }

        /// <summary>
        /// Cookie lifetime in seconds. Zero (the default) issues a session cookie. Minimum is 0. Maximum is
        /// 31,536,000 (one year). Values are clamped into range.
        /// </summary>
        public int TtlSeconds
        {
            get => _TtlSeconds;
            set => _TtlSeconds = Math.Clamp(value, 0, 31536000);
        }

        /// <summary>
        /// Cookie path. Default is <c>/</c>.
        /// </summary>
        public string Path
        {
            get => _Path;
            set => _Path = String.IsNullOrWhiteSpace(value) ? "/" : value.Trim();
        }

        /// <summary>
        /// True to mark the cookie <c>Secure</c>. Default is false.
        /// </summary>
        public bool Secure { get; set; } = false;

        /// <summary>
        /// True to mark the cookie <c>HttpOnly</c>. Default is true.
        /// </summary>
        public bool HttpOnly { get; set; } = true;

        /// <summary>
        /// <c>SameSite</c> attribute: <c>Lax</c>, <c>Strict</c>, or <c>None</c>. Default is <c>Lax</c>.
        /// Unrecognized values are treated as <c>Lax</c>.
        /// </summary>
        public string SameSite
        {
            get => _SameSite;
            set
            {
                string v = (value ?? "").Trim();
                if (v.Equals("strict", StringComparison.OrdinalIgnoreCase)) _SameSite = "Strict";
                else if (v.Equals("none", StringComparison.OrdinalIgnoreCase)) _SameSite = "None";
                else _SameSite = "Lax";
            }
        }

        #endregion

        #region Private-Members

        private string _Name = "sb-affinity";
        private int _TtlSeconds = 0;
        private string _Path = "/";
        private string _SameSite = "Lax";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AffinityCookieSettings()
        {
        }

        #endregion
    }
}
