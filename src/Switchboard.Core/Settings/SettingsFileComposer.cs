#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using Switchboard.Core.Models;

    /// <summary>
    /// Builds the settings file a settings save writes (<c>PUT /settings</c>). The save owns every section except the
    /// resources the file defines for itself: <c>Origins</c>, <c>Endpoints</c>, <c>TcpEndpoints</c>, and
    /// <c>BlockedHeaders</c> are written back exactly as the file on disk has them (absent when the file has none), never
    /// from the live settings, whose lists also hold the resources created through the API. A listener rename saved
    /// with the settings changes the references inside the file's own endpoints (<c>Listeners</c>) and TCP endpoints
    /// (<c>Listener</c>) in the same write.
    /// </summary>
    /// <remarks>Stateless; thread safe.</remarks>
    public static class SettingsFileComposer
    {
        #region Public-Members

        /// <summary>
        /// The sections the settings file owns: a settings save writes them back as the file has them.
        /// </summary>
        public static IReadOnlyList<string> FileOwnedSections { get; } = new List<string>
        {
            nameof(SwitchboardSettings.Origins),
            nameof(SwitchboardSettings.Endpoints),
            nameof(SwitchboardSettings.TcpEndpoints),
            nameof(SwitchboardSettings.BlockedHeaders)
        };

        #endregion

        #region Private-Members

        private static readonly JsonSerializerOptions _WriteOptions = new JsonSerializerOptions { WriteIndented = true };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compose the settings file to write.
        /// </summary>
        /// <param name="settingsJson">The live settings serialized as JSON (a JSON object).</param>
        /// <param name="fileJson">The settings file as it is on disk (a JSON object).</param>
        /// <param name="renames">Listener renames saved with the settings, applied in order to the file's own endpoints
        /// and TCP endpoints; null or empty for none.</param>
        /// <returns>The JSON to write, indented.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument other than <paramref name="renames"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when either document is not valid JSON or not a JSON object.</exception>
        public static string Compose(string settingsJson, string fileJson, IReadOnlyList<ListenerRename>? renames)
        {
            ArgumentNullException.ThrowIfNull(settingsJson);
            ArgumentNullException.ThrowIfNull(fileJson);

            JsonObject written = ParseObject(settingsJson, "settings");
            JsonObject file = ParseObject(fileJson, "settings file");

            foreach (string section in FileOwnedSections)
            {
                string? writtenName = FindProperty(written, section);
                string? fileName = FindProperty(file, section);
                JsonNode? fileValue = fileName != null ? file[fileName] : null;

                if (fileName == null)
                {
                    if (writtenName != null) written.Remove(writtenName);
                    continue;
                }

                JsonNode? copy = fileValue?.DeepClone();
                if (writtenName != null) written[writtenName] = copy;
                else written[section] = copy;
            }

            if (renames != null)
            {
                foreach (ListenerRename rename in renames)
                {
                    if (rename == null || String.IsNullOrEmpty(rename.From) || String.IsNullOrEmpty(rename.To)) continue;
                    RenameInEndpoints(written, rename.From, rename.To);
                    RenameInTcpEndpoints(written, rename.From, rename.To);
                }
            }

            return written.ToJsonString(_WriteOptions);
        }

        #endregion

        #region Private-Methods

        private static JsonObject ParseObject(string json, string what)
        {
            JsonObject? obj = JsonNode.Parse(json) as JsonObject;
            if (obj == null) throw new JsonException("The " + what + " is not a JSON object.");
            return obj;
        }

        // The settings file is read without regard to the case of property names, so a section may be spelled any way.
        private static string? FindProperty(JsonObject obj, string name)
        {
            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                if (String.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)) return property.Key;
            }
            return null;
        }

        private static IEnumerable<JsonObject> Items(JsonObject root, string section)
        {
            string? name = FindProperty(root, section);
            if (name == null || root[name] is not JsonArray array) yield break;
            foreach (JsonNode? item in array)
            {
                if (item is JsonObject obj) yield return obj;
            }
        }

        // Same rule as the stored rename: the first of From or To (compared without regard to case) becomes To, and any
        // later one is dropped, so the list never names a listener twice.
        private static void RenameInEndpoints(JsonObject root, string from, string to)
        {
            foreach (JsonObject endpoint in Items(root, nameof(SwitchboardSettings.Endpoints)))
            {
                string? name = FindProperty(endpoint, nameof(ApiEndpoint.Listeners));
                if (name == null || endpoint[name] is not JsonArray listeners) continue;

                bool names = false;
                foreach (JsonNode? id in listeners)
                {
                    if (IsString(id, from)) names = true;
                }
                if (!names) continue;

                JsonArray renamed = new JsonArray();
                bool placed = false;
                foreach (JsonNode? id in listeners)
                {
                    if (IsString(id, from) || IsString(id, to))
                    {
                        if (!placed) renamed.Add(JsonValue.Create(to));
                        placed = true;
                        continue;
                    }
                    renamed.Add(id?.DeepClone());
                }
                endpoint[name] = renamed;
            }
        }

        private static void RenameInTcpEndpoints(JsonObject root, string from, string to)
        {
            foreach (JsonObject endpoint in Items(root, nameof(SwitchboardSettings.TcpEndpoints)))
            {
                string? name = FindProperty(endpoint, nameof(TcpEndpoint.Listener));
                if (name != null && IsString(endpoint[name], from)) endpoint[name] = JsonValue.Create(to);
            }
        }

        private static bool IsString(JsonNode? node, string value)
        {
            return node is JsonValue v
                && v.TryGetValue(out string? s)
                && String.Equals(s, value, StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}
