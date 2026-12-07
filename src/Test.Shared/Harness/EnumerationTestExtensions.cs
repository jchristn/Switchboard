#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Models;

    /// <summary>
    /// Test helpers that read a whole collection through the paged <c>EnumerateAsync</c> client methods, in creation
    /// order unless a query says otherwise. Production code never holds a whole table this way; tests use it to
    /// assert on small fixtures.
    /// </summary>
    public static class EnumerationTestExtensions
    {
        #region Public-Methods

        /// <summary>
        /// Read every origin.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<OriginServerConfig>> AllAsync(this IOriginServerMethods methods, EnumerationQuery? query = null)
        {
            return WalkAsync<EnumerationQuery, OriginServerConfig>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every endpoint.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<ApiEndpointConfig>> AllAsync(this IApiEndpointMethods methods, EnumerationQuery? query = null)
        {
            return WalkAsync<EnumerationQuery, ApiEndpointConfig>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every route.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<EndpointRoute>> AllAsync(this IEndpointRouteMethods methods, RouteEnumerationQuery? query = null)
        {
            return WalkAsync<RouteEnumerationQuery, EndpointRoute>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every mapping.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<EndpointOriginMapping>> AllAsync(this IEndpointOriginMappingMethods methods, MappingEnumerationQuery? query = null)
        {
            return WalkAsync<MappingEnumerationQuery, EndpointOriginMapping>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every rewrite.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<UrlRewrite>> AllAsync(this IUrlRewriteMethods methods, RewriteEnumerationQuery? query = null)
        {
            return WalkAsync<RewriteEnumerationQuery, UrlRewrite>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every blocked header.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<BlockedHeader>> AllAsync(this IBlockedHeaderMethods methods, EnumerationQuery? query = null)
        {
            return WalkAsync<EnumerationQuery, BlockedHeader>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every user.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<UserMaster>> AllAsync(this IUserMethods methods, UserEnumerationQuery? query = null)
        {
            return WalkAsync<UserEnumerationQuery, UserMaster>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every credential.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<Credential>> AllAsync(this ICredentialMethods methods, CredentialEnumerationQuery? query = null)
        {
            return WalkAsync<CredentialEnumerationQuery, Credential>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read every request history record.
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="query">Optional filters; paging fields are managed by the walk.</param>
        /// <returns>All matching records.</returns>
        public static Task<List<RequestHistory>> AllAsync(this IRequestHistoryMethods methods, RequestHistoryEnumerationQuery? query = null)
        {
            return WalkAsync<RequestHistoryEnumerationQuery, RequestHistory>(methods.EnumerateAsync, query);
        }

        /// <summary>
        /// Read the newest request history records (CreatedDescending).
        /// </summary>
        /// <param name="methods">Client methods.</param>
        /// <param name="count">Records to return (1-1000).</param>
        /// <returns>Up to count records, newest first.</returns>
        public static async Task<List<RequestHistory>> RecentAsync(this IRequestHistoryMethods methods, int count)
        {
            RequestHistoryEnumerationQuery query = new RequestHistoryEnumerationQuery();
            query.MaxResults = count;
            query.Ordering = EnumerationOrderEnum.CreatedDescending;
            EnumerationResult<RequestHistory> page = await methods.EnumerateAsync(query).ConfigureAwait(false);
            return page.Objects;
        }

        #endregion

        #region Private-Methods

        private static async Task<List<T>> WalkAsync<TQuery, T>(
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch,
            TQuery? query) where TQuery : EnumerationQuery, new()
        {
            TQuery effective = query ?? EnumerationPager.CreationOrder<TQuery>();
            if (query != null) effective.MaxResults = EnumerationQuery.MaximumMaxResults;
            List<T> items = new List<T>();
            await foreach (T item in EnumerationPager.WalkAsync(fetch, effective, CancellationToken.None).ConfigureAwait(false))
                items.Add(item);
            return items;
        }

        #endregion
    }
}
