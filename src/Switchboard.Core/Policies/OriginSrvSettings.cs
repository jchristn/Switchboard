#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// DNS SRV discovery for an origin (<see cref="OriginConnectionSettings.Srv"/>, 7.4.0). Switchboard asks for the SRV
    /// records of <see cref="Name"/> and turns each target and port into virtual instances, one per address of the
    /// target, named <c>origin@address:port</c>, like <see cref="OriginConnectionSettings.ExpandAddresses"/> does for A
    /// and AAAA records: each instance has its own health checks, passive ejection, drain state, and connection pool, and
    /// connects to its address and port while <c>Host</c> and TLS still use the origin's hostname. The records are asked
    /// for again when their time to live runs out, kept between <see cref="MinRefreshSeconds"/> and
    /// <see cref="MaxRefreshSeconds"/>. The record's priority orders instances into tiers below the endpoint mapping's own
    /// priority (lower first), and its weight scales the mapping's weight in weight-aware modes.
    /// </summary>
    public class OriginSrvSettings
    {
        #region Public-Members

        /// <summary>
        /// The SRV owner name to ask for, for example <c>_http._tcp.api.example.com</c>. Required.
        /// </summary>
        public string? Name
        {
            get => _Name;
            set => _Name = String.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('.');
        }

        /// <summary>
        /// DNS servers to ask, as <c>address</c> or <c>address:port</c> (IPv6 in brackets with a port, for example
        /// <c>[fd00::53]:5353</c>). Empty (the default) asks the system's DNS servers (the network interfaces' DNS
        /// addresses, else <c>/etc/resolv.conf</c>). The targets' addresses are asked of the same servers when the SRV
        /// answer does not carry them; a target they do not know is resolved by the system resolver. At most 8 entries.
        /// </summary>
        public List<string> Resolvers
        {
            get => _Resolvers;
            set => _Resolvers = value ?? new List<string>();
        }

        /// <summary>
        /// Shortest time, in seconds, between two lookups, however short the records' time to live. Also the retry
        /// interval after a failed lookup when that is longer than the expansion service's retry interval. Default is 5.
        /// Minimum is 1. Maximum is 3,600. Values are clamped.
        /// </summary>
        public int MinRefreshSeconds
        {
            get => _MinRefreshSeconds;
            set => _MinRefreshSeconds = Math.Clamp(value, 1, 3600);
        }

        /// <summary>
        /// Longest time, in seconds, between two lookups, however long the records' time to live. Must not be less than
        /// <see cref="MinRefreshSeconds"/>. Default is 300. Minimum is 1. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int MaxRefreshSeconds
        {
            get => _MaxRefreshSeconds;
            set => _MaxRefreshSeconds = Math.Clamp(value, 1, 86400);
        }

        /// <summary>
        /// Time allowed for each DNS server to answer one question, in milliseconds. Default is 2,000. Minimum is 100.
        /// Maximum is 30,000. Values are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 100, 30000);
        }

        /// <summary>
        /// Most entries in <see cref="Resolvers"/>.
        /// </summary>
        public const int MaxResolvers = 8;

        #endregion

        #region Private-Members

        private string? _Name = null;
        private List<string> _Resolvers = new List<string>();
        private int _MinRefreshSeconds = 5;
        private int _MaxRefreshSeconds = 300;
        private int _TimeoutMs = 2000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginSrvSettings()
        {
        }

        #endregion
    }
}
