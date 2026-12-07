namespace Switchboard.Core.Security
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// How a management API caller authenticated.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ManagementAuthMethodEnum
    {
        /// <summary>
        /// Authentication is disabled (<c>Management.RequireAuthentication</c> is false).
        /// </summary>
        None,
        /// <summary>
        /// The static admin token (<c>Management.AdminToken</c>).
        /// </summary>
        AdminToken,
        /// <summary>
        /// A credential's bearer token.
        /// </summary>
        Credential,
        /// <summary>
        /// A sign-in session token from <c>POST /login</c>.
        /// </summary>
        Session
    }
}
