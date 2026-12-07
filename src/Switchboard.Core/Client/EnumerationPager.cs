#nullable enable

namespace Switchboard.Core.Client
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Convenience iterator over an enumeration method: follows <see cref="EnumerationResult{T}.ContinuationToken"/>
    /// one bounded page at a time. For in-process work that must visit every record (configuration reload,
    /// validation, retention). Never collect its output into a single API response. Thread-safe (stateless).
    /// </summary>
    public static class EnumerationPager
    {
        #region Public-Methods

        /// <summary>
        /// Visit every record matched by a query, page by page.
        /// </summary>
        /// <typeparam name="TQuery">Query type.</typeparam>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="fetch">Enumeration method, for example <c>client.ApiEndpoints.EnumerateAsync</c>.</param>
        /// <param name="query">Query with the filters and ordering to apply. Its <see cref="EnumerationQuery.ContinuationToken"/>
        /// is overwritten as the walk advances; a fresh instance should be passed. <see cref="EnumerationQuery.MaxResults"/>
        /// sets the page size (use 1000 for the fewest round trips).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records in the query's order.</returns>
        /// <exception cref="ArgumentNullException">Thrown when fetch or query is null.</exception>
        public static async IAsyncEnumerable<T> WalkAsync<TQuery, T>(
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch,
            TQuery query,
            [EnumeratorCancellation] CancellationToken token = default) where TQuery : EnumerationQuery
        {
            ArgumentNullException.ThrowIfNull(fetch);
            ArgumentNullException.ThrowIfNull(query);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnumerationResult<T> page = await fetch(query, token).ConfigureAwait(false);
                foreach (T item in page.Objects) yield return item;
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken) || page.Objects.Count == 0) yield break;
                query.ContinuationToken = page.ContinuationToken;
            }
        }

        /// <summary>
        /// A query for walking a whole collection in creation order with the largest page size (1000).
        /// </summary>
        /// <typeparam name="TQuery">Query type.</typeparam>
        /// <returns>Query.</returns>
        public static TQuery CreationOrder<TQuery>() where TQuery : EnumerationQuery, new()
        {
            TQuery query = new TQuery();
            query.MaxResults = EnumerationQuery.MaximumMaxResults;
            query.Ordering = Switchboard.Core.EnumerationOrderEnum.CreatedAscending;
            return query;
        }

        #endregion
    }
}
