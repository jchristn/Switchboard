#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Thrown by the <see cref="SwitchboardDaemon"/> constructor when the management settings cannot be used safely with
    /// the host options given (7.1.0). Thrown before the database is opened and before any listener binds, so nothing
    /// is created and nothing is left running.
    /// </summary>
    public class ManagementConfigurationException : InvalidOperationException
    {
        #region Public-Members

        /// <summary>
        /// The code for a management API that would be reachable with the default administrator token
        /// (<see cref="Constants.DefaultAdminToken"/>), or with no administrator token at all, while
        /// <see cref="SwitchboardHostOptions.SeedDefaultAdmin"/> is false.
        /// </summary>
        public const string CodeAdminTokenRequired = "AdminTokenRequired";

        /// <summary>
        /// The rule that failed, for example <see cref="CodeAdminTokenRequired"/>. Never null.
        /// </summary>
        public string Code { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="code">The rule that failed; must not be null.</param>
        /// <param name="message">Description naming the setting to change.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="code"/> is null.</exception>
        public ManagementConfigurationException(string code, string message)
            : base(message)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
        }

        #endregion
    }
}
