#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Enumeration query for origin servers. <see cref="EnumerationQuery.Search"/> matches Identifier, Name, and Hostname; name ordering sorts by Name.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class OriginEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only origins of this type (<see cref="OriginTypeEnum.Http"/> or <see cref="OriginTypeEnum.Tcp"/>). Null for every type.
        /// Query-string name: <c>type</c> (case-insensitive).
        /// </summary>
        public OriginTypeEnum? Type { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public OriginEnumerationQuery()
        {
        }

        #endregion
    }
}
