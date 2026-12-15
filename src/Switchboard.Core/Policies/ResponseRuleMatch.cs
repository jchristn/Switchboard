#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What an origin response must look like for a response rule (<see cref="ResponseRule"/>) to apply (7.4.0): its status
    /// is in <see cref="StatusCodes"/> and, when <see cref="Header"/> is set, that response header passes
    /// <see cref="Operator"/> and <see cref="Value"/>.
    /// </summary>
    public class ResponseRuleMatch
    {
        #region Public-Members

        /// <summary>
        /// Status codes and inclusive ranges, for example <c>404</c> or <c>500-599,404</c> (100 through 599). Required.
        /// Default is <c>404</c>.
        /// </summary>
        public string StatusCodes
        {
            get => _StatusCodes;
            set => _StatusCodes = value?.Trim() ?? "";
        }

        /// <summary>
        /// Name of a response header the origin's response must also match. Null (the default) checks no header.
        /// </summary>
        public string? Header
        {
            get => _Header;
            set => _Header = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// How the header is compared: <c>Present</c> (the default), <c>Absent</c>, <c>Equals</c>, <c>NotEquals</c>,
        /// <c>Prefix</c>, <c>Suffix</c>, <c>Contains</c>, or <c>Regex</c> (a pattern the non-backtracking engine accepts).
        /// <c>In</c> and <c>Cidr</c> are rejected by validation. Ignored when <see cref="Header"/> is null.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public MatchConditionOperatorEnum Operator { get; set; } = MatchConditionOperatorEnum.Present;

        /// <summary>
        /// The value <see cref="Operator"/> compares with; required except for <c>Present</c> and <c>Absent</c>. Default
        /// is null.
        /// </summary>
        public string? Value { get; set; } = null;

        /// <summary>
        /// True (the default) to compare the header value case-insensitively.
        /// </summary>
        public bool IgnoreCase { get; set; } = true;

        #endregion

        #region Private-Members

        private string _StatusCodes = "404";
        private string? _Header = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ResponseRuleMatch()
        {
        }

        #endregion
    }
}
