#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Writes DNS wire format (RFC 1035 section 4): big-endian integers, names as uncompressed label sequences, and
    /// character strings. Not thread safe.
    /// </summary>
    internal sealed class DnsWireWriter
    {
        #region Public-Members

        /// <summary>
        /// Bytes written so far.
        /// </summary>
        public int Length
        {
            get => _Buffer.Count;
        }

        #endregion

        #region Private-Members

        private readonly List<byte> _Buffer = new List<byte>(512);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write a 16-bit integer.
        /// </summary>
        /// <param name="value">Value.</param>
        public void WriteUInt16(ushort value)
        {
            _Buffer.Add((byte)(value >> 8));
            _Buffer.Add((byte)value);
        }

        /// <summary>
        /// Write a 32-bit integer.
        /// </summary>
        /// <param name="value">Value.</param>
        public void WriteUInt32(uint value)
        {
            _Buffer.Add((byte)(value >> 24));
            _Buffer.Add((byte)(value >> 16));
            _Buffer.Add((byte)(value >> 8));
            _Buffer.Add((byte)value);
        }

        /// <summary>
        /// Write a 48-bit integer (the TSIG time).
        /// </summary>
        /// <param name="value">Value; only the low 48 bits are written.</param>
        public void WriteUInt48(long value)
        {
            for (int shift = 40; shift >= 0; shift -= 8) _Buffer.Add((byte)(value >> shift));
        }

        /// <summary>
        /// Write raw bytes.
        /// </summary>
        /// <param name="data">Bytes.</param>
        public void WriteBytes(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            _Buffer.AddRange(data);
        }

        /// <summary>
        /// Write a domain name as labels, uncompressed, ending with the root label. A trailing dot is optional; an empty
        /// name or "." is the root.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="lowercase">Lowercase the labels (the canonical form TSIG signs).</param>
        /// <exception cref="ArgumentException">Thrown for an empty label or a label over 63 bytes, or a name over 255 bytes.</exception>
        public void WriteName(string name, bool lowercase = false)
        {
            _Buffer.AddRange(EncodeName(name, lowercase));
        }

        /// <summary>
        /// Write one character string (a length byte and up to 255 bytes of UTF-8).
        /// </summary>
        /// <param name="text">Text.</param>
        /// <exception cref="ArgumentException">Thrown when the text is over 255 bytes.</exception>
        public void WriteCharacterString(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
            if (bytes.Length > 255) throw new ArgumentException("A DNS character string holds at most 255 bytes.", nameof(text));
            _Buffer.Add((byte)bytes.Length);
            _Buffer.AddRange(bytes);
        }

        /// <summary>
        /// Overwrite a 16-bit integer written earlier.
        /// </summary>
        /// <param name="offset">Offset of the integer.</param>
        /// <param name="value">Value.</param>
        public void PatchUInt16(int offset, ushort value)
        {
            _Buffer[offset] = (byte)(value >> 8);
            _Buffer[offset + 1] = (byte)value;
        }

        /// <summary>
        /// The bytes written.
        /// </summary>
        /// <returns>A copy of the buffer.</returns>
        public byte[] ToArray()
        {
            return _Buffer.ToArray();
        }

        /// <summary>
        /// A domain name in wire format (uncompressed).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="lowercase">Lowercase the labels.</param>
        /// <returns>Bytes.</returns>
        /// <exception cref="ArgumentException">Thrown for an invalid name.</exception>
        public static byte[] EncodeName(string name, bool lowercase = false)
        {
            string n = (name ?? "").Trim();
            if (n.EndsWith('.')) n = n.Substring(0, n.Length - 1);
            List<byte> result = new List<byte>(n.Length + 2);
            if (n.Length > 0)
            {
                foreach (string label in n.Split('.'))
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(lowercase ? label.ToLowerInvariant() : label);
                    if (bytes.Length == 0 || bytes.Length > 63) throw new ArgumentException("Invalid DNS name '" + name + "': labels hold 1 to 63 characters.", nameof(name));
                    result.Add((byte)bytes.Length);
                    result.AddRange(bytes);
                }
            }
            result.Add(0);
            if (result.Count > 255) throw new ArgumentException("Invalid DNS name '" + name + "': longer than 255 bytes.", nameof(name));
            return result.ToArray();
        }

        #endregion
    }
}
