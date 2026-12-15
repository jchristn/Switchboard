#nullable enable

namespace Switchboard.Core.Certificates
{
    using System;
    using System.Collections.Generic;
    using System.Formats.Asn1;
    using System.Linq;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Certificate building for the internal CA (7.4.0): a self-signed root (ECDSA P-384, path length 1), intermediates
    /// signed by it (ECDSA P-256, path length 0, optional name constraints), and server certificates signed by an
    /// intermediate (ECDSA P-256, not a CA, digital signature, server authentication). Only intermediates sign server
    /// certificates; the root key signs intermediates only. Stateless and thread-safe; the caller disposes what it gets.
    /// </summary>
    public static class InternalCertificateAuthority
    {
        #region Public-Members

        /// <summary>
        /// OID of the server authentication extended key usage.
        /// </summary>
        public const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

        /// <summary>
        /// OID of the name constraints extension.
        /// </summary>
        public const string NameConstraintsOid = "2.5.29.30";

        /// <summary>
        /// Organization in every certificate the internal CA makes.
        /// </summary>
        public const string Organization = "Switchboard";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a root CA: self-signed, ECDSA P-384, basic constraints CA with path length 1 (critical), key usage
        /// certificate signing and CRL signing (critical), and a subject key identifier.
        /// </summary>
        /// <param name="name">Common name.</param>
        /// <param name="validityDays">Validity in days.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <returns>The root with its private key; the caller disposes it.</returns>
        public static X509Certificate2 CreateRoot(string name, int validityDays, DateTime nowUtc)
        {
            if (String.IsNullOrWhiteSpace(name)) throw new ArgumentNullException(nameof(name));
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            CertificateRequest request = new CertificateRequest(Subject(name), key, HashAlgorithmName.SHA384);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            DateTimeOffset notBefore = new DateTimeOffset(nowUtc.AddMinutes(-5), TimeSpan.Zero);
            using X509Certificate2 created = request.CreateSelfSigned(notBefore, notBefore.AddDays(validityDays));
            return Reload(created);
        }

