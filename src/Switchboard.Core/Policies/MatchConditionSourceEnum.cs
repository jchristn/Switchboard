namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Request attribute a route match condition inspects.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MatchConditionSourceEnum
    {
        /// <summary>
        /// A request header, by name (case-insensitive).
        /// </summary>
        [EnumMember(Value = "Header")]
        Header,
        /// <summary>
        /// A query-string parameter, by name.
        /// </summary>
        [EnumMember(Value = "Query")]
        Query,
        /// <summary>
        /// A request cookie, by name.
        /// </summary>
        [EnumMember(Value = "Cookie")]
        Cookie
    }
}
