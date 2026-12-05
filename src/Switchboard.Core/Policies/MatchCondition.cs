#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// A condition an endpoint's routes require in addition to the path and method, evaluated against a
    /// request header, query parameter, or cookie. All of an endpoint's conditions must hold for its routes
    /// to match. When several endpoints match the same request, endpoints with conditions are considered
    /// before endpoints without them (within the same host tier).
    /// </summary>
    public class MatchCondition
    {
        #region Public-Members

        /// <summary>
        /// Request attribute to inspect. Default is <see cref="MatchConditionSourceEnum.Header"/>.
        /// </summary>
        public MatchConditionSourceEnum Source { get; set; } = MatchConditionSourceEnum.Header;

        /// <summary>
        /// Attribute name. Required; must not be null or whitespace.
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
        /// Comparison to perform. Default is <see cref="MatchConditionOperatorEnum.Equals"/>.
        /// </summary>
        public MatchConditionOperatorEnum Operator { get; set; } = MatchConditionOperatorEnum.Equals;

        /// <summary>
        /// Comparison value. Ignored for Present and Absent. For Regex, a .NET regular expression evaluated
        /// with a 100 ms timeout (a timeout counts as no match). For In, a comma-separated list. Default is null.
        /// </summary>
        public string? Value { get; set; } = null;

        /// <summary>
        /// True to compare case-insensitively (Equals, NotEquals, Prefix, Suffix, Contains, In, Regex).
        /// Default is false.
        /// </summary>
        public bool IgnoreCase { get; set; } = false;

        #endregion

        #region Private-Members

        private string _Name = "x-switchboard";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MatchCondition()
        {
        }

        /// <summary>
        /// Instantiate with values.
        /// </summary>
        /// <param name="source">Attribute to inspect.</param>
        /// <param name="name">Attribute name.</param>
        /// <param name="op">Comparison operator.</param>
        /// <param name="value">Comparison value; may be null.</param>
        public MatchCondition(MatchConditionSourceEnum source, string name, MatchConditionOperatorEnum op, string? value = null)
        {
            Source = source;
            Name = name;
            Operator = op;
            Value = value;
        }

        #endregion
    }
}
