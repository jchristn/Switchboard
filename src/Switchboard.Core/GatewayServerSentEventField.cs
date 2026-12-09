#nullable enable

namespace Switchboard.Core
{
    using System;

    /// <summary>
    /// One line of a server-sent event (<see cref="GatewayServerSentEvent"/>): a field such as <c>data</c>, <c>event</c>,
    /// <c>id</c>, or <c>retry</c>, or a comment. Lines that are not changed are sent byte for byte as the origin wrote them;
    /// a changed or new line is written as <c>name: value</c> (or <c>: text</c> for a comment). Not thread-safe.
    /// </summary>
    public class GatewayServerSentEventField
    {
        #region Public-Members

        /// <summary>
        /// Field name, for example <c>data</c>. Empty for a comment (a line that starts with <c>:</c>). Must not contain
        /// <c>:</c>, carriage returns, or line feeds. Never null; null is stored as empty.
        /// </summary>
        public string Name
        {
            get => _Name;
            set => _Name = value ?? "";
        }

        /// <summary>
        /// Field value, or the comment text: what follows the first <c>:</c>, without one leading space. Empty when the
        /// line has no value. Must not contain carriage returns or line feeds. Never null; null is stored as empty.
        /// </summary>
        public string Value
        {
            get => _Value;
            set => _Value = value ?? "";
        }

        /// <summary>
        /// True when this line is a comment (<see cref="Name"/> is empty).
        /// </summary>
        public bool IsComment => _Name.Length == 0;

        #endregion

        #region Private-Members

        private string _Name = "";
        private string _Value = "";
        private string? _RawLine = null;
        private string? _OriginalName = null;
        private string? _OriginalValue = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a field.
        /// </summary>
        /// <param name="name">Field name; empty or null for a comment.</param>
        /// <param name="value">Value or comment text; null for empty.</param>
        public GatewayServerSentEventField(string name, string value)
        {
            Name = name;
            Value = value;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A field parsed from a line of the origin's stream, remembering the line so it is written back unchanged.
        /// </summary>
        internal static GatewayServerSentEventField FromLine(string line)
        {
            string name;
            string value;
            int colon = line.IndexOf(':');
            if (colon < 0)
            {
                name = line;
                value = "";
            }
            else
            {
                name = line.Substring(0, colon);
                value = line.Substring(colon + 1);
                if (value.Length > 0 && value[0] == ' ') value = value.Substring(1);
            }

            GatewayServerSentEventField field = new GatewayServerSentEventField(name, value);
            field._RawLine = line;
            field._OriginalName = field._Name;
            field._OriginalValue = field._Value;
            return field;
        }

        /// <summary>
        /// True when the field is the one parsed from the origin and has not been changed.
        /// </summary>
        internal bool IsUnchanged()
        {
            return _RawLine != null
                && String.Equals(_Name, _OriginalName, StringComparison.Ordinal)
                && String.Equals(_Value, _OriginalValue, StringComparison.Ordinal);
        }

        /// <summary>
        /// The line to write, without its line ending.
        /// </summary>
        internal string ToLine()
        {
            if (IsUnchanged()) return _RawLine!;
            if (IsComment) return _Value.Length == 0 ? ":" : ": " + _Value;
            return _Value.Length == 0 ? _Name : _Name + ": " + _Value;
        }

        #endregion
    }
}
