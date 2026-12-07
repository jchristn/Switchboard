#nullable enable

namespace Switchboard.Core.Services
{
    using System.Collections.Generic;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Resolves an origin hostname to its addresses for origins expanded from DNS
    /// (<see cref="Switchboard.Core.Policies.OriginConnectionSettings.ExpandAddresses"/>). The default is
    /// <see cref="SystemOriginAddressResolver"/>; tests supply their own. Implementations must be thread-safe.
    /// </summary>
    public interface IOriginAddressResolver
    {
        /// <summary>
        /// Resolve a hostname to its A and AAAA addresses.
        /// </summary>
        /// <param name="hostname">Hostname. Never null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The addresses, in any order, possibly with duplicates. Never null; empty when the name has none.</returns>
        /// <exception cref="System.Net.Sockets.SocketException">Thrown when the name cannot be resolved.</exception>
        /// <exception cref="System.OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        Task<IReadOnlyList<IPAddress>> ResolveAsync(string hostname, CancellationToken token);
    }
}
