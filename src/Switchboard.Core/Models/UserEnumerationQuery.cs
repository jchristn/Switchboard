#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Enumeration query for users. <see cref="EnumerationQuery.Search"/> matches Username, Email, FirstName and LastName; name ordering sorts by Username.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class UserEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only active (true) or inactive (false) records. Null for both. Query-string name: <c>active</c>.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public UserEnumerationQuery()
        {
        }

        #endregion
    }
}
