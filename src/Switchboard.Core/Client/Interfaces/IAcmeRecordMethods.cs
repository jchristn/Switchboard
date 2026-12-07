#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for ACME state operations (account, certificate, pending challenges).
    /// </summary>
    public interface IAcmeRecordMethods
    {
        /// <summary>
        /// Get a record by identifier.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null if not found.</returns>
        Task<AcmeRecord?> GetAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Create or replace a record. Its <see cref="AcmeRecord.UpdatedUtc"/> is set to now.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record as written.</returns>
        Task<AcmeRecord> WriteAsync(AcmeRecord record, CancellationToken token = default);

        /// <summary>
        /// Delete a record by identifier. Deleting one that does not exist is not an error.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteAsync(string id, CancellationToken token = default);
    }
}
