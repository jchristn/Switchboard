#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// One listener rename sent with <c>PUT /settings</c> in <c>ListenerRenames</c>: the listener stored as
    /// <see cref="From"/> is the one the body lists as <see cref="To"/>. Every stored reference to <see cref="From"/>
    /// (HTTP endpoints' <c>Listeners</c> lists and TCP endpoints' <c>Listener</c>) is changed to <see cref="To"/> in one
    /// transaction with the settings change. Not thread safe.
    /// </summary>
    public class ListenerRename
    {
        #region Public-Members

        /// <summary>
        /// The listener's current identifier, trimmed. Default is an empty string. Never null.
        /// </summary>
        public string From
        {
            get => _From;
            set => _From = value?.Trim() ?? "";
        }

        /// <summary>
        /// The listener's new identifier, trimmed. Default is an empty string. Never null.
        /// </summary>
        public string To
        {
            get => _To;
            set => _To = value?.Trim() ?? "";
        }

        #endregion

        #region Private-Members

        private string _From = "";
        private string _To = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ListenerRename()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="from">Current identifier; null is treated as empty.</param>
        /// <param name="to">New identifier; null is treated as empty.</param>
        public ListenerRename(string? from, string? to)
        {
            From = from ?? "";
            To = to ?? "";
        }

        #endregion
    }
}
