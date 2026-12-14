#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Collections.Generic;

    /// <summary>
    /// Redaction rules of a <see cref="HistoryPolicy"/> (an endpoint's <c>History</c>, or a listener's history
    /// default), v7.4.0. The rules run after the global <c>RequestHistory.Redaction.Rules</c>, unless
    /// <see cref="ReplaceGlobalRules"/> is true. Not thread-safe for writes; treat an instance as read-only once it is in
    /// use.
    /// </summary>
    public class HistoryRedactionPolicy
    {
        #region Public-Members

        /// <summary>
        /// Rules applied in list order. At most <see cref="HistoryRedactor.MaxRules"/>. Null sets an empty list. Never
        /// null.
        /// </summary>
        public List<RedactionRule> Rules
        {
            get => _Rules;
            set => _Rules = value ?? new List<RedactionRule>();
        }

        /// <summary>
        /// True to apply only these rules and skip the global <c>RequestHistory.Redaction.Rules</c>. The built-in
        /// credential redaction (<c>Authorization</c>, <c>Proxy-Authorization</c>, <c>Cookie</c>, <c>Set-Cookie</c>,
        /// <c>X-Api-Key</c>, and the endpoint's API key header and query parameter) always applies. Default is false
        /// (global rules first, then these).
        /// </summary>
        public bool ReplaceGlobalRules { get; set; } = false;

        #endregion

        #region Private-Members

        private List<RedactionRule> _Rules = new List<RedactionRule>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with no rules.
        /// </summary>
        public HistoryRedactionPolicy()
        {
        }

        #endregion
    }
}
