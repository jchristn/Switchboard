namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How an IP filter list is interpreted.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum IpFilterModeEnum
    {
        /// <summary>
        /// Only clients whose address matches one of the listed CIDR ranges are permitted.
        /// </summary>
        [EnumMember(Value = "Allow")]
        Allow,
        /// <summary>
        /// Clients whose address matches one of the listed CIDR ranges are rejected; all others are permitted.
        /// </summary>
        [EnumMember(Value = "Deny")]
        Deny
    }
}
