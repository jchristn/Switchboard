#nullable enable

namespace Switchboard.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json;
    using Switchboard.Core;

    /// <summary>
    /// Applies what a script returns. Unknown and mistyped fields are refused, so a spelling mistake in a script is reported
    /// instead of ignored. Messages name the field, never its value.
    /// </summary>
    internal static class ScriptOutput
    {
        #region Private-Members

        private const string _InvalidResult = "invalid_result";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Apply the result of the request stage to a decision. A null or empty result changes nothing.
        /// </summary>
        /// <param name="data">JSON the script returned.</param>
        /// <param name="decision">Decision to change.</param>
        /// <returns>The state for the response stage as JSON, or null.</returns>
        internal static string? ApplyToRequest(string? data, GatewayDecision decision)
        {
            using JsonDocument? document = Parse(data);
            if (document == null) return null;

            string? state = null;
            byte[]? body = null;
            string? bodyType = null;
            string? contentType = null;

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                JsonElement value = property.Value;
                switch (property.Name)
                {
                    case "respond":
                        if (value.ValueKind != JsonValueKind.Null) ApplyRespond(value, decision);
                        break;
                    case "path":
                        decision.RewritePath = ReadString(value, "path");
                        break;
                    case "query":
                        decision.RewriteQuery = ReadString(value, "query");
                        break;
                    case "setHeaders":
                        decision.SetHeaders = ReadHeaders(value, "setHeaders");
                        break;
                    case "removeHeaders":
                        decision.RemoveHeaders = ReadNames(value, "removeHeaders");
                        break;
                    case "body":
                        body = ReadBody(value, ref bodyType);
                        break;
                    case "bodyBase64":
                        body = ReadBase64(value, "bodyBase64") ?? body;
                        break;
                    case "contentType":
                        contentType = ReadString(value, "contentType");
                        break;
                    case "identity":
                        decision.Identity = ReadString(value, "identity");
                        break;
                    case "claims":
                        decision.Claims = ReadMap(value, "claims");
                        break;
                    case "tags":
                        decision.HistoryTags = ReadMap(value, "tags");
                        break;
                    case "captureBodies":
                        decision.CaptureBodies = ReadBoolean(value, "captureBodies");
                        break;
                    case "cacheVaryKey":
                        decision.CacheVaryKey = ReadString(value, "cacheVaryKey");
                        break;
                    case "state":
                        state = value.ValueKind == JsonValueKind.Null ? null : value.GetRawText();
                        break;
                    default:
                        throw Unknown(property.Name);
                }
            }

            if (body != null) decision.ReplaceBody(body, contentType ?? bodyType);
            else if (contentType != null) throw Invalid("'contentType' needs 'body' or 'bodyBase64'");
            return state;
        }

        /// <summary>
        /// Apply the result of the response stage. A null or empty result changes nothing.
        /// </summary>
        /// <param name="data">JSON the script returned.</param>
        /// <param name="context">Response to change.</param>
        internal static void ApplyToResponse(string? data, GatewayResponseContext context)
        {
            using JsonDocument? document = Parse(data);
            if (document == null) return;

            byte[]? body = null;
            string? bodyType = null;
            string? contentType = null;
            List<string>? remove = null;
            NameValueCollection? set = null;

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                JsonElement value = property.Value;
                switch (property.Name)
                {
                    case "status":
                        context.StatusCode = ReadStatus(value) ?? context.StatusCode;
                        break;
                    case "setHeaders":
                        set = ReadHeaders(value, "setHeaders");
                        break;
                    case "removeHeaders":
                        remove = ReadNames(value, "removeHeaders");
                        break;
                    case "body":
                        body = ReadBody(value, ref bodyType);
                        break;
                    case "bodyBase64":
                        body = ReadBase64(value, "bodyBase64") ?? body;
                        break;
                    case "contentType":
                        contentType = ReadString(value, "contentType");
                        break;
                    default:
                        throw Unknown(property.Name);
                }
            }

            if (body != null)
            {
                if (context.Mode != GatewayResponseModeEnum.Buffered) throw Invalid("'body' cannot be set, because the script was not given the body of this response");
                context.ReplaceBody(body, bodyType);
                // These describe the body the origin sent.
                foreach (string name in new string[] { "ETag", "Content-MD5", "Digest", "Content-Digest", "Repr-Digest" }) context.Headers.Remove(name);
            }

            if (contentType != null) context.ContentType = contentType;
            if (remove != null) foreach (string name in remove) context.Headers.Remove(name);
            if (set != null) foreach (string? name in set.AllKeys) context.Headers.Set(name, set[name]);
        }

        #endregion

        #region Private-Methods

        private static JsonDocument? Parse(string? data)
        {
            if (String.IsNullOrWhiteSpace(data)) return null;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(data);
            }
            catch (JsonException e)
            {
                // Python writes NaN and Infinity, which are not JSON.
                throw new ScriptException(_InvalidResult, "the script returned a value that is not valid JSON", e);
            }

            JsonValueKind kind = document.RootElement.ValueKind;
            if (kind == JsonValueKind.Object && !document.RootElement.TryGetProperty("stage", out _)) return document;

            document.Dispose();
            if (kind == JsonValueKind.Null) return null;
            if (kind == JsonValueKind.Object) throw Invalid("the script returned its input; return only the changes, or nothing");
            throw Invalid("the script must return an object with changes, or nothing");
        }

        private static void ApplyRespond(JsonElement value, GatewayDecision decision)
        {
            if (value.ValueKind != JsonValueKind.Object) throw Invalid("'respond' must be an object");

            int status = 200;
            byte[]? body = null;
            string? bodyType = null;
            string? contentType = null;
            NameValueCollection? headers = null;

            foreach (JsonProperty property in value.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "status":
                        status = ReadStatus(property.Value) ?? status;
                        break;
                    case "contentType":
                        contentType = ReadString(property.Value, "respond.contentType");
                        break;
                    case "headers":
                        headers = ReadHeaders(property.Value, "respond.headers");
                        break;
                    case "body":
                        body = ReadBody(property.Value, ref bodyType);
                        break;
                    case "bodyBase64":
                        body = ReadBase64(property.Value, "respond.bodyBase64") ?? body;
                        break;
                    default:
                        throw Unknown("respond." + property.Name);
                }
            }

            decision.Kind = GatewayDecisionKindEnum.Respond;
            decision.ResponseStatusCode = status;
            decision.ResponseBody = body;
            decision.ResponseContentType = contentType ?? bodyType;
            decision.ResponseHeaders = headers;
        }

        private static byte[]? ReadBody(JsonElement value, ref string? contentType)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Null:
                    return null;
                case JsonValueKind.String:
                    contentType = "text/plain; charset=utf-8";
                    return Encoding.UTF8.GetBytes(value.GetString()!);
                default:
                    contentType = "application/json";
                    return Encoding.UTF8.GetBytes(value.GetRawText());
            }
        }

        private static byte[]? ReadBase64(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind == JsonValueKind.String && value.TryGetBytesFromBase64(out byte[]? bytes)) return bytes;
            throw Invalid("'" + name + "' must be base64 text");
        }

        private static int? ReadStatus(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int status) && status >= 200 && status <= 599) return status;
            throw Invalid("'status' must be a number from 200 to 599");
        }

        private static bool? ReadBoolean(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
            throw Invalid("'" + name + "' must be true or false");
        }

        private static string? ReadString(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            return ReadText(value) ?? throw Invalid("'" + name + "' must be text");
        }

        private static string? ReadText(JsonElement value)
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }

        private static NameValueCollection? ReadHeaders(JsonElement value, string name)
        {
            Dictionary<string, string>? map = ReadMap(value, name);
            if (map == null) return null;

            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (KeyValuePair<string, string> entry in map) headers.Set(entry.Key, entry.Value);
            return headers;
        }

        private static Dictionary<string, string>? ReadMap(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.Object) throw Invalid("'" + name + "' must be an object of names and text values");

            Dictionary<string, string> map = new Dictionary<string, string>();
            foreach (JsonProperty property in value.EnumerateObject())
                map[property.Name] = ReadText(property.Value) ?? throw Invalid("'" + name + "' must have only text values");
            return map;
        }

        private static List<string>? ReadNames(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.Array) throw Invalid("'" + name + "' must be a list of names");

            List<string> names = new List<string>();
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) throw Invalid("'" + name + "' must be a list of names");
                names.Add(item.GetString()!);
            }
            return names;
        }

        private static ScriptException Unknown(string name)
        {
            // A name is part of the script, but a script can also build one from a request.
            return Invalid("the script returned an unknown field '" + (name.Length <= 64 ? name : name.Substring(0, 64)) + "'");
        }

        private static ScriptException Invalid(string message)
        {
            return new ScriptException(_InvalidResult, message);
        }

        #endregion
    }
}
