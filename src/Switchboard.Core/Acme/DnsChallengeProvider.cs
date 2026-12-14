#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Acme.Dns;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Answers DNS-01 challenges (7.4.0): publishes the TXT record <c>_acme-challenge.{name}</c> (or the target of a
    /// CNAME there) through an <see cref="IDnsProvider"/>, waits until the records are visible on the name servers
    /// (<see cref="AcmeDnsSettings"/>), and removes them afterwards. Needed for wildcard names. Thread safe.
    /// </summary>
    public sealed class DnsChallengeProvider : IAcmeChallengeProvider
    {
        #region Public-Members

        /// <summary>
        /// The label prepended to a name for its challenge record.
        /// </summary>
        public const string RecordLabel = "_acme-challenge";

        /// <inheritdoc />
        public string ChallengeType => "dns-01";

        /// <summary>
        /// The DNS provider that changes the records.
        /// </summary>
        public IDnsProvider DnsProvider { get; }

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeDns] ";
        private readonly AcmeDnsSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly DnsPropagationChecker _Checker;
        private readonly ConcurrentDictionary<string, PendingRecord> _Pending = new ConcurrentDictionary<string, PendingRecord>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dnsProvider">The DNS provider.</param>
        /// <param name="settings">DNS-01 settings (propagation check, CNAME following); null uses the defaults.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="dnsProvider"/> is null.</exception>
        public DnsChallengeProvider(IDnsProvider dnsProvider, AcmeDnsSettings? settings = null, LoggingModule? logging = null)
        {
            DnsProvider = dnsProvider ?? throw new ArgumentNullException(nameof(dnsProvider));
            _Settings = settings ?? new AcmeDnsSettings();
            _Logging = logging;
            _Checker = new DnsPropagationChecker(_Settings, logging);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The TXT value for a key authorization: base64url (no padding) of its SHA-256 (RFC 8555 section 8.4).
        /// </summary>
        /// <param name="keyAuthorization">Key authorization.</param>
        /// <returns>43 characters.</returns>
        public static string TxtValue(string keyAuthorization)
        {
            if (String.IsNullOrEmpty(keyAuthorization)) throw new ArgumentNullException(nameof(keyAuthorization));
            return AcmeJws.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(keyAuthorization)));
        }

        /// <summary>
        /// The challenge record name for a host name: <c>_acme-challenge.{name}</c>, lowercased, without a wildcard label
        /// or trailing dot (a wildcard is validated at the name it covers).
        /// </summary>
        /// <param name="hostName">Host name (as in the authorization, or with a leading <c>*.</c>).</param>
        /// <returns>Record name.</returns>
        public static string RecordName(string hostName)
        {
            if (String.IsNullOrWhiteSpace(hostName)) throw new ArgumentNullException(nameof(hostName));
            string name = hostName.Trim().TrimEnd('.').ToLowerInvariant();
            if (name.StartsWith("*.", StringComparison.Ordinal)) name = name.Substring(2);
            return RecordLabel + "." + name;
        }

        /// <inheritdoc />
        public async Task PresentAsync(string hostName, string token, string keyAuthorization, CancellationToken cancellationToken = default)
        {
            if (String.IsNullOrEmpty(token)) throw new ArgumentNullException(nameof(token));
            string recordName = await _Checker.ResolveRecordNameAsync(RecordName(hostName), cancellationToken).ConfigureAwait(false);
            string value = TxtValue(keyAuthorization);
            try
            {
                await DnsProvider.CreateTxtRecordAsync(recordName.ToLowerInvariant(), value, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is DnsProviderException) && !(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                throw new DnsProviderException("The DNS provider " + DnsProvider.Name + " could not publish " + recordName + ": " + e.Message, 0, e);
            }
            _Pending[token] = new PendingRecord(recordName.ToLowerInvariant(), value);
            _Logging?.Info(_Header + "published the DNS-01 record " + recordName + " for " + hostName + " through " + DnsProvider.Name);
        }

        /// <summary>
        /// Wait until every record presented and not yet cleaned up is visible on the name servers, or the propagation
        /// timeout passes (then the ACME service is asked anyway, with a warning logged).
        /// </summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WaitUntilReadyAsync(CancellationToken cancellationToken = default)
        {
            Dictionary<string, HashSet<string>> expected = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (PendingRecord p in _Pending.Values.ToList())
            {
                if (!expected.TryGetValue(p.RecordName, out HashSet<string>? values)) expected[p.RecordName] = values = new HashSet<string>(StringComparer.Ordinal);
                values.Add(p.Value);
            }
            if (expected.Count == 0) return;
            await _Checker.WaitAsync(expected, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task CleanupAsync(string hostName, string token, CancellationToken cancellationToken = default)
        {
            if (String.IsNullOrEmpty(token)) return;
            if (!_Pending.TryRemove(token, out PendingRecord? pending)) return;
            try
            {
                await DnsProvider.DeleteTxtRecordAsync(pending.RecordName, pending.Value, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is DnsProviderException) && !(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                throw new DnsProviderException("The DNS provider " + DnsProvider.Name + " could not remove " + pending.RecordName + ": " + e.Message, 0, e);
            }
            _Logging?.Debug(_Header + "removed the DNS-01 record " + pending.RecordName + " for " + hostName);
        }

        #endregion

        #region Private-Classes

        private sealed class PendingRecord
        {
            public string RecordName { get; }
            public string Value { get; }

            public PendingRecord(string recordName, string value)
            {
                RecordName = recordName;
                Value = value;
            }
        }

        #endregion
    }
}
