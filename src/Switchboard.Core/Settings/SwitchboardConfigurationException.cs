#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Models;

    /// <summary>
    /// Thrown by <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/> when the configuration has at least one error
    /// (7.1.0). Thrown before anything is written, so the database and the running configuration are unchanged.
    /// </summary>
    public class SwitchboardConfigurationException : InvalidOperationException
    {
        #region Public-Members

        /// <summary>
        /// Every issue found: the errors that stopped the apply and any warnings, in the order they were found. Never
        /// null; contains at least one error.
        /// </summary>
        public IReadOnlyList<ConfigurationIssue> Issues { get; }

        /// <summary>
        /// The errors in <see cref="Issues"/>. Never null.
        /// </summary>
        public IReadOnlyList<ConfigurationIssue> Errors => Issues.Where(i => !i.IsWarning).ToList();

        /// <summary>
        /// The most errors named in <see cref="Exception.Message"/>; <see cref="Issues"/> has all of them.
        /// </summary>
        public const int MaxErrorsInMessage = 10;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="issues">Issues found; must not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="issues"/> is null.</exception>
        public SwitchboardConfigurationException(IEnumerable<ConfigurationIssue> issues)
            : this(Materialize(issues))
        {
        }

        private SwitchboardConfigurationException(List<ConfigurationIssue> issues)
            : base(Describe(issues))
        {
            Issues = issues;
        }

        #endregion

        #region Private-Methods

        private static List<ConfigurationIssue> Materialize(IEnumerable<ConfigurationIssue> issues)
        {
            ArgumentNullException.ThrowIfNull(issues);
            return issues.Where(i => i != null).ToList();
        }

        private static string Describe(List<ConfigurationIssue> issues)
        {
            List<ConfigurationIssue> errors = issues.Where(i => !i.IsWarning).ToList();
            string listed = String.Join("; ", errors.Take(MaxErrorsInMessage).Select(e => e.ToString()));
            string more = errors.Count > MaxErrorsInMessage ? "; and " + (errors.Count - MaxErrorsInMessage) + " more" : "";
            return "The configuration was not applied: " + errors.Count + " error(s): " + listed + more;
        }

        #endregion
    }
}
