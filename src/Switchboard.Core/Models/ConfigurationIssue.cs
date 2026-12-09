#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// One problem found in a configuration (7.1.0): an error that stops
    /// <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/>, or a warning. The codes are the ones
    /// <c>POST /config/validate</c> reports (for example <c>OriginNotFound</c>, <c>NoRoutes</c>,
    /// <c>InvalidEndpointPolicy</c>, <c>TcpEndpointListenerInUse</c>), plus <c>IdentifierRequired</c>,
    /// <c>DuplicateIdentifier</c>, and <c>InvalidRewritePattern</c>, which the management API reports as a
    /// <c>400</c> or <c>409</c> when a single resource is created.
    /// </summary>
    /// <remarks>Immutable; thread safe.</remarks>
    public sealed class ConfigurationIssue
    {
        #region Public-Members

        /// <summary>
        /// Error or warning code. Never null.
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// Human-readable description naming the resource concerned. Never null. Never carries a secret value.
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// True for a warning (the configuration is applied anyway), false for an error.
        /// </summary>
        public bool IsWarning { get; }

        /// <summary>
        /// Identifier of the HTTP endpoint or TCP endpoint concerned; null when the issue is not about one.
        /// </summary>
        public string? Endpoint { get; }

        /// <summary>
        /// Identifier of the origin concerned; null when the issue is not about one.
        /// </summary>
        public string? Origin { get; }

        /// <summary>
        /// Identifier of the listener concerned; null when the issue is not about one.
        /// </summary>
        public string? Listener { get; }

        #endregion

        #region Internal-Members

        // The item POST /config/validate returns for this issue, kept exactly as that route has always built it.
        internal object Detail { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="code">Code. Cannot be null.</param>
        /// <param name="message">Description. Cannot be null.</param>
        /// <param name="isWarning">True for a warning.</param>
        /// <param name="endpoint">Endpoint identifier; may be null.</param>
        /// <param name="origin">Origin identifier; may be null.</param>
        /// <param name="listener">Listener identifier; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="code"/> or <paramref name="message"/> is null.</exception>
        public ConfigurationIssue(string code, string message, bool isWarning, string? endpoint = null, string? origin = null, string? listener = null)
            : this(code, message, isWarning, endpoint, origin, listener, null)
        {
        }

        internal ConfigurationIssue(string code, string message, bool isWarning, string? endpoint, string? origin, string? listener, object? detail)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Message = message ?? throw new ArgumentNullException(nameof(message));
            IsWarning = isWarning;
            Endpoint = endpoint;
            Origin = origin;
            Listener = listener;
            Detail = detail ?? new { code, message, endpoint, origin, listener };
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override string ToString()
        {
            return Code + ": " + Message;
        }

        #endregion
    }
}
