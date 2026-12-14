#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.NetworkInformation;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A name server given as <c>host</c> or <c>host:port</c> (IPv6 in brackets, or bare without a port).
    /// </summary>
    internal sealed class DnsServerAddress
    {
        #region Public-Members

        /// <summary>
        /// Host name or IP address.
        /// </summary>
        public string Host { get; }

        /// <summary>
        /// Port (53 unless given).
        /// </summary>
        public int Port { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="host">Host.</param>
        /// <param name="port">Port.</param>
        public DnsServerAddress(string host, int port)
        {
            Host = host;
            Port = port;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse <c>host</c>, <c>host:port</c>, <c>[v6]</c>, <c>[v6]:port</c>, or a bare IPv6 address.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="address">The address, or null.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParse(string? text, out DnsServerAddress? address)
        {
            address = null;
            if (String.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            string host;
            int port = 53;
            if (s.StartsWith('['))
            {
                int close = s.IndexOf(']');
                if (close < 0) return false;
                host = s.Substring(1, close - 1);
                string rest = s.Substring(close + 1);
                if (rest.Length > 0)
                {
                    if (!rest.StartsWith(':') || !TryPort(rest.Substring(1), out port)) return false;
                }
                if (!IPAddress.TryParse(host, out IPAddress? v6) || v6.AddressFamily != AddressFamily.InterNetworkV6) return false;
            }
            else if (s.Count(c => c == ':') > 1)
            {
                if (!IPAddress.TryParse(s, out IPAddress? v6) || v6.AddressFamily != AddressFamily.InterNetworkV6) return false;
                host = s;
            }
            else
            {
                int colon = s.IndexOf(':');
                host = colon < 0 ? s : s.Substring(0, colon);
                if (colon >= 0 && !TryPort(s.Substring(colon + 1), out port)) return false;
                if (!IPAddress.TryParse(host, out _) && !IsHostName(host)) return false;
            }
            address = new DnsServerAddress(host, port);
            return true;
        }

        /// <summary>
        /// The endpoints to send queries to: the address itself, or every address the host name resolves to.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Endpoints; empty when the name does not resolve.</returns>
        public async Task<List<IPEndPoint>> ResolveAsync(CancellationToken token)
        {
            if (IPAddress.TryParse(Host, out IPAddress? ip)) return new List<IPEndPoint> { new IPEndPoint(ip, Port) };
            try
            {
                IPAddress[] addresses = await System.Net.Dns.GetHostAddressesAsync(Host, token).ConfigureAwait(false);
                return addresses.Select(a => new IPEndPoint(a, Port)).ToList();
            }
            catch (SocketException)
            {
                return new List<IPEndPoint>();
            }
        }

        /// <summary>
        /// The resolvers the operating system uses, from the network interfaces that are up (IPv4 first).
        /// </summary>
        /// <returns>Endpoints on port 53; empty when none are known.</returns>
        public static List<IPEndPoint> SystemResolvers()
        {
            List<IPEndPoint> result = new List<IPEndPoint>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (IPAddress a in nic.GetIPProperties().DnsAddresses)
                    {
                        if (a.IsIPv6LinkLocal || a.IsIPv6SiteLocal) continue;
                        if (!result.Any(r => r.Address.Equals(a))) result.Add(new IPEndPoint(a, 53));
                    }
                }
            }
            catch (NetworkInformationException)
            {
            }
            catch (PlatformNotSupportedException)
            {
            }
            return result.OrderBy(r => r.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToList();
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return (Host.Contains(':') ? "[" + Host + "]" : Host) + ":" + Port.ToString(CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Methods

        private static bool TryPort(string text, out int port)
        {
            return Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port >= 1 && port <= 65535;
        }

        private static bool IsHostName(string host)
        {
            if (host.Length == 0 || host.Length > 253) return false;
            foreach (string label in host.TrimEnd('.').Split('.'))
            {
                if (label.Length == 0 || label.Length > 63) return false;
                foreach (char c in label)
                {
                    if (!Char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') return false;
                }
            }
            return true;
        }

        #endregion
    }
}
