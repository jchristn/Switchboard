namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Status code for requests the legacy <see cref="SwitchboardCallbacks.AuthenticateAndAuthorize"/> callback denies
    /// (<see cref="SwitchboardCallbacks.LegacyDenialStatus"/>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LegacyDenialStatusEnum
    {
        /// <summary>
        /// Every denial is 401 <c>AuthenticationFailed</c>, and a result whose authentication or authorization
        /// succeeded is allowed (the 7.0 behavior). The default.
        /// </summary>
        [EnumMember(Value = "AlwaysUnauthorized")]
        AlwaysUnauthorized,

        /// <summary>
        /// A result whose authentication succeeded and whose authorization was denied is answered with 403
        /// <c>Forbidden</c> instead of being allowed; every other denial stays 401.
        /// </summary>
        [EnumMember(Value = "DistinguishForbidden")]
        DistinguishForbidden
    }
}
