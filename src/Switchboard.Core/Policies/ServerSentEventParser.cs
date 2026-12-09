#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Splits a server-sent event stream into complete event blocks as its bytes arrive, for the event transform (plan
    /// item E5). A block is every line up to and including the blank line that ends an event; lines end with CR LF, LF, or
    /// CR, and a CR at the end of the bytes so far waits for the next read to see whether an LF follows. A UTF-8 byte order
    /// mark at the start of the stream is returned as a block of its own. Bytes after the last complete event when the
    /// stream ends are an unfinished event, which clients discard, and are dropped. At most <c>maxEventBytes</c> are held
    /// for one event. Not thread-safe; one instance per stream.
    /// </summary>
    internal sealed class ServerSentEventParser
    {
        #region Internal-Members

        /// <summary>
        /// True once an event (or the pending part of one) is larger than the limit. No more blocks are returned.
        /// </summary>
        internal bool TooLarge { get; private set; } = false;

        /// <summary>
        /// Bytes held for the event not yet complete.
        /// </summary>
        internal int PendingBytes => _End - _Start;

        #endregion

        #region Private-Members

        private static readonly byte[] _Bom = new byte[] { 0xEF, 0xBB, 0xBF };

        private readonly long _MaxEventBytes;
        private byte[] _Buffer;
        // Unconsumed bytes are _Buffer[_Start.._End). Blocks are taken by moving _Start; the rest moves to the front once
        // per Append, so a read holding many events costs one copy, not one per event.
        private int _Start = 0;
        private int _End = 0;
        private int _Scan = 0;
        private int _LineStart = 0;
        private bool _Ended = false;
        private bool _BomChecked = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a parser.
        /// </summary>
        /// <param name="maxEventBytes">Largest event, in bytes, including its line endings. Minimum 1.</param>
        internal ServerSentEventParser(long maxEventBytes)
        {
            _MaxEventBytes = Math.Max(1, maxEventBytes);
            _Buffer = new byte[(int)Math.Min(16384, _MaxEventBytes + 2)];
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add bytes read from the stream.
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
        /// Mark the end of the stream: a CR at the end of the bytes ends its line.
        /// </summary>
        internal void Complete()
        {
            _Ended = true;
        }

        /// <summary>
        /// Take the next complete block.
        /// </summary>
        /// <param name="block">The block's bytes, or null.</param>
        /// <param name="isBom">True when the block is the byte order mark at the start of the stream.</param>
        /// <returns>True when a block was taken; false when more bytes are needed, the stream ended, or
        /// <see cref="TooLarge"/> is set.</returns>
        internal bool TryRead(out byte[]? block, out bool isBom)
        {
            block = null;
            isBom = false;
            if (TooLarge) return false;

            if (!_BomChecked)
            {
                int count = _End - _Start;
                if (count < _Bom.Length && !_Ended && StartsWithPartialBom()) return false;
                _BomChecked = true;
                if (count >= _Bom.Length && _Buffer[_Start] == _Bom[0] && _Buffer[_Start + 1] == _Bom[1] && _Buffer[_Start + 2] == _Bom[2])
                {
                    block = Take(_Bom.Length);
                    isBom = true;
                    return true;
                }
            }

            int i = _Scan;
            while (i < _End)
            {
                byte b = _Buffer[i];
                if (b != (byte)'\r' && b != (byte)'\n')
                {
                    i++;
                    continue;
                }

                int end;
                if (b == (byte)'\r')
                {
                    if (i + 1 >= _End && !_Ended) break;
                    end = i + 1 < _End && _Buffer[i + 1] == (byte)'\n' ? i + 2 : i + 1;
                }
                else
                {
                    end = i + 1;
                }

                bool blank = i == _LineStart;
                i = end;
                _LineStart = end;
                if (!blank) continue;

                if (end - _Start > _MaxEventBytes)
                {
                    TooLarge = true;
                    return false;
                }
                block = Take(end - _Start);
                return true;
            }

            _Scan = i;
            if (_End - _Start > _MaxEventBytes) TooLarge = true;
            return false;
        }

        #endregion

        #region Private-Methods

        private bool StartsWithPartialBom()
        {
            for (int i = 0; i < _End - _Start; i++)
            {
                if (_Buffer[_Start + i] != _Bom[i]) return false;
            }
            return true;
        }

        private byte[] Take(int length)
        {
            byte[] block = new byte[length];
            Buffer.BlockCopy(_Buffer, _Start, block, 0, length);
            _Start += length;
            if (_Start == _End)
            {
                _Start = 0;
                _End = 0;
            }
            _Scan = _Start;
            _LineStart = _Start;
            return block;
        }

        // Move the unconsumed bytes to the front of the buffer, keeping the scan positions relative to them.
        private void Compact()
        {
            if (_Start == 0) return;
            int count = _End - _Start;
            if (count > 0) Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, count);
            _Scan -= _Start;
            _LineStart -= _Start;
            _Start = 0;
            _End = count;
        }

        #endregion
    }
}
