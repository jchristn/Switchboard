#nullable enable

namespace Switchboard.Core.Models
{
    /// <summary>
    /// Body of <c>POST /cache/purge</c>. With no fields, every entry is deleted.
    /// </summary>
    public class CachePurgeRequest
    {
        #region Public-Members

        /// <summary>
        /// Endpoint whose entries are deleted; null for every endpoint.
        /// </summary>
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Exact path and query whose entries are deleted, as clients request it (for example
        /// <c>/api/users?page=2</c>). Cannot be combined with <see cref="Prefix"/>.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// Path prefix whose entries are deleted (for example <c>/api/users</c> deletes <c>/api/users</c>,
        /// <c>/api/users?page=2</c>, and <c>/api/users/42</c>). Cannot be combined with <see cref="Path"/>.
        /// </summary>
        public string? Prefix { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CachePurgeRequest()
        {
        }

        #endregion
    }
}
