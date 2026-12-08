#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What one listener rename changed in the database: the HTTP endpoints and TCP endpoints whose stored reference
    /// was changed from <see cref="From"/> to <see cref="To"/>. Returned by <c>PUT /settings</c> in
    /// <c>listenerRenames</c>. Not thread safe; a snapshot.
    /// </summary>
    public class ListenerRenameResult
    {
        #region Public-Members

        /// <summary>
        /// The listener's previous identifier. Default is an empty string. Never null.
        /// </summary>
        public string From
        {
            get => _From;
            set => _From = value ?? "";
        }

        /// <summary>
        /// The listener's new identifier. Default is an empty string. Never null.
        /// </summary>
        public string To
        {
            get => _To;
            set => _To = value ?? "";
        }

        /// <summary>
        /// Number of HTTP endpoints whose <c>Listeners</c> list was updated (the length of <see cref="Endpoints"/>).
        /// </summary>
        public int EndpointsUpdated
        {
            get => _Endpoints.Count;
        }

        /// <summary>
        /// Number of TCP endpoints whose <c>Listener</c> was updated (the length of <see cref="TcpEndpoints"/>).
        /// </summary>
        public int TcpEndpointsUpdated
        {
            get => _TcpEndpoints.Count;
        }

        /// <summary>
        /// Identifiers of the HTTP endpoints whose <c>Listeners</c> list was updated, in identifier order. Never null.
        /// </summary>
        public List<string> Endpoints
        {
            get => _Endpoints;
            set => _Endpoints = value ?? new List<string>();
        }

        /// <summary>
        /// Identifiers of the TCP endpoints whose <c>Listener</c> was updated, in identifier order. Never null.
        /// </summary>
        public List<string> TcpEndpoints
        {
            get => _TcpEndpoints;
            set => _TcpEndpoints = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private string _From = "";
        private string _To = "";
        private List<string> _Endpoints = new List<string>();
        private List<string> _TcpEndpoints = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ListenerRenameResult()
        {
        }

        #endregion
    }
}
