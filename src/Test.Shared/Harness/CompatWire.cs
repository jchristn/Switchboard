namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Parsing, normalization, and golden comparison for the Compat suite (<c>CompatSuites</c>).
    /// <para>
    /// A golden is the expected message head written as text: the start line, then one <c>Name: value</c> line per header
    /// in wire order, joined with <c>\n</c>. Placeholders in braces (<c>{proxyPort}</c>, <c>{originAPort}</c>, ...) are
    /// replaced with the values of this run before comparing, so a golden is computed from the inputs of the case.
    /// </para>
    /// <para>
    /// Normalization is explicit and limited to values that legitimately differ per request or per run. The values of
    /// the headers in <see cref="DefaultMaskedHeaders"/>, and of any header a case names, are replaced with
    /// <see cref="Masked"/> on both sides. The header itself, its name, its case, and its position stay compared. Bodies
    /// are compared after transfer decoding, because chunk boundaries depend on read timing; header bytes and body bytes
    /// are otherwise compared exactly.
    /// </para>
    /// Thread safe (stateless).
    /// </summary>
    public static class CompatWire
    {
        #region Public-Members

        /// <summary>
        /// The text that replaces a masked header value.
        /// </summary>
        public const string Masked = "<masked>";

        /// <summary>
        /// Headers whose values are masked in every comparison: <c>Date</c> (the time of the response),
        /// <c>x-sb-request-id</c> (a new GUID per request), and <c>traceparent</c> and <c>tracestate</c> (W3C trace
        /// context, new per request when present).
        /// </summary>
        public static readonly IReadOnlyList<string> DefaultMaskedHeaders = new List<string>
        {
            "Date",
            "x-sb-request-id",
            "traceparent",
            "tracestate"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a message head (start line and header lines, without the final blank line).
        /// </summary>
        /// <param name="head">Head text.</param>
        /// <returns>The message with an empty body.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="head"/> is null.</exception>
        public static CompatHttpMessage ParseHead(string head)
        {
            ArgumentNullException.ThrowIfNull(head);
            CompatHttpMessage message = new CompatHttpMessage();
            string[] lines = head.Split("\r\n");
            message.StartLine = lines[0];
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                message.Headers.Add(new KeyValuePair<string, string>(lines[i].Substring(0, colon), lines[i].Substring(colon + 1).Trim()));
            }
            return message;
        }

        /// <summary>
        /// Read one request (head and body) from a connection. The body is read by <c>Content-Length</c> or chunked
        /// framing; a request with neither has no body.
        /// </summary>
        /// <param name="reader">Reader over the connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The request, or null when the connection ended before a request began.</returns>
        public static async Task<CompatHttpMessage?> ReadRequestAsync(CompatByteReader reader, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(reader);
            string? head = await reader.ReadHeadAsync(token).ConfigureAwait(false);
            if (head == null) return null;
            CompatHttpMessage message = ParseHead(head);
            await ReadBodyAsync(reader, message, false, token).ConfigureAwait(false);
            return message;
        }

        /// <summary>
        /// Read one response (head and body). The body is read by <c>Content-Length</c>, by chunked framing, or until the
        /// connection closes; a response to <c>HEAD</c> and a 1xx, 204, or 304 response have none.
        /// </summary>
        /// <param name="reader">Reader over the connection.</param>
        /// <param name="requestMethod">Method of the request answered.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response.</returns>
        /// <exception cref="InvalidDataException">Thrown when the connection ended before a response.</exception>
        public static async Task<CompatHttpMessage> ReadResponseAsync(CompatByteReader reader, string requestMethod, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(reader);
            string? head = await reader.ReadHeadAsync(token).ConfigureAwait(false);
            if (head == null) throw new InvalidDataException("The connection closed before a response.");
            CompatHttpMessage message = ParseHead(head);
            int status = message.Status;
            bool noBody = String.Equals(requestMethod, "HEAD", StringComparison.OrdinalIgnoreCase)
                || (status >= 100 && status < 200) || status == 204 || status == 304;
            if (!noBody) await ReadBodyAsync(reader, message, true, token).ConfigureAwait(false);
            return message;
        }

        /// <summary>
        /// Render a message head as golden text, with masked values replaced.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="extraMasked">Headers to mask in addition to <see cref="DefaultMaskedHeaders"/>; may be null.</param>
        /// <returns>Start line and header lines joined with <c>\n</c>.</returns>
        public static string RenderHead(CompatHttpMessage message, IEnumerable<string>? extraMasked)
        {
            ArgumentNullException.ThrowIfNull(message);
            HashSet<string> masked = new HashSet<string>(DefaultMaskedHeaders, StringComparer.OrdinalIgnoreCase);
            if (extraMasked != null) foreach (string name in extraMasked) masked.Add(name);
            StringBuilder sb = new StringBuilder(message.StartLine);
            foreach (KeyValuePair<string, string> kvp in message.Headers)
            {
                sb.Append('\n').Append(kvp.Key).Append(": ").Append(masked.Contains(kvp.Key) ? Masked : kvp.Value);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Replace <c>{name}</c> placeholders with values.
        /// </summary>
        /// <param name="template">Template text.</param>
        /// <param name="values">Placeholder values by name (without braces).</param>
        /// <returns>The expanded text.</returns>
        public static string Expand(string template, IReadOnlyDictionary<string, string> values)
        {
            ArgumentNullException.ThrowIfNull(template);
            ArgumentNullException.ThrowIfNull(values);
            string text = template;
            foreach (KeyValuePair<string, string> kvp in values) text = text.Replace("{" + kvp.Key + "}", kvp.Value, StringComparison.Ordinal);
            return text;
        }

        /// <summary>
        /// Compare a message head with a golden template.
        /// </summary>
        /// <param name="golden">Golden template (see the class summary).</param>
        /// <param name="actual">Message received.</param>
        /// <param name="values">Placeholder values.</param>
        /// <param name="label">What is compared, for the failure message.</param>
        /// <param name="extraMasked">Headers to mask for this comparison only, in addition to the defaults.</param>
        /// <exception cref="InvalidOperationException">Thrown when the head differs; the message shows both sides and the first differing line.</exception>
        public static void AssertHead(string golden, CompatHttpMessage actual, IReadOnlyDictionary<string, string> values, string label, params string[] extraMasked)
        {
            ArgumentNullException.ThrowIfNull(actual);
            string expected = Expand(golden, values);
            string got = RenderHead(actual, extraMasked);
            if (String.Equals(expected, got, StringComparison.Ordinal)) return;
            string[] e = expected.Split('\n');
            string[] g = got.Split('\n');
            int line = 0;
            while (line < e.Length && line < g.Length && String.Equals(e[line], g[line], StringComparison.Ordinal)) line++;
            throw new InvalidOperationException(label + ": head differs from the golden at line " + (line + 1)
                + " (expected '" + (line < e.Length ? e[line] : "(end)") + "', got '" + (line < g.Length ? g[line] : "(end)") + "')."
                + "\n--- expected ---\n" + expected + "\n--- actual ---\n" + got + "\n--- end ---");
        }

        /// <summary>
        /// Compare two byte arrays exactly.
        /// </summary>
        /// <param name="expected">Expected bytes.</param>
        /// <param name="actual">Actual bytes.</param>
        /// <param name="label">What is compared, for the failure message.</param>
        /// <exception cref="InvalidOperationException">Thrown when the bytes differ; the message names the first differing offset.</exception>
        public static void AssertBytes(byte[] expected, byte[] actual, string label)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(actual);
            if (expected.AsSpan().SequenceEqual(actual)) return;
            int i = 0;
            while (i < expected.Length && i < actual.Length && expected[i] == actual[i]) i++;
            throw new InvalidOperationException(label + ": " + actual.Length + " bytes differ from the expected " + expected.Length
                + " bytes at offset " + i + ". Expected text: '" + Preview(expected) + "', actual text: '" + Preview(actual) + "'.");
        }

        /// <summary>
        /// Compare a body with expected UTF-8 text exactly.
        /// </summary>
        /// <param name="expected">Expected text.</param>
        /// <param name="actual">Actual bytes.</param>
        /// <param name="label">What is compared, for the failure message.</param>
        /// <exception cref="InvalidOperationException">Thrown when the bytes differ.</exception>
        public static void AssertBody(string expected, byte[] actual, string label)
        {
            AssertBytes(Encoding.UTF8.GetBytes(expected ?? ""), actual, label);
        }

        #endregion

        #region Private-Methods

        private static async Task ReadBodyAsync(CompatByteReader reader, CompatHttpMessage message, bool untilClose, CancellationToken token)
        {
            string? te = message.Header("Transfer-Encoding");
            string? cl = message.Header("Content-Length");
            if (te != null && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                List<byte> body = new List<byte>();
                while (true)
                {
                    string sizeLine = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    int semi = sizeLine.IndexOf(';');
                    string sizeText = (semi >= 0 ? sizeLine.Substring(0, semi) : sizeLine).Trim();
                    int size = Int32.Parse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (size == 0)
                    {
                        // Trailers until the blank line.
                        while ((await reader.ReadLineAsync(token).ConfigureAwait(false)).Length > 0) { }
                        message.ChunkedComplete = true;
                        break;
                    }
                    body.AddRange(await reader.ReadExactAsync(size, token).ConfigureAwait(false));
                    string crlf = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    if (crlf.Length != 0) throw new InvalidDataException("Chunk data was not followed by CRLF.");
                }
                message.Body = body.ToArray();
            }
            else if (cl != null)
            {
                message.Body = await reader.ReadExactAsync(Int32.Parse(cl, CultureInfo.InvariantCulture), token).ConfigureAwait(false);
            }
            else if (untilClose)
            {
                message.Body = await reader.ReadToEndAsync(token).ConfigureAwait(false);
            }
        }

        private static string Preview(byte[] data)
        {
            string text = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 200));
            return data.Length > 200 ? text + "..." : text;
        }

        #endregion
    }
}
