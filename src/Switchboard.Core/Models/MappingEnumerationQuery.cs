#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Enumeration query for endpoint-origin mappings. Name ordering sorts by the endpoint identifier.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class MappingEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only records of this endpoint (exact match on the endpoint identifier). Null for every endpoint.
        /// Query-string name: <c>endpoint</c>.
        /// </summary>
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only records of this origin (exact match on the origin identifier). Null for every origin.
        /// Query-string name: <c>origin</c>.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public MappingEnumerationQuery()
        {
        }

        #endregion
    }
}
