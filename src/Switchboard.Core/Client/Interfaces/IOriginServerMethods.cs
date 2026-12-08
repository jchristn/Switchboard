#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for origin server operations.
    /// </summary>
    public interface IOriginServerMethods
    {
        /// <summary>
        /// Create an origin server.
        /// </summary>
        /// <param name="config">Origin server configuration.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Created origin server configuration.</returns>
        Task<OriginServerConfig> CreateAsync(OriginServerConfig config, CancellationToken token = default);

        /// <summary>
        /// Get an origin server by GUID.
        /// </summary>
        /// <param name="guid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Origin server configuration or null if not found.</returns>
        Task<OriginServerConfig?> GetByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Get an origin server by identifier.
        /// </summary>
        /// <param name="identifier">Origin server identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Origin server configuration or null if not found.</returns>
        Task<OriginServerConfig?> GetByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Enumerate origin servers one page at a time. Filtering, ordering, and paging run in the database. <see cref="EnumerationQuery.Search"/> matches Identifier, Name, and Hostname; name ordering sorts by Name.
        /// Pass an <see cref="OriginEnumerationQuery"/> to return only origins of one <see cref="OriginTypeEnum"/>.
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters): an <see cref="EnumerationQuery"/> or an <see cref="OriginEnumerationQuery"/>. Null uses the defaults (100 records, newest first, every type).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token, or an undefined origin type.</exception>
        Task<EnumerationResult<OriginServerConfig>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Update an origin server.
        /// </summary>
        /// <param name="config">Origin server configuration to update.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Updated origin server configuration.</returns>
        Task<OriginServerConfig> UpdateAsync(OriginServerConfig config, CancellationToken token = default);

        /// <summary>
        /// Delete an origin server by GUID.
        /// </summary>
        /// <param name="guid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Delete an origin server by identifier.
        /// </summary>
        /// <param name="identifier">Origin server identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Check if an origin server exists by GUID.
        /// </summary>
        /// <param name="guid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if exists, false otherwise.</returns>
        Task<bool> ExistsByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Check if an origin server exists by identifier.
        /// </summary>
        /// <param name="identifier">Origin server identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if exists, false otherwise.</returns>
        Task<bool> ExistsByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Get the total count of origin servers.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<int> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Record which origin servers the settings file defines: those named get the stored settings-file mark, and any
        /// other that had it loses it (it is then an ordinary API-managed row). Used by the settings import.
        /// </summary>
        /// <param name="identifiers">The settings file's origin identifiers. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The keys whose mark was removed: rows the settings file defined before and no longer does. Never null.</returns>
        Task<List<string>> MarkSettingsFileAsync(IReadOnlyCollection<string> identifiers, CancellationToken token = default);
    }
}
