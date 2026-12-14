namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Comparison a route match condition performs.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MatchConditionOperatorEnum
    {
        /// <summary>
        /// The value equals the condition value.
        /// </summary>
        [EnumMember(Value = "Equals")]
        Equals,
        /// <summary>
        /// The value is absent or does not equal the condition value.
        /// </summary>
        [EnumMember(Value = "NotEquals")]
        NotEquals,
        /// <summary>
        /// The attribute is present (any value, including empty).
        /// </summary>
        [EnumMember(Value = "Present")]
        Present,
        /// <summary>
        /// The attribute is not present.
        /// </summary>
        [EnumMember(Value = "Absent")]
        Absent,
        /// <summary>
        /// The value starts with the condition value.
        /// </summary>
        [EnumMember(Value = "Prefix")]
        Prefix,
        /// <summary>
        /// The value ends with the condition value.
        /// </summary>
        [EnumMember(Value = "Suffix")]
        Suffix,
        /// <summary>
        /// The value contains the condition value.
        /// </summary>
        [EnumMember(Value = "Contains")]
        Contains,
        /// <summary>
        /// The value matches the regular expression in the condition value.
        /// </summary>
        [EnumMember(Value = "Regex")]
        Regex,
        /// <summary>
        /// The value equals one of the comma-separated entries in the condition value.
        /// </summary>
        [EnumMember(Value = "In")]
        In,
        /// <summary>
        /// The value is an IP address inside one of the comma-separated addresses or CIDR ranges in the condition value
        /// (7.4.0), typically with <see cref="MatchConditionSourceEnum.ClientIp"/>. A value that is not an IP address
        /// does not match.
        /// </summary>
        [EnumMember(Value = "Cidr")]
        Cidr
    }
}
