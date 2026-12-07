#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for endpoint route operations.
    /// </summary>
    public interface IEndpointRouteMethods
    {
        /// <summary>
        /// Create an endpoint route.
        /// </summary>
        /// <param name="route">Endpoint route to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Created endpoint route.</returns>
        Task<EndpointRoute> CreateAsync(EndpointRoute route, CancellationToken token = default);

        /// <summary>
        /// Get an endpoint route by ID.
        /// </summary>
        /// <param name="id">Endpoint route ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Endpoint route or null if not found.</returns>
        Task<EndpointRoute?> GetByIdAsync(int id, CancellationToken token = default);

        /// <summary>
        /// Enumerate endpoint routes one page at a time. Filtering, ordering, and paging run in the database. Created orderings sort by Id (creation order).
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token.</exception>
        Task<EnumerationResult<EndpointRoute>> EnumerateAsync(RouteEnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Update an endpoint route.
        /// </summary>
        /// <param name="route">Endpoint route to update.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Updated endpoint route.</returns>
        Task<EndpointRoute> UpdateAsync(EndpointRoute route, CancellationToken token = default);

        /// <summary>
        /// Delete an endpoint route by ID.
        /// </summary>
        /// <param name="id">Endpoint route ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdAsync(int id, CancellationToken token = default);

        /// <summary>
        /// Delete all routes for an API endpoint.
        /// </summary>
        /// <param name="endpointGuid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default);

        /// <summary>
        /// Get the total count of endpoint routes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<int> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Get the count of routes for an API endpoint.
        /// </summary>
        /// <param name="endpointGuid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Route count.</returns>
        Task<int> CountByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default);
    }
}
