#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// TLS settings for connections to an https origin (proxied requests, WebSocket tunnels, and health checks).
    /// The defaults validate the origin's certificate against the system's roots and the origin's hostname, and
    /// send no client certificate.
    /// </summary>
    public class OriginTlsSettings
    {
        #region Public-Members

        /// <summary>
        /// When true (the default), the origin's certificate must chain to a trusted root and name the server.
        /// False accepts any certificate, for development only: the connection is still encrypted but the origin is
        /// not authenticated. Prefer <see cref="TrustedCaCertificateFile"/> for a private CA.
        /// </summary>
        public bool ValidateCertificate { get; set; } = true;

        /// <summary>
        /// A PEM file of CA certificates trusted for this origin in addition to the system's roots, for origins with
        /// certificates from a private CA. Null trusts the system's roots only. Read when the origin's connections
        /// are first made; after replacing the file, update the origin (or restart) to reload it.
        /// </summary>
        public string? TrustedCaCertificateFile
        {
            get => _TrustedCaCertificateFile;
            set => _TrustedCaCertificateFile = Normalize(value);
        }

        /// <summary>
        /// The name sent in TLS SNI and expected in the origin's certificate, when it differs from the origin's
        /// Hostname (an origin reached by IP address, or a shared front end that routes on SNI). It is also the Host
        /// header of requests and health checks to the origin (with the port when not 443; a health check's
        /// HostHeader still wins), since the connection is made for that name. Null uses Hostname.
        /// </summary>
        public string? ServerName
        {
            get => _ServerName;
            set => _ServerName = Normalize(value);
        }

        /// <summary>
        /// A client certificate presented to the origin (mutual TLS): a PEM certificate file with its key in
        /// <see cref="ClientKeyFile"/>, or a PKCS#12 (.pfx, .p12) file holding both. The key must not be
        /// password-protected; protect the file with permissions. Null sends no client certificate.
        /// </summary>
        public string? ClientCertificateFile
        {
            get => _ClientCertificateFile;
            set => _ClientCertificateFile = Normalize(value);
        }

        /// <summary>
        /// The PEM private key file of <see cref="ClientCertificateFile"/>, when that is a PEM certificate. Null when
        /// the key is in the same PEM file or the certificate is PKCS#12.
        /// </summary>
        public string? ClientKeyFile
        {
            get => _ClientKeyFile;
            set => _ClientKeyFile = Normalize(value);
        }

        /// <summary>
        /// True when every setting is the default.
        /// </summary>
        public bool IsDefault =>
            ValidateCertificate
            && TrustedCaCertificateFile == null
            && ServerName == null
            && ClientCertificateFile == null
            && ClientKeyFile == null;

        #endregion

        #region Private-Members

        private string? _TrustedCaCertificateFile = null;
        private string? _ServerName = null;
        private string? _ClientCertificateFile = null;
        private string? _ClientKeyFile = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginTlsSettings()
        {
        }

        #endregion

        #region Private-Methods

        private static string? Normalize(string? value)
        {
            return String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        #endregion
    }
}
