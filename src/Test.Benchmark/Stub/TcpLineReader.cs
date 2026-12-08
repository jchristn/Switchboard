namespace Test.Benchmark.Stub
{
    using System;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads newline-terminated ASCII lines (the TCP stub's greeting and commands) from a stream, keeping any bytes
    /// that arrived after the line so the caller can relay them. Not thread safe; one reader per connection.
    /// </summary>
    public sealed class TcpLineReader
    {
        #region Public-Members

        /// <summary>
        /// Bytes read past the last line returned. Valid until the next read. Never null.
        /// </summary>
        public ReadOnlyMemory<byte> Buffered
        {
            get { return _Buffer.AsMemory(0, _Count); }
        }

        #endregion

        #region Private-Members

        private readonly byte[] _Buffer;
        private readonly int _MaxLineBytes;
        private int _Count = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a reader.
        /// </summary>
        /// <param name="bufferBytes">Read buffer size. Minimum is <paramref name="maxLineBytes"/>.</param>
        /// <param name="maxLineBytes">Longest accepted line, newline included. Minimum 2.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when a size is out of range.</exception>
        public TcpLineReader(int bufferBytes, int maxLineBytes)
        {
            if (maxLineBytes < 2) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
            if (bufferBytes < maxLineBytes) throw new ArgumentOutOfRangeException(nameof(bufferBytes));
            _Buffer = new byte[bufferBytes];
            _MaxLineBytes = maxLineBytes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the next line.
        /// </summary>
        /// <param name="stream">Stream to read from.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The line without its newline, or null when the stream ended first.</returns>
        /// <exception cref="InvalidDataException">Thrown when no newline arrives within the longest accepted line.</exception>
        public async Task<string?> ReadLineAsync(Stream stream, CancellationToken token)
        {
            while (true)
            {
                int newline = Array.IndexOf(_Buffer, (byte)'\n', 0, _Count);
                if (newline >= 0)
                {
                    string line = Encoding.ASCII.GetString(_Buffer, 0, newline);
                    int rest = _Count - newline - 1;
                    Buffer.BlockCopy(_Buffer, newline + 1, _Buffer, 0, rest);
                    _Count = rest;
                    return line;
                }
                if (_Count >= _MaxLineBytes) throw new InvalidDataException("No newline within " + _MaxLineBytes + " bytes.");

                int read = await stream.ReadAsync(_Buffer.AsMemory(_Count), token).ConfigureAwait(false);
                if (read == 0) return null;
                _Count += read;
            }
        }

        /// <summary>
        /// Forget the bytes in <see cref="Buffered"/> after the caller has used them.
        /// </summary>
        public void ClearBuffered()
        {
            _Count = 0;
        }

        #endregion
    }
}
