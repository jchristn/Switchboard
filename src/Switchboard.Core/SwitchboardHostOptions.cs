#nullable enable

namespace Switchboard.Core
{
    using System;

    /// <summary>
    /// How an application hosts a <see cref="SwitchboardDaemon"/> (7.1.0). The defaults reproduce the behavior of the
    /// <see cref="SwitchboardDaemon(SwitchboardSettings)"/> constructor exactly, so only the options a host changes
    /// differ from a standalone server. Read once by the daemon's constructor; changing an instance afterwards has no
    /// effect on a daemon already built from it. Not thread safe.
    /// </summary>
    public class SwitchboardHostOptions
    {
        #region Public-Members

        /// <summary>
        /// True (the default) to bind every listener and start every background service in the constructor, as
        /// <see cref="SwitchboardDaemon(SwitchboardSettings)"/> does. False to have the constructor validate the
        /// settings, open the database, seed and import, and stop there: nothing listens and no background loop runs
        /// until <see cref="SwitchboardDaemon.StartAsync"/>. Use false to assign
        /// <see cref="SwitchboardDaemon.Callbacks"/> before the first connection can arrive.
        /// </summary>
        public bool AutoStart { get; set; } = true;

        /// <summary>
        /// True (the default) to create the default administrator (user <see cref="Constants.DefaultAdminUsername"/>
        /// with the documented default password, and a credential with bearer token
        /// <see cref="Constants.DefaultAdminToken"/>) when the database has no users. False to create no user, no
        /// credential, and no token. With false and <c>Management.Enable</c> true, <c>Management.AdminToken</c> must be
        /// set to a value other than <see cref="Constants.DefaultAdminToken"/> (and not only whitespace), or the constructor
        /// throws <see cref="Settings.ManagementConfigurationException"/>. False does not remove a default administrator or
        /// credential that an earlier start created in the same database: they keep working, and the constructor logs a
        /// warning while the user has the default password or the credential accepts the default token.
        /// </summary>
        public bool SeedDefaultAdmin { get; set; } = true;

        /// <summary>
        /// True (the default) to write a generated <c>Management.SecretEncryptionKey</c> into the settings file at
        /// <see cref="SettingsFilePath"/> when that file exists, so stored credential tokens can still be revealed after a
        /// restart. False to keep a generated key in memory only (the live settings still carry it, and a warning says
        /// it was not saved). A key the settings already carry is never written.
        /// </summary>
        public bool PersistGeneratedSecrets { get; set; } = true;

        /// <summary>
        /// The settings file the daemon may read and write. Defaults to <see cref="Constants.SettingsFile"/> as it is when
        /// the options are created (<c>./sb.json</c> unless a host changed it). Null disables every settings-file read and
        /// write: no generated key is saved, and <c>PUT /settings</c> is refused with <c>409 SettingsFileDisabled</c>
        /// (the changes it would make could not survive a restart). The origins, endpoints, TCP endpoints, and blocked
        /// headers in the <see cref="SwitchboardSettings"/> object are still copied into the database at construction, as
        /// they are for a settings file; that copy reads no file. Null, empty, and white-space values are stored as null.
        /// </summary>
        public string? SettingsFilePath
        {
            get => _SettingsFilePath;
            set => _SettingsFilePath = String.IsNullOrWhiteSpace(value) ? null : value;
        }

        #endregion

        #region Private-Members

        private string? _SettingsFilePath = Constants.SettingsFile;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults, which match a standalone server: start at once, seed the default administrator,
        /// save a generated key, and use <see cref="Constants.SettingsFile"/>.
        /// </summary>
        public SwitchboardHostOptions()
        {
        }

        #endregion
    }
}
