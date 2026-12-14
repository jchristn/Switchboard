#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Publishes DNS-01 challenge records with RFC 2136 dynamic updates sent to the primary name server, signed with TSIG
    /// (RFC 8945, HMAC-SHA256 or HMAC-SHA512) when a key is configured; the server's signed answer is verified. An add
    /// leaves other values at the name; a delete removes only the value given. Thread safe.
    /// </summary>
    internal sealed class Rfc2136DnsProvider : IDnsProvider
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "Rfc2136";

        /// <summary>
        /// The clock used for TSIG times; tests replace it.
        /// </summary>
        public Func<DateTimeOffset> UtcNow { get; set; } = () => DateTimeOffset.UtcNow;

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeDns] ";
        private readonly AcmeRfc2136Settings _Settings;
        private readonly uint _Ttl;
        private readonly LoggingModule? _Logging;
        private readonly DnsClient _Client;
        private readonly DnsServerAddress _Server;
        private readonly byte[]? _Secret;
        private readonly ConcurrentDictionary<string, string> _Zones = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">RFC 2136 settings.</param>
        /// <param name="ttlSeconds">Record TTL.</param>
        /// <param name="timeoutMs">Timeout of each exchange.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="DnsProviderException">Thrown when the server, key, or algorithm is invalid.</exception>
        public Rfc2136DnsProvider(AcmeRfc2136Settings settings, int ttlSeconds, int timeoutMs, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Ttl = (uint)Math.Max(1, ttlSeconds);
            _Logging = logging;
            _Client = new DnsClient(timeoutMs);
            if (!DnsServerAddress.TryParse(settings.Server, out DnsServerAddress? server))
                throw new DnsProviderException("Acme.Dns.Rfc2136.Server must be host or host:port; got '" + settings.Server + "'.");
            _Server = server!;
            if (settings.TsigKeyName != null)
            {
                if (!DnsTsig.IsSupported(settings.TsigAlgorithm))
                    throw new DnsProviderException("Acme.Dns.Rfc2136.TsigAlgorithm must be hmac-sha256 or hmac-sha512; got '" + settings.TsigAlgorithm + "'.");
                try
                {
                    _Secret = Convert.FromBase64String(settings.TsigSecret ?? "");
                }
                catch (FormatException)
                {
                    throw new DnsProviderException("Acme.Dns.Rfc2136.TsigSecret must be base64.");
                }
                if (_Secret.Length == 0) throw new DnsProviderException("Acme.Dns.Rfc2136.TsigSecret is required with TsigKeyName.");
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            IPEndPoint server = await ServerAsync(token).ConfigureAwait(false);
            string zone = await ZoneAsync(server, recordName, token).ConfigureAwait(false);
            await SendAsync(server, DnsUpdateMessage.BuildAdd(DnsClient.NewId(), zone, recordName, value, _Ttl), "adding a TXT value at " + recordName, token).ConfigureAwait(false);
            _Logging?.Debug(_Header + "RFC 2136: added a TXT value at " + recordName + " in " + zone);
        }

        /// <inheritdoc />
        public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            IPEndPoint server = await ServerAsync(token).ConfigureAwait(false);
            string zone = await ZoneAsync(server, recordName, token).ConfigureAwait(false);
            await SendAsync(server, DnsUpdateMessage.BuildDelete(DnsClient.NewId(), zone, recordName, value), "deleting a TXT value at " + recordName, token).ConfigureAwait(false);
            _Logging?.Debug(_Header + "RFC 2136: deleted a TXT value at " + recordName + " in " + zone);
        }

        /// <summary>
        /// The name of a DNS response code.
        /// </summary>
        /// <param name="rcode">Code.</param>
        /// <returns>Name.</returns>
        public static string RcodeName(int rcode)
        {
            return rcode switch
            {
                0 => "NOERROR",
                1 => "FORMERR",
                2 => "SERVFAIL",
                3 => "NXDOMAIN",
                4 => "NOTIMP",
                5 => "REFUSED",
                6 => "YXDOMAIN",
                7 => "YXRRSET",
                8 => "NXRRSET",
                9 => "NOTAUTH",
                10 => "NOTZONE",
                _ => "RCODE " + rcode
            };
        }

        #endregion

        #region Private-Methods

        private async Task<IPEndPoint> ServerAsync(CancellationToken token)
        {
            List<IPEndPoint> endpoints = await _Server.ResolveAsync(token).ConfigureAwait(false);
            return endpoints.FirstOrDefault(e => e.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                ?? endpoints.FirstOrDefault()
                ?? throw new DnsProviderException("The RFC 2136 server " + _Server + " does not resolve.");
        }

        private async Task<string> ZoneAsync(IPEndPoint server, string recordName, CancellationToken token)
        {
            if (_Settings.Zone != null)
            {
                string configured = _Settings.Zone;
                if (!String.Equals(recordName, configured, StringComparison.OrdinalIgnoreCase) && !recordName.EndsWith("." + configured, StringComparison.OrdinalIgnoreCase))
                    throw new DnsProviderException(recordName + " is not inside Acme.Dns.Rfc2136.Zone " + configured + ".");
                return configured;
            }
            if (_Zones.TryGetValue(recordName, out string? cached)) return cached;
            DnsMessage answer;
            try
            {
                answer = await _Client.QueryAsync(server, recordName, DnsRecordTypeEnum.SOA, false, token).ConfigureAwait(false);
            }
            catch (DnsQueryException e)
            {
                throw new DnsProviderException("Could not find the zone of " + recordName + " on " + server + ": " + e.Message + " Set Acme.Dns.Rfc2136.Zone.", 0, e);
            }
            DnsRecord? soa = answer.Answers.FirstOrDefault(r => r.Type == (ushort)DnsRecordTypeEnum.SOA)
                ?? answer.Authorities.FirstOrDefault(r => r.Type == (ushort)DnsRecordTypeEnum.SOA);
            if (soa == null) throw new DnsProviderException(server + " did not say which zone holds " + recordName + " (" + RcodeName(answer.Rcode) + "). Set Acme.Dns.Rfc2136.Zone.");
            string zone = soa.Name.TrimEnd('.');
            _Zones[recordName] = zone;
            return zone;
        }

        private async Task SendAsync(IPEndPoint server, byte[] message, string what, CancellationToken token)
        {
            byte[]? requestMac = null;
            byte[] request = message;
            if (_Secret != null)
            {
                request = DnsTsig.Sign(message, _Settings.TsigKeyName!, _Settings.TsigAlgorithm, _Secret, UtcNow().ToUnixTimeSeconds(), out byte[] mac);
                requestMac = mac;
            }

            byte[] response;
            try
            {
                response = await _Client.ExchangeAsync(server, request, token).ConfigureAwait(false);
            }
            catch (DnsQueryException e)
            {
                throw new DnsProviderException("RFC 2136 update failed " + what + ": " + e.Message, 0, e);
            }

            DnsMessage parsed;
            try
            {
                parsed = DnsMessage.Parse(response);
            }
            catch (FormatException e)
            {
                throw new DnsProviderException("RFC 2136 update failed " + what + ": the answer from " + server + " is malformed (" + e.Message + ").", 0, e);
            }

            if (requestMac != null)
            {
                string? problem = DnsTsig.VerifyResponse(response, requestMac, _Settings.TsigKeyName!, _Settings.TsigAlgorithm, _Secret!);
                if (problem != null)
                {
                    string rcode = parsed.Rcode != 0 ? " (" + RcodeName(parsed.Rcode) + ")" : "";
                    throw new DnsProviderException("RFC 2136 update failed " + what + ": " + problem + rcode + ". Check Acme.Dns.Rfc2136.TsigKeyName, TsigSecret, TsigAlgorithm, and the clock.");
                }
            }
            if (parsed.Rcode != DnsMessage.RcodeNoError)
                throw new DnsProviderException("RFC 2136 update failed " + what + ": " + server + " answered " + RcodeName(parsed.Rcode) + ".");
        }

        #endregion
    }
}
