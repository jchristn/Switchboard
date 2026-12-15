#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;

    /// <summary>
    /// Reads an inline JSON schema through when it is assigned (7.4.1). A <see cref="JsonObject"/> parsed from text finds a
    /// repeated property name only when it is first read, which would otherwise be during a configuration reload. Stateless;
    /// thread safe.
    /// </summary>
    internal static class OpenApiSchemaReader
    {
        #region Internal-Methods

        /// <summary>
        /// Read every object of a schema.
        /// </summary>
        /// <param name="schema">Schema; null has nothing to read.</param>
        /// <param name="name">Name of the setting, for the message.</param>
        /// <returns>The same schema.</returns>
        /// <exception cref="ArgumentException">Thrown when an object in the schema has the same property twice.</exception>
        internal static JsonObject? Read(JsonObject? schema, string name)
        {
            try
            {
                Visit(schema);
            }
            catch (ArgumentException e)
            {
                throw new ArgumentException("The JSON schema in " + name + " has an object with a repeated property name: " + e.Message, name, e);
            }
            return schema;
        }

        #endregion

        #region Private-Methods

        private static void Visit(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach (KeyValuePair<string, JsonNode?> property in obj) Visit(property.Value);
            }
            else if (node is JsonArray array)
            {
                foreach (JsonNode? item in array) Visit(item);
            }
        }

        #endregion
    }
}
