#nullable enable

using Switchboard;

namespace Switchboard.Core.Settings
{
    using System;
    using System.Text.Json.Serialization;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// Settings for the Management API.
    /// </summary>
    public class ManagementSettings
    {
        #region Public-Members

        /// <summary>
        /// Enable or disable the Management API.
        /// Default is true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Address the management listener binds to: a host name, an IP address, or <c>*</c> for every address.
        /// The management API, the dashboard's backend, the management OpenAPI document, the Swagger UI, and the gateway
        /// OpenAPI document are served on this listener only; gateway traffic is served by <c>Listeners.Http</c>.
        /// Default is <c>*</c>. Null or empty sets the default. Restart required.
        /// </summary>
        public string Hostname
        {
            get => _Hostname;
            set
            {
                _Hostname = String.IsNullOrWhiteSpace(value) ? "*" : value.Trim();
                _HostnameSpecified = true;
            }
        }

        /// <summary>
        /// Port the management listener binds to. Default is 9000. Minimum is 1, maximum is 65535; a value outside the
        /// range is reported by settings validation and stops startup. It must differ from every gateway listener's
        /// port. Restart required.
        /// </summary>
        public int Port
        {
            get => _Port;
            set
            {
                _Port = value;
                _PortSpecified = true;
            }
        }

        /// <summary>
        /// TLS for the management listener (Watson SSL settings: <c>Enable</c>, <c>PfxCertificateFile</c>,
        /// <c>PfxCertificatePassword</c>, <c>MutuallyAuthenticate</c>, <c>AcceptInvalidAcertificates</c>). Default is
        /// TLS off. Null sets the default. Never null. Restart required.
        /// </summary>
        public SslSettings Ssl
        {
            get => _Ssl;
            set
            {
                _Ssl = value ?? new SslSettings();
                _SslSpecified = true;
            }
        }

        /// <summary>
        /// True when <see cref="Hostname"/> was set (for example by the settings file) rather than left at its default.
        /// Used to decide whether a legacy <c>Webserver</c> section supplies the value. Not serialized.
        /// </summary>
        [JsonIgnore]
        public bool HostnameSpecified
        {
            get => _HostnameSpecified;
        }

        /// <summary>
        /// True when <see cref="Port"/> was set (for example by the settings file) rather than left at its default.
        /// Used to decide whether a legacy <c>Webserver</c> section supplies the value. Not serialized.
        /// </summary>
        [JsonIgnore]
        public bool PortSpecified
        {
            get => _PortSpecified;
        }

        /// <summary>
        /// True when <see cref="Ssl"/> was set (for example by the settings file) rather than left at its default.
        /// Used to decide whether a legacy <c>Webserver</c> section supplies the value. Not serialized.
        /// </summary>
        [JsonIgnore]
        public bool SslSpecified
        {
            get => _SslSpecified;
        }

        /// <summary>
        /// Base path for the Management API.
        /// Default is /_sb/v1.0/.
        /// </summary>
        public string BasePath
        {
            get => _BasePath;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) value = "/_sb/v1.0/";
                if (!value.EndsWith("/")) value += "/";
                if (!value.StartsWith("/")) value = "/" + value;
                _BasePath = value;
            }
        }

        /// <summary>
        /// Admin bearer token for authentication.
        /// Default is "sbadmin".
        /// </summary>
        public string? AdminToken { get; set; } = "sbadmin";

        /// <summary>
        /// True to require authentication for all management endpoints.
        /// Default is true.
        /// </summary>
        public bool RequireAuthentication { get; set; } = true;

        /// <summary>
        /// Key used to encrypt credential bearer tokens at rest (AES-256-GCM) so an administrator can reveal them later
        /// through <c>POST /credentials/{guid}/reveal</c>. Base64 encoding of at least 32 random bytes.
        /// Default is null: on startup Switchboard generates a key and writes it to the settings file so it survives
        /// restarts. Changing or removing the key makes previously stored tokens unrecoverable (reveal returns 409 until
        /// the credential is regenerated); existing tokens keep working for authentication. Restart required.
        /// Masked by the management settings API.
        /// </summary>
        public string? SecretEncryptionKey { get; set; } = null;

        /// <summary>
        /// Lifetime in minutes of a sign-in session created by <c>POST /login</c>. Sessions expire this long after
        /// sign-in; there is no sliding renewal. Default is 480 (8 hours). Minimum 5, maximum 10080 (7 days); values
        /// outside the range are clamped. Applies to sessions created after a change.
        /// </summary>
        public int SessionLifetimeMinutes
        {
            get => _SessionLifetimeMinutes;
            set
            {
                if (value < 5) value = 5;
                if (value > 10080) value = 10080;
                _SessionLifetimeMinutes = value;
            }
        }

        #endregion

        #region Private-Members

        private string _BasePath = "/_sb/v1.0/";
        private int _SessionLifetimeMinutes = 480;
        private string _Hostname = "*";
        private int _Port = 9000;
        private SslSettings _Ssl = new SslSettings();
        private bool _HostnameSpecified = false;
        private bool _PortSpecified = false;
        private bool _SslSpecified = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementSettings()
        {
        }

        #endregion
    }
}
