#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// Matches IP addresses against a list of CIDR ranges and single addresses. IPv4-mapped IPv6 addresses
    /// (<c>::ffff:192.0.2.1</c>) are compared as IPv4. Invalid entries are skipped and reported through
    /// <see cref="InvalidEntries"/>. Immutable and thread-safe once constructed.
    /// </summary>
    public class IpAddressMatcher
    {
        #region Public-Members

        /// <summary>
        /// Entries that could not be parsed. Never null.
        /// </summary>
        public IReadOnlyList<string> InvalidEntries
        {
            get => _InvalidEntries;
        }

        /// <summary>
        /// Number of valid ranges.
        /// </summary>
        public int Count
        {
            get => _Networks.Count;
        }

        #endregion

        #region Private-Members

        private readonly List<IPNetwork> _Networks = new List<IPNetwork>();
        private readonly List<string> _InvalidEntries = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate from CIDR ranges or single addresses.
        /// </summary>
        /// <param name="entries">Entries; null is treated as empty.</param>
        public IpAddressMatcher(IEnumerable<string>? entries)
        {
            if (entries == null) return;
            foreach (string entry in entries)
            {
                if (TryParseEntry(entry, out IPNetwork network)) _Networks.Add(network);
                else _InvalidEntries.Add(entry ?? "");
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a CIDR range (<c>10.0.0.0/8</c>) or single address (<c>192.0.2.1</c>, <c>2001:db8::1</c>).
        /// Host bits set in a CIDR base address are cleared, so <c>10.1.2.3/8</c> means <c>10.0.0.0/8</c>.
        /// </summary>
        /// <param name="entry">Entry; may be null.</param>
        /// <param name="network">Parsed network.</param>
        /// <returns>True if parsed.</returns>
        public static bool TryParseEntry(string? entry, out IPNetwork network)
        {
            network = default;
            if (String.IsNullOrWhiteSpace(entry)) return false;
            string e = entry.Trim();

            int slash = e.IndexOf('/');
            if (slash < 0)
            {
                if (!IPAddress.TryParse(e, out IPAddress? single)) return false;
                single = Normalize(single);
                network = new IPNetwork(single, single.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
                return true;
            }

            string addressPart = e.Substring(0, slash);
            string prefixPart = e.Substring(slash + 1);
            if (!IPAddress.TryParse(addressPart, out IPAddress? baseAddress)) return false;
            if (!Int32.TryParse(prefixPart, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int prefix)) return false;

            baseAddress = Normalize(baseAddress);
            int max = baseAddress.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            if (prefix < 0 || prefix > max) return false;

            byte[] bytes = baseAddress.GetAddressBytes();
            for (int bit = prefix; bit < max; bit++)
            {
                bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
            }

            network = new IPNetwork(new IPAddress(bytes), prefix);
            return true;
        }

        /// <summary>
        /// Determine whether an address string is inside any range.
        /// </summary>
        /// <param name="address">Address; may be null or invalid (returns false).</param>
        /// <returns>True if contained.</returns>
        public bool Contains(string? address)
        {
            if (String.IsNullOrWhiteSpace(address)) return false;
            if (!IPAddress.TryParse(StripZoneAndBrackets(address), out IPAddress? parsed)) return false;
            return Contains(parsed);
        }

        /// <summary>
        /// Determine whether an address is inside any range.
        /// </summary>
        /// <param name="address">Address; may be null (returns false).</param>
        /// <returns>True if contained.</returns>
        public bool Contains(IPAddress? address)
        {
            if (address == null) return false;
            IPAddress normalized = Normalize(address);
            foreach (IPNetwork network in _Networks)
            {
                if (network.BaseAddress.AddressFamily != normalized.AddressFamily) continue;
                if (network.Contains(normalized)) return true;
            }
            return false;
        }

        /// <summary>
        /// Normalize an address: IPv4-mapped IPv6 becomes IPv4, and any IPv6 scope id is dropped.
        /// </summary>
        /// <param name="address">Address.</param>
        /// <returns>Normalized address.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the address is null.</exception>
        public static IPAddress Normalize(IPAddress address)
        {
            ArgumentNullException.ThrowIfNull(address);
            if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
                return new IPAddress(address.GetAddressBytes());
            return address;
        }

        /// <summary>
        /// Remove surrounding brackets and a trailing port from an address literal, for example
        /// <c>[2001:db8::1]:443</c> becomes <c>2001:db8::1</c> and <c>192.0.2.1:80</c> becomes <c>192.0.2.1</c>.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>Address text, or an empty string.</returns>
        public static string StripZoneAndBrackets(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "";
            string v = value.Trim().Trim('"');
            if (v.StartsWith("[", StringComparison.Ordinal))
            {
                int close = v.IndexOf(']');
                return close > 0 ? v.Substring(1, close - 1) : v.TrimStart('[');
            }
            int firstColon = v.IndexOf(':');
            if (firstColon > 0 && firstColon == v.LastIndexOf(':')) v = v.Substring(0, firstColon);
            return v;
        }

        #endregion
    }
}
