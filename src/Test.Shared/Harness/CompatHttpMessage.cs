namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One HTTP/1.1 message as it crossed a socket in the Compat suite: the start line, every header line in wire order
    /// (duplicates kept, names in the case they were sent), and the body after transfer decoding. Built by
    /// <see cref="CompatWire.ParseHead"/> and completed by the reader that consumed the body. Not thread safe.
    /// </summary>
    public sealed class CompatHttpMessage
    {
        #region Public-Members

        /// <summary>
        /// The request line or status line, without the line ending. Never null.
        /// </summary>
        public string StartLine { get; set; } = "";

        /// <summary>
        /// Header lines in wire order. Never null.
        /// </summary>
        public List<KeyValuePair<string, string>> Headers { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// Body after transfer decoding (chunked framing removed). Empty when there was none. Never null.
        /// </summary>
        public byte[] Body { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// True when the body was sent with <c>Transfer-Encoding: chunked</c> and the framing ended with the zero-length
        /// chunk.
        /// </summary>
        public bool ChunkedComplete { get; set; }

        /// <summary>
        /// Status code parsed from a status line; 0 for a request.
        /// </summary>
        public int Status
        {
            get
            {
                string[] parts = StartLine.Split(' ');
                if (parts.Length > 1 && parts[0].StartsWith("HTTP/", StringComparison.Ordinal) && Int32.TryParse(parts[1], out int status)) return status;
                return 0;
            }
        }

        /// <summary>
        /// Request path and query parsed from a request line; empty for a response.
        /// </summary>
        public string Target
        {
            get
            {
                string[] parts = StartLine.Split(' ');
                if (parts.Length > 1 && !parts[0].StartsWith("HTTP/", StringComparison.Ordinal)) return parts[1];
                return "";
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The first value of a header, compared case-insensitively.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>The value, or null when absent.</returns>
        public string? Header(string name)
        {
            foreach (KeyValuePair<string, string> kvp in Headers)
            {
                if (String.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase)) return kvp.Value;
            }
            return null;
        }

        #endregion
    }
}
