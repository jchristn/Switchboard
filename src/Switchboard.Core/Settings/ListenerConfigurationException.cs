#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Thrown at startup when the listener configuration is invalid (see <see cref="ListenerValidator"/>), or when a
    /// listener cannot bind its socket. No listener is left running when it is thrown.
    /// </summary>
    public class ListenerConfigurationException : InvalidOperationException
    {
        #region Public-Members

        /// <summary>
        /// The problems found. Empty for a bind failure, which sets <see cref="ListenerId"/> instead. Never null.
        /// </summary>
        public IReadOnlyList<ListenerValidationIssue> Issues { get; }

        /// <summary>
        /// The listener that failed to start, for a bind failure (<c>management</c> for the management listener). Null
        /// for a validation failure.
        /// </summary>
        public string? ListenerId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for validation errors.
        /// </summary>
        /// <param name="issues">Errors; must not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="issues"/> is null.</exception>
        public ListenerConfigurationException(IEnumerable<ListenerValidationIssue> issues)
            : base(BuildMessage(issues))
        {
            Issues = issues.ToList();
        }

        /// <summary>
        /// Instantiate for a listener that could not start.
        /// </summary>
        /// <param name="listenerId">Listener identifier.</param>
        /// <param name="message">Description, naming the listener, its address, and the reason.</param>
        /// <param name="inner">The underlying exception; may be null.</param>
        public ListenerConfigurationException(string? listenerId, string message, Exception? inner)
            : base(message, inner)
        {
            Issues = new List<ListenerValidationIssue>();
            ListenerId = listenerId;
        }

        #endregion

        #region Private-Methods

        private static string BuildMessage(IEnumerable<ListenerValidationIssue> issues)
        {
            ArgumentNullException.ThrowIfNull(issues);
            List<ListenerValidationIssue> list = issues.ToList();
            return "Invalid listener configuration: " + String.Join(" ", list.Select(i => i.Code + ": " + i.Message));
        }

        #endregion
    }
}
