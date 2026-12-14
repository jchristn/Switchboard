#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Rules for TCP endpoints, used by the management API (create and update), <c>/config/validate</c>, and the
    /// configuration reload. Each rule has its own error code. Stateless and thread-safe.
    /// </summary>
    public static class TcpEndpointValidator
    {
        #region Public-Members

        /// <summary>The identifier is empty or longer than 255 characters.</summary>
        public const string CodeIdentifierInvalid = "TcpEndpointIdentifierInvalid";

        /// <summary>A TCP endpoint with this identifier already exists (management API create, 409).</summary>
        public const string CodeExists = "TcpEndpointExists";

        /// <summary>No listener is named.</summary>
        public const string CodeListenerRequired = "TcpEndpointListenerRequired";

        /// <summary>The named listener is not a listener on this instance. An error in the management API; a warning in
        /// <c>/config/validate</c>, because instances with different listeners can share one database (D15).</summary>
        public const string CodeListenerNotFound = "TcpEndpointListenerNotFound";

        /// <summary>The named listener is an HTTP listener.</summary>
        public const string CodeListenerNotTcp = "TcpEndpointListenerNotTcp";

        /// <summary>Another TCP endpoint already serves the listener.</summary>
        public const string CodeListenerInUse = "TcpEndpointListenerInUse";

        /// <summary>No origin is named.</summary>
        public const string CodeOriginsRequired = "TcpEndpointOriginsRequired";

        /// <summary>More than <see cref="TcpEndpoint.MaxOriginServers"/> origins, or an origin named twice.</summary>
        public const string CodeOriginsInvalid = "TcpEndpointOriginsInvalid";

        /// <summary>A named origin does not exist.</summary>
        public const string CodeOriginNotFound = "TcpEndpointOriginNotFound";

        /// <summary>A named origin is not of type <c>Tcp</c> (same code as <see cref="OriginValidator.TcpEndpointRequiresTcpOriginCode"/>).</summary>
        public const string CodeRequiresTcpOrigin = OriginValidator.TcpEndpointRequiresTcpOriginCode;

        /// <summary>The load-balancing mode does not apply to connections (only RoundRobin, Random, LeastConnections, FirstAvailable, and Hash do).</summary>
        public const string CodeLoadBalancingUnsupported = "TcpEndpointLoadBalancingUnsupported";

        /// <summary>The IP filter has an invalid entry or more than <see cref="PolicyValidator.MaxCidrs"/> entries.</summary>
        public const string CodeIpFilterInvalid = "TcpEndpointIpFilterInvalid";

        /// <summary>An origin cannot be deleted, or changed to another type, while a TCP endpoint names it (409 or 400).</summary>
        public const string CodeOriginInUse = "OriginInUseByTcpEndpoint";

        /// <summary>The <c>Handler</c> key breaks <see cref="HookKeyRules"/>: it is longer than
        /// <see cref="TcpEndpoint.MaxHandlerLength"/> characters or has a character other than letters, digits, <c>_</c>,
        /// <c>-</c>, <c>.</c>, and <c>:</c> (v7.1, E8).</summary>
        public const string CodeHandlerInvalid = "TcpEndpointHandlerInvalid";

        /// <summary>
        /// The load-balancing modes a TCP endpoint accepts. <c>FirstAvailable</c> and <c>Hash</c> (always on the client
        /// address) were added in 7.4.0.
        /// </summary>
        public static readonly IReadOnlyList<LoadBalancingMode> SupportedModes = new List<LoadBalancingMode>
        {
            LoadBalancingMode.RoundRobin,
            LoadBalancingMode.Random,
            LoadBalancingMode.LeastConnections,
            LoadBalancingMode.FirstAvailable,
            LoadBalancingMode.Hash
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate one TCP endpoint.
        /// </summary>
        /// <param name="endpoint">The endpoint. Cannot be null.</param>
        /// <param name="listeners">This instance's listeners; null is treated as none.</param>
        /// <param name="originTypes">Every known origin identifier (ordinal) and its type; null skips the origin existence
        /// and type checks.</param>
        /// <param name="otherEndpoints">The other TCP endpoints (the endpoint itself, matched by identifier, is ignored);
        /// null skips the one-endpoint-per-listener check.</param>
        /// <param name="listenerMissingIsWarning">True to report a listener this instance does not have as a warning (D15),
        /// false to report it as an error.</param>
        /// <returns>Issues, errors and warnings. Never null; empty when valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/> is null.</exception>
        public static List<ListenerValidationIssue> Validate(
            TcpEndpoint endpoint,
            ListenersSettings? listeners,
            IReadOnlyDictionary<string, OriginTypeEnum>? originTypes,
            IEnumerable<TcpEndpoint>? otherEndpoints,
            bool listenerMissingIsWarning)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            List<ListenerValidationIssue> issues = new List<ListenerValidationIssue>();
            string id = endpoint.Identifier;
            string label = "TCP endpoint '" + id + "'";

            if (String.IsNullOrWhiteSpace(id) || id.Length > 255)
                issues.Add(Issue(CodeIdentifierInvalid, "A TCP endpoint needs an Identifier of 1 to 255 characters.", null, "Identifier", id));

            // Listener: exists here, is TCP, and is not served by another TCP endpoint.
            if (String.IsNullOrEmpty(endpoint.Listener))
            {
                issues.Add(Issue(CodeListenerRequired, label + " names no Listener; set it to a Listeners.Tcp[].Id.", null, "Listener", id));
            }
            else
            {
                bool isTcp = (listeners?.Tcp ?? new List<TcpListenerSettings>()).Any(l => l != null && String.Equals(l.Id, endpoint.Listener, StringComparison.OrdinalIgnoreCase));
                bool isHttp = (listeners?.Http ?? new List<HttpListenerSettings>()).Any(l => l != null && String.Equals(l.Id, endpoint.Listener, StringComparison.OrdinalIgnoreCase));
                if (isHttp && !isTcp)
                {
                    issues.Add(Issue(CodeListenerNotTcp, label + " names listener '" + endpoint.Listener + "', which is an HTTP listener; TCP endpoints serve Listeners.Tcp entries only.", endpoint.Listener, "Listener", id));
                }
                else if (!isTcp)
                {
                    string text = label + " names listener '" + endpoint.Listener + "', which is not a TCP listener on this instance"
                        + (listenerMissingIsWarning ? ", so the endpoint is inactive here." : ".");
                    issues.Add(Issue(CodeListenerNotFound, text, endpoint.Listener, "Listener", id, listenerMissingIsWarning));
                }

                if (otherEndpoints != null)
                {
                    TcpEndpoint? other = otherEndpoints.FirstOrDefault(o => o != null
                        && !String.Equals(o.Identifier, id, StringComparison.Ordinal)
                        && String.Equals(o.Listener, endpoint.Listener, StringComparison.OrdinalIgnoreCase));
                    if (other != null)
                    {
                        issues.Add(Issue(CodeListenerInUse, label + " names listener '" + endpoint.Listener + "', which TCP endpoint '" + other.Identifier
                            + "' already serves; a TCP listener has at most one TCP endpoint.", endpoint.Listener, "Listener", id));
                    }
                }
            }

            // Origins: one to 64, each named once, existing, and of type Tcp.
            List<string> origins = endpoint.OriginServers.Where(o => !String.IsNullOrWhiteSpace(o)).ToList();
            if (origins.Count == 0)
            {
                issues.Add(Issue(CodeOriginsRequired, label + " names no origin; add at least one origin of type Tcp to OriginServers.", null, "OriginServers", id));
            }
            else if (origins.Count > TcpEndpoint.MaxOriginServers)
            {
                issues.Add(Issue(CodeOriginsInvalid, label + " names " + origins.Count + " origins; at most " + TcpEndpoint.MaxOriginServers + " are allowed.", null, "OriginServers", id));
            }

            List<string> duplicates = origins.GroupBy(o => o, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (duplicates.Count > 0)
                issues.Add(Issue(CodeOriginsInvalid, label + " names origin(s) " + String.Join(", ", duplicates) + " more than once.", null, "OriginServers", id));

            if (originTypes != null)
            {
                foreach (string origin in origins.Distinct(StringComparer.Ordinal))
                {
                    if (!originTypes.TryGetValue(origin, out OriginTypeEnum type))
                    {
                        issues.Add(Issue(CodeOriginNotFound, label + " references origin '" + origin + "', which does not exist.", null, "OriginServers", id));
                        continue;
                    }
                    if (!OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Tcp, id, origin, type, out string? code, out string? message))
                        issues.Add(Issue(code ?? CodeRequiresTcpOrigin, message ?? "", null, "OriginServers", id));
                }
            }

            if (!SupportedModes.Contains(endpoint.LoadBalancing))
            {
                issues.Add(Issue(CodeLoadBalancingUnsupported, label + " uses LoadBalancing " + endpoint.LoadBalancing
                    + ", which does not apply to connections; use RoundRobin, Random, LeastConnections, FirstAvailable, or Hash.", null, "LoadBalancing", id));
            }

            if (endpoint.IpFilter.Cidrs.Count > PolicyValidator.MaxCidrs)
            {
                issues.Add(Issue(CodeIpFilterInvalid, label + " has " + endpoint.IpFilter.Cidrs.Count + " IpFilter.Cidrs entries; at most "
                    + PolicyValidator.MaxCidrs + " are allowed.", null, "IpFilter.Cidrs", id));
            }
            foreach (string cidr in endpoint.IpFilter.Cidrs)
            {
                if (!IpAddressMatcher.TryParseEntry(cidr, out _))
                    issues.Add(Issue(CodeIpFilterInvalid, label + ": IP filter entry '" + cidr + "' is not a valid address or CIDR range.", null, "IpFilter.Cidrs", id));
            }

            if (endpoint.Handler != null && !IsValidHandlerKey(endpoint.Handler))
            {
                issues.Add(Issue(CodeHandlerInvalid, label + " has a Handler key '" + endpoint.Handler + "' that is not valid; " + HookKeyRules.Description + ".", null, "Handler", id));
            }

            return issues;
        }

        /// <summary>
        /// True when a <c>Handler</c> key follows <see cref="HookKeyRules"/>: 1 to <see cref="TcpEndpoint.MaxHandlerLength"/>
        /// characters of letters, digits, <c>_</c>, <c>-</c>, <c>.</c>, and <c>:</c>, as HTTP hook keys.
        /// </summary>
        /// <param name="key">Key; null returns false.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidHandlerKey(string? key)
        {
            return HookKeyRules.IsValid(key);
        }

        #endregion

        #region Private-Methods

        private static ListenerValidationIssue Issue(string code, string message, string? listener, string field, string? endpoint, bool warning = false)
        {
            return new ListenerValidationIssue(code, message, listener, field, endpoint, warning);
        }

        #endregion
    }
}
