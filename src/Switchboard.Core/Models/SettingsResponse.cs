namespace Switchboard.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    using Switchboard.Core;

    /// <summary>
    /// The settings payload returned by the management API: the full <see cref="SwitchboardSettings"/>
    /// tree (with secrets masked) plus metadata describing which fields require a restart and which
    /// apply at runtime. The metadata arrays are serialized in camelCase and after the configuration
    /// sections, matching the documented response shape. The management API leaves the unbounded
    /// <see cref="SwitchboardSettings.Endpoints"/>, <see cref="SwitchboardSettings.Origins"/>, and
    /// <see cref="SwitchboardSettings.BlockedHeaders"/> lists out of the serialized response; they are read
    /// page by page from the /endpoints, /origins, and /headers collections instead.
    /// </summary>
    public sealed class SettingsResponse : SwitchboardSettings
    {
        #region Public-Members

        /// <summary>
        /// Dotted setting paths that only take effect after a restart.
        /// </summary>
        [JsonPropertyName("restartRequiredSettings")]
        [JsonPropertyOrder(1000)]
        public string[] RestartRequiredSettings { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Dotted setting paths that apply immediately at runtime.
        /// </summary>
        [JsonPropertyName("runtimeEditableSettings")]
        [JsonPropertyOrder(1001)]
        public string[] RuntimeEditableSettings { get; set; } = Array.Empty<string>();

        /// <summary>
        /// The listener renames a <c>PUT /settings</c> applied (its <c>ListenerRenames</c>), each with the endpoints and
        /// TCP endpoints whose stored reference was updated. Null (and omitted) otherwise.
        /// </summary>
        [JsonPropertyName("listenerRenames")]
        [JsonPropertyOrder(1002)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<ListenerRenameResult> ListenerRenames { get; set; } = null;

        #endregion
    }
}
