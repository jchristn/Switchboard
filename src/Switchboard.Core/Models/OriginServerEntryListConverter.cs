#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Reads and writes an endpoint's <c>OriginServers</c> list in settings files. Each entry is either an origin
    /// identifier string (weight 100, priority 0, no canary) or an object with <c>Identifier</c> and optional
    /// <c>Weight</c>, <c>Priority</c>, <c>CanaryHeader</c>, and <c>CanaryValue</c>; the two forms can be mixed.
    /// Entries with default values are written back as plain strings, so files that only list identifiers are
    /// unchanged.
    /// </summary>
    public class OriginServerEntryListConverter : JsonConverter<List<OriginBinding>>
    {
        #region Public-Methods

        /// <inheritdoc />
        public override List<OriginBinding> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            List<OriginBinding> result = new List<OriginBinding>();
            if (reader.TokenType == JsonTokenType.Null) return result;
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("OriginServers must be an array of origin identifiers or objects.");

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) return result;
                if (reader.TokenType == JsonTokenType.Null) continue;
                if (reader.TokenType == JsonTokenType.String)
                {
                    string? id = reader.GetString();
                    if (!String.IsNullOrWhiteSpace(id)) result.Add(new OriginBinding(id.Trim()));
                    continue;
                }
                if (reader.TokenType != JsonTokenType.StartObject)
                    throw new JsonException("Each OriginServers entry must be an origin identifier or an object with an Identifier.");

                string? identifier = null;
                int weight = 100;
                int priority = 0;
                string? canaryHeader = null;
                string? canaryValue = null;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    string name = reader.GetString() ?? "";
                    reader.Read();
                    if (Is(name, nameof(OriginBinding.Identifier))) identifier = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
                    else if (Is(name, nameof(OriginBinding.Weight))) weight = reader.GetInt32();
                    else if (Is(name, nameof(OriginBinding.Priority))) priority = reader.GetInt32();
                    else if (Is(name, nameof(OriginBinding.CanaryHeader))) canaryHeader = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
                    else if (Is(name, nameof(OriginBinding.CanaryValue))) canaryValue = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
                    else reader.Skip();
                }
                if (String.IsNullOrWhiteSpace(identifier))
                    throw new JsonException("An OriginServers object entry needs an Identifier.");
                result.Add(new OriginBinding(identifier.Trim())
                {
                    Weight = weight,
                    Priority = priority,
                    CanaryHeader = String.IsNullOrWhiteSpace(canaryHeader) ? null : canaryHeader.Trim(),
                    CanaryValue = canaryValue
                });
            }
            throw new JsonException("Unterminated OriginServers array.");
        }

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, List<OriginBinding> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            if (value != null)
            {
                foreach (OriginBinding b in value)
                {
                    if (b == null) continue;
                    if (IsDefault(b))
                    {
                        writer.WriteStringValue(b.Identifier);
                        continue;
                    }
                    writer.WriteStartObject();
                    writer.WriteString(nameof(OriginBinding.Identifier), b.Identifier);
                    writer.WriteNumber(nameof(OriginBinding.Weight), b.Weight);
                    writer.WriteNumber(nameof(OriginBinding.Priority), b.Priority);
                    if (b.CanaryHeader != null) writer.WriteString(nameof(OriginBinding.CanaryHeader), b.CanaryHeader);
                    if (b.CanaryValue != null) writer.WriteString(nameof(OriginBinding.CanaryValue), b.CanaryValue);
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndArray();
        }

        /// <summary>
        /// Whether a binding has only default values (weight 100, priority 0, no canary).
        /// </summary>
        /// <param name="binding">Binding.</param>
        /// <returns>True when it can be written as a plain identifier.</returns>
        public static bool IsDefault(OriginBinding binding)
        {
            return binding != null && binding.Weight == 100 && binding.Priority == 0 && binding.CanaryHeader == null && binding.CanaryValue == null;
        }

        #endregion

        #region Private-Methods

        private static bool Is(string name, string expected) => String.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

        #endregion
    }
}
