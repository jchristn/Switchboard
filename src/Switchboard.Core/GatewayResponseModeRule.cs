#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;

    /// <summary>
    /// One rule of a <see cref="GatewayResponseModeEnum.ByContentType"/> decision (plan item SB-2, 7.2.0): responses whose
    /// media type matches <see cref="ContentType"/> go through <see cref="Mode"/>. Rules are tried in order and the first
    /// match wins (<see cref="GatewayDecision.ResponseModeRules"/>, the endpoint's <c>Hooks.ResponseModeRules</c>, or
    /// <see cref="Defaults"/>). Serializes to and from JSON. Not thread-safe; treat a list as read-only once it is in use.
    /// </summary>
    public class GatewayResponseModeRule
    {
        #region Public-Members

        /// <summary>
        /// Most rules in one list (<see cref="GatewayDecision.ResponseModeRules"/> or <c>Hooks.ResponseModeRules</c>).
        /// </summary>
        public const int MaxRules = 32;

        /// <summary>
        /// Media type to match, without parameters: an exact type (<c>application/json</c>), a type wildcard
        /// (<c>text/*</c>), or <c>*/*</c>. Compared case-insensitively against the origin's media type with parameters
        /// removed. A response without <c>Content-Type</c> matches only <c>*/*</c>. Default <c>*/*</c>.
        /// </summary>
        public string ContentType { get; set; } = "*/*";

        /// <summary>
        /// Mode for a matching response: <see cref="GatewayResponseModeEnum.HeadersOnly"/>,
        /// <see cref="GatewayResponseModeEnum.Buffered"/>, <see cref="GatewayResponseModeEnum.EventStream"/>, or
        /// <see cref="GatewayResponseModeEnum.Stream"/>. <see cref="GatewayResponseModeEnum.None"/> and
        /// <see cref="GatewayResponseModeEnum.ByContentType"/> are invalid. Default <see cref="GatewayResponseModeEnum.Buffered"/>.
        /// </summary>
        public GatewayResponseModeEnum Mode { get; set; } = GatewayResponseModeEnum.Buffered;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a rule that sends every response (<c>*/*</c>) through <see cref="GatewayResponseModeEnum.Buffered"/>.
        /// </summary>
        public GatewayResponseModeRule()
        {
        }

        /// <summary>
        /// Instantiate a rule.
        /// </summary>
        /// <param name="contentType">Media type to match; see <see cref="ContentType"/>.</param>
        /// <param name="mode">Mode for a matching response; see <see cref="Mode"/>.</param>
        public GatewayResponseModeRule(string contentType, GatewayResponseModeEnum mode)
        {
            ContentType = contentType;
            Mode = mode;
        }

        /// <summary>
        /// A new list: <c>text/event-stream</c> to <see cref="GatewayResponseModeEnum.EventStream"/>,
        /// <c>application/x-ndjson</c> to <see cref="GatewayResponseModeEnum.Stream"/>, <c>*/*</c> to
        /// <see cref="GatewayResponseModeEnum.Buffered"/>. A decision that relies on it needs the response, event, and
        /// chunk transforms.
        /// </summary>
        /// <returns>A new list the caller owns.</returns>
        public static List<GatewayResponseModeRule> Defaults()
        {
            return new List<GatewayResponseModeRule>
            {
                new GatewayResponseModeRule("text/event-stream", GatewayResponseModeEnum.EventStream),
                new GatewayResponseModeRule("application/x-ndjson", GatewayResponseModeEnum.Stream),
                new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.Buffered)
            };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True when this rule matches a <c>Content-Type</c> value (parameters are ignored).
        /// </summary>
        /// <param name="contentType">The response's <c>Content-Type</c>; null or empty when it has none.</param>
        /// <returns>True on a match.</returns>
        public bool Matches(string? contentType)
        {
            string pattern = (ContentType ?? "").Trim();
            if (pattern == "*/*") return true;
            string? media = MediaTypeOf(contentType);
            if (media == null) return false;
            if (pattern.EndsWith("/*", StringComparison.Ordinal))
            {
                string type = pattern.Substring(0, pattern.Length - 1);
                return media.StartsWith(type, StringComparison.OrdinalIgnoreCase);
            }
            return String.Equals(pattern, media, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The first rule of a list that matches a <c>Content-Type</c> value.
        /// </summary>
        /// <param name="rules">Rules, in order; null matches nothing.</param>
        /// <param name="contentType">The response's <c>Content-Type</c>; null when it has none.</param>
        /// <returns>The rule, or null when none matches.</returns>
        public static GatewayResponseModeRule? FirstMatch(IEnumerable<GatewayResponseModeRule>? rules, string? contentType)
        {
            if (rules == null) return null;
            foreach (GatewayResponseModeRule rule in rules)
            {
                if (rule != null && rule.Matches(contentType)) return rule;
            }
            return null;
        }

        /// <summary>
        /// Check a list of rules: at most <see cref="MaxRules"/>, no null entry, a well-formed <see cref="ContentType"/>
        /// (<c>type/subtype</c>, <c>type/*</c>, or <c>*/*</c>, without parameters), and a <see cref="Mode"/> other than
        /// <see cref="GatewayResponseModeEnum.None"/> and <see cref="GatewayResponseModeEnum.ByContentType"/>.
        /// </summary>
        /// <param name="rules">Rules; null is valid (no rules).</param>
        /// <param name="field">Field name used in the messages, for example <c>ResponseModeRules</c>.</param>
        /// <returns>Problems; empty when valid. Never null.</returns>
        public static List<string> Validate(IList<GatewayResponseModeRule>? rules, string field)
        {
            List<string> problems = new List<string>();
            if (rules == null) return problems;
            if (rules.Count > MaxRules) problems.Add(field + " has " + rules.Count + " rules; the maximum is " + MaxRules + ".");
            for (int i = 0; i < rules.Count; i++)
            {
                GatewayResponseModeRule rule = rules[i];
                string label = field + " rule " + (i + 1);
                if (rule == null)
                {
                    problems.Add(label + " is null.");
                    continue;
                }
                if (!IsValidPattern(rule.ContentType))
                    problems.Add(label + " has a ContentType that is not type/subtype, type/*, or */* without parameters.");
                if (!Enum.IsDefined(typeof(GatewayResponseModeEnum), rule.Mode)
                    || rule.Mode == GatewayResponseModeEnum.None
                    || rule.Mode == GatewayResponseModeEnum.ByContentType)
                    problems.Add(label + " has Mode " + rule.Mode + "; use HeadersOnly, Buffered, EventStream, or Stream.");
            }
            return problems;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The media type of a <c>Content-Type</c> value: parameters removed, trimmed. Null when there is none.
        /// </summary>
        internal static string? MediaTypeOf(string? contentType)
        {
            if (String.IsNullOrWhiteSpace(contentType)) return null;
            int semicolon = contentType.IndexOf(';');
            string media = (semicolon >= 0 ? contentType.Substring(0, semicolon) : contentType).Trim();
            return media.Length == 0 ? null : media;
        }

        #endregion

        #region Private-Methods

        private static bool IsValidPattern(string? pattern)
        {
            if (pattern == null) return false;
            string p = pattern.Trim();
            if (p == "*/*") return true;
            int slash = p.IndexOf('/');
            if (slash <= 0 || slash != p.LastIndexOf('/') || slash == p.Length - 1) return false;
            string type = p.Substring(0, slash);
            string sub = p.Substring(slash + 1);
            if (!PolicyValidator.IsToken(type) || type.Contains('*')) return false;
            if (sub == "*") return true;
            return PolicyValidator.IsToken(sub) && !sub.Contains('*');
        }

        #endregion
    }
}
