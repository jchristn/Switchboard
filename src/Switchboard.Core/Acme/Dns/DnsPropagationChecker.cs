#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Waits until DNS-01 challenge records are visible before the ACME service is asked to validate them, and follows
    /// CNAME delegation of <c>_acme-challenge</c> names. Asks the configured resolvers (<see cref="AcmeDnsSettings.Resolvers"/>,
    /// recursion desired), or else the zone's authoritative name servers (found through the system's resolvers) directly.
    /// Thread safe.
    /// </summary>
    internal sealed class DnsPropagationChecker
    {
        #region Public-Members

        /// <summary>
        /// The resolvers used to find zones, name servers, and CNAMEs when none are configured. Defaults to the system's;
        /// tests replace it.
        /// </summary>
        public Func<List<IPEndPoint>> SystemResolvers { get; set; } = DnsServerAddress.SystemResolvers;

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeDns] ";
        private const int _MaxCnameHops = 8;
        private readonly AcmeDnsSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly DnsClient _Client;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">DNS-01 settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        public DnsPropagationChecker(AcmeDnsSettings settings, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Client = new DnsClient(Math.Min(settings.RequestTimeoutMs, 5000));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The name to publish the TXT record at: <paramref name="recordName"/>, or the end of the CNAME chain that starts
        /// there when <see cref="AcmeDnsSettings.FollowCname"/> is set.
        /// </summary>
        /// <param name="recordName">The <c>_acme-challenge</c> name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Name, without the trailing dot.</returns>
        public async Task<string> ResolveRecordNameAsync(string recordName, CancellationToken token)
        {
            string name = recordName.TrimEnd('.');
            if (!_Settings.FollowCname) return name;
            List<IPEndPoint> servers = await RecursiveServersAsync(token).ConfigureAwait(false);
            if (servers.Count == 0) return name;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
            for (int hop = 0; hop < _MaxCnameHops; hop++)
            {
                DnsMessage? answer = await AskAnyAsync(servers, name, DnsRecordTypeEnum.CNAME, true, token).ConfigureAwait(false);
                DnsRecord? cname = answer?.Answers.FirstOrDefault(r => r.Type == (ushort)DnsRecordTypeEnum.CNAME && String.Equals(r.Name.TrimEnd('.'), name, StringComparison.OrdinalIgnoreCase));
                if (cname?.Target == null) break;
                string target = cname.Target.TrimEnd('.');
                if (!seen.Add(target)) break;
                _Logging?.Debug(_Header + name + " is a CNAME for " + target + "; the challenge record goes there");
                name = target;
            }
            return name;
        }

        /// <summary>
        /// Wait until every name answers with all of its values on every server checked, or the propagation timeout
        /// passes. Never throws for DNS failures: a server that does not answer simply has not caught up yet.
        /// </summary>
        /// <param name="expected">Record names and the values each must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when all were seen; false when the timeout passed first (a warning is logged) or the check is
        /// skipped or impossible.</returns>
        public async Task<bool> WaitAsync(IReadOnlyDictionary<string, HashSet<string>> expected, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(expected);
            if (expected.Count == 0 || _Settings.SkipPropagationCheck || _Settings.PropagationTimeoutSeconds == 0) return false;
            DateTime deadline = DateTime.UtcNow.AddSeconds(_Settings.PropagationTimeoutSeconds);
            Dictionary<string, List<IPEndPoint>> serversByName = new Dictionary<string, List<IPEndPoint>>(StringComparer.OrdinalIgnoreCase);
            bool configured = _Settings.Resolvers.Any(r => !String.IsNullOrWhiteSpace(r));
            foreach (string name in expected.Keys)
            {
                List<IPEndPoint> servers = configured
                    ? await ConfiguredServersAsync(token).ConfigureAwait(false)
                    : await AuthoritativeServersAsync(name, token).ConfigureAwait(false);
                if (servers.Count == 0)
                {
                    _Logging?.Warn(_Header + "no name server to check " + name + " on (no resolvers configured or found); not waiting for it to propagate");
                    continue;
                }
                serversByName[name] = servers;
            }
            if (serversByName.Count == 0) return false;

            List<string> pending = serversByName.Keys.ToList();
            while (true)
            {
                List<string> still = new List<string>();
                foreach (string name in pending)
                {
                    if (!await VisibleEverywhereAsync(name, expected[name], serversByName[name], !configured, token).ConfigureAwait(false)) still.Add(name);
                }
                pending = still;
                if (pending.Count == 0)
                {
                    _Logging?.Debug(_Header + "the challenge records are visible on every name server checked");
                    return true;
                }
                if (DateTime.UtcNow >= deadline)
                {
                    _Logging?.Warn(_Header + "the challenge records for " + String.Join(", ", pending) + " were not visible on every name server within "
                        + _Settings.PropagationTimeoutSeconds + " seconds (Acme.Dns.PropagationTimeoutSeconds); asking the ACME service to validate anyway");
                    return false;
                }
                TimeSpan wait = TimeSpan.FromSeconds(_Settings.PropagationPollSeconds);
                TimeSpan left = deadline - DateTime.UtcNow;
                await Task.Delay(wait < left ? wait : left, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The zone that contains a name, from the SOA record the given servers answer with (in the answer or the
        /// authority section).
        /// </summary>
        /// <param name="servers">Servers to ask.</param>
        /// <param name="name">Name.</param>
        /// <param name="recursionDesired">Set RD.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zone name without the trailing dot, or null when no server says.</returns>
        public async Task<string?> FindZoneAsync(List<IPEndPoint> servers, string name, bool recursionDesired, CancellationToken token)
        {
            DnsMessage? answer = await AskAnyAsync(servers, name, DnsRecordTypeEnum.SOA, recursionDesired, token).ConfigureAwait(false);
            if (answer == null) return null;
            DnsRecord? soa = answer.Answers.FirstOrDefault(r => r.Type == (ushort)DnsRecordTypeEnum.SOA)
                ?? answer.Authorities.FirstOrDefault(r => r.Type == (ushort)DnsRecordTypeEnum.SOA);
            return soa?.Name.TrimEnd('.');
        }

        #endregion

        #region Private-Methods

        private async Task<bool> VisibleEverywhereAsync(string name, HashSet<string> values, List<IPEndPoint> servers, bool authoritative, CancellationToken token)
        {
            foreach (IPEndPoint server in servers)
            {
                try
                {
                    DnsMessage answer = await _Client.QueryAsync(server, name, DnsRecordTypeEnum.TXT, !authoritative, token).ConfigureAwait(false);
                    HashSet<string> seen = new HashSet<string>(answer.Answers.Where(r => r.Type == (ushort)DnsRecordTypeEnum.TXT).Select(r => r.Text), StringComparer.Ordinal);
                    if (!values.All(seen.Contains)) return false;
                }
                catch (DnsQueryException e)
                {
                    _Logging?.Debug(_Header + "checking " + name + " on " + server + ": " + e.Message);
                    return false;
                }
            }
            return true;
        }

        private async Task<List<IPEndPoint>> ConfiguredServersAsync(CancellationToken token)
        {
            List<IPEndPoint> result = new List<IPEndPoint>();
            foreach (string text in _Settings.Resolvers.ToList())
            {
                if (!DnsServerAddress.TryParse(text, out DnsServerAddress? address)) continue;
                List<IPEndPoint> endpoints = await address!.ResolveAsync(token).ConfigureAwait(false);
                IPEndPoint? first = endpoints.FirstOrDefault(e => e.AddressFamily == AddressFamily.InterNetwork) ?? endpoints.FirstOrDefault();
                if (first != null) result.Add(first);
            }
            return result;
        }

        private async Task<List<IPEndPoint>> RecursiveServersAsync(CancellationToken token)
        {
            if (_Settings.Resolvers.Any(r => !String.IsNullOrWhiteSpace(r))) return await ConfiguredServersAsync(token).ConfigureAwait(false);
            return SystemResolvers();
        }

        private async Task<List<IPEndPoint>> AuthoritativeServersAsync(string name, CancellationToken token)
        {
            List<IPEndPoint> recursive = SystemResolvers();
            if (recursive.Count == 0) return new List<IPEndPoint>();
            string? zone = await FindZoneAsync(recursive, name, true, token).ConfigureAwait(false);
            if (zone == null) return new List<IPEndPoint>();
            DnsMessage? ns = await AskAnyAsync(recursive, zone, DnsRecordTypeEnum.NS, true, token).ConfigureAwait(false);
            List<IPEndPoint> result = new List<IPEndPoint>();
            foreach (DnsRecord record in ns?.Answers.Where(r => r.Type == (ushort)DnsRecordTypeEnum.NS && r.Target != null) ?? Enumerable.Empty<DnsRecord>())
            {
                try
                {
                    IPAddress[] addresses = await System.Net.Dns.GetHostAddressesAsync(record.Target!, token).ConfigureAwait(false);
                    IPAddress? a = addresses.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
                    if (a != null) result.Add(new IPEndPoint(a, 53));
                }
                catch (SocketException)
                {
                }
            }
            if (result.Count > 0)
                _Logging?.Debug(_Header + "checking " + name + " on the authoritative name servers of " + zone + ": " + String.Join(", ", result));
            return result;
        }

        private async Task<DnsMessage?> AskAnyAsync(List<IPEndPoint> servers, string name, DnsRecordTypeEnum type, bool recursionDesired, CancellationToken token)
        {
            foreach (IPEndPoint server in servers)
            {
                try
                {
                    return await _Client.QueryAsync(server, name, type, recursionDesired, token).ConfigureAwait(false);
                }
                catch (DnsQueryException e)
                {
                    _Logging?.Debug(_Header + "asking " + server + " for " + name + " " + type + ": " + e.Message);
                }
            }
            return null;
        }

        #endregion
    }
}
