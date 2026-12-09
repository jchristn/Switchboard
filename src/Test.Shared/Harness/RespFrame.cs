#nullable enable

namespace Test.Shared.Harness
{
    using System.Collections.Generic;

    /// <summary>
    /// One RESP2 value read by <see cref="RespReader"/>: its type byte, its exact bytes on the wire, and its text.
    /// </summary>
    public sealed class RespFrame
    {
        /// <summary>
        /// Type byte: <c>+</c>, <c>-</c>, <c>:</c>, <c>$</c>, or <c>*</c>.
        /// </summary>
        public char Type { get; set; }

        /// <summary>
        /// The value's bytes exactly as read, so it can be written on unchanged.
        /// </summary>
        public byte[] Raw { get; set; } = new byte[0];

        /// <summary>
        /// Text of a simple string, error, integer, or bulk string; null for a null bulk string and for arrays.
        /// </summary>
        public string? Text { get; set; }

        /// <summary>
        /// Elements of an array, as text (nested arrays are flattened to null); null when not an array.
        /// </summary>
        public List<string?>? Items { get; set; }
    }
}
