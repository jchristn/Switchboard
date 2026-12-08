namespace Switchboard.Core.Models
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Where a resource reported by the management API is defined on this instance.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ConfigurationSourceEnum
    {
        /// <summary>
        /// Defined in the database only (created through the management API or the dashboard, or by another instance
        /// sharing the database). Changes through the management API take effect without a restart.
        /// </summary>
        [EnumMember(Value = "Database")]
        Database,

        /// <summary>
        /// Defined in this instance's settings file. The settings file stays the source of truth: the database copy is
        /// kept in sync at startup, and the management API refuses to update or delete it.
        /// </summary>
        [EnumMember(Value = "SettingsFile")]
        SettingsFile
    }
}
