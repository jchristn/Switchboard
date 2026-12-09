namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a <see cref="WebSocketVerdict"/> does with an intercepted message.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum WebSocketVerdictKindEnum
    {
        /// <summary>
        /// Send the message on unchanged.
        /// </summary>
        [EnumMember(Value = "Forward")]
        Forward,

        /// <summary>
        /// Send the verdict's payload on in place of the message.
        /// </summary>
        [EnumMember(Value = "Replace")]
        Replace,

        /// <summary>
        /// Discard the message.
        /// </summary>
        [EnumMember(Value = "Drop")]
        Drop,

        /// <summary>
        /// Discard the message and send the verdict's payload back to the side it came from.
        /// </summary>
        [EnumMember(Value = "Reply")]
        Reply,

        /// <summary>
        /// Close the connection on both sides with the verdict's code and reason.
        /// </summary>
        [EnumMember(Value = "Close")]
        Close
    }
}
