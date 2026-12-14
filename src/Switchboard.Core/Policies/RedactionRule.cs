#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// One request history redaction rule (v7.4.0): which value it applies to (<see cref="Target"/>, plus
    /// <see cref="Name"/> or <see cref="NamePattern"/> for headers and query parameters) and what it does
    /// (<see cref="Action"/>). Rules run in list order when the history record is built, global rules
    /// (<c>RequestHistory.Redaction.Rules</c>) first, then the request's <see cref="HistoryPolicy.Redaction"/> rules;
    /// each rule sees the value as the rules before it left it. See <see cref="HistoryRedactor"/>. Not thread-safe for
    /// writes; treat an instance as read-only once it is in use.
    /// </summary>
    public class RedactionRule
    {
        #region Public-Members

        /// <summary>
        /// The value the rule applies to. Default is <see cref="RedactionTargetEnum.RequestHeader"/>.
        /// </summary>
        public RedactionTargetEnum Target { get; set; } = RedactionTargetEnum.RequestHeader;

        /// <summary>
        /// Header or query parameter name, compared case-insensitively. Used only for
        /// <see cref="RedactionTargetEnum.RequestHeader"/>, <see cref="RedactionTargetEnum.ResponseHeader"/>, and
        /// <see cref="RedactionTargetEnum.QueryParameter"/>, which need this or <see cref="NamePattern"/> (a name matches
        /// when either matches). Trimmed; empty is null. Default is null.
        /// </summary>
        public string? Name
        {
            get => _Name;
            set => _Name = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Regular expression matched case-insensitively against header or query parameter names (unanchored: use
        /// <c>^...$</c> for a whole-name match). Evaluated with <c>RegexOptions.NonBacktracking</c> and a match timeout.
        /// Empty is null. Default is null.
        /// </summary>
        public string? NamePattern
        {
            get => _NamePattern;
            set => _NamePattern = String.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// What the rule does to a matched value. Default is <see cref="RedactionActionEnum.Delete"/>.
        /// </summary>
        public RedactionActionEnum Action { get; set; } = RedactionActionEnum.Delete;

        /// <summary>
        /// For <see cref="RedactionActionEnum.Replace"/>: regular expression matched against the value (case-sensitive
        /// unless the pattern says otherwise, for example <c>(?i)</c>); every match is replaced with
        /// <see cref="Replacement"/>. Null replaces the whole value. Evaluated with <c>RegexOptions.NonBacktracking</c>
        /// and a match timeout; a value that times out is replaced whole with <c>[redacted]</c>. Empty is null.
        /// Default is null.
        /// </summary>
        public string? Pattern
        {
            get => _Pattern;
            set => _Pattern = String.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// For <see cref="RedactionActionEnum.Replace"/>: the replacement text. With a <see cref="Pattern"/>,
        /// substitutions such as <c>$1</c> are honored. Null is <c>[redacted]</c>. Default is null.
        /// </summary>
        public string? Replacement { get; set; } = null;

        /// <summary>
        /// For <see cref="RedactionActionEnum.Mask"/>: prefix length kept of an IPv4 address (an IPv4-mapped IPv6
        /// address counts as IPv4). Default is 24. Minimum is 0. Maximum is 32. Values are clamped.
        /// </summary>
        public int IPv4PrefixLength
        {
            get => _IPv4PrefixLength;
            set => _IPv4PrefixLength = Math.Clamp(value, 0, 32);
        }

        /// <summary>
        /// For <see cref="RedactionActionEnum.Mask"/>: prefix length kept of an IPv6 address. Default is 64. Minimum is
        /// 0. Maximum is 128. Values are clamped.
        /// </summary>
        public int IPv6PrefixLength
        {
            get => _IPv6PrefixLength;
            set => _IPv6PrefixLength = Math.Clamp(value, 0, 128);
        }

        #endregion

        #region Private-Members

        private string? _Name = null;
        private string? _NamePattern = null;
        private string? _Pattern = null;
        private int _IPv4PrefixLength = 24;
        private int _IPv6PrefixLength = 64;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults (delete a request header; set a name before use).
        /// </summary>
        public RedactionRule()
        {
        }

        #endregion
    }
}
