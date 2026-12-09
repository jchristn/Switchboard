#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Specialized;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// JSON converter for <see cref="NameValueCollection"/>, used by the decision hook types so they serialize as an object
    /// of names to values instead of a bare list of names. A name with one value is written as a string and a name with
    /// several values as an array of strings; both forms are read back. Names compare case-insensitively after reading.
    /// Stateless and thread-safe.
    /// </summary>
    public class NameValueCollectionJsonConverter : JsonConverter<NameValueCollection>
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NameValueCollectionJsonConverter()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a collection from a JSON object.
        /// </summary>
        /// <param name="reader">Reader.</param>
        /// <param name="typeToConvert">Type to convert.</param>
        /// <param name="options">Options.</param>
        /// <returns>The collection; null for JSON null.</returns>
        /// <exception cref="JsonException">Thrown when the JSON is not an object of strings or string arrays.</exception>
        public override NameValueCollection? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected an object of names to values.");

            NameValueCollection result = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) return result;
                if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException("Expected a name.");
                string name = reader.GetString() ?? "";
                if (!reader.Read()) throw new JsonException("Expected a value for '" + name + "'.");

                if (reader.TokenType == JsonTokenType.String)
                {
                    result.Add(name, reader.GetString());
                }
                else if (reader.TokenType == JsonTokenType.StartArray)
                {
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Expected string values for '" + name + "'.");
                        result.Add(name, reader.GetString());
                    }
                }
                else if (reader.TokenType != JsonTokenType.Null)
                {
                    throw new JsonException("Expected a string or an array of strings for '" + name + "'.");
                }
            }

            throw new JsonException("Unterminated object.");
        }

        /// <summary>
        /// Write a collection as a JSON object.
        /// </summary>
        /// <param name="writer">Writer.</param>
        /// <param name="value">Collection.</param>
        /// <param name="options">Options.</param>
        public override void Write(Utf8JsonWriter writer, NameValueCollection value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteStartObject();
            if (value != null)
            {
                foreach (string? name in value.AllKeys)
                {
                    if (name == null) continue;
                    string[]? values = value.GetValues(name);
                    writer.WritePropertyName(name);
                    if (values == null || values.Length == 0) writer.WriteNullValue();
                    else if (values.Length == 1) writer.WriteStringValue(values[0]);
                    else
                    {
                        writer.WriteStartArray();
                        foreach (string v in values) writer.WriteStringValue(v);
                        writer.WriteEndArray();
                    }
                }
            }
            writer.WriteEndObject();
        }

        #endregion
    }
}
