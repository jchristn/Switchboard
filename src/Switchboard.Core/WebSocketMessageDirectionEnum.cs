namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Which way an intercepted WebSocket message travels.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum WebSocketMessageDirectionEnum
    {
        /// <summary>
        /// From the client to the origin.
        /// </summary>
        [EnumMember(Value = "ClientToOrigin")]
        ClientToOrigin,

        /// <summary>
        /// From the origin to the client.
        /// </summary>
        [EnumMember(Value = "OriginToClient")]
        OriginToClient
    }
}
