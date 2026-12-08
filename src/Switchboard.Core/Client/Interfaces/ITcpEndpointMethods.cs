#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// TCP endpoint operations. Records are read with their origin list and IP filter entries filled in from the
    /// child tables. Thread safety follows the database driver (both drivers are safe for concurrent use).
    /// </summary>
    public interface ITcpEndpointMethods
    {
        /// <summary>
        /// Create a TCP endpoint, with its origin list and IP filter entries. Sets <see cref="TcpEndpointConfig.CreatedUtc"/>
        /// and <see cref="TcpEndpointConfig.ModifiedUtc"/>. The record is not validated here (see
        /// <see cref="Switchboard.Core.Policies.TcpEndpointValidator"/>).
        /// </summary>
        /// <param name="config">TCP endpoint. Cannot be null; its identifier cannot be empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created record.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the identifier is empty.</exception>
        Task<TcpEndpointConfig> CreateAsync(TcpEndpointConfig config, CancellationToken token = default);

        /// <summary>
        /// Get a TCP endpoint by its GUID (derived from the identifier).
        /// </summary>
        /// <param name="guid">GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when none matches.</returns>
        Task<TcpEndpointConfig?> GetByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Get a TCP endpoint by identifier (case-sensitive).
        /// </summary>
        /// <param name="identifier">Identifier. Cannot be null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when none matches.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="identifier"/> is null or empty.</exception>
        Task<TcpEndpointConfig?> GetByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Enumerate TCP endpoints one page at a time. Filtering, ordering, and paging run in the database.
        /// <see cref="EnumerationQuery.Search"/> matches Identifier, Name, and Listener; name ordering sorts by Name.
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token.</exception>
        Task<EnumerationResult<TcpEndpointConfig>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Update a TCP endpoint, replacing its origin list and IP filter entries. Sets
        /// <see cref="TcpEndpointConfig.ModifiedUtc"/>; <see cref="TcpEndpointConfig.CreatedUtc"/> is kept from the stored record.
        /// </summary>
        /// <param name="config">TCP endpoint. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated record.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> is null.</exception>
        Task<TcpEndpointConfig> UpdateAsync(TcpEndpointConfig config, CancellationToken token = default);

        /// <summary>
        /// Delete a TCP endpoint by identifier; its child rows go with it. Deleting a missing record does nothing.
        /// </summary>
        /// <param name="identifier">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Check whether a TCP endpoint exists by identifier (case-sensitive).
        /// </summary>
        /// <param name="identifier">Identifier; null or empty returns false.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it exists.</returns>
        Task<bool> ExistsByIdentifierAsync(string identifier, CancellationToken token = default);

        /// <summary>
        /// Count TCP endpoints.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<int> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Record which TCP endpoints the settings file defines: those named get the stored settings-file mark, and any
        /// other that had it loses it (it is then an ordinary API-managed row). Used by the settings import.
        /// </summary>
        /// <param name="identifiers">The settings file's TCP endpoint identifiers. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The keys whose mark was removed: rows the settings file defined before and no longer does. Never null.</returns>
        Task<List<string>> MarkSettingsFileAsync(IReadOnlyCollection<string> identifiers, CancellationToken token = default);
    }
}
