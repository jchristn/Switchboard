#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Built-in HTTP Basic authentication (RFC 7617). The <c>Authorization: Basic</c> header is decoded as UTF-8 and the
    /// user name and password are checked against <see cref="Users"/>, whose passwords are stored only as
    /// PBKDF2-HMAC-SHA256 hashes. Verified results are cached in memory so the deliberately slow hash is not recomputed
    /// for every request. A failure is answered with 401 and <c>WWW-Authenticate: Basic realm="..."</c>.
    /// </summary>
    public class BasicAuthSettings
    {
        #region Public-Members

        /// <summary>
        /// True to accept HTTP Basic credentials. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Realm sent in the <c>WWW-Authenticate</c> challenge. Default is <c>Switchboard</c>. At most 128 characters,
        /// without double quotes, backslashes, or control characters. Null or whitespace restores the default.
        /// </summary>
        public string Realm
        {
            get => _Realm;
            set => _Realm = String.IsNullOrWhiteSpace(value) ? "Switchboard" : value.Trim();
        }

        /// <summary>
        /// Accepted users. Default is empty. At most 256 entries
        /// (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxBasicUsers"/>); user names must be unique.
        /// </summary>
        public List<BasicAuthUser> Users
        {
            get => _Users;
            set => _Users = value ?? new List<BasicAuthUser>();
        }

        /// <summary>
        /// True to remove the <c>Authorization</c> header before the request is forwarded to the origin when Basic
        /// authentication authenticated it, as API keys are stripped. A request authenticated another way keeps its
        /// header. Default is true.
        /// </summary>
        public bool StripFromRequest { get; set; } = true;

        #endregion

        #region Private-Members

        private string _Realm = "Switchboard";
        private List<BasicAuthUser> _Users = new List<BasicAuthUser>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public BasicAuthSettings()
        {
        }

        #endregion
    }
}
