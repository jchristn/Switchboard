namespace Switchboard.Core.Models
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The kind of a configured listener, as reported by the listener API.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ListenerTypeEnum
    {
        /// <summary>
        /// An HTTP listener (<c>Listeners.Http</c>): one web server for gateway traffic.
        /// </summary>
        [EnumMember(Value = "Http")]
        Http,

        /// <summary>
        /// A TCP listener (<c>Listeners.Tcp</c>): raw TCP relayed by a TCP endpoint.
        /// </summary>
        [EnumMember(Value = "Tcp")]
        Tcp
    }
}
