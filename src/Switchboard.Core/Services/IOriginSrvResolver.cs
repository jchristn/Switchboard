#nullable enable

namespace Switchboard.Core.Services
{
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Looks up the SRV records of an origin with <see cref="OriginConnectionSettings.Srv"/> (7.4.0) and the addresses of
    /// their targets. The default is <see cref="DnsOriginSrvResolver"/>; tests supply their own. Implementations must be
    /// thread-safe.
    /// </summary>
    public interface IOriginSrvResolver
    {
        /// <summary>
        /// Look up the SRV records of <see cref="OriginSrvSettings.Name"/>.
        /// </summary>
        /// <param name="settings">SRV settings: the name, the DNS servers, the timeout. Never null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records with the addresses found for their targets (a target whose addresses are not known has none,
        /// and the caller resolves it). Empty when the name has no SRV records. Never null.</returns>
        /// <exception cref="Switchboard.Core.Dns.DnsQueryException">Thrown when no DNS server answered.</exception>
        /// <exception cref="System.OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        Task<SrvLookupResult> ResolveAsync(OriginSrvSettings settings, CancellationToken token);
    }
}
