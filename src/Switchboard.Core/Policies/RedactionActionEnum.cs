namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a <see cref="RedactionRule"/> does to a matched value (v7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RedactionActionEnum
    {
        /// <summary>
        /// Remove the value: a header or query parameter is dropped, the client address and bodies are stored as null.
        /// Not allowed for <see cref="RedactionTargetEnum.Path"/>.
        /// </summary>
        [EnumMember(Value = "Delete")]
        Delete,
        /// <summary>
        /// Replace the value with a keyed hash: <c>hmac:</c> followed by the first 16 hexadecimal characters of the
        /// HMAC-SHA256 of the value. Equal values give equal hashes, so records can still be grouped, but the value
        /// cannot be read back.
        /// </summary>
        [EnumMember(Value = "Hash")]
        Hash,
        /// <summary>
        /// Truncate IP addresses to a prefix (<see cref="RedactionRule.IPv4PrefixLength"/>,
        /// <see cref="RedactionRule.IPv6PrefixLength"/>), written as a CIDR range such as <c>203.0.113.0/24</c>. A
        /// header or query value can hold a comma-separated list (for example <c>X-Forwarded-For</c>); an entry that is
        /// not an address becomes <c>[redacted]</c>. Allowed for headers, query parameters, and the client address.
        /// </summary>
        [EnumMember(Value = "Mask")]
        Mask,
        /// <summary>
        /// Replace each match of <see cref="RedactionRule.Pattern"/> with <see cref="RedactionRule.Replacement"/>, or the
        /// whole value when no pattern is set.
        /// </summary>
        [EnumMember(Value = "Replace")]
        Replace
    }
}
