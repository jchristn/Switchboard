#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.IO;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;

    /// <summary>
    /// Certificates for the v7 host tests, made once per run: a private CA (its PEM file in <see cref="CaFile"/>), a
    /// server certificate for 127.0.0.1 and localhost, and one for <c>origin.test</c> only. Thread-safe.
    /// </summary>
    public sealed class V7TestPki
    {
        #region Public-Members

        /// <summary>
        /// The shared instance, created on first use.
        /// </summary>
        public static V7TestPki Instance
        {
            get => _Instance.Value;
        }

        /// <summary>
        /// Server certificate for 127.0.0.1 and localhost, issued by the CA.
        /// </summary>
        public X509Certificate2 LoopbackCert { get; }

        /// <summary>
        /// Server certificate for origin.test only, issued by the CA.
        /// </summary>
        public X509Certificate2 NamedCert { get; }

        /// <summary>
        /// PEM file with the CA certificate.
        /// </summary>
        public string CaFile { get; }

        #endregion

        #region Private-Members

        private static readonly Lazy<V7TestPki> _Instance = new Lazy<V7TestPki>(() => new V7TestPki(), LazyThreadSafetyMode.ExecutionAndPublication);

        #endregion

        #region Constructors-and-Factories

        private V7TestPki()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sb-v7-pki-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            AppDomain.CurrentDomain.ProcessExit += (sender, e) => { try { Directory.Delete(dir, true); } catch (Exception) { } };

            using X509Certificate2 ca = CreateCa("CN=Switchboard v7 Test CA");
            LoopbackCert = Issue(ca, "CN=127.0.0.1", san => { san.AddIpAddress(IPAddress.Loopback); san.AddDnsName("localhost"); });
            NamedCert = Issue(ca, "CN=origin.test", san => san.AddDnsName("origin.test"));
            CaFile = Path.Combine(dir, "ca.pem");
            File.WriteAllText(CaFile, ca.ExportCertificatePem());
        }

        #endregion

        #region Private-Methods

        private static X509Certificate2 CreateCa(string subject)
        {
            using RSA rsa = RSA.Create(2048);
            CertificateRequest req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
            using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
        }

        private static X509Certificate2 Issue(X509Certificate2 ca, string subject, Action<SubjectAlternativeNameBuilder> names)
        {
            using RSA rsa = RSA.Create(2048);
            CertificateRequest req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
            SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
            names(san);
            req.CertificateExtensions.Add(san.Build());
            byte[] serial = new byte[16];
            RandomNumberGenerator.Fill(serial);
            serial[0] &= 0x7F;
            using X509Certificate2 issued = req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(29), serial);
            using X509Certificate2 withKey = issued.CopyWithPrivateKey(rsa);
            return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
        }

        #endregion
    }
}
