namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The outcome class of an analytics record: an HTTP status below 400, 4xx, or 5xx; a TCP connection by its close reason.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StatusClassEnum
    {
        /// <summary>
        /// Status below 400, or a TCP connection that ended normally.
        /// </summary>
        [EnumMember(Value = "Success")]
        Success,

        /// <summary>
        /// Status 400 to 499, or a TCP connection ended by the client side or a limit.
        /// </summary>
        [EnumMember(Value = "ClientError")]
        ClientError,

        /// <summary>
        /// Status 500 and above, or a TCP connection the origin side failed.
        /// </summary>
        [EnumMember(Value = "ServerError")]
        ServerError
    }
}
