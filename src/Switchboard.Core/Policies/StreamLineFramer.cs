#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Cuts a response body into lines as its bytes arrive, for the chunk transform with
    /// <see cref="GatewayChunkFramingEnum.Lines"/> (plan item SB-2). A line is every byte up to and including an LF (so a CR
    /// before it stays part of the line). A partial line is carried across reads; when the body ends, a final line without
    /// LF is returned as a line of its own. At most <c>maxLineBytes</c> are held for one line; a longer one sets
    /// <see cref="TooLarge"/>. This is the one place a pending line is held in memory. Not thread-safe; one instance per
    /// stream.
    /// </summary>
    internal sealed class StreamLineFramer
    {
        #region Internal-Members

        /// <summary>
        /// True once a line (or the pending part of one) is larger than the limit. No more lines are returned.
        /// </summary>
        internal bool TooLarge { get; private set; } = false;

        /// <summary>
        /// Bytes held for the line not yet complete.
        /// </summary>
        internal int PendingBytes => _End - _Start;

        #endregion

        #region Private-Members

        private readonly long _MaxLineBytes;
        private byte[] _Buffer;
        // Unconsumed bytes are _Buffer[_Start.._End); _Scan is where the search for the next LF resumes.
        private int _Start = 0;
        private int _End = 0;
        private int _Scan = 0;
        private bool _Ended = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a framer.
        /// </summary>
        /// <param name="maxLineBytes">Largest line, in bytes, including its LF. Minimum 1.</param>
        internal StreamLineFramer(long maxLineBytes)
        {
            _MaxLineBytes = Math.Max(1, maxLineBytes);
            _Buffer = new byte[(int)Math.Min(16384, _MaxLineBytes + 1)];
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add bytes read from the body.
        /// </summary>
        /// <param name="data">Bytes, in order.</param>
        internal void Append(ReadOnlySpan<byte> data)
        {
            if (TooLarge || data.Length == 0) return;
            Compact();
            int needed = _End + data.Length;
            if (needed > _Buffer.Length)
            {
                int size = _Buffer.Length;
                while (size < needed) size = size > Int32.MaxValue / 2 ? Int32.MaxValue : size * 2;
                Array.Resize(ref _Buffer, size);
            }
            data.CopyTo(new Span<byte>(_Buffer, _End, data.Length));
            _End += data.Length;
        }

        /// <summary>
        /// Mark the end of the body: the bytes after the last LF become the final line.
        /// </summary>
        internal void Complete()
        {
            _Ended = true;
        }

        /// <summary>
        /// Take the next complete line.
        /// </summary>
        /// <param name="line">The line's bytes, including its LF (none for a final line without one), or null.</param>
        /// <returns>True when a line was taken; false when more bytes are needed, nothing is left, or
        /// <see cref="TooLarge"/> is set.</returns>
        internal bool TryRead(out byte[]? line)
        {
            line = null;
            if (TooLarge) return false;

            int lf = _Scan < _End ? Array.IndexOf(_Buffer, (byte)'\n', _Scan, _End - _Scan) : -1;
            if (lf >= 0)
            {
                int length = lf + 1 - _Start;
                if (length > _MaxLineBytes)
                {
                    TooLarge = true;
                    return false;
                }
                line = Take(length);
                return true;
            }

            _Scan = _End;
            int pending = _End - _Start;
            if (pending > _MaxLineBytes)
            {
                TooLarge = true;
                return false;
            }
            if (_Ended && pending > 0)
            {
                line = Take(pending);
                return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private byte[] Take(int length)
        {
            byte[] taken = new byte[length];
            Buffer.BlockCopy(_Buffer, _Start, taken, 0, length);
            _Start += length;
            if (_Start == _End)
            {
                _Start = 0;
                _End = 0;
            }
            _Scan = _Start;
            return taken;
        }

        // Move the unconsumed bytes to the front of the buffer, keeping the scan position relative to them.
        private void Compact()
        {
            if (_Start == 0) return;
            int count = _End - _Start;
            if (count > 0) Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, count);
            _Scan -= _Start;
            _Start = 0;
            _End = count;
        }

        #endregion
    }
}
