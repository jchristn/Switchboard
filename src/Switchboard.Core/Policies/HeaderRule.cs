#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// A single header manipulation applied to the request forwarded to an origin, or to the response
    /// returned to the client. Rules are applied in list order after blocked-header filtering; a rule can
    /// never reintroduce a hop-by-hop header (connection, keep-alive, transfer-encoding, upgrade, and so on).
    /// Values may contain template variables such as <c>{client_ip}</c>; see <see cref="HeaderTemplate"/>.
    /// Instances are not thread-safe for mutation; treat them as immutable once configured.
    /// </summary>
    public class HeaderRule
    {
        #region Public-Members

        /// <summary>
        /// Message the rule applies to. Default is <see cref="HeaderRulePhaseEnum.Request"/>.
        /// </summary>
        public HeaderRulePhaseEnum Phase { get; set; } = HeaderRulePhaseEnum.Request;

        /// <summary>
        /// Operation to perform. Default is <see cref="HeaderRuleActionEnum.Set"/>.
        /// </summary>
        public HeaderRuleActionEnum Action { get; set; } = HeaderRuleActionEnum.Set;

        /// <summary>
        /// Header name. Required; must not be null or whitespace.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null or whitespace.</exception>
        public string Name
        {
            get => _Name;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Name));
                _Name = value.Trim();
            }
        }

        /// <summary>
        /// Header value, which may contain template variables. Ignored for <see cref="HeaderRuleActionEnum.Remove"/>.
        /// Null is treated as an empty string. Default is null.
        /// </summary>
        public string? Value { get; set; } = null;

        #endregion

        #region Private-Members

        private string _Name = "x-switchboard";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public HeaderRule()
        {
        }

        /// <summary>
        /// Instantiate with values.
        /// </summary>
        /// <param name="phase">Message the rule applies to.</param>
        /// <param name="action">Operation to perform.</param>
        /// <param name="name">Header name.</param>
        /// <param name="value">Header value; may be null.</param>
        public HeaderRule(HeaderRulePhaseEnum phase, HeaderRuleActionEnum action, string name, string? value = null)
        {
            Phase = phase;
            Action = action;
            Name = name;
            Value = value;
        }

        #endregion
    }
}
