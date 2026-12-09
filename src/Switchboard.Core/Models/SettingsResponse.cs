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

        /// <summary>
        /// The shared state store this instance uses when the host application supplies it
        /// (<see cref="SwitchboardHostOptions.SharedStateStore"/>, 7.2.0), as <c>host:&lt;Name&gt;</c>; <c>SharedState.Store</c>
        /// and its settings are then ignored. Null (and omitted) when the store is built from the settings.
        /// </summary>
        [JsonPropertyName("sharedStateStoreInUse")]
        [JsonPropertyOrder(1003)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SharedStateStoreInUse { get; set; } = null;

        /// <summary>
        /// The store learned affinity uses on this instance when the host application supplies it
        /// (<see cref="SwitchboardHostOptions.LearnedAffinityStore"/> or <see cref="SwitchboardHostOptions.SharedStateStore"/>,
        /// 7.2.0), as <c>host:&lt;Name&gt;</c>. Null (and omitted) when learned affinity uses the store built from the
        /// settings.
        /// </summary>
        [JsonPropertyName("learnedAffinityStoreInUse")]
        [JsonPropertyOrder(1004)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string LearnedAffinityStoreInUse { get; set; } = null;

        /// <summary>
        /// A note on restart-required settings that do not apply to this instance (7.2.0): with a host-supplied store,
        /// changes to <c>SharedState</c> are accepted and stored but take effect only on an instance without a host store.
        /// Null (and omitted) otherwise.
        /// </summary>
        [JsonPropertyName("restartRequiredNote")]
        [JsonPropertyOrder(1005)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RestartRequiredNote { get; set; } = null;

        #endregion
    }
}
