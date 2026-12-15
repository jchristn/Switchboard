#nullable enable

namespace Switchboard.Scripting
{
    using System;
    using System.Buffers;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using Switchboard.Core;

    /// <summary>
    /// Builds the <c>req</c> a script gets. The fields are documented in docs/SCRIPTING.md.
    /// </summary>
    internal static class ScriptInput
    {
        #region Private-Members

        private static readonly UTF8Encoding _StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly JsonWriterOptions _Options = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        #endregion

        #region Internal-Methods

        internal static string ForRequest(string script, GatewayDecisionContext context)
        {
            return Build(writer =>
            {
                WriteCommon(writer, "request", script, context.RequestId, context.TraceId, context.ListenerId, context.EndpointId, context.Method, context.Path);
                writer.WriteString("queryString", context.QueryString);
                WriteValues(writer, "query", context.Query, true);
                WriteValues(writer, "routeParameters", context.RouteParameters, true);
                WriteValues(writer, "headers", context.Headers, false);
                writer.WriteString("clientIp", context.ClientIp);
                writer.WriteString("scheme", context.Scheme);
                writer.WriteString("host", context.Host);
                writer.WriteString("httpVersion", context.HttpVersion);
                writer.WriteBoolean("webSocket", context.IsWebSocketUpgrade);
                writer.WriteNumber("contentLength", context.ContentLength);
                writer.WriteString("bodyState", context.BodyState.ToString());
                WriteBody(writer, context.BodyState == GatewayBodyStateEnum.Buffered, context.Body.Span);
            });
        }

        internal static string ForResponse(string script, GatewayResponseContext context, string? state)
        {
            return Build(writer =>
            {
                WriteCommon(writer, "response", script, context.RequestId, context.TraceId, context.ListenerId, context.EndpointId, context.Method, context.Path);
                writer.WriteString("origin", context.OriginId);
                writer.WriteNumber("status", context.StatusCode);
                writer.WriteString("contentType", context.ContentType);
                WriteValues(writer, "headers", context.Headers, false);
                writer.WriteNumber("contentLength", context.OriginContentLength);
                WriteBody(writer, context.Body != null, context.Body);
                writer.WritePropertyName("state");
                if (state == null) writer.WriteNullValue();
                else writer.WriteRawValue(state);
            });
        }

        #endregion

        #region Private-Methods

        private static string Build(Action<Utf8JsonWriter> write)
        {
            ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>(1024);
            using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer, _Options))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        private static void WriteCommon(Utf8JsonWriter writer, string stage, string script, string requestId, string? traceId, string? listener, string? endpoint, string method, string path)
        {
            writer.WriteString("stage", stage);
            writer.WriteString("script", script);
            writer.WriteString("requestId", requestId);
            writer.WriteString("traceId", traceId);
            writer.WriteString("listener", listener);
            writer.WriteString("endpoint", endpoint);
            writer.WriteString("method", method);
            writer.WriteString("path", path);
        }

        private static void WriteValues(Utf8JsonWriter writer, string property, NameValueCollection values, bool keepCase)
        {
            writer.WriteStartObject(property);
            foreach (string? name in values.AllKeys)
            {
                if (name == null) continue;
                // Header names are in lower case, so scripts can look them up. A repeated header is one value separated by
                // commas, as HTTP defines; of a repeated query parameter the first counts, and queryString has them all.
                string[]? all = values.GetValues(name);
                string value = all == null || all.Length == 0 ? "" : keepCase ? all[0] : String.Join(", ", all);
                writer.WriteString(keepCase ? name : name.ToLowerInvariant(), value);
            }
            writer.WriteEndObject();
        }

        private static void WriteBody(Utf8JsonWriter writer, bool present, ReadOnlySpan<byte> body)
        {
            string? text = null;
            bool binary = false;

            if (present)
            {
                try
                {
                    text = _StrictUtf8.GetString(body);
                }
                catch (DecoderFallbackException)
                {
                    binary = true;
                }
            }

            writer.WriteString("body", text);
            if (binary) writer.WriteBase64String("bodyBase64", body);
            else writer.WriteNull("bodyBase64");
        }

        #endregion
    }
}
