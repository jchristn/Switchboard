#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for blocked header operations.
    /// </summary>
    public interface IBlockedHeaderMethods
    {
        /// <summary>
        /// Create a blocked header.
        /// </summary>
        /// <param name="header">Blocked header to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Created blocked header.</returns>
        Task<BlockedHeader> CreateAsync(BlockedHeader header, CancellationToken token = default);

        /// <summary>
        /// Get a blocked header by ID.
        /// </summary>
        /// <param name="id">Blocked header ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Blocked header or null if not found.</returns>
        Task<BlockedHeader?> GetByIdAsync(int id, CancellationToken token = default);

        /// <summary>
        /// Get a blocked header by name.
        /// </summary>
        /// <param name="headerName">Header name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Blocked header or null if not found.</returns>
        Task<BlockedHeader?> GetByNameAsync(string headerName, CancellationToken token = default);

        /// <summary>
        /// Enumerate blocked headers one page at a time. Filtering, ordering, and paging run in the database. Created orderings sort by Id (creation order).
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token.</exception>
        Task<EnumerationResult<BlockedHeader>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Delete a blocked header by ID.
        /// </summary>
        /// <param name="id">Blocked header ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdAsync(int id, CancellationToken token = default);

        /// <summary>
        /// Delete a blocked header by name.
        /// </summary>
        /// <param name="headerName">Header name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByNameAsync(string headerName, CancellationToken token = default);

        /// <summary>
        /// Check if a header is blocked.
        /// </summary>
        /// <param name="headerName">Header name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if blocked, false otherwise.</returns>
        Task<bool> IsBlockedAsync(string headerName, CancellationToken token = default);

        /// <summary>
        /// Get the total count of blocked headers.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<int> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Record which blocked headers the settings file defines: those named get the stored settings-file mark, and any
        /// other that had it loses it (it is then an ordinary API-managed row). Used by the settings import.
        /// </summary>
        /// <param name="identifiers">The settings file's header names (compared without regard to case). Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The keys whose mark was removed: rows the settings file defined before and no longer does. Never null.</returns>
        Task<List<string>> MarkSettingsFileAsync(IReadOnlyCollection<string> identifiers, CancellationToken token = default);
    }
}
