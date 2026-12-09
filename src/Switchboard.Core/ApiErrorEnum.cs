namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// API error codes.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ApiErrorEnum
    {
        /// <summary>
        /// Authentication failed.
        /// </summary>
        [EnumMember(Value = "AuthenticationFailed")]
        AuthenticationFailed,
        /// <summary>
        /// Authorization failed.
        /// </summary>
        [EnumMember(Value = "AuthorizationFailed")]
        AuthorizationFailed,
        /// <summary>
        /// Bad gateway.
        /// </summary>
        [EnumMember(Value = "BadGateway")]
        BadGateway,
        /// <summary>
        /// Bad request.
        /// </summary>
        [EnumMember(Value = "BadRequest")]
        BadRequest,
        /// <summary>
        /// Conflict.
        /// </summary>
        [EnumMember(Value = "Conflict")]
        Conflict,
        /// <summary>
        /// DeserializationError.
        /// </summary>
        [EnumMember(Value = "DeserializationError")]
        DeserializationError,
        /// <summary>
        /// The origin did not respond in time.
        /// </summary>
        [EnumMember(Value = "GatewayTimeout")]
        GatewayTimeout,
        /// <summary>
        /// The request was rejected by an access policy, such as an IP filter.
        /// </summary>
        [EnumMember(Value = "Forbidden")]
        Forbidden,
        /// <summary>
        /// Inactive.
        /// </summary>
        [EnumMember(Value = "Inactive")]
        Inactive,
        /// <summary>
        /// Internal error.
        /// </summary>
        [EnumMember(Value = "InternalError")]
        InternalError,
        /// <summary>
        /// Invalid range.
        /// </summary>
        [EnumMember(Value = "InvalidRange")]
        InvalidRange,
        /// <summary>
        /// In use.
        /// </summary>
        [EnumMember(Value = "InUse")]
        InUse,
        /// <summary>
        /// Not empty.
        /// </summary>
        [EnumMember(Value = "NotEmpty")]
        NotEmpty,
        /// <summary>
        /// Not found.
        /// </summary>
        [EnumMember(Value = "NotFound")]
        NotFound,
        /// <summary>
        /// The signed-in user must change their password before making this request.
        /// </summary>
        [EnumMember(Value = "PasswordChangeRequired")]
        PasswordChangeRequired,
        /// <summary>
        /// Slow down.
        /// </summary>
        [EnumMember(Value = "SlowDown")]
        SlowDown,
        /// <summary>
        /// The service is temporarily unavailable, for example during maintenance.
        /// </summary>
        [EnumMember(Value = "ServiceUnavailable")]
        ServiceUnavailable,
        /// <summary>
        /// The blocked header is defined in the settings file and cannot be deleted through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileBlockedHeader")]
        SettingsFileBlockedHeader,
        /// <summary>
        /// The instance runs embedded with no settings file, so settings cannot be saved through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileDisabled")]
        SettingsFileDisabled,
        /// <summary>
        /// The endpoint is defined in the settings file and cannot be updated or deleted through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileEndpoint")]
        SettingsFileEndpoint,
        /// <summary>
        /// The origin mapping belongs to an endpoint defined in the settings file and cannot be created or deleted through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileMapping")]
        SettingsFileMapping,
        /// <summary>
        /// The origin is defined in the settings file and cannot be updated or deleted through the management API (drain and undrain still work).
        /// </summary>
        [EnumMember(Value = "SettingsFileOrigin")]
        SettingsFileOrigin,
        /// <summary>
        /// The URL rewrite belongs to an endpoint defined in the settings file and cannot be created, updated, or deleted through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileRewrite")]
        SettingsFileRewrite,
        /// <summary>
        /// The route belongs to an endpoint defined in the settings file and cannot be created, updated, or deleted through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileRoute")]
        SettingsFileRoute,
        /// <summary>
        /// The TCP endpoint is defined in the settings file and cannot be updated or deleted through the management API.
        /// </summary>
        [EnumMember(Value = "SettingsFileTcpEndpoint")]
        SettingsFileTcpEndpoint,
        /// <summary>
        /// Token expired.
        /// </summary>
        [EnumMember(Value = "TokenExpired")]
        TokenExpired,
        /// <summary>
        /// Request too large.
        /// </summary>
        [EnumMember(Value = "TooLarge")]
        TooLarge,
        /// <summary>
        /// Unsupported HTTP version.
        /// </summary>
        [EnumMember(Value = "UnsupportedHttpVersion")]
        UnsupportedHttpVersion
    }
}
