#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A response rule (7.4.0, endpoint <c>ResponseRules</c>): when the final response of an origin (after retries and
    /// failover, and after stale-if-error had its chance) matches <see cref="Match"/>, Switchboard answers with
    /// <see cref="Action"/> instead of relaying it. Rules are evaluated in order once the origin's response headers
    /// arrive, before any body byte goes to the client; the first match wins. The origin's body is not relayed (the
    /// origin connection is closed when it is not read to its end). An intercepted response is never stored in the
    /// response cache, and the origin's status still counts for passive health and ejection. gRPC and WebSocket requests
    /// are never intercepted.
    /// </summary>
    public class ResponseRule
    {
        #region Public-Members

        /// <summary>
        /// Name, used in logs, telemetry (<c>rule</c> label), and the request history tag <c>sb.response_rule</c>. Null
        /// (the default) uses the rule's position, <c>#1</c> for the first. At most 64 characters of letters, digits,
        /// <c>_</c>, <c>.</c>, and <c>-</c>.
        /// </summary>
        public string? Name
        {
            get => _Name;
            set => _Name = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// What the origin's response must look like. Null sets the default (status 404, no header). Never null.
        /// </summary>
        public ResponseRuleMatch Match
        {
            get => _Match;
            set => _Match = value ?? new ResponseRuleMatch();
        }

        /// <summary>
        /// What to answer with. Default is <see cref="ResponseRuleActionEnum.Respond"/>. The matching settings object
        /// (<see cref="Respond"/>, <see cref="Redirect"/>, <see cref="Template"/>, or <see cref="Forward"/>) is required by
        /// validation, except <see cref="Template"/>, whose default keeps the origin's status.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ResponseRuleActionEnum Action { get; set; } = ResponseRuleActionEnum.Respond;

        /// <summary>
        /// Settings of the <see cref="ResponseRuleActionEnum.Respond"/> action; <c>{status}</c> in its templates is the
        /// origin's status. Default is null.
        /// </summary>
        public StaticResponse? Respond { get; set; } = null;

        /// <summary>
        /// Settings of the <see cref="ResponseRuleActionEnum.Redirect"/> action. Default is null.
        /// </summary>
        public RedirectResponse? Redirect { get; set; } = null;

        /// <summary>
        /// Settings of the <see cref="ResponseRuleActionEnum.Template"/> action. Null (the default) keeps the origin's
        /// status.
        /// </summary>
        public ResponseRuleTemplate? Template { get; set; } = null;

        /// <summary>
        /// Settings of the <see cref="ResponseRuleActionEnum.Forward"/> action. Default is null.
        /// </summary>
        public ResponseRuleForward? Forward { get; set; } = null;

        #endregion

        #region Private-Members

        private string? _Name = null;
        private ResponseRuleMatch _Match = new ResponseRuleMatch();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ResponseRule()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The rule's label: its <see cref="Name"/>, else <c>#</c> and its one-based position.
        /// </summary>
        /// <param name="index">Zero-based position of the rule in the endpoint's list.</param>
        /// <returns>Label; never null.</returns>
        public string LabelAt(int index)
        {
            return Name ?? ("#" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        #endregion
    }
}
