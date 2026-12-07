#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Enumeration query for credentials. <see cref="EnumerationQuery.Search"/> matches Name and Description; name ordering sorts by Name.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class CredentialEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only credentials of this user. Null for every user. Query-string name: <c>user</c>.
        /// </summary>
        public Guid? UserGUID { get; set; } = null;

        /// <summary>
        /// Only active (true) or inactive (false) records. Null for both. Query-string name: <c>active</c>.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public CredentialEnumerationQuery()
        {
        }

        #endregion
    }
}
