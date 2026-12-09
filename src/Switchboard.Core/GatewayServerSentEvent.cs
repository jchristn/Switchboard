#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// One server-sent event as the event transform (<see cref="SwitchboardCallbacks.TransformEvent"/>) sees it: its lines
    /// in order (<see cref="Fields"/>), with shortcuts for <see cref="Data"/>, <see cref="EventType"/>, <see cref="Id"/>,
    /// <see cref="Retry"/>, and <see cref="Comments"/>. An event the transform leaves unchanged is sent byte for byte as the
    /// origin wrote it. A changed event is written line by line: lines that were not changed keep their original bytes,
    /// changed and new lines are written as <c>name: value</c>, every line ends with <see cref="LineEnding"/> (the one the
    /// origin used), and a blank line ends the event. Text is UTF-8, as the server-sent events format requires. Not
    /// thread-safe.
    /// </summary>
    public class GatewayServerSentEvent
    {
        #region Public-Members

        /// <summary>
        /// The event's lines in order: fields and comments. Add, remove, reorder, or change them freely. Never null.
        /// </summary>
        public List<GatewayServerSentEventField> Fields { get; } = new List<GatewayServerSentEventField>();

        /// <summary>
        /// Line ending written after each line when the event is changed: <c>"\n"</c> (the default for a new event),
        /// <c>"\r\n"</c>, or <c>"\r"</c>. Set to the origin's line ending for a parsed event. Other values fail validation.
        /// </summary>
        public string LineEnding
        {
            get => _LineEnding;
            set => _LineEnding = value ?? "\n";
        }

        /// <summary>
        /// The event's data: the values of its <c>data</c> lines joined with <c>"\n"</c>, as a browser's
        /// <c>EventSource</c> would deliver it. Null when the event has no <c>data</c> line. Setting it replaces every
        /// <c>data</c> line with one line per line of the new text (split at <c>"\r\n"</c>, <c>"\r"</c>, and <c>"\n"</c>), at
        /// the position of the first one (or at the end); setting null removes them, which leaves an event a browser does
        /// not dispatch. Setting the current value changes nothing.
        /// </summary>
        public string? Data
        {
            get
            {
                StringBuilder? sb = null;
                foreach (GatewayServerSentEventField line in Fields)
                {
                    if (!String.Equals(line.Name, DataField, StringComparison.Ordinal)) continue;
                    if (sb == null) sb = new StringBuilder(line.Value);
                    else sb.Append('\n').Append(line.Value);
                }
                return sb?.ToString();
            }
            set
            {
                if (String.Equals(value, Data, StringComparison.Ordinal)) return;
                int position = RemoveAll(DataField);
                if (value == null) return;
                string[] lines = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
                List<GatewayServerSentEventField> added = new List<GatewayServerSentEventField>(lines.Length);
                foreach (string line in lines) added.Add(new GatewayServerSentEventField(DataField, line));
                Fields.InsertRange(position < 0 ? Fields.Count : position, added);
            }
        }

        /// <summary>
        /// The event type (the last <c>event</c> line), or null when there is none (a browser then dispatches a
        /// <c>message</c> event). Setting it changes the value of the first <c>event</c> line and removes any others, or
        /// adds one at the end; null removes them. Setting the current value changes nothing.
        /// </summary>
        public string? EventType
        {
            get => GetLast(EventField);
            set => SetSingle(EventField, value);
        }

        /// <summary>
        /// The event ID (the last <c>id</c> line), or null when there is none. Set as for <see cref="EventType"/>.
        /// </summary>
        public string? Id
        {
            get => GetLast(IdField);
            set => SetSingle(IdField, value);
        }

        /// <summary>
        /// The reconnection time in milliseconds as written (the last <c>retry</c> line), or null when there is none. Set
        /// as for <see cref="EventType"/>.
        /// </summary>
        public string? Retry
        {
            get => GetLast(RetryField);
            set => SetSingle(RetryField, value);
        }

        /// <summary>
        /// The comment texts, in order. A copy; use <see cref="AddComment"/> or <see cref="Fields"/> to change them.
        /// Never null.
        /// </summary>
        public IReadOnlyList<string> Comments
        {
            get
            {
                List<string> comments = new List<string>();
                foreach (GatewayServerSentEventField line in Fields)
                {
                    if (line.IsComment) comments.Add(line.Value);
                }
                return comments;
            }
        }

        #endregion

        #region Private-Members

        private const string DataField = "data";
        private const string EventField = "event";
        private const string IdField = "id";
        private const string RetryField = "retry";

        private string _LineEnding = "\n";
        private byte[]? _Raw = null;
        private GatewayServerSentEventField[]? _Original = null;
        private string? _OriginalLineEnding = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty event.
        /// </summary>
        public GatewayServerSentEvent()
        {
        }

        /// <summary>
        /// An event with data and, optionally, a type and an ID.
        /// </summary>
        /// <param name="data">Data; may contain line breaks. Null for none.</param>
        /// <param name="eventType">Event type; null for none.</param>
        /// <param name="id">Event ID; null for none.</param>
        /// <returns>A new event.</returns>
        public static GatewayServerSentEvent Create(string? data, string? eventType = null, string? id = null)
        {
            GatewayServerSentEvent ev = new GatewayServerSentEvent();
            if (eventType != null) ev.EventType = eventType;
            if (id != null) ev.Id = id;
            ev.Data = data;
            return ev;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a comment line at the end of the event.
        /// </summary>
        /// <param name="text">Comment text; null for an empty comment.</param>
        public void AddComment(string? text)
        {
            Fields.Add(new GatewayServerSentEventField("", text ?? ""));
        }

        /// <summary>
        /// Check the event: field names without <c>:</c>, no carriage returns or line feeds in names and values, and a
        /// <see cref="LineEnding"/> of <c>"\n"</c>, <c>"\r\n"</c>, or <c>"\r"</c>. Messages never contain the values.
        /// </summary>
        /// <returns>Problems; empty when valid. Never null.</returns>
        public List<string> Validate()
        {
            List<string> problems = new List<string>();
            if (_LineEnding != "\n" && _LineEnding != "\r\n" && _LineEnding != "\r")
                problems.Add("LineEnding must be \\n, \\r\\n, or \\r.");
            foreach (GatewayServerSentEventField field in Fields)
            {
                if (field == null)
                {
                    problems.Add("Fields contains a null entry.");
                    continue;
                }
                if (field.Name.IndexOf(':') >= 0 || HasLineBreak(field.Name)) problems.Add("A field name contains ':' or a line break.");
                if (HasLineBreak(field.Value)) problems.Add("A field value or comment contains a line break; set Data to send several data lines.");
            }
            return problems;
        }

        /// <summary>
        /// The bytes sent for this event, ending with the blank line that ends it: the origin's bytes when nothing was
        /// changed; otherwise each line with <see cref="LineEnding"/>. An event with no lines is empty.
        /// </summary>
        /// <returns>The bytes. Never null.</returns>
        public byte[] ToBytes()
        {
            if (_Raw != null && IsUnchanged()) return _Raw;
            if (Fields.Count == 0) return Array.Empty<byte>();

            StringBuilder sb = new StringBuilder();
            foreach (GatewayServerSentEventField field in Fields)
            {
                sb.Append(field.ToLine()).Append(_LineEnding);
            }
            sb.Append(_LineEnding);
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Parse one complete event block: its lines, each ended by CR LF, LF, or CR, then the blank line that ends it.
        /// The block's bytes are kept and sent as they are when the event is not changed.
        /// </summary>
        internal static GatewayServerSentEvent Parse(byte[] block)
        {
            GatewayServerSentEvent ev = new GatewayServerSentEvent();
            ev._Raw = block;
            string? lineEnding = null;
            int lineStart = 0;
            int i = 0;
            while (i < block.Length)
            {
                byte b = block[i];
                if (b != (byte)'\r' && b != (byte)'\n')
                {
                    i++;
                    continue;
                }

                int terminatorLength = b == (byte)'\r' && i + 1 < block.Length && block[i + 1] == (byte)'\n' ? 2 : 1;
                if (lineEnding == null) lineEnding = terminatorLength == 2 ? "\r\n" : (b == (byte)'\r' ? "\r" : "\n");
                if (i == lineStart) break;
                ev.Fields.Add(GatewayServerSentEventField.FromLine(Encoding.UTF8.GetString(block, lineStart, i - lineStart)));
                i += terminatorLength;
                lineStart = i;
            }

            ev._LineEnding = lineEnding ?? "\n";
            ev._OriginalLineEnding = ev._LineEnding;
            ev._Original = ev.Fields.ToArray();
            return ev;
        }

        /// <summary>
        /// True when the event is the one parsed from the origin and nothing in it was changed.
        /// </summary>
        internal bool IsUnchanged()
        {
            if (_Original == null || _Original.Length != Fields.Count) return false;
            if (!String.Equals(_LineEnding, _OriginalLineEnding, StringComparison.Ordinal)) return false;
            for (int i = 0; i < _Original.Length; i++)
            {
                if (!ReferenceEquals(_Original[i], Fields[i]) || !Fields[i].IsUnchanged()) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private string? GetLast(string name)
        {
            string? value = null;
            foreach (GatewayServerSentEventField field in Fields)
            {
                if (String.Equals(field.Name, name, StringComparison.Ordinal)) value = field.Value;
            }
            return value;
        }

        private void SetSingle(string name, string? value)
        {
            if (value == null)
            {
                RemoveAll(name);
                return;
            }

            int first = Fields.FindIndex(f => String.Equals(f.Name, name, StringComparison.Ordinal));
            if (first < 0)
            {
                Fields.Add(new GatewayServerSentEventField(name, value));
                return;
            }

            // Changing the value in place keeps an unchanged line byte for byte.
            Fields[first].Value = value;
            for (int i = Fields.Count - 1; i > first; i--)
            {
                if (String.Equals(Fields[i].Name, name, StringComparison.Ordinal)) Fields.RemoveAt(i);
            }
        }

        /// <summary>
        /// Remove every line with the name; returns the index of the first one removed, or -1.
        /// </summary>
        private int RemoveAll(string name)
        {
            int first = -1;
            for (int i = Fields.Count - 1; i >= 0; i--)
            {
                if (!String.Equals(Fields[i].Name, name, StringComparison.Ordinal)) continue;
                Fields.RemoveAt(i);
                first = i;
            }
            return first;
        }

        private static bool HasLineBreak(string value)
        {
            return value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0;
        }

        #endregion
    }
}
