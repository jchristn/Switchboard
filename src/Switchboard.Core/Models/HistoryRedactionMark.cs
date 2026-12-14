#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Notes that a redaction rule changed or removed a value of a request history record (v7.4.0), so a reader can
    /// tell a removed value from one that was never there. Stored in <see cref="RequestHistory.Redactions"/>.
    /// </summary>
    public class HistoryRedactionMark
    {
        #region Public-Members

        /// <summary>
        /// The kind of value that was redacted.
        /// </summary>
        public RedactionTargetEnum Target { get; set; } = RedactionTargetEnum.RequestHeader;

        /// <summary>
        /// Header or query parameter name as it appeared in the request or response; null for the client address, the
        /// path, and bodies.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// What was done to the value.
        /// </summary>
        public RedactionActionEnum Action { get; set; } = RedactionActionEnum.Delete;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public HistoryRedactionMark()
        {
        }

        /// <summary>
        /// Instantiate with values.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="name">Header or query parameter name; null for other targets.</param>
        /// <param name="action">Action.</param>
        public HistoryRedactionMark(RedactionTargetEnum target, string? name, RedactionActionEnum action)
        {
            Target = target;
            Name = name;
            Action = action;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether this mark describes the same target, name (case-insensitive), and action as another.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="name">Name; may be null.</param>
        /// <param name="action">Action.</param>
        /// <returns>True when they match.</returns>
        public bool Matches(RedactionTargetEnum target, string? name, RedactionActionEnum action)
        {
            return Target == target && Action == action && String.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}
