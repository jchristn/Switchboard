#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Net;
    using System.Text;

    /// <summary>
    /// Resolves the real client address, scheme, host, and port of a request. Forwarding headers
    /// (<c>Forwarded</c>, <c>X-Forwarded-For</c>, <c>X-Forwarded-Proto</c>, <c>X-Forwarded-Host</c>,
    /// <c>X-Forwarded-Port</c>) are honored only when the directly connected peer is a trusted proxy. The
    /// address chain is walked from the right, skipping trusted hops, so a client cannot spoof its address
    /// by sending its own forwarding headers. Stateless and thread-safe.
    /// </summary>
    public static class ClientAddressResolver
    {
        #region Public-Methods

        /// <summary>
        /// Resolve the client view of a request.
        /// </summary>
        /// <param name="peerIp">Directly connected peer address; may be null.</param>
        /// <param name="localScheme">Scheme of the listener (<c>http</c> or <c>https</c>); may be null.</param>
        /// <param name="headers">Request headers; may be null.</param>
        /// <param name="settings">Forwarding settings; may be null (nothing trusted).</param>
        /// <param name="trusted">Trusted proxy matcher; may be null (nothing trusted).</param>
        /// <returns>Resolved client; never null.</returns>
        public static ResolvedClient Resolve(
            string? peerIp,
            string? localScheme,
            NameValueCollection? headers,
            ForwardingSettings? settings,
            IpAddressMatcher? trusted)
        {
            ResolvedClient ret = new ResolvedClient
            {
                ClientIp = String.IsNullOrEmpty(peerIp) ? null : IpAddressMatcher.StripZoneAndBrackets(peerIp),
                Scheme = String.IsNullOrEmpty(localScheme) ? "http" : localScheme.ToLowerInvariant(),
                Host = headers?.Get("host")
            };

            if (settings == null || trusted == null || trusted.Count == 0 || headers == null) return ret;
            if (String.IsNullOrEmpty(ret.ClientIp) || !trusted.Contains(ret.ClientIp)) return ret;

            ret.PeerTrusted = true;

            List<ForwardedElement> chain = new List<ForwardedElement>();
            bool usedForwarded = false;

            if (settings.TrustForwardedHeader)
            {
                string[]? forwardedValues = headers.GetValues("forwarded");
                if (forwardedValues != null && forwardedValues.Length > 0)
                {
                    chain = ParseForwarded(String.Join(",", forwardedValues));
                    usedForwarded = chain.Count > 0;
                }
            }

            if (!usedForwarded && settings.TrustXForwardedHeaders)
            {
                string[]? xffValues = headers.GetValues("x-forwarded-for");
                if (xffValues != null && xffValues.Length > 0)
                {
                    string joined = String.Join(",", xffValues);
                    ret.TrustedForwardedFor = joined;
                    foreach (string part in joined.Split(','))
                    {
                        string p = part.Trim();
                        if (p.Length == 0) continue;
                        chain.Add(new ForwardedElement { For = p });
                    }
                }
            }
            else if (usedForwarded && settings.TrustXForwardedHeaders)
            {
                string[]? xffValues = headers.GetValues("x-forwarded-for");
                if (xffValues != null && xffValues.Length > 0) ret.TrustedForwardedFor = String.Join(",", xffValues);
            }

            // Walk the chain from the right; the first untrusted hop is the client. If every hop is trusted,
            // the leftmost hop is the client. An unparseable hop ends the walk at the last trusted hop.
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                string candidate = IpAddressMatcher.StripZoneAndBrackets(chain[i].For);
                if (!IPAddress.TryParse(candidate, out IPAddress? parsed)) break;
                ret.ClientIp = IpAddressMatcher.Normalize(parsed).ToString();
                if (!trusted.Contains(parsed)) break;
            }

            // Scheme, host, and port describe the original client-facing request: the leftmost element.
            if (usedForwarded)
            {
                ForwardedElement first = chain[0];
                if (!String.IsNullOrEmpty(first.Proto)) ret.Scheme = first.Proto.ToLowerInvariant();
                if (!String.IsNullOrEmpty(first.Host)) ret.Host = first.Host;
            }

            if (settings.TrustXForwardedHeaders)
            {
                string? proto = FirstListValue(headers.Get("x-forwarded-proto"));
                string? host = FirstListValue(headers.Get("x-forwarded-host"));
                string? port = FirstListValue(headers.Get("x-forwarded-port"));
                if (!usedForwarded || String.IsNullOrEmpty(chain[0].Proto))
                {
                    if (!String.IsNullOrEmpty(proto)) ret.Scheme = proto.ToLowerInvariant();
                }
                if (!usedForwarded || String.IsNullOrEmpty(chain[0].Host))
                {
                    if (!String.IsNullOrEmpty(host)) ret.Host = host;
                }
                if (!String.IsNullOrEmpty(port)
                    && Int32.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPort)
                    && parsedPort > 0 && parsedPort <= 65535)
                {
                    ret.Port = parsedPort;
                }
            }

            if (ret.Scheme != "http" && ret.Scheme != "https" && ret.Scheme != "ws" && ret.Scheme != "wss") ret.Scheme = "http";
            return ret;
        }

        /// <summary>
        /// Parse an RFC 7239 <c>Forwarded</c> header value into its elements, honoring quoted strings.
        /// </summary>
        /// <param name="value">Header value; may be null.</param>
        /// <returns>Elements in order; never null.</returns>
        public static List<ForwardedElement> ParseForwarded(string? value)
        {
            List<ForwardedElement> ret = new List<ForwardedElement>();
            if (String.IsNullOrWhiteSpace(value)) return ret;

            foreach (string element in SplitOutsideQuotes(value, ','))
            {
                ForwardedElement fe = new ForwardedElement();
                bool any = false;
                foreach (string pair in SplitOutsideQuotes(element, ';'))
                {
                    int eq = pair.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = pair.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = pair.Substring(eq + 1).Trim();
                    if (val.Length >= 2 && val[0] == '"' && val[val.Length - 1] == '"') val = val.Substring(1, val.Length - 2);
                    switch (key)
                    {
                        case "for": fe.For = val; any = true; break;
                        case "proto": fe.Proto = val; any = true; break;
                        case "host": fe.Host = val; any = true; break;
                        case "by": fe.By = val; any = true; break;
                    }
                }
                if (any) ret.Add(fe);
            }

            return ret;
        }

        #endregion

        #region Private-Methods

        private static string? FirstListValue(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            int comma = value.IndexOf(',');
            string first = (comma >= 0 ? value.Substring(0, comma) : value).Trim();
            return first.Length == 0 ? null : first;
        }

        private static List<string> SplitOutsideQuotes(string value, char separator)
        {
            List<string> parts = new List<string>();
            StringBuilder current = new StringBuilder();
            bool inQuotes = false;
            foreach (char c in value)
            {
                if (c == '"') inQuotes = !inQuotes;
                if (c == separator && !inQuotes)
                {
                    if (current.ToString().Trim().Length > 0) parts.Add(current.ToString().Trim());
                    current.Clear();
                    continue;
                }
                current.Append(c);
            }
            if (current.ToString().Trim().Length > 0) parts.Add(current.ToString().Trim());
            return parts;
        }

        #endregion
    }
}
