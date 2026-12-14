#nullable enable

namespace Switchboard.Core.Services
{
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// One instance an expanded origin should have after a refresh, built by <see cref="OriginAddressExpansionService"/>:
    /// an address for A and AAAA expansion, or an address, port, and SRV record details for SRV discovery (7.4.0). Not
    /// thread-safe; used under the service's lock.
    /// </summary>
    internal sealed class OriginInstanceSpec
    {
        #region Internal-Members

        /// <summary>
        /// Address to connect to.
        /// </summary>
        internal IPAddress Address { get; set; } = IPAddress.None;

        /// <summary>
        /// For an SRV instance, the record's port; null for A and AAAA expansion (the origin's port).
        /// </summary>
        internal int? Port { get; set; } = null;

        /// <summary>
        /// For an SRV instance, the record's target; null otherwise.
        /// </summary>
        internal string? Target { get; set; } = null;

        /// <summary>
        /// For an SRV instance, the record's priority.
        /// </summary>
        internal int Priority { get; set; } = 0;

        /// <summary>
        /// For an SRV instance, the record's weight.
        /// </summary>
        internal int Weight { get; set; } = 0;

        /// <summary>
        /// For an SRV instance, the rank of its priority among the lookup's priorities (0 = lowest value).
        /// </summary>
        internal int Rank { get; set; } = 0;

        /// <summary>
        /// For an SRV instance, the factor its weight applies to the endpoint mapping's weight.
        /// </summary>
        internal double Scale { get; set; } = 1.0;

        /// <summary>
        /// The key that matches the spec to an existing instance: the address, or for SRV the address and port.
        /// </summary>
        internal string Key
        {
            get => KeyOf(Address, Port);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The instance key for an address and an optional port: <c>address</c>, <c>address:port</c>, or
        /// <c>[ipv6]:port</c>. Also the part of the instance identifier after <c>@</c>.
        /// </summary>
        /// <param name="address">Address.</param>
        /// <param name="port">Port, or null.</param>
        /// <returns>Key.</returns>
        internal static string KeyOf(IPAddress address, int? port)
        {
            if (!port.HasValue) return address.ToString();
            return address.AddressFamily == AddressFamily.InterNetworkV6
                ? "[" + address + "]:" + port.Value
                : address + ":" + port.Value;
        }

        #endregion
    }
}
