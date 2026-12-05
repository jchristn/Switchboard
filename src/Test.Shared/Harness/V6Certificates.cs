namespace Test.Shared.Harness
{
    using System;
    using System.IO;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// In-test self-signed certificates for the v6 TLS, HTTP/2, and mutual-TLS integration tests. Certificates
    /// are generated with <see cref="CertificateRequest"/> and round-tripped through PFX so that the private key
    /// is usable by <see cref="System.Net.Security.SslStream"/> on every platform (macOS rejects ephemeral keys).
    /// </summary>
    public static class V6Certificates
    {
        #region Public-Members

        /// <summary>
        /// Password used for every generated PFX.
        /// </summary>
        public const string PfxPassword = "switchboard-test";

        #endregion

        #region Private-Members

        private static readonly object _Lock = new object();
        private static byte[]? _ServerPfx;
        private static byte[]? _ClientPfx;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A self-signed server certificate for 127.0.0.1 / localhost (server-authentication EKU), with its
        /// private key. A new <see cref="X509Certificate2"/> instance is returned on each call.
        /// </summary>
        /// <returns>Certificate with private key.</returns>
        public static X509Certificate2 Server()
        {
            lock (_Lock)
            {
                _ServerPfx ??= Create("CN=Switchboard Test Server", true);
                return Load(_ServerPfx);
            }
        }

        /// <summary>
        /// A self-signed client certificate (client-authentication EKU), with its private key.
        /// </summary>
        /// <returns>Certificate with private key.</returns>
        public static X509Certificate2 Client()
        {
            lock (_Lock)
            {
                _ClientPfx ??= Create("CN=Switchboard Test Client", false);
                return Load(_ClientPfx);
            }
        }

        /// <summary>
        /// Write the server certificate to a temporary PFX file protected by <see cref="PfxPassword"/>.
        /// The caller deletes the file.
        /// </summary>
        /// <returns>Absolute path of the PFX file.</returns>
        public static string WriteServerPfx()
        {
            byte[] pfx;
            lock (_Lock)
            {
                _ServerPfx ??= Create("CN=Switchboard Test Server", true);
                pfx = _ServerPfx;
            }
            string path = Path.Combine(Path.GetTempPath(), "sb_v6_server_" + Guid.NewGuid().ToString("N") + ".pfx");
            File.WriteAllBytes(path, pfx);
            return path;
        }

        #endregion

        #region Private-Methods

        private static byte[] Create(string subject, bool server)
        {
            using (RSA rsa = RSA.Create(2048))
            {
                CertificateRequest req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                OidCollection eku = new OidCollection();
                eku.Add(new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2"));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
                if (server)
                {
                    SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                    san.AddIpAddress(IPAddress.Loopback);
                    san.AddDnsName("localhost");
                    req.CertificateExtensions.Add(san.Build());
                }

                using (X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30)))
                {
                    return cert.Export(X509ContentType.Pkcs12, PfxPassword);
                }
            }
        }

        private static X509Certificate2 Load(byte[] pfx)
        {
            return X509CertificateLoader.LoadPkcs12(pfx, PfxPassword, X509KeyStorageFlags.Exportable);
        }

        #endregion
    }
}
