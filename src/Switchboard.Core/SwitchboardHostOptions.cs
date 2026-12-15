#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Acme;
    using Switchboard.Core.SharedState;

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

        /// <summary>
        /// A shared state store supplied by the host (7.2.0), used instead of the store named by
        /// <c>SharedState.Store</c> for shared rate limits and learned affinity. Null (the default) builds the store from
        /// the settings, as before. The daemon wraps it for telemetry and for <see cref="SharedStateStoreTimeoutMs"/>, and
        /// never disposes it: the host owns its lifetime and must keep it usable until <c>StopAsync</c> or <c>Dispose</c>
        /// returns. With a host store, <c>SharedState.Store</c> and its sub-settings are ignored (one informational log
        /// line names the host store), and the management API reports the store as <c>host:&lt;Name&gt;</c>.
        /// </summary>
        public ISharedStateStore? SharedStateStore { get; set; } = null;

        /// <summary>
        /// A store used only for learned affinity (7.2.0). Null (the default) uses <see cref="SharedStateStore"/> when set,
        /// otherwise the store named by the settings. Lets a host keep rate limit counters in one place and session routes
        /// in another. Never disposed by the daemon.
        /// </summary>
        public ISharedStateStore? LearnedAffinityStore { get; set; } = null;

        /// <summary>
        /// Longest time, in milliseconds, one operation on a host-supplied store may take before it counts as a store
        /// failure. Applies only to <see cref="SharedStateStore"/> and <see cref="LearnedAffinityStore"/>; the built-in
        /// remote stores keep their own <c>TimeoutMs</c>. Default is 500. Minimum is 50. Maximum is 60000. Values are
        /// clamped.
        /// </summary>
        public int SharedStateStoreTimeoutMs
        {
            get => _SharedStateStoreTimeoutMs;
            set => _SharedStateStoreTimeoutMs = Math.Clamp(value, HostSharedStateStore.MinimumTimeoutMs, HostSharedStateStore.MaximumTimeoutMs);
        }

        /// <summary>
        /// A DNS provider supplied by the host for ACME DNS-01 challenges (7.4.0), used instead of the provider named by
        /// <c>Acme.Dns.Provider</c> when <c>Acme.ChallengeType</c> is <c>Dns01</c>. Null (the default) builds the provider
        /// from the settings. The daemon never disposes it; it must stay usable until <c>StopAsync</c> or <c>Dispose</c>
        /// returns. The management API reports it as <c>host:&lt;Name&gt;</c>.
        /// </summary>
        public IDnsProvider? DnsProvider { get; set; } = null;

        /// <summary>
        /// On-demand TLS gate supplied by the host (7.4.0): called with the normalized name a TLS handshake asks for before
        /// a certificate is issued on demand (<c>Certificates.OnDemand</c>); issuance goes ahead only when it returns true.
        /// It runs in addition to <c>OnDemand.AllowedNames</c> and <c>OnDemand.AskUrl</c> (every configured gate must allow
        /// the name). An exception, or no answer within <c>OnDemand.AskTimeoutMs</c>, refuses the name. Called concurrently
        /// and must be thread-safe. Null (the default) adds no gate.
        /// </summary>
        public Func<string, CancellationToken, Task<bool>>? OnDemandTlsAllowed { get; set; } = null;

        #endregion

        #region Private-Members

        private string? _SettingsFilePath = Constants.SettingsFile;
        private int _SharedStateStoreTimeoutMs = HostSharedStateStore.DefaultTimeoutMs;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults, which match a standalone server: start at once, seed the default administrator,
        /// save a generated key, use <see cref="Constants.SettingsFile"/>, and build the shared state store from the
        /// settings.
        /// </summary>
        public SwitchboardHostOptions()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Copy every option, so a later change to this instance does not reach the daemon built from it. The stores, the
        /// DNS provider, and the callback are shared with the copy, not duplicated.
        /// </summary>
        /// <returns>The copy.</returns>
        internal SwitchboardHostOptions Copy()
        {
            return (SwitchboardHostOptions)MemberwiseClone();
        }

        #endregion
    }
}
