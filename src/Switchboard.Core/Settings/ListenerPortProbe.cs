#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Finds another process already accepting connections on a listener's port before Switchboard binds it
    /// (<see cref="ListenerValidator.CodePortInUse"/>). macOS and Windows let a socket bind a more specific address
    /// (for example 127.0.0.1) beside another socket on the wildcard address of the same port, and the more specific
    /// socket then takes every connection to its address; Linux normally refuses such a bind. The probe makes the
    /// clash an error on every operating system: it connects to the addresses the listener would serve (the loopback
    /// addresses 127.0.0.1 and ::1 for a wildcard bind such as <c>*</c>, <c>+</c>, <c>0.0.0.0</c>, or <c>::</c>; the
    /// resolved addresses of <c>localhost</c> or another host name; the address itself otherwise), and any connection
    /// accepted means another listener is there. It runs before any Switchboard socket is bound, so listeners of the
    /// same instance that share a port on different addresses never find each other. A listener on a non-loopback
    /// address of another process is not seen when Switchboard binds a wildcard address. Thread-safe (stateless).
    /// </summary>
    public static class ListenerPortProbe
    {
        #region Public-Members

        /// <summary>
        /// Longest wait for each probe connection, in milliseconds. A probe that is not answered in time counts as no
        /// listener. Value is 250.
        /// </summary>
        public const int DefaultTimeoutMs = 250;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The addresses a listener bound to <paramref name="hostname"/> would serve, as probed by
        /// <see cref="FindListener"/>.
        /// </summary>
        /// <param name="hostname">Bind host name or address; null or empty is the wildcard address.</param>
        /// <returns>Addresses to probe; empty when the host name cannot be resolved. Never null.</returns>
        public static List<IPAddress> AddressesToProbe(string? hostname)
        {
            List<IPAddress> addresses = new List<IPAddress>();
            string host = String.IsNullOrWhiteSpace(hostname) ? "*" : hostname.Trim();
            if (host.StartsWith("[", StringComparison.Ordinal) && host.EndsWith("]", StringComparison.Ordinal)) host = host.Substring(1, host.Length - 2);

            if (host == "*" || host == "+" || host == "0.0.0.0" || host == "::" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                addresses.Add(IPAddress.Loopback);
                addresses.Add(IPAddress.IPv6Loopback);
                return addresses;
            }

            if (IPAddress.TryParse(host, out IPAddress? parsed))
            {
                addresses.Add(parsed);
                return addresses;
            }

            try
            {
                addresses.AddRange(Dns.GetHostAddresses(host).Distinct());
            }
            catch (SocketException)
            {
            }
            catch (ArgumentException)
            {
            }
            return addresses;
        }

        /// <summary>
        /// Find another listener on the port: the first probed address (see <see cref="AddressesToProbe"/>) that
        /// accepts a connection. The probes run at the same time, each for at most <paramref name="timeoutMs"/>.
        /// </summary>
        /// <param name="hostname">Bind host name or address; null or empty is the wildcard address.</param>
        /// <param name="port">Port; outside 1 to 65535 returns null.</param>
        /// <param name="timeoutMs">Longest wait per probe, in milliseconds. Minimum is 1.</param>
        /// <returns>The address and port that answered (for example <c>127.0.0.1:8000</c>), or null when none did.</returns>
        public static string? FindListener(string? hostname, int port, int timeoutMs = DefaultTimeoutMs)
        {
            if (port < 1 || port > 65535) return null;
            List<IPAddress> addresses = AddressesToProbe(hostname);
            if (addresses.Count == 0) return null;

            Task<bool>[] probes = addresses.Select(a => AcceptsAsync(a, port, Math.Max(1, timeoutMs))).ToArray();
            Task.WaitAll(probes);
            for (int i = 0; i < probes.Length; i++)
            {
                if (probes[i].Result) return new IPEndPoint(addresses[i], port).ToString();
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static async Task<bool> AcceptsAsync(IPAddress address, int port, int timeoutMs)
        {
            try
            {
                using (Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
                using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
                {
                    await socket.ConnectAsync(new IPEndPoint(address, port), cts.Token).ConfigureAwait(false);
                    return true;
                }
            }
            catch (SocketException)
            {
                // Refused, or the address family or address is not available here (for example no IPv6 loopback).
                return false;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        #endregion
    }
}
