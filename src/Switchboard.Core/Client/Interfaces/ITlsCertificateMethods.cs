#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Per-name TLS certificates in the <c>tls_certificates</c> table (7.4.0). Records carry the encrypted PKCS#12 in
    /// <see cref="TlsCertificateRecord.EncryptedPfx"/>; these methods store and return it as is (the daemon's
    /// certificate manager encrypts and decrypts it). Thread-safe when the underlying driver is.
    /// </summary>
    public interface ITlsCertificateMethods
    {
        /// <summary>
        /// Get a certificate by its name (case-insensitive; names are stored lowercase).
        /// </summary>
        /// <param name="name">Name: a host name, a wildcard name, or an IP address.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record, or null when none is stored under the name.</returns>
        /// <exception cref="System.ArgumentNullException">Thrown when <paramref name="name"/> is null or empty.</exception>
        Task<TlsCertificateRecord?> GetAsync(string name, CancellationToken token = default);

        /// <summary>
        /// Page through stored certificates. Paging, ordering, search (name and host names), and the
        /// <see cref="TlsCertificateEnumerationQuery.Issuer"/> and <see cref="TlsCertificateEnumerationQuery.Source"/>
        /// filters run in SQL.
        /// </summary>
        /// <param name="query">Query; null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        Task<EnumerationResult<TlsCertificateRecord>> EnumerateAsync(TlsCertificateEnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Read every stored certificate, a page of 1000 at a time.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>All records, ordered by name. Never null.</returns>
        Task<List<TlsCertificateRecord>> ReadAllAsync(CancellationToken token = default);

        /// <summary>
        /// Insert a certificate under a name that has none.
        /// </summary>
        /// <param name="record">Record; <see cref="TlsCertificateRecord.Name"/> is lowercased.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when inserted; false when a record with that name already exists (another instance stored it first).</returns>
        Task<bool> TryInsertAsync(TlsCertificateRecord record, CancellationToken token = default);

        /// <summary>
        /// Insert or replace a certificate. Sets <see cref="TlsCertificateRecord.UpdatedUtc"/>.
        /// </summary>
        /// <param name="record">Record; <see cref="TlsCertificateRecord.Name"/> is lowercased.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record written.</returns>
        Task<TlsCertificateRecord> WriteAsync(TlsCertificateRecord record, CancellationToken token = default);

        /// <summary>
        /// Delete a certificate by name. Nothing happens when none is stored.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a record was deleted.</returns>
        Task<bool> DeleteAsync(string name, CancellationToken token = default);

        /// <summary>
        /// Count stored certificates.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<long> CountAsync(CancellationToken token = default);
    }
}
