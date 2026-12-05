namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Operation a header rule performs.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum HeaderRuleActionEnum
    {
        /// <summary>
        /// Add the header, keeping any existing value with the same name (the value is appended as an additional value).
        /// </summary>
        [EnumMember(Value = "Add")]
        Add,
        /// <summary>
        /// Set the header, replacing any existing value with the same name.
        /// </summary>
        [EnumMember(Value = "Set")]
        Set,
        /// <summary>
        /// Remove the header, if present. The rule value is ignored.
        /// </summary>
        [EnumMember(Value = "Remove")]
        Remove
    }
}
