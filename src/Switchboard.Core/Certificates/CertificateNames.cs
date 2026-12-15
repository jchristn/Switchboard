#nullable enable

namespace Switchboard.Core.Certificates
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Name rules for per-name certificates (7.4.0): normalizing names from settings and from the TLS server name
    /// indication, validating them, matching the pattern syntax of <see cref="CertificateIssuerRule.Pattern"/> and
    /// <see cref="OnDemandTlsSettings.AllowedNames"/>, and choosing the issuer for a name. Stateless and thread-safe.
    /// </summary>
    public static class CertificateNames
    {
        #region Public-Members

        /// <summary>
        /// The pattern that matches any IP address literal.
        /// </summary>
        public const string IpPattern = "IP";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Normalize a name: trimmed, without brackets or a trailing dot, lowercase; an IP address in its canonical text
        /// form (an IPv4-mapped IPv6 address as IPv4).
        /// </summary>
        /// <param name="name">Name; may be null.</param>
        /// <returns>The normalized name, or an empty string for null or blank input.</returns>
        public static string Normalize(string? name)
        {
            if (String.IsNullOrWhiteSpace(name)) return "";
            string trimmed = name.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']')) trimmed = trimmed.Substring(1, trimmed.Length - 2);
            if (IPAddress.TryParse(trimmed, out IPAddress? ip) && LooksLikeIp(trimmed))
                return IpAddressMatcher.Normalize(ip).ToString();
            return trimmed.TrimEnd('.').ToLowerInvariant();
        }

        /// <summary>
        /// True when the (normalized) name is an IP address literal.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True for an IP address.</returns>
        public static bool IsIpAddress(string? name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            return LooksLikeIp(name) && IPAddress.TryParse(name, out _);
        }

        /// <summary>
        /// True when the (normalized) name is a wildcard name: <c>*.</c> followed by a valid host name.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True for a wildcard name.</returns>
        public static bool IsWildcard(string? name)
        {
            return !String.IsNullOrEmpty(name) && name.StartsWith("*.", StringComparison.Ordinal) && IsValidHostName(name.Substring(2));
        }

        /// <summary>
        /// True when the (normalized) name is a valid DNS host name: labels of 1 to 63 letters, digits, and hyphens (not
        /// at either end of a label), 253 characters at most. Single labels such as <c>localhost</c> are valid. Wildcards
        /// and IP addresses are not.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidHostName(string? name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 253) return false;
            if (IsIpAddress(name)) return false;
            foreach (string label in name.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63) return false;
                if (label[0] == '-' || label[label.Length - 1] == '-') return false;
                foreach (char c in label)
                {
                    if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-' && c != '_') return false;
                }
            }
            return true;
        }

        /// <summary>
        /// True when the (normalized) name can be stored and served: a host name, a wildcard name, or an IP address.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidCertificateName(string? name)
        {
            return IsValidHostName(name) || IsWildcard(name) || IsIpAddress(name);
        }

        /// <summary>
        /// The wildcard name that would cover a host name (<c>*.example.com</c> for <c>shop.example.com</c>), or null
        /// for a single label, a wildcard, or an IP address. A wildcard covers exactly one label.
        /// </summary>
        /// <param name="name">Normalized host name.</param>
        /// <returns>Wildcard name, or null.</returns>
        public static string? WildcardFor(string? name)
        {
            if (String.IsNullOrEmpty(name) || IsIpAddress(name) || name.StartsWith('*')) return null;
            int dot = name.IndexOf('.');
            if (dot <= 0 || dot == name.Length - 1) return null;
            return "*" + name.Substring(dot);
        }

        /// <summary>
        /// Validate a pattern of <see cref="CertificateIssuerRule.Pattern"/>, <see cref="OnDemandTlsSettings.AllowedNames"/>,
        /// or <see cref="InternalCaSettings.PermittedNames"/>.
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <param name="error">Why it is invalid; null when valid.</param>
        /// <returns>True when valid.</returns>
        public static bool TryValidatePattern(string? pattern, out string? error)
        {
            error = null;
            if (String.IsNullOrWhiteSpace(pattern))
            {
                error = "the pattern is empty";
                return false;
            }
            string p = pattern.Trim();
            if (String.Equals(p, IpPattern, StringComparison.OrdinalIgnoreCase)) return true;
            if (p.Contains('/'))
            {
                if (IpAddressMatcher.TryParseEntry(p, out _)) return true;
                error = "'" + p + "' is not a valid CIDR block";
                return false;
            }
            string n = Normalize(p);
            if (IsValidCertificateName(n)) return true;
            error = "'" + p + "' is not an exact name, a *.suffix wildcard, an IP address, a CIDR block, or IP";
            return false;
        }

        /// <summary>
        /// True when a (normalized) name matches a pattern: an exact name (case-insensitive), <c>*.suffix</c> (any name
        /// under the suffix at any depth, not the suffix itself; a wildcard name matches when it is under the suffix too),
        /// <c>IP</c> (any IP address literal), an IP address, or a CIDR block (IP addresses inside it).
        /// </summary>
        /// <param name="name">Normalized name.</param>
        /// <param name="pattern">Pattern.</param>
        /// <returns>True on a match. An invalid pattern matches nothing.</returns>
        public static bool Matches(string? name, string? pattern)
        {
            if (String.IsNullOrEmpty(name) || String.IsNullOrWhiteSpace(pattern)) return false;
            string p = pattern.Trim();
            bool ip = IsIpAddress(name);
            if (String.Equals(p, IpPattern, StringComparison.OrdinalIgnoreCase)) return ip;
            if (p.Contains('/'))
            {
                if (!ip || !IpAddressMatcher.TryParseEntry(p, out IPNetwork network)) return false;
                return network.Contains(IpAddressMatcher.Normalize(IPAddress.Parse(name)));
            }
            string np = Normalize(p);
            if (np.StartsWith("*.", StringComparison.Ordinal))
            {
                if (ip) return false;
                string suffix = np.Substring(1);
                string subject = name.StartsWith("*.", StringComparison.Ordinal) ? name.Substring(1) : name;
                return subject.Length > suffix.Length && subject.EndsWith(suffix, StringComparison.Ordinal);
            }
            return String.Equals(name, np, StringComparison.Ordinal);
        }

        /// <summary>
        /// True when the name matches any pattern in the list.
        /// </summary>
        /// <param name="name">Normalized name.</param>
        /// <param name="patterns">Patterns; may be null.</param>
        /// <returns>True on any match.</returns>
        public static bool MatchesAny(string? name, IEnumerable<string>? patterns)
        {
            if (patterns == null) return false;
            foreach (string pattern in patterns)
            {
                if (Matches(name, pattern)) return true;
            }
            return false;
        }

        /// <summary>
        /// The first issuer rule matching the name, or null when none does.
        /// </summary>
        /// <param name="name">Normalized name.</param>
        /// <param name="settings">Certificate settings.</param>
        /// <returns>Rule, or null.</returns>
        public static CertificateIssuerRule? MatchingRule(string? name, CertificatesSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            foreach (CertificateIssuerRule rule in settings.IssuerRules)
            {
                if (rule != null && Matches(name, rule.Pattern)) return rule;
            }
            return null;
        }

        /// <summary>
        /// The issuer for a name: the first matching rule in <see cref="CertificatesSettings.IssuerRules"/>, else
        /// <see cref="CertificatesSettings.Issuer"/>.
        /// </summary>
        /// <param name="name">Normalized name.</param>
        /// <param name="settings">Certificate settings.</param>
        /// <returns>Issuer.</returns>
        public static CertificateIssuerEnum IssuerFor(string? name, CertificatesSettings settings)
        {
            CertificateIssuerRule? rule = MatchingRule(name, settings);
            return rule != null ? rule.Issuer : settings.Issuer;
        }

        #endregion

        #region Private-Methods

        // IPAddress.TryParse accepts forms such as "1" or "0x7f.1" (inet_aton); only dotted quads and IPv6 count here.
        private static bool LooksLikeIp(string value)
        {
            if (value.Contains(':')) return true;
            int dots = 0;
            foreach (char c in value)
            {
                if (c == '.') dots++;
                else if (c < '0' || c > '9') return false;
            }
            return dots == 3;
        }

        #endregion
    }
}
