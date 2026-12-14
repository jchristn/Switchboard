#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Automatic TLS certificates from an ACME service (Let's Encrypt by default). When enabled, Switchboard obtains
    /// one certificate covering every configured host name, serves it on the TLS listener, stores it (encrypted with
    /// <c>Management.SecretEncryptionKey</c>) in the database, and renews it before it expires. Domain ownership is
    /// proven with the HTTP-01 challenge, answered by a plain HTTP listener on <see cref="HttpChallengePort"/>, or with
    /// the DNS-01 challenge through a DNS provider (<see cref="ChallengeType"/>, <see cref="Dns"/>).
    /// Changes require a restart.
    /// </summary>
    public class AcmeSettings
    {
        #region Public-Members

        /// <summary>
        /// Let's Encrypt's production directory.
        /// </summary>
        public const string LetsEncryptProduction = "https://acme-v02.api.letsencrypt.org/directory";

        /// <summary>
        /// Let's Encrypt's staging directory: untrusted certificates with much higher rate limits, for trying things out.
        /// </summary>
        public const string LetsEncryptStaging = "https://acme-staging-v02.api.letsencrypt.org/directory";

        /// <summary>
        /// Obtain and renew certificates. Turning this on also turns on TLS for the listener
        /// (<c>Webserver.Ssl.Enable</c>) and takes the place of <c>Webserver.Ssl.PfxCertificateFile</c>. Default is false.
        /// </summary>
        public bool Enable { get; set; } = false;

        /// <summary>
        /// The ACME directory URL. Default is Let's Encrypt production; any RFC 8555 service works (Let's Encrypt
        /// staging, ZeroSSL, Google Trust Services, step-ca). Must be an absolute HTTPS URL.
        /// </summary>
        public string DirectoryUrl
        {
            get => _DirectoryUrl;
            set => _DirectoryUrl = String.IsNullOrWhiteSpace(value) ? LetsEncryptProduction : value.Trim();
        }

        /// <summary>
        /// Contact email for the ACME account, used by the service for expiry and policy notices. Optional.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Agree to the ACME service's terms of service. Must be true before an account can be created. Default is false.
        /// </summary>
        public bool AcceptTermsOfService { get; set; } = false;

        /// <summary>
        /// The most names one certificate order takes (Let's Encrypt's limit): <see cref="HostNames"/> holds at most this
        /// many entries, and when endpoint host names bring the total over it, the names past it are left out.
        /// </summary>
        public const int MaxHostNames = 100;

        /// <summary>
        /// Host names to put on the certificate. With the HTTP-01 challenge (the default), exact names only: wildcards
        /// are ignored with a warning. With <see cref="ChallengeType"/> <see cref="AcmeChallengeTypeEnum.Dns01"/>, wildcard
        /// names (<c>*.example.com</c>) are certified too. At most <see cref="MaxHostNames"/> (100) entries, validated by
        /// <c>PUT /settings</c> and at startup; these names come first in the order, before endpoint host names. Never null.
        /// </summary>
        public List<string> HostNames
        {
            get => _HostNames;
            set => _HostNames = value ?? new List<string>();
        }

        /// <summary>
        /// Also certify the exact host names endpoints route on (their <c>Hosts</c>). When endpoints change, the
        /// certificate is reissued to match. Default is true.
        /// </summary>
        public bool IncludeEndpointHosts { get; set; } = true;

        /// <summary>
        /// Renew this many days before the certificate expires. Default is 30. Minimum is 1. Maximum is 89. Values are clamped.
        /// </summary>
        public int RenewBeforeDays
        {
            get => _RenewBeforeDays;
            set => _RenewBeforeDays = Math.Clamp(value, 1, 89);
        }

        /// <summary>
        /// How often to check whether the certificate needs renewing (and whether another instance sharing the database
        /// already renewed it), in seconds. Default is 43,200 (12 hours). Minimum is 10. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int CheckIntervalSeconds
        {
            get => _CheckIntervalSeconds;
            set => _CheckIntervalSeconds = Math.Clamp(value, 10, 86400);
        }

        /// <summary>
        /// After a failed attempt, try again after this many seconds instead of waiting for the next check. Default is
        /// 600. Minimum is 10. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int RetryAfterFailureSeconds
        {
            get => _RetryAfterFailureSeconds;
            set => _RetryAfterFailureSeconds = Math.Clamp(value, 10, 86400);
        }

        /// <summary>
        /// Port of the plain HTTP listener that answers HTTP-01 challenges (<c>/.well-known/acme-challenge/</c>). The
        /// ACME service always connects to port 80, so anything else needs a port forward. Default is 80. Minimum is 1.
        /// Maximum is 65535. Values are clamped.
        /// </summary>
        public int HttpChallengePort
        {
            get => _HttpChallengePort;
            set => _HttpChallengePort = Math.Clamp(value, 1, 65535);
        }

        /// <summary>
        /// Address the HTTP-01 listener binds to. Default is <c>*</c> (every interface).
        /// </summary>
        public string HttpChallengeHostname
        {
            get => _HttpChallengeHostname;
            set => _HttpChallengeHostname = String.IsNullOrWhiteSpace(value) ? "*" : value.Trim();
        }

        /// <summary>
        /// Answer every other request on the HTTP-01 listener with a 301 redirect to HTTPS (on the TLS listener's port).
        /// When false, they get 404. Default is true.
        /// </summary>
        public bool RedirectHttpToHttps { get; set; } = true;

        /// <summary>
        /// HTTPS port clients use, for the redirect from the HTTP-01 listener. Set it when the listener is reached
        /// through a port forward or a container port mapping (for example 443 when the listener is on 8443 behind
        /// a router). Default is 0, which uses the port of the first gateway listener with TLS enabled, else the management listener's port. Minimum is 0. Maximum is 65535. Values are clamped.
        /// </summary>
        public int HttpsRedirectPort
        {
            get => _HttpsRedirectPort;
            set => _HttpsRedirectPort = Math.Clamp(value, 0, 65535);
        }

        /// <summary>
        /// External account binding key identifier, for services that require one (ZeroSSL, Google Trust Services).
        /// </summary>
        public string? ExternalAccountKeyId { get; set; } = null;

        /// <summary>
        /// External account binding HMAC key (base64url, as the service issues it). Secret: masked in the management API.
        /// </summary>
        public string? ExternalAccountHmacKey { get; set; } = null;

        /// <summary>
        /// A PEM file of CA certificates to trust for the ACME directory's own HTTPS, for private ACME services (step-ca,
        /// Pebble). Null trusts the system's roots only.
        /// </summary>
        public string? TrustedCaCertificateFile { get; set; } = null;

        /// <summary>
        /// The certificate's key type. Default is <see cref="AcmeKeyTypeEnum.EcdsaP256"/>.
        /// </summary>
        public AcmeKeyTypeEnum KeyType { get; set; } = AcmeKeyTypeEnum.EcdsaP256;

        /// <summary>
        /// Timeout for each request to the ACME service, in milliseconds. Default is 30,000. Minimum is 1,000. Maximum is
        /// 300,000. Values are clamped.
        /// </summary>
        public int RequestTimeoutMs
        {
            get => _RequestTimeoutMs;
            set => _RequestTimeoutMs = Math.Clamp(value, 1000, 300000);
        }

        /// <summary>
        /// Longest to wait for the ACME service to validate the challenges and issue the certificate, in seconds.
        /// Default is 180. Minimum is 10. Maximum is 3,600. Values are clamped.
        /// </summary>
        public int OrderTimeoutSeconds
        {
            get => _OrderTimeoutSeconds;
            set => _OrderTimeoutSeconds = Math.Clamp(value, 10, 3600);
        }

        /// <summary>
        /// How control of the host names is proven (7.4.0). Default is <see cref="AcmeChallengeTypeEnum.Http01"/>.
        /// <see cref="AcmeChallengeTypeEnum.Dns01"/> publishes TXT records through <see cref="Dns"/> and allows wildcard
        /// names.
        /// </summary>
        public AcmeChallengeTypeEnum ChallengeType { get; set; } = AcmeChallengeTypeEnum.Http01;

        /// <summary>
        /// DNS-01 settings (7.4.0): the DNS provider, its credentials, and the propagation check. Used only when
        /// <see cref="ChallengeType"/> is <see cref="AcmeChallengeTypeEnum.Dns01"/>. Never null.
        /// </summary>
        public AcmeDnsSettings Dns
        {
            get => _Dns;
            set => _Dns = value ?? new AcmeDnsSettings();
        }

        /// <summary>
        /// Use ACME Renewal Information (ARI, RFC 9773) when the ACME service offers it (7.4.0): ask the service when to
        /// renew each certificate, renew at a random time inside the window it suggests (at once when the window is in
        /// the past, which is how a service announces a revoked or soon-revoked certificate), and mark the new order as
        /// the replacement of the old certificate. Without ARI from the service, renewal falls back to
        /// <see cref="RenewBeforeDays"/>. Default is false.
        /// </summary>
        public bool UseRenewalInfo { get; set; } = false;

        #endregion

        #region Private-Members

        private AcmeDnsSettings _Dns = new AcmeDnsSettings();

        private string _DirectoryUrl = LetsEncryptProduction;
        private List<string> _HostNames = new List<string>();
        private int _RenewBeforeDays = 30;
        private int _CheckIntervalSeconds = 43200;
        private int _RetryAfterFailureSeconds = 600;
        private int _HttpChallengePort = 80;
        private int _HttpsRedirectPort = 0;
        private string _HttpChallengeHostname = "*";
        private int _RequestTimeoutMs = 30000;
        private int _OrderTimeoutSeconds = 180;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeSettings()
        {
        }

        #endregion
    }
}
