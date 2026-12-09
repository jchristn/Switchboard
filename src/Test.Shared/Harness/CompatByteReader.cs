namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A buffered reader over a socket stream for the Compat suite: reads a message head up to the blank line, exact byte
    /// counts, CRLF lines, and the rest of the stream, keeping bytes read past a message for the next one on the same
    /// connection. Not thread safe.
    /// </summary>
    public sealed class CompatByteReader
    {
        #region Public-Members

        /// <summary>
        /// Largest message head accepted, in bytes. Default 65536.
        /// </summary>
        public int MaxHeadBytes { get; set; } = 65536;

        #endregion

        #region Private-Members

        private readonly Stream _Stream;
        private readonly byte[] _Buffer = new byte[65536];
        private int _Start;
        private int _End;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Wrap a stream.
        /// </summary>
        /// <param name="stream">Stream to read; not disposed by the reader.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="stream"/> is null.</exception>
        public CompatByteReader(Stream stream)
        {
            _Stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a message head through its terminating blank line.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The head as ASCII text without the final CRLF CRLF, or null when the stream ended before any byte.</returns>
        /// <exception cref="InvalidDataException">Thrown when the stream ends inside a head or the head is too large.</exception>
        public async Task<string?> ReadHeadAsync(CancellationToken token)
        {
            List<byte> head = new List<byte>();
            while (true)
            {
                int b = await ReadByteAsync(token).ConfigureAwait(false);
                if (b < 0)
                {
                    if (head.Count == 0) return null;
                    throw new InvalidDataException("The stream ended inside a message head after " + head.Count + " bytes.");
                }
                head.Add((byte)b);
                int n = head.Count;
                if (n >= 4 && head[n - 1] == '\n' && head[n - 2] == '\r' && head[n - 3] == '\n' && head[n - 4] == '\r')
                    return Encoding.ASCII.GetString(head.ToArray(), 0, n - 4);
                if (n > MaxHeadBytes) throw new InvalidDataException("Message head over " + MaxHeadBytes + " bytes.");
            }
        }

        /// <summary>
        /// Read exactly <paramref name="count"/> bytes.
        /// </summary>
        /// <param name="count">Bytes wanted (0 or more).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes.</returns>
        /// <exception cref="EndOfStreamException">Thrown when the stream ends first.</exception>
        public async Task<byte[]> ReadExactAsync(int count, CancellationToken token)
        {
            byte[] data = new byte[count];
            int got = 0;
            while (got < count)
            {
                if (_Start == _End && !await FillAsync(token).ConfigureAwait(false))
                    throw new EndOfStreamException("The stream ended after " + got + " of " + count + " bytes.");
                int take = Math.Min(count - got, _End - _Start);
                Buffer.BlockCopy(_Buffer, _Start, data, got, take);
                _Start += take;
                got += take;
            }
            return data;
        }

        /// <summary>
        /// Read one CRLF-terminated line.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The line without its CRLF, as ASCII text.</returns>
        /// <exception cref="EndOfStreamException">Thrown when the stream ends first.</exception>
        public async Task<string> ReadLineAsync(CancellationToken token)
        {
            List<byte> line = new List<byte>();
            while (true)
            {
                int b = await ReadByteAsync(token).ConfigureAwait(false);
                if (b < 0) throw new EndOfStreamException("The stream ended inside a line.");
                line.Add((byte)b);
                if (line.Count >= 2 && line[line.Count - 1] == '\n' && line[line.Count - 2] == '\r')
                    return Encoding.ASCII.GetString(line.ToArray(), 0, line.Count - 2);
            }
        }

        /// <summary>
        /// Read until the stream ends.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Every remaining byte.</returns>
        public async Task<byte[]> ReadToEndAsync(CancellationToken token)
        {
            List<byte> data = new List<byte>();
            while (true)
            {
                if (_Start == _End && !await FillAsync(token).ConfigureAwait(false)) break;
                for (int i = _Start; i < _End; i++) data.Add(_Buffer[i]);
                _Start = _End;
            }
            return data.ToArray();
        }

        #endregion

        #region Private-Methods

        private async Task<int> ReadByteAsync(CancellationToken token)
        {
            if (_Start == _End && !await FillAsync(token).ConfigureAwait(false)) return -1;
            return _Buffer[_Start++];
        }

        private async Task<bool> FillAsync(CancellationToken token)
        {
            _Start = 0;
            _End = 0;
            int read;
            try
            {
                read = await _Stream.ReadAsync(_Buffer, 0, _Buffer.Length, token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return false;
            }
            if (read <= 0) return false;
            _End = read;
            return true;
        }

        #endregion
    }
}
