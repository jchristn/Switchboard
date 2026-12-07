#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Certificate helpers for ACME: certificate keys, signing requests, turning the service's PEM chain into a
    /// certificate with its private key, and the temporary self-signed certificate served until the first one is issued.
    /// </summary>
    public static class AcmeCertificates
    {
        #region Public-Methods

        /// <summary>
        /// Create a certificate key.
        /// </summary>
        /// <param name="keyType">Key type.</param>
        /// <returns>The key (ECDsa or RSA); the caller disposes it.</returns>
        public static AsymmetricAlgorithm CreateKey(AcmeKeyTypeEnum keyType)
        {
            return keyType == AcmeKeyTypeEnum.Rsa2048
                ? RSA.Create(2048)
                : ECDsa.Create(ECCurve.NamedCurves.nistP256);
        }

        /// <summary>
        /// A certificate signing request (DER) for the host names: all are subject alternative names, and the first
        /// that fits (64 characters at most) is the subject's common name. With none that fits, the subject is empty.
        /// </summary>
        /// <param name="key">Certificate key (ECDsa or RSA).</param>
        /// <param name="hostNames">Host names; at least one.</param>
        /// <returns>DER bytes.</returns>
        public static byte[] CreateSigningRequest(AsymmetricAlgorithm key, IReadOnlyList<string> hostNames)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (hostNames == null || hostNames.Count < 1) throw new ArgumentException("At least one host name is required.", nameof(hostNames));
            CertificateRequest request = NewRequest(key, hostNames);
            return request.CreateSigningRequest();
        }

        /// <summary>
        /// Combine the service's PEM chain (leaf first) with the certificate key into a PKCS#12 blob holding the leaf,
        /// its key, and the intermediates.
        /// </summary>
        /// <param name="pemChain">PEM certificate chain.</param>
        /// <param name="key">Certificate key the signing request was made with.</param>
        /// <returns>PKCS#12 bytes (no password).</returns>
        /// <exception cref="AcmeException">Thrown when the chain is empty or does not match the key.</exception>
        public static byte[] Assemble(string pemChain, AsymmetricAlgorithm key)
        {
            ArgumentNullException.ThrowIfNull(key);
            X509Certificate2Collection chain = new X509Certificate2Collection();
            try
            {
                chain.ImportFromPem(pemChain ?? "");
            }
            catch (CryptographicException e)
            {
                throw new AcmeException("The ACME service returned a certificate chain that is not valid PEM: " + e.Message, inner: e);
            }
            if (chain.Count < 1) throw new AcmeException("The ACME service returned an empty certificate chain.");

            X509Certificate2 leaf = chain[0];
            X509Certificate2 withKey;
            try
            {
                withKey = key switch
                {
                    ECDsa ec => leaf.CopyWithPrivateKey(ec),
                    RSA rsa => leaf.CopyWithPrivateKey(rsa),
                    _ => throw new AcmeException("Unsupported certificate key type " + key.GetType().Name + ".")
                };
            }
            catch (Exception e) when (e is CryptographicException || e is ArgumentException)
            {
                throw new AcmeException("The issued certificate does not match the key it was requested with: " + e.Message, inner: e);
            }

            X509Certificate2Collection export = new X509Certificate2Collection { withKey };
            for (int i = 1; i < chain.Count; i++) export.Add(chain[i]);
            byte[] pfx = export.Export(X509ContentType.Pkcs12)!;
            withKey.Dispose();
            foreach (X509Certificate2 c in chain) c.Dispose();
            return pfx;
        }

        /// <summary>
        /// Load the leaf certificate, with its private key, from a PKCS#12 blob made by <see cref="Assemble"/> or
        /// <see cref="CreatePlaceholder"/>.
        /// </summary>
        /// <param name="pfx">PKCS#12 bytes.</param>
        /// <returns>Certificate; the caller disposes it.</returns>
        public static X509Certificate2 Load(byte[] pfx)
        {
            ArgumentNullException.ThrowIfNull(pfx);
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
        }

        /// <summary>
        /// The intermediate certificates in a PKCS#12 blob (every certificate without a private key).
        /// </summary>
        /// <param name="pfx">PKCS#12 bytes.</param>
        /// <returns>Intermediates; the caller disposes them.</returns>
        public static List<X509Certificate2> Intermediates(byte[] pfx)
        {
            ArgumentNullException.ThrowIfNull(pfx);
            List<X509Certificate2> result = new List<X509Certificate2>();
            foreach (X509Certificate2 c in X509CertificateLoader.LoadPkcs12Collection(pfx, null))
            {
                if (c.HasPrivateKey) c.Dispose();
                else result.Add(c);
            }
            return result;
        }

        /// <summary>
        /// A self-signed certificate for the host names, valid for seven days, served until a real one is issued so
        /// the TLS listener can start. Clients will not trust it.
        /// </summary>
        /// <param name="hostNames">Host names; when empty, <c>localhost</c>.</param>
        /// <returns>PKCS#12 bytes (no password).</returns>
        public static byte[] CreatePlaceholder(IReadOnlyList<string> hostNames)
        {
            List<string> names = hostNames != null && hostNames.Count > 0 ? hostNames.ToList() : new List<string> { "localhost" };
            using (ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                string? cn = CommonName(names);
                CertificateRequest request = NewRequest(key, names, (cn != null ? "CN=" + cn + ", " : "") + "O=Switchboard placeholder");
                using (X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(7)))
                {
                    return cert.Export(X509ContentType.Pkcs12)!;
                }
            }
        }

        /// <summary>
        /// True when the certificate is a placeholder from <see cref="CreatePlaceholder"/>.
        /// </summary>
        /// <param name="cert">Certificate.</param>
        /// <returns>True for a placeholder.</returns>
        public static bool IsPlaceholder(X509Certificate2 cert)
        {
            ArgumentNullException.ThrowIfNull(cert);
            return cert.Subject.Contains("O=Switchboard placeholder", StringComparison.Ordinal);
        }

        /// <summary>
        /// The DNS names in the certificate's subject alternative name extension, lowercased.
        /// </summary>
        /// <param name="cert">Certificate.</param>
        /// <returns>Names.</returns>
        public static List<string> DnsNames(X509Certificate2 cert)
        {
            ArgumentNullException.ThrowIfNull(cert);
            List<string> names = new List<string>();
            foreach (X509Extension ext in cert.Extensions)
            {
                if (ext is X509SubjectAlternativeNameExtension san)
                {
                    foreach (string name in san.EnumerateDnsNames()) names.Add(name.ToLowerInvariant());
                }
            }
            return names;
        }

        /// <summary>
        /// True when the certificate names every one of the host names.
        /// </summary>
        /// <param name="cert">Certificate.</param>
        /// <param name="hostNames">Host names.</param>
        /// <returns>True when all are covered.</returns>
        public static bool Covers(X509Certificate2 cert, IEnumerable<string> hostNames)
        {
            HashSet<string> names = new HashSet<string>(DnsNames(cert), StringComparer.OrdinalIgnoreCase);
            foreach (string host in hostNames ?? Enumerable.Empty<string>())
            {
                if (!names.Contains(host)) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static CertificateRequest NewRequest(AsymmetricAlgorithm key, IReadOnlyList<string> hostNames, string? subject = null)
        {
            string? cn = CommonName(hostNames);
            X500DistinguishedName dn = new X500DistinguishedName(subject ?? (cn != null ? "CN=" + cn : ""));
            CertificateRequest request = key switch
            {
                ECDsa ec => new CertificateRequest(dn, ec, HashAlgorithmName.SHA256),
                RSA rsa => new CertificateRequest(dn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                _ => throw new ArgumentException("Unsupported key type " + key.GetType().Name + ".", nameof(key))
            };
            SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
            foreach (string host in hostNames) san.AddDnsName(host);
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | (key is RSA ? X509KeyUsageFlags.KeyEncipherment : 0), false));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            return request;
        }

        // The common name is limited to 64 characters (RFC 5280 ub-common-name), and ACME services reject a signing
        // request with a longer one; the names themselves are in the subject alternative names either way.
        private static string? CommonName(IReadOnlyList<string> hostNames)
        {
            foreach (string host in hostNames)
            {
                if (!String.IsNullOrEmpty(host) && host.Length <= 64) return host;
            }
            return null;
        }

        #endregion
    }
}
