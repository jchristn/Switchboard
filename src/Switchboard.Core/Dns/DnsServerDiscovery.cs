#nullable enable

namespace Switchboard.Core.Dns
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.NetworkInformation;
    using System.Net.Sockets;

    /// <summary>
    /// Finds the DNS servers to ask (the system's, or configured ones) and parses configured server entries. Stateless and
    /// thread-safe.
    /// </summary>
    public static class DnsServerDiscovery
    {
        #region Public-Members

        /// <summary>
        /// The DNS port, 53.
        /// </summary>
        public const int DefaultPort = 53;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The system's DNS servers: the DNS addresses of every network interface that is up
        /// (<see cref="NetworkInterface.GetAllNetworkInterfaces"/>), in order and without duplicates, on port 53. When the
        /// interfaces report none, the <c>nameserver</c> lines of <c>/etc/resolv.conf</c> when that file exists.
        /// </summary>
        /// <returns>Server endpoints; empty when none is found. Never null.</returns>
        public static List<IPEndPoint> SystemServers()
        {
            List<IPEndPoint> servers = new List<IPEndPoint>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    IPAddressCollection addresses;
                    try
                    {
                        addresses = nic.GetIPProperties().DnsAddresses;
                    }
                    catch (Exception e) when (e is NetworkInformationException || e is PlatformNotSupportedException)
                    {
                        continue;
                    }

                    foreach (IPAddress address in addresses) Add(servers, seen, address);
                }
            }
            catch (NetworkInformationException)
            {
            }

            if (servers.Count == 0) ReadResolvConf(servers, seen, "/etc/resolv.conf");
            return servers;
        }

        /// <summary>
        /// Parse a configured DNS server entry: an IPv4 address, an IPv6 address, either with a port (<c>10.0.0.2:5353</c>,
        /// <c>[fd00::53]:5353</c>), or without one (port 53).
        /// </summary>
        /// <param name="entry">Entry; null or blank fails.</param>
        /// <param name="endPoint">The endpoint, when the entry is valid.</param>
        /// <returns>True when the entry is valid.</returns>
        public static bool TryParseServer(string? entry, out IPEndPoint? endPoint)
        {
            endPoint = null;
            if (String.IsNullOrWhiteSpace(entry)) return false;
            string text = entry.Trim();

            if (IPAddress.TryParse(text, out IPAddress? bare) && !text.StartsWith('['))
            {
                // A bare IPv6 address parses here too ("fd00::53"); IPv4 with a port does not.
                endPoint = new IPEndPoint(bare, DefaultPort);
                return true;
            }

            if (!IPEndPoint.TryParse(text, out IPEndPoint? parsed) || parsed == null) return false;
            if (text.StartsWith('[') && !text.Contains("]:", StringComparison.Ordinal)) parsed.Port = DefaultPort;
            if (parsed.Port == 0)
            {
                if (text.EndsWith(":0", StringComparison.Ordinal)) return false;
                parsed.Port = DefaultPort;
            }
            endPoint = parsed;
            return true;
        }

        /// <summary>
        /// The servers for a configured list: the parsed entries when any is given (invalid entries are skipped), else the
        /// system's (<see cref="SystemServers"/>).
        /// </summary>
        /// <param name="configured">Configured entries; null or empty uses the system's.</param>
        /// <returns>Server endpoints; empty when none is found. Never null.</returns>
        public static List<IPEndPoint> Resolve(IEnumerable<string>? configured)
        {
            List<IPEndPoint> servers = new List<IPEndPoint>();
            if (configured != null)
            {
                foreach (string entry in configured)
                    if (TryParseServer(entry, out IPEndPoint? ep) && ep != null) servers.Add(ep);
            }
            return servers.Count > 0 ? servers : SystemServers();
        }

        #endregion

        #region Private-Methods

        private static void Add(List<IPEndPoint> servers, HashSet<string> seen, IPAddress address)
        {
            if (address == null) return;
            if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6) return;
            // fec0:0:0:ffff::1-3 are the deprecated site-local defaults Windows reports when no IPv6 server is configured.
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv6SiteLocal) return;
            if (seen.Add(address.ToString())) servers.Add(new IPEndPoint(address, DefaultPort));
        }

        private static void ReadResolvConf(List<IPEndPoint> servers, HashSet<string> seen, string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (!line.StartsWith("nameserver", StringComparison.Ordinal)) continue;
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    string value = parts[1];
                    int zone = value.IndexOf('%', StringComparison.Ordinal);
                    if (zone >= 0) value = value.Substring(0, zone);
                    if (IPAddress.TryParse(value, out IPAddress? address)) Add(servers, seen, address);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        #endregion
    }
}
