#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for endpoint-origin mapping operations.
    /// </summary>
    public interface IEndpointOriginMappingMethods
    {
        /// <summary>
        /// Create an endpoint-origin mapping.
        /// </summary>
        /// <param name="mapping">Mapping to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Created mapping.</returns>
        Task<EndpointOriginMapping> CreateAsync(EndpointOriginMapping mapping, CancellationToken token = default);

        /// <summary>
        /// Get a mapping by ID.
        /// </summary>
        /// <param name="id">Mapping ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Mapping or null if not found.</returns>
        Task<EndpointOriginMapping?> GetByIdAsync(int id, CancellationToken token = default);

        /// <summary>
        /// Enumerate endpoint-origin mappings one page at a time. Filtering, ordering, and paging run in the database. Created orderings sort by Id (creation order).
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token.</exception>
        Task<EnumerationResult<EndpointOriginMapping>> EnumerateAsync(MappingEnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Delete a mapping by ID.
        /// </summary>
        /// <param name="id">Mapping ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdAsync(int id, CancellationToken token = default);

        /// <summary>
        /// Delete all mappings for an API endpoint.
        /// </summary>
        /// <param name="endpointGuid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default);

        /// <summary>
        /// Delete all mappings for an origin server.
        /// </summary>
        /// <param name="originGuid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByOriginGuidAsync(Guid originGuid, CancellationToken token = default);

        /// <summary>
        /// Check if a mapping exists.
        /// </summary>
        /// <param name="endpointGuid">API endpoint GUID.</param>
        /// <param name="originGuid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if exists, false otherwise.</returns>
        Task<bool> ExistsAsync(Guid endpointGuid, Guid originGuid, CancellationToken token = default);

        /// <summary>
        /// Get the total count of mappings.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<int> CountAsync(CancellationToken token = default);
    }
}
