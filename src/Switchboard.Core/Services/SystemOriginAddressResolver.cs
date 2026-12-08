#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Resolves origin hostnames with the operating system resolver (<see cref="Dns.GetHostAddressesAsync(string, CancellationToken)"/>).
    /// An IP address literal resolves to itself. Stateless and thread-safe.
    /// </summary>
    public class SystemOriginAddressResolver : IOriginAddressResolver
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SystemOriginAddressResolver()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string hostname, CancellationToken token)
        {
            if (String.IsNullOrEmpty(hostname)) throw new ArgumentNullException(nameof(hostname));
            if (IPAddress.TryParse(hostname.Trim('[', ']'), out IPAddress? literal)) return new List<IPAddress> { literal };
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(hostname, token).ConfigureAwait(false);
            return addresses ?? Array.Empty<IPAddress>();
        }

        #endregion
    }
}
