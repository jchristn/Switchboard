#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// One problem found by <see cref="ListenerValidator"/>: an error that stops startup, or a warning.
    /// </summary>
    /// <remarks>Immutable; thread safe.</remarks>
    public sealed class ListenerValidationIssue
    {
        #region Public-Members

        /// <summary>
        /// Error or warning code, one of the <c>ListenerValidator.Code*</c> constants (for example
        /// <c>ListenerIdDuplicate</c>). Never null.
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// Human-readable description naming the listener and the field. Never null.
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// Identifier of the listener concerned, or <c>management</c> for the management listener. Null when the issue
        /// is not about one listener, or the listener has no identifier.
        /// </summary>
        public string? ListenerId { get; }

        /// <summary>
        /// Settings path of the field concerned, for example <c>Listeners.Http[1].Port</c>. May be null.
        /// </summary>
        public string? Field { get; }

        /// <summary>
        /// Identifier of the endpoint concerned, for endpoint warnings. May be null.
        /// </summary>
        public string? EndpointId { get; }

        /// <summary>
        /// True for a warning, false for an error that stops startup.
        /// </summary>
        public bool IsWarning { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="code">Code; see <see cref="Code"/>.</param>
        /// <param name="message">Description.</param>
        /// <param name="listenerId">Listener identifier; may be null.</param>
        /// <param name="field">Settings path; may be null.</param>
        /// <param name="endpointId">Endpoint identifier; may be null.</param>
        /// <param name="isWarning">True for a warning.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="code"/> or <paramref name="message"/> is null.</exception>
        public ListenerValidationIssue(string code, string message, string? listenerId, string? field, string? endpointId = null, bool isWarning = false)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Message = message ?? throw new ArgumentNullException(nameof(message));
            ListenerId = listenerId;
            Field = field;
            EndpointId = endpointId;
            IsWarning = isWarning;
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
