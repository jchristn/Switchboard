#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The stored configuration that names one listener (<c>GET /listeners/{id}/references</c>): what a rename of the
    /// listener changes, and the settings-file endpoints that keep it from being renamed through the API. Endpoints
    /// with an empty <c>Listeners</c> list serve every HTTP listener without naming one, so they are not listed. Not
    /// thread safe; a snapshot.
    /// </summary>
    public class ListenerReferences
    {
        #region Public-Members

        /// <summary>
        /// The listener identifier. Default is an empty string. Never null.
        /// </summary>
        public string ListenerId
        {
            get => _ListenerId;
            set => _ListenerId = value ?? "";
        }

        /// <summary>
        /// Identifiers of the database HTTP endpoints whose <c>Listeners</c> list names the listener (compared without
        /// regard to case), in identifier order. A rename updates them. Never null.
        /// </summary>
        public List<string> Endpoints
        {
            get => _Endpoints;
            set => _Endpoints = value ?? new List<string>();
        }

        /// <summary>
        /// Identifiers of the database TCP endpoints whose <c>Listener</c> is the listener, in identifier order. A
        /// rename updates them. Never null.
        /// </summary>
        public List<string> TcpEndpoints
        {
            get => _TcpEndpoints;
            set => _TcpEndpoints = value ?? new List<string>();
        }

        /// <summary>
        /// Identifiers of the settings-file HTTP endpoints that name the listener, in identifier order. While any is
        /// listed, a rename is refused with 409. Never null.
        /// </summary>
        public List<string> SettingsFileEndpoints
        {
            get => _SettingsFileEndpoints;
            set => _SettingsFileEndpoints = value ?? new List<string>();
        }

        /// <summary>
        /// Identifiers of the settings-file TCP endpoints that name the listener, in identifier order. While any is
        /// listed, a rename is refused with 409. Never null.
        /// </summary>
        public List<string> SettingsFileTcpEndpoints
        {
            get => _SettingsFileTcpEndpoints;
            set => _SettingsFileTcpEndpoints = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private string _ListenerId = "";
        private List<string> _Endpoints = new List<string>();
        private List<string> _TcpEndpoints = new List<string>();
        private List<string> _SettingsFileEndpoints = new List<string>();
        private List<string> _SettingsFileTcpEndpoints = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ListenerReferences()
        {
        }

        #endregion
    }
}
