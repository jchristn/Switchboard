#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads RESP2 values (simple strings, errors, integers, bulk strings, arrays) from a stream, keeping each value's
    /// exact bytes. Also encodes commands. One reader per stream; not thread safe.
    /// </summary>
    public sealed class RespReader
    {
        #region Private-Members

        private readonly Stream _Stream;
        private readonly byte[] _Buffer = new byte[16384];
        private int _Start = 0;
        private int _End = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="stream">Stream to read. Cannot be null.</param>
        public RespReader(Stream stream)
        {
            _Stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a command as a RESP array of bulk strings.
        /// </summary>
        /// <param name="parts">Command and arguments.</param>
        /// <returns>Bytes.</returns>
        public static byte[] Command(params string[] parts)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(parts.Length).Append("\r\n");
            foreach (string part in parts)
            {
                sb.Append('$').Append(Encoding.UTF8.GetByteCount(part)).Append("\r\n").Append(part).Append("\r\n");
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Read one value.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when the stream ended before one started.</returns>
        /// <exception cref="InvalidDataException">Thrown on malformed input or a stream that ends inside a value.</exception>
        public async Task<RespFrame?> ReadFrameAsync(CancellationToken token)
        {
            if (!await FillAsync(1, token).ConfigureAwait(false)) return null;
            MemoryStream raw = new MemoryStream();
            RespFrame frame = await ReadValueAsync(raw, token).ConfigureAwait(false);
            frame.Raw = raw.ToArray();
            return frame;
        }

        #endregion

        #region Private-Methods

        private async Task<RespFrame> ReadValueAsync(MemoryStream raw, CancellationToken token)
        {
            string line = await ReadLineAsync(raw, token).ConfigureAwait(false);
            if (line.Length == 0) throw new InvalidDataException("empty RESP line");
            char type = line[0];
            string rest = line.Substring(1);
            switch (type)
            {
                case '+':
                case '-':
                case ':':
                    return new RespFrame { Type = type, Text = rest };
                case '$':
                    {
                        int length = Int32.Parse(rest, CultureInfo.InvariantCulture);
                        if (length < 0) return new RespFrame { Type = type, Text = null };
                        byte[] data = await ReadExactAsync(length + 2, raw, token).ConfigureAwait(false);
                        return new RespFrame { Type = type, Text = Encoding.UTF8.GetString(data, 0, length) };
                    }
                case '*':
                    {
                        int count = Int32.Parse(rest, CultureInfo.InvariantCulture);
                        List<string?> items = new List<string?>();
                        for (int i = 0; i < count; i++)
                        {
                            RespFrame item = await ReadValueAsync(raw, token).ConfigureAwait(false);
                            items.Add(item.Type == '*' ? null : item.Text);
                        }
                        return new RespFrame { Type = type, Items = count < 0 ? null : items };
                    }
                default:
                    throw new InvalidDataException("unknown RESP type '" + type + "'");
            }
        }

        private async Task<string> ReadLineAsync(MemoryStream raw, CancellationToken token)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                if (!await FillAsync(1, token).ConfigureAwait(false)) throw new InvalidDataException("stream ended inside a RESP line");
                byte b = _Buffer[_Start++];
                raw.WriteByte(b);
                if (b == (byte)'\n' && sb.Length > 0 && sb[sb.Length - 1] == '\r')
                {
                    sb.Length--;
                    return sb.ToString();
                }
                sb.Append((char)b);
            }
        }

        private async Task<byte[]> ReadExactAsync(int count, MemoryStream raw, CancellationToken token)
        {
            byte[] data = new byte[count];
            int got = 0;
            while (got < count)
            {
                if (!await FillAsync(1, token).ConfigureAwait(false)) throw new InvalidDataException("stream ended inside a RESP value");
                int take = Math.Min(count - got, _End - _Start);
                Array.Copy(_Buffer, _Start, data, got, take);
                _Start += take;
                got += take;
            }
            raw.Write(data, 0, data.Length);
            return data;
        }

        private async Task<bool> FillAsync(int needed, CancellationToken token)
        {
            if (_End - _Start >= needed) return true;
            if (_Start > 0)
            {
                Array.Copy(_Buffer, _Start, _Buffer, 0, _End - _Start);
                _End -= _Start;
                _Start = 0;
            }
            while (_End - _Start < needed)
            {
                int read = await _Stream.ReadAsync(_Buffer.AsMemory(_End, _Buffer.Length - _End), token).ConfigureAwait(false);
                if (read == 0) return false;
                _End += read;
            }
            return true;
        }

        #endregion
    }
}
