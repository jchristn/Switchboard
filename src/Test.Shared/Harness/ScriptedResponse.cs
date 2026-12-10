#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;

    /// <summary>
    /// A response a <see cref="ScriptedOrigin"/> sends: the status, headers, and body pieces exactly as given. A chunked
    /// response sends each piece as one chunk, flushed, with <see cref="PieceDelayMs"/> between pieces; otherwise the
    /// pieces are joined and sent with a <c>Content-Length</c> (unless <see cref="OmitContentLength"/>, which ends the body
    /// by closing the connection). <see cref="Writer"/> generates a large body of <see cref="WriterLength"/> bytes instead.
    /// </summary>
    public sealed class ScriptedResponse
    {
        #region Public-Members

        /// <summary>
        /// Status code.
        /// </summary>
        public int Status { get; set; } = 200;

        /// <summary>
        /// Headers, in order, without Content-Length and Transfer-Encoding (added from the other settings).
        /// </summary>
        public List<KeyValuePair<string, string>> Headers { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// Body pieces.
        /// </summary>
        public List<byte[]> Pieces { get; } = new List<byte[]>();

        /// <summary>
        /// True to send the body chunked, one chunk per piece.
        /// </summary>
        public bool Chunked { get; set; } = false;

        /// <summary>
        /// True to send no Content-Length on a body that is not chunked (the body ends when the connection closes).
        /// </summary>
        public bool OmitContentLength { get; set; } = false;

        /// <summary>
        /// Milliseconds between chunked pieces.
        /// </summary>
        public int PieceDelayMs { get; set; } = 0;

        /// <summary>
        /// Writes a generated body of <see cref="WriterLength"/> bytes with a Content-Length; null to send <see cref="Pieces"/>.
        /// </summary>
        public Func<Stream, Task>? Writer { get; set; } = null;

        /// <summary>
        /// Length of the body <see cref="Writer"/> writes.
        /// </summary>
        public long WriterLength { get; set; } = 0;

        /// <summary>
        /// With <see cref="Chunked"/>, produces the body as it likes instead of <see cref="Pieces"/>: it is handed a
        /// function that writes one chunk and flushes it (an exception from it means the gateway went away). The final
        /// empty chunk is written when it returns. Null to send <see cref="Pieces"/>.
        /// </summary>
        public Func<Func<byte[], Task>, Task>? ChunkSource { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A response with a text body and a Content-Length.
        /// </summary>
        /// <param name="status">Status code.</param>
        /// <param name="contentType">Content type; null for none.</param>
        /// <param name="text">Body text (UTF-8).</param>
        /// <returns>The response.</returns>
        public static ScriptedResponse Text(int status, string? contentType, string text)
        {
            ScriptedResponse r = new ScriptedResponse { Status = status };
            if (contentType != null) r.Headers.Add(new KeyValuePair<string, string>("Content-Type", contentType));
            r.Pieces.Add(Encoding.UTF8.GetBytes(text));
            return r;
        }

        /// <summary>
        /// A chunked <c>text/event-stream</c> response made of the given pieces.
        /// </summary>
        /// <param name="pieces">Pieces, one chunk each.</param>
        /// <param name="delayMs">Milliseconds between pieces.</param>
        /// <returns>The response.</returns>
        public static ScriptedResponse EventStream(IEnumerable<byte[]> pieces, int delayMs)
        {
            ScriptedResponse r = new ScriptedResponse { Chunked = true, PieceDelayMs = delayMs };
            r.Headers.Add(new KeyValuePair<string, string>("Content-Type", "text/event-stream"));
            r.Headers.Add(new KeyValuePair<string, string>("Cache-Control", "no-cache"));
            r.Pieces.AddRange(pieces);
            return r;
        }

        /// <summary>
        /// Add a header.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>This response.</returns>
        public ScriptedResponse With(string name, string value)
        {
            Headers.Add(new KeyValuePair<string, string>(name, value));
            return this;
        }

        #endregion
    }
}
