namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a matching response rule (<see cref="ResponseRule"/>) does with the origin's response (7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ResponseRuleActionEnum
    {
        /// <summary>
        /// Answer with the rule's <c>Respond</c> settings (status, headers, and a templated body).
        /// </summary>
        [EnumMember(Value = "Respond")]
        Respond,
        /// <summary>
        /// Answer with a redirect built from the rule's <c>Redirect</c> settings.
        /// </summary>
        [EnumMember(Value = "Redirect")]
        Redirect,
        /// <summary>
        /// Answer as Switchboard answers its own errors: the body comes from the global <c>ErrorResponses</c> template for
        /// the status (the rule's <c>Template.StatusCode</c>, or the origin's status), else the standard JSON error body.
        /// </summary>
        [EnumMember(Value = "Template")]
        Template,
        /// <summary>
        /// Send the request once more, to the origin named by the rule's <c>Forward.Origin</c>, and relay that origin's
        /// response instead. Response rules are not applied to the forwarded response, so a forward never loops.
        /// </summary>
        [EnumMember(Value = "Forward")]
        Forward
    }
}
