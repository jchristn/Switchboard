#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net.Security;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Applies an origin's <see cref="OriginTlsSettings"/> to the TLS options of a connection to it. Certificate files
    /// are read once per file version (path and last write time), so connections share them and a replaced file is
    /// picked up by the next connection pool or tunnel that is created.
    /// </summary>
    public static class OriginTls
    {
        #region Private-Members

        private static readonly ConcurrentDictionary<string, X509Certificate2Collection> _CaFiles = new ConcurrentDictionary<string, X509Certificate2Collection>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, X509Certificate2> _ClientCertificates = new ConcurrentDictionary<string, X509Certificate2>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Configure TLS client options for an origin: target host (SNI and the name checked in the certificate),
        /// certificate validation, and the client certificate.
        /// </summary>
        /// <param name="options">Options to configure.</param>
        /// <param name="tls">The origin's TLS settings; null is the defaults.</param>
        /// <param name="hostname">The origin's hostname, used when no server name is set.</param>
        /// <exception cref="OriginTlsException">Thrown when a certificate file cannot be read.</exception>
        public static void Apply(SslClientAuthenticationOptions options, OriginTlsSettings? tls, string hostname)
        {
            ArgumentNullException.ThrowIfNull(options);
            tls ??= new OriginTlsSettings();
            options.TargetHost = tls.ServerName ?? hostname;
            options.RemoteCertificateValidationCallback = ValidationCallback(tls);

            X509Certificate2? client = LoadClientCertificate(tls);
            if (client != null)
            {
                options.ClientCertificates = new X509CertificateCollection { client };
                options.LocalCertificateSelectionCallback = (sender, targetHost, localCertificates, remoteCertificate, acceptableIssuers) => client;
            }
        }

        /// <summary>
        /// Build the certificate validation callback for TLS settings, or null for the system's default validation.
        /// </summary>
        /// <param name="tls">TLS settings.</param>
        /// <returns>The callback, or null.</returns>
        /// <exception cref="OriginTlsException">Thrown when the trusted CA file cannot be read.</exception>
        public static RemoteCertificateValidationCallback? ValidationCallback(OriginTlsSettings tls)
        {
            ArgumentNullException.ThrowIfNull(tls);
            if (!tls.ValidateCertificate) return (sender, certificate, chain, errors) => true;
            if (tls.TrustedCaCertificateFile == null) return null;

            X509Certificate2Collection roots = LoadCaFile(tls.TrustedCaCertificateFile);
            return (sender, certificate, chain, errors) =>
            {
                if (errors == SslPolicyErrors.None) return true;
                // A wrong name or a missing certificate is never rescued by a trusted CA.
                if ((errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) != 0) return false;
                if (certificate == null) return false;
                using X509Chain custom = new X509Chain();
                custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                custom.ChainPolicy.CustomTrustStore.AddRange(roots);
                if (chain != null)
                {
                    foreach (X509ChainElement element in chain.ChainElements) custom.ChainPolicy.ExtraStore.Add(element.Certificate);
                }
                return custom.Build(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
            };
        }

        /// <summary>
        /// Check that the certificate files named in TLS settings can be read, without keeping them.
        /// </summary>
        /// <param name="tls">TLS settings.</param>
        /// <returns>A description of the problem, or null when the files load.</returns>
        public static string? Check(OriginTlsSettings? tls)
        {
            if (tls == null) return null;
            try
            {
                if (tls.TrustedCaCertificateFile != null) LoadCaFile(tls.TrustedCaCertificateFile);
                LoadClientCertificate(tls);
                return null;
            }
            catch (OriginTlsException e)
            {
                return e.Message;
            }
        }

        /// <summary>
        /// The name an origin's TLS connections are made with, for SNI and the certificate check:
        /// <c>Connection.Tls.ServerName</c>, else the origin's <c>Hostname</c>.
        /// </summary>
        /// <param name="origin">Origin.</param>
        /// <returns>The server name; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when origin is null.</exception>
        public static string ServerName(OriginServer origin)
        {
            ArgumentNullException.ThrowIfNull(origin);
            return origin.Connection?.Tls?.ServerName ?? origin.Hostname ?? "";
        }

        /// <summary>
        /// True when the host name in a <c>Host</c> header value (the port and IPv6 brackets ignored, case ignored) is
        /// the origin's TLS server name (<see cref="ServerName"/>). The HTTP handler takes SNI and the certificate
        /// check from the <c>Host</c> header, so a request whose <c>Host</c> names the origin's own server can go
        /// through the origin's default connection pool, HTTP/3 included, and keep the origin's name for TLS.
        /// </summary>
        /// <param name="origin">Origin.</param>
        /// <param name="hostHeader">Host header value, for example <c>origin.test:8443</c> or <c>[::1]:443</c>; null
        /// or empty never matches.</param>
        /// <returns>True when the names are the same.</returns>
        /// <exception cref="ArgumentNullException">Thrown when origin is null.</exception>
        public static bool HostNamesServer(OriginServer origin, string? hostHeader)
        {
            ArgumentNullException.ThrowIfNull(origin);
            string host = HostName(hostHeader);
            if (host.Length == 0) return false;
            return String.Equals(host, HostName(ServerName(origin)), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The Host header for requests to an https origin with a server name set: the server name, with the port
        /// when it is not 443. The HTTP handler takes the TLS server name (SNI and the certificate check) from the
        /// Host header, so the two are always the same. Null when the origin is http or has no server name.
        /// </summary>
        /// <param name="origin">Origin.</param>
        /// <returns>Host header value, or null.</returns>
        public static string? HostHeader(OriginServer origin)
        {
            ArgumentNullException.ThrowIfNull(origin);
            string? name = origin.Ssl ? origin.Connection?.Tls?.ServerName : null;
            if (name == null) return null;
            return origin.Port == 443 ? name : name + ":" + origin.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A string identifying TLS settings, for keying connection pools and health monitors.
        /// </summary>
        /// <param name="tls">TLS settings; null is the defaults.</param>
        /// <returns>Key.</returns>
        public static string Key(OriginTlsSettings? tls)
        {
            if (tls == null || tls.IsDefault) return "";
            return (tls.ValidateCertificate ? "v" : "nv")
                + "|" + tls.TrustedCaCertificateFile
                + "|" + tls.ServerName
                + "|" + tls.ClientCertificateFile
                + "|" + tls.ClientKeyFile;
        }

        #endregion

        #region Private-Methods

        private static string HostName(string? value)
        {
            string v = (value ?? "").Trim();
            if (v.StartsWith("[", StringComparison.Ordinal))
            {
                int close = v.IndexOf(']');
                return close > 0 ? v.Substring(1, close - 1) : v.Substring(1);
            }

            // One colon separates a port; more than one is a bare IPv6 address.
            int colon = v.IndexOf(':');
            if (colon >= 0 && colon == v.LastIndexOf(':')) v = v.Substring(0, colon);
            return v;
        }

        private static string Version(string path)
        {
            try
            {
                return path + "\u0001" + File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch (Exception)
            {
                return path;
            }
        }

        private static X509Certificate2Collection LoadCaFile(string path)
        {
            return _CaFiles.GetOrAdd(Version(path), _ =>
            {
                X509Certificate2Collection roots = new X509Certificate2Collection();
                try
                {
                    roots.ImportFromPemFile(path);
                }
                catch (Exception e) when (e is IOException || e is CryptographicException || e is UnauthorizedAccessException)
                {
                    throw new OriginTlsException("Connection.Tls.TrustedCaCertificateFile could not be read: " + e.Message, e);
                }
                if (roots.Count == 0) throw new OriginTlsException("Connection.Tls.TrustedCaCertificateFile holds no PEM certificates.", null);
                return roots;
            });
        }

        private static X509Certificate2? LoadClientCertificate(OriginTlsSettings tls)
        {
            if (tls.ClientCertificateFile == null) return null;
            string path = tls.ClientCertificateFile;
            string key = Version(path) + "\u0002" + (tls.ClientKeyFile != null ? Version(tls.ClientKeyFile) : "");
            return _ClientCertificates.GetOrAdd(key, _ =>
            {
                try
                {
                    X509Certificate2 cert;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext == ".pfx" || ext == ".p12")
                    {
                        cert = X509CertificateLoader.LoadPkcs12FromFile(path, null);
                    }
                    else
                    {
                        using X509Certificate2 pem = X509Certificate2.CreateFromPemFile(path, tls.ClientKeyFile);
                        // Round-trip through PKCS#12: SslStream on Windows and macOS needs a key that is not ephemeral.
                        cert = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
                    }

                    if (!cert.HasPrivateKey)
                    {
                        cert.Dispose();
                        throw new OriginTlsException("Connection.Tls.ClientCertificateFile has no private key; set ClientKeyFile.", null);
                    }
                    return cert;
                }
                catch (Exception e) when (e is IOException || e is CryptographicException || e is UnauthorizedAccessException || e is ArgumentException)
                {
                    throw new OriginTlsException("Connection.Tls client certificate could not be read: " + e.Message, e);
                }
            });
        }

        #endregion
    }
}
