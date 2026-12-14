#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Dns;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Looks up SRV records with the built-in DNS client (<see cref="DnsClient"/>, 7.4.0): the configured servers
    /// (<see cref="OriginSrvSettings.Resolvers"/>) or the system's, UDP with a TCP retry for a truncated answer. A target's
    /// addresses come from the answer's additional section, else from A and AAAA lookups of the target on the same servers;
    /// an IP address target is used as is. A target none of these answer is returned without addresses. Stateless and
    /// thread-safe.
    /// </summary>
    public class DnsOriginSrvResolver : IOriginSrvResolver
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DnsOriginSrvResolver()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<SrvLookupResult> ResolveAsync(OriginSrvSettings settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (String.IsNullOrEmpty(settings.Name)) throw new ArgumentException("The SRV settings have no Name.", nameof(settings));

            List<IPEndPoint> servers = DnsServerDiscovery.Resolve(settings.Resolvers);
            if (servers.Count == 0) throw new DnsQueryException("No DNS server is configured or known to the system.");
            DnsClient client = new DnsClient(servers) { TimeoutMs = settings.TimeoutMs };

            DnsResponse answer = await client.QueryAsync(settings.Name, DnsRecordTypeEnum.SRV, token).ConfigureAwait(false);
            SrvLookupResult result = new SrvLookupResult();
            uint? ttl = null;

            foreach (DnsResourceRecord record in answer.Answers)
            {
                if (record.Type != (ushort)DnsRecordTypeEnum.SRV) continue;
                ttl = Min(ttl, record.Ttl);
                if (String.IsNullOrEmpty(record.Target)) continue;
                result.Records.Add(new SrvTargetRecord
                {
                    Target = record.Target!,
                    Port = record.Port,
                    Priority = record.Priority,
                    Weight = record.Weight
                });
            }

            Dictionary<string, List<IPAddress>> byTarget = new Dictionary<string, List<IPAddress>>(StringComparer.OrdinalIgnoreCase);
            foreach (string target in result.Records.Select(r => r.Target).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                List<IPAddress> addresses = new List<IPAddress>();
                if (IPAddress.TryParse(target, out IPAddress? literal))
                {
                    addresses.Add(literal);
                }
                else
                {
                    foreach (DnsResourceRecord extra in answer.Additionals)
                    {
                        if (extra.Address == null || !String.Equals(extra.Name, target, StringComparison.OrdinalIgnoreCase)) continue;
                        addresses.Add(extra.Address);
                        ttl = Min(ttl, extra.Ttl);
                    }

                    if (addresses.Count == 0)
                    {
                        foreach (DnsRecordTypeEnum type in new[] { DnsRecordTypeEnum.A, DnsRecordTypeEnum.AAAA })
                        {
                            try
                            {
                                DnsResponse lookup = await client.QueryAsync(target, type, token).ConfigureAwait(false);
                                foreach (DnsResourceRecord rr in lookup.Answers)
                                {
                                    if (rr.Address == null || rr.Type != (ushort)type) continue;
                                    addresses.Add(rr.Address);
                                    ttl = Min(ttl, rr.Ttl);
                                }
                            }
                            catch (DnsQueryException)
                            {
                                // Left to the caller's resolver.
                            }
                        }
                    }
                }
                byTarget[target] = addresses;
            }

            foreach (SrvTargetRecord record in result.Records)
                record.Addresses = new List<IPAddress>(byTarget[record.Target]);

            result.TtlSeconds = ttl.HasValue ? (int)Math.Min(ttl.Value, Int32.MaxValue) : null;
            return result;
        }

        #endregion

        #region Private-Methods

        private static uint Min(uint? current, uint value)
        {
            return current.HasValue ? Math.Min(current.Value, value) : value;
        }

        #endregion
    }
}
