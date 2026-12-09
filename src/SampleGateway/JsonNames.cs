namespace SampleGateway
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// JSON helpers for the sample's name mapping. Thread safe (no state).
    /// </summary>
    public static class JsonNames
    {
        #region Public-Methods

        /// <summary>
        /// Parse JSON text, returning null instead of throwing when it is not JSON.
        /// </summary>
        /// <param name="text">Text; null or empty gives null.</param>
        /// <returns>The parsed node, or null.</returns>
        public static JsonNode? TryParse(string? text)
        {
            if (String.IsNullOrEmpty(text)) return null;

            try
            {
                return JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Replace every string value in a JSON tree for which <paramref name="rename"/> returns a new value. Property
        /// names are left alone.
        /// </summary>
        /// <param name="node">Root of the tree; null does nothing.</param>
        /// <param name="rename">Returns the replacement for a value, or null to keep it.</param>
        /// <returns>The number of values replaced.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rename"/> is null.</exception>
        public static int RenameValues(JsonNode? node, Func<string, string?> rename)
        {
            ArgumentNullException.ThrowIfNull(rename);

            if (node is JsonObject obj)
            {
                int count = 0;
                foreach (KeyValuePair<string, JsonNode?> property in obj.ToList())
                {
                    if (TryRename(property.Value, rename, out string? replacement)) { obj[property.Key] = replacement; count++; }
                    else count += RenameValues(property.Value, rename);
                }
                return count;
            }

            if (node is JsonArray array)
            {
                int count = 0;
                for (int i = 0; i < array.Count; i++)
                {
                    if (TryRename(array[i], rename, out string? replacement)) { array[i] = replacement; count++; }
                    else count += RenameValues(array[i], rename);
                }
                return count;
            }

            return 0;
        }

        /// <summary>
        /// Rename one property of a JSON object and map its string value.
        /// </summary>
        /// <param name="obj">The object; null does nothing.</param>
        /// <param name="from">Property name to look for.</param>
        /// <param name="to">Property name to write.</param>
        /// <param name="map">Maps the value; returns null when the value has no mapping.</param>
        /// <returns>True when the property was present with a string value that mapped; false otherwise (nothing changed).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="from"/>, <paramref name="to"/>, or <paramref name="map"/> is null.</exception>
        public static bool RenameProperty(JsonObject? obj, string from, string to, Func<string, string?> map)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            ArgumentNullException.ThrowIfNull(map);

            if (obj == null || !obj.TryGetPropertyValue(from, out JsonNode? value)) return false;
            if (value is not JsonValue scalar || !scalar.TryGetValue(out string? text) || text == null) return false;

            string? mapped = map(text);
            if (mapped == null) return false;

            if (from != to) obj.Remove(from);
            obj[to] = mapped;
            return true;
        }

        #endregion

        #region Private-Methods

        private static bool TryRename(JsonNode? node, Func<string, string?> rename, out string? replacement)
        {
            replacement = null;
            if (node is not JsonValue scalar || !scalar.TryGetValue(out string? text) || text == null) return false;
            replacement = rename(text);
            return replacement != null;
        }

        #endregion
    }
}
