#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// Counts the server-sent events in a relayed <c>text/event-stream</c> body (counter <c>SseEventsRelayed</c>): an
    /// event ends at a blank line that follows at least one non-blank line. Lines end in CRLF, LF, or CR (the
    /// event stream grammar), and a line ending split across two reads is handled, so the count does not depend on how
    /// the origin's body arrives. The bytes are only read, never changed. Observing a read allocates nothing.
    /// Not thread-safe: one counter per stream, used by the one task that relays it. A mutable struct, so keep it in a
    /// local or field and call it in place, never through a copy.
    /// </summary>
    public struct SseEventCounter
    {
        #region Public-Members

        /// <summary>
        /// Events counted so far.
        /// </summary>
        public long Events
        {
            get
            {
                return _Events;
            }
        }

        #endregion

        #region Private-Members

        private long _Events;
        private bool _LineHasContent;
        private bool _EventHasLines;
        private bool _LastWasCr;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read one chunk of the stream, in order.
        /// </summary>
        /// <param name="data">The bytes relayed; may be empty.</param>
        public void Observe(ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if (b == (byte)'\n')
                {
                    if (_LastWasCr)
                    {
                        // The LF of a CRLF: the line already ended at the CR.
                        _LastWasCr = false;
                        continue;
                    }
                    EndLine();
                }
                else if (b == (byte)'\r')
                {
                    EndLine();
                    _LastWasCr = true;
                }
                else
                {
                    _LastWasCr = false;
                    _LineHasContent = true;
                }
            }
        }

        #endregion

        #region Private-Methods

        private void EndLine()
        {
            if (_LineHasContent)
            {
                _EventHasLines = true;
                _LineHasContent = false;
            }
            else if (_EventHasLines)
            {
                _Events++;
                _EventHasLines = false;
            }
        }

        #endregion
    }
}