        /// <summary>
        /// Create an intermediate CA signed by the root: ECDSA P-256, basic constraints CA with path length 0 (critical),
        /// key usage certificate signing and CRL signing (critical), server authentication extended key usage, subject
        /// and authority key identifiers, and name constraints (critical) when <paramref name="permittedNames"/> has any.
        /// Never valid past the root.
        /// </summary>
        /// <param name="root">Root with its private key.</param>
        /// <param name="name">Common name.</param>
        /// <param name="validityDays">Validity in days.</param>
        /// <param name="permittedNames">DNS suffixes and CIDR blocks for the name constraints; may be null or empty.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <returns>The intermediate with its private key; the caller disposes it.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the root has no private key or has expired.</exception>
        public static X509Certificate2 CreateIntermediate(X509Certificate2 root, string name, int validityDays, IReadOnlyList<string>? permittedNames, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(root);
            if (!root.HasPrivateKey) throw new InvalidOperationException("The root CA has no private key.");
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest request = new CertificateRequest(Subject(name), key, HashAlgorithmName.SHA384);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(ServerAuthOid) }, false));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
            X509Extension? constraints = BuildNameConstraints(permittedNames);
            if (constraints != null) request.CertificateExtensions.Add(constraints);

            DateTimeOffset notBefore = new DateTimeOffset(nowUtc.AddMinutes(-5), TimeSpan.Zero);
            DateTimeOffset notAfter = Min(notBefore.AddDays(validityDays), new DateTimeOffset(root.NotAfter.ToUniversalTime(), TimeSpan.Zero));
            if (notAfter <= notBefore) throw new InvalidOperationException("The root CA has expired.");
            using X509Certificate2 signed = request.Create(root, notBefore, notAfter, NewSerial());
            using X509Certificate2 withKey = signed.CopyWithPrivateKey(key);
            return Reload(withKey);
        }

        /// <summary>
        /// Issue a server certificate signed by the intermediate: ECDSA P-256, basic constraints not a CA (critical), key
        /// usage digital signature (critical), server authentication, subject alternative names (DNS names, wildcards, and
        /// IP addresses), subject and authority key identifiers, and a random 128-bit serial. Valid from five minutes ago
        /// for <paramref name="validityDays"/>, never past the intermediate.
        /// </summary>
        /// <param name="intermediate">Intermediate with its private key.</param>
        /// <param name="names">Normalized names (host names, wildcards, IP addresses); at least one.</param>
        /// <param name="validityDays">Validity in days.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <returns>PKCS#12 bytes (no password): the leaf with its key, then the intermediate.</returns>
        /// <exception cref="ArgumentException">Thrown when a name is not valid.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the intermediate has no private key or has expired.</exception>
        public static byte[] IssueServerCertificate(X509Certificate2 intermediate, IReadOnlyList<string> names, int validityDays, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(intermediate);
            if (names == null || names.Count < 1) throw new ArgumentException("At least one name is required.", nameof(names));
            if (!intermediate.HasPrivateKey) throw new InvalidOperationException("The intermediate CA has no private key.");

            SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
            string? commonName = null;
            foreach (string name in names)
            {
                if (CertificateNames.IsIpAddress(name))
                {
                    san.AddIpAddress(IPAddress.Parse(name));
                }
                else if (CertificateNames.IsValidHostName(name) || CertificateNames.IsWildcard(name))
                {
                    san.AddDnsName(name);
                    if (commonName == null && name.Length <= 64) commonName = name;
                }
                else
                {
                    throw new ArgumentException("'" + name + "' is not a host name, a wildcard name, or an IP address.", nameof(names));
                }
            }
            commonName ??= names[0].Length <= 64 ? names[0] : null;

            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            X500DistinguishedName subject = new X500DistinguishedName(commonName != null ? "CN=" + commonName : "");
            CertificateRequest request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(ServerAuthOid) }, false));
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(intermediate, true, false));

            DateTimeOffset notBefore = new DateTimeOffset(nowUtc.AddMinutes(-5), TimeSpan.Zero);
            DateTimeOffset notAfter = Min(notBefore.AddDays(validityDays), new DateTimeOffset(intermediate.NotAfter.ToUniversalTime(), TimeSpan.Zero));
            if (notAfter <= notBefore) throw new InvalidOperationException("The intermediate CA has expired.");
            using X509Certificate2 signed = request.Create(intermediate, notBefore, notAfter, NewSerial());
            using X509Certificate2 leaf = signed.CopyWithPrivateKey(key);
            using X509Certificate2 publicIntermediate = X509CertificateLoader.LoadCertificate(intermediate.RawData);
            X509Certificate2Collection collection = new X509Certificate2Collection { leaf, publicIntermediate };
            return collection.Export(X509ContentType.Pkcs12)!;
        }

        /// <summary>
        /// True when every name is allowed by the permitted names (RFC 5280 semantics): DNS names (and wildcards) must be
        /// under one of the DNS suffixes when any DNS suffix is listed; IP addresses must be inside one of the CIDR blocks
        /// when any CIDR block is listed. An empty list permits everything.
        /// </summary>
        /// <param name="names">Normalized names.</param>
        /// <param name="permittedNames">Permitted DNS suffixes and CIDR blocks.</param>
        /// <param name="refused">The first name that is not permitted; null when all are.</param>
        /// <returns>True when all are permitted.</returns>
        public static bool Permits(IEnumerable<string> names, IReadOnlyList<string>? permittedNames, out string? refused)
        {
            refused = null;
            if (permittedNames == null || permittedNames.Count == 0) return true;
            List<string> suffixes = new List<string>();
            List<IPNetwork> networks = new List<IPNetwork>();
            Split(permittedNames, suffixes, networks);
            foreach (string name in names)
            {
                if (CertificateNames.IsIpAddress(name))
                {
                    if (networks.Count == 0) continue;
                    IPAddress ip = IpAddressMatcher.Normalize(IPAddress.Parse(name));
                    if (!networks.Any(n => n.Contains(ip)))
                    {
                        refused = name;
                        return false;
                    }
                }
                else
                {
                    if (suffixes.Count == 0) continue;
                    string host = name.StartsWith("*.", StringComparison.Ordinal) ? name.Substring(2) : name;
                    if (!suffixes.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal)))
                    {
                        refused = name;
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Normalize one entry of <see cref="InternalCaSettings.PermittedNames"/>: a DNS suffix (a leading <c>*.</c> or
        /// <c>.</c> is dropped, lowercased) or a CIDR block (an IP address alone is a single-address block).
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="normalized">The DNS suffix or the CIDR text.</param>
        /// <returns>True when valid.</returns>
        public static bool TryNormalizePermittedName(string? entry, out string normalized)
        {
            normalized = "";
            if (String.IsNullOrWhiteSpace(entry)) return false;
            string e = entry.Trim();
            if (e.Contains('/') || CertificateNames.IsIpAddress(CertificateNames.Normalize(e)))
            {
                if (!IpAddressMatcher.TryParseEntry(e, out IPNetwork network)) return false;
                normalized = network.ToString();
                return true;
            }
            string host = CertificateNames.Normalize(e);
            if (host.StartsWith("*.", StringComparison.Ordinal)) host = host.Substring(2);
            else if (host.StartsWith('.')) host = host.Substring(1);
            if (!CertificateNames.IsValidHostName(host)) return false;
            normalized = host;
            return true;
        }

        /// <summary>
        /// Build the name constraints extension (critical) permitting the given DNS suffixes and CIDR blocks.
        /// </summary>
        /// <param name="permittedNames">Permitted names; invalid entries are skipped.</param>
        /// <returns>The extension, or null when there is nothing to permit.</returns>
        public static X509Extension? BuildNameConstraints(IReadOnlyList<string>? permittedNames)
        {
            if (permittedNames == null || permittedNames.Count == 0) return null;
            List<string> suffixes = new List<string>();
            List<IPNetwork> networks = new List<IPNetwork>();
            Split(permittedNames, suffixes, networks);
            if (suffixes.Count == 0 && networks.Count == 0) return null;

            AsnWriter writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                {
                    foreach (string suffix in suffixes)
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteCharacterString(UniversalTagNumber.IA5String, suffix, new Asn1Tag(TagClass.ContextSpecific, 2));
                        }
                    }
                    foreach (IPNetwork network in networks)
                    {
                        byte[] address = network.BaseAddress.GetAddressBytes();
                        byte[] mask = new byte[address.Length];
                        for (int i = 0; i < mask.Length; i++)
                        {
                            int bits = Math.Clamp(network.PrefixLength - i * 8, 0, 8);
                            mask[i] = (byte)(0xFF << (8 - bits));
                        }
                        byte[] value = new byte[address.Length * 2];
                        Buffer.BlockCopy(address, 0, value, 0, address.Length);
                        Buffer.BlockCopy(mask, 0, value, address.Length, mask.Length);
                        using (writer.PushSequence())
                        {
                            writer.WriteOctetString(value, new Asn1Tag(TagClass.ContextSpecific, 7));
                        }
                    }
                }
            }
            return new X509Extension(new Oid(NameConstraintsOid), writer.Encode(), true);
        }

        /// <summary>
        /// The certificate in PEM form (public part only).
        /// </summary>
        /// <param name="certificate">Certificate.</param>
        /// <returns>PEM text ending with a newline.</returns>
        public static string ToPem(X509Certificate2 certificate)
        {
            ArgumentNullException.ThrowIfNull(certificate);
            return new string(PemEncoding.Write("CERTIFICATE", certificate.RawData)) + "\n";
        }

        /// <summary>
        /// When a certificate valid from <paramref name="notBeforeUtc"/> to <paramref name="notAfterUtc"/> should be
        /// replaced: when a third of its lifetime is left.
        /// </summary>
        /// <param name="notBeforeUtc">Start of validity (UTC).</param>
        /// <param name="notAfterUtc">End of validity (UTC).</param>
        /// <returns>Due time (UTC).</returns>
        public static DateTime RenewalDue(DateTime notBeforeUtc, DateTime notAfterUtc)
        {
            TimeSpan lifetime = notAfterUtc - notBeforeUtc;
            return notAfterUtc - TimeSpan.FromTicks(Math.Max(0, lifetime.Ticks / 3));
        }

        #endregion

        #region Private-Methods

        private static X500DistinguishedName Subject(string name)
        {
            X500DistinguishedNameBuilder builder = new X500DistinguishedNameBuilder();
            builder.AddCommonName(name.Length > 64 ? name.Substring(0, 64) : name);
            builder.AddOrganizationName(Organization);
            return builder.Build();
        }

        private static void Split(IReadOnlyList<string> permittedNames, List<string> suffixes, List<IPNetwork> networks)
        {
            foreach (string entry in permittedNames)
            {
                if (!TryNormalizePermittedName(entry, out string normalized)) continue;
                if (normalized.Contains('/'))
                {
                    if (IpAddressMatcher.TryParseEntry(normalized, out IPNetwork network) && !networks.Contains(network)) networks.Add(network);
                }
                else if (!suffixes.Contains(normalized))
                {
                    suffixes.Add(normalized);
                }
            }
        }

        // 16 random bytes, positive (high bit clear) and never starting with a zero byte, so the DER integer keeps 16 bytes.
        private static byte[] NewSerial()
        {
            byte[] serial = RandomNumberGenerator.GetBytes(16);
            serial[0] = (byte)((serial[0] & 0x7F) | 0x01);
            return serial;
        }

        private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b)
        {
            return a < b ? a : b;
        }

        // Round trip through PKCS#12 so the key is exportable and usable on every platform (an ephemeral key from
        // CopyWithPrivateKey cannot always be used by SslStream on Windows).
        private static X509Certificate2 Reload(X509Certificate2 certificate)
        {
            byte[] pfx = certificate.Export(X509ContentType.Pkcs12)!;
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
        }

        #endregion
    }
}
