#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// Built-in authentication for an endpoint's authenticated routes. When any built-in method (API key, JWT, HTTP
    /// Basic, or forward authentication) is enabled, a request to an authenticated route must satisfy at least one
    /// enabled method. The methods are tried in that order (API key, JWT, Basic, forward authentication) and the first
    /// success authenticates the request; the forward authentication subrequest is therefore sent only when the
    /// methods before it did not succeed. The <c>AuthenticateAndAuthorize</c> callback is then invoked only when
    /// <see cref="InvokeCallback"/> is true. When no method is enabled, the callback alone decides, as in earlier
    /// releases.
    /// </summary>
    public class EndpointAuthenticationPolicy
    {
        #region Public-Members

        /// <summary>
        /// API key authentication. Never null.
        /// </summary>
        public ApiKeyAuthSettings ApiKey
        {
            get => _ApiKey;
            set => _ApiKey = value ?? new ApiKeyAuthSettings();
        }

        /// <summary>
        /// JWT bearer authentication. Never null.
        /// </summary>
        public JwtAuthSettings Jwt
        {
            get => _Jwt;
            set => _Jwt = value ?? new JwtAuthSettings();
        }

        /// <summary>
        /// HTTP Basic authentication (7.4.0). Never null.
        /// </summary>
        public BasicAuthSettings Basic
        {
            get => _Basic;
            set => _Basic = value ?? new BasicAuthSettings();
        }

        /// <summary>
        /// Forward authentication through an external service (7.4.0). Never null.
        /// </summary>
        public ForwardAuthSettings ForwardAuth
        {
            get => _ForwardAuth;
            set => _ForwardAuth = value ?? new ForwardAuthSettings();
        }

        /// <summary>
        /// True to also invoke the <c>AuthenticateAndAuthorize</c> callback after built-in authentication
        /// succeeds, for example to apply authorization rules. The callback must also succeed. Default is false.
        /// </summary>
        public bool InvokeCallback { get; set; } = false;

        /// <summary>
        /// True when API key, JWT, HTTP Basic, or forward authentication is enabled.
        /// </summary>
        public bool AnyBuiltInEnabled
        {
            get => _ApiKey.Enabled || _Jwt.Enabled || _Basic.Enabled || _ForwardAuth.Enabled;
        }

        #endregion

        #region Private-Members

        private ApiKeyAuthSettings _ApiKey = new ApiKeyAuthSettings();
        private JwtAuthSettings _Jwt = new JwtAuthSettings();
        private BasicAuthSettings _Basic = new BasicAuthSettings();
        private ForwardAuthSettings _ForwardAuth = new ForwardAuthSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public EndpointAuthenticationPolicy()
        {
        }

        #endregion
    }
}
