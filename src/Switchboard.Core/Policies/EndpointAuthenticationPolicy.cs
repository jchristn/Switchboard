#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// Built-in authentication for an endpoint's authenticated routes. When API key or JWT authentication is
    /// enabled, a request to an authenticated route must satisfy at least one enabled method; the
    /// <c>AuthenticateAndAuthorize</c> callback is then invoked only when <see cref="InvokeCallback"/> is true.
    /// When neither method is enabled, the callback alone decides, as in earlier releases.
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
        /// True to also invoke the <c>AuthenticateAndAuthorize</c> callback after built-in authentication
        /// succeeds, for example to apply authorization rules. The callback must also succeed. Default is false.
        /// </summary>
        public bool InvokeCallback { get; set; } = false;

        /// <summary>
        /// True when API key or JWT authentication is enabled.
        /// </summary>
        public bool AnyBuiltInEnabled
        {
            get => _ApiKey.Enabled || _Jwt.Enabled;
        }

        #endregion

        #region Private-Members

        private ApiKeyAuthSettings _ApiKey = new ApiKeyAuthSettings();
        private JwtAuthSettings _Jwt = new JwtAuthSettings();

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
