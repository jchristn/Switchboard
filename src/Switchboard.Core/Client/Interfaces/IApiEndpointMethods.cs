#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for API endpoint operations.
    /// </summary>
    public interface IApiEndpointMethods
    {
        /// <summary>
        /// Create an API endpoint.
        /// </summary>
        /// <param name="config">API endpoint configuration.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Created API endpoint configuration.</returns>
        Task<ApiEndpointConfig> CreateAsync(ApiEndpointConfig config, CancellationToken token = default);

        /// <summary>
        /// Get an API endpoint by GUID.
        /// </summary>
        /// <param name="guid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>API endpoint configuration or null if not found.</returns>
        Task<ApiEndpointConfig?> GetByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Get an API endpoint by identifier.
        /// </summary>
        /// <param name="identifier">API endpoint identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>API endpoint configuration or null if not found.</returns>
        Task<ApiEndpointConfig?> GetByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Enumerate API endpoints one page at a time. Filtering, ordering, and paging run in the database. <see cref="EnumerationQuery.Search"/> matches Identifier and Name; name ordering sorts by Name.
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token.</exception>
        Task<EnumerationResult<ApiEndpointConfig>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Update an API endpoint.
        /// </summary>
        /// <param name="config">API endpoint configuration to update.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Updated API endpoint configuration.</returns>
        Task<ApiEndpointConfig> UpdateAsync(ApiEndpointConfig config, CancellationToken token = default);

        /// <summary>
        /// Delete an API endpoint by GUID.
        /// </summary>
        /// <param name="guid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Delete an API endpoint by identifier.
        /// </summary>
        /// <param name="identifier">API endpoint identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Check if an API endpoint exists by GUID.
        /// </summary>
        /// <param name="guid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if exists, false otherwise.</returns>
        Task<bool> ExistsByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Check if an API endpoint exists by identifier.
        /// </summary>
        /// <param name="identifier">API endpoint identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if exists, false otherwise.</returns>
        Task<bool> ExistsByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Get the total count of API endpoints.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<int> CountAsync(CancellationToken token = default);
    }
}
