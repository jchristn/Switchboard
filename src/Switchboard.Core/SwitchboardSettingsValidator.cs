#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Checks a whole settings object without starting anything (7.4.0): no socket is bound, no port is probed, and no
    /// database is opened. It runs the checks startup and the management API run: the deprecated sections startup
    /// applies (reported as <see cref="CodeDeprecatedSetting"/> warnings), the listener and management listener rules
    /// (<c>ListenerValidator</c> codes), identifiers and rewrite patterns, and every check behind
    /// <c>POST /config/validate</c> for the origins, endpoints, and TCP endpoints in the settings, plus the global
    /// policies <c>PUT /settings</c> refuses (<see cref="CodeInvalidGlobalPolicy"/>, <see cref="CodeInvalidAcmeSettings"/>).
    /// The port-in-use probe (<c>ListenerPortInUse</c>) is not run. Resources stored only in the database are not seen.
    /// Used by the standalone server's <c>validate</c> command. Stateless and thread safe; the settings object must not
    /// be changed by another thread during the call.
    /// </summary>
    public static class SwitchboardSettingsValidator
    {
        #region Public-Members

        /// <summary>
        /// Warning code for a deprecated settings section that startup still reads (the v6 <c>Webserver</c> section,
        /// <c>Listeners.ShutdownTimeoutMs</c>).
        /// </summary>
        public const string CodeDeprecatedSetting = "DeprecatedSetting";

        /// <summary>
        /// Error code for a problem in the global policies (<c>Forwarding</c>, <c>Cors</c>, <c>ErrorResponses</c>), which
        /// <c>PUT /settings</c> refuses with 400 and startup logs as a warning.
        /// </summary>
        public const string CodeInvalidGlobalPolicy = "InvalidGlobalPolicy";

        /// <summary>
        /// Error code for a problem in the <c>Acme</c> settings, which <c>PUT /settings</c> refuses with 400.
        /// </summary>
        public const string CodeInvalidAcmeSettings = "InvalidAcmeSettings";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check a settings object. Errors are problems that stop startup or that the management API would refuse;
        /// warnings are what startup logs and runs with anyway.
        /// The deprecated sections are applied to <paramref name="settings"/> as startup applies them (the v6 <c>Webserver</c>
        /// section sets the management bind settings; <c>Listeners.ShutdownTimeoutMs</c> sets
        /// <c>Shutdown.DrainTimeoutMs</c>), so the object is changed the same way a start would change it.
        /// </summary>
        /// <param name="settings">Settings. Cannot be null.</param>
        /// <param name="callbacks">The callbacks hook keys are resolved against (<c>HookHandlerNotRegistered</c> warnings);
        /// null reports every named hook key as unresolved, which is what the standalone server, which registers no hooks,
        /// would find.</param>
        /// <returns>Errors and warnings, in the order the checks run. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public static List<ConfigurationIssue> Validate(SwitchboardSettings settings, SwitchboardCallbacks? callbacks = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();

            string? legacyWebserver = settings.ApplyLegacyWebserver();
            if (legacyWebserver != null) issues.Add(new ConfigurationIssue(CodeDeprecatedSetting, legacyWebserver, true));
            string? legacyShutdown = settings.ApplyLegacyShutdownTimeout();
            if (legacyShutdown != null) issues.Add(new ConfigurationIssue(CodeDeprecatedSetting, legacyShutdown, true));

            // Without callbacks the settings are judged on their own, and the scripts in them are handlers (7.5.0).
            if (callbacks == null)
            {
                callbacks = new SwitchboardCallbacks();
                foreach (ScriptSettings script in settings.Scripting.Scripts)
                    if (script != null && HookKeyRules.IsValid(script.Name))
                        callbacks.DecisionHandlers[script.Name] = (context, token) => Task.FromResult(GatewayDecision.Continue());
            }

            SwitchboardConfiguration configuration = SwitchboardConfiguration.FromSettings(settings);
            issues.AddRange(ConfigurationProjection.CheckIdentifiers(configuration));

            // Rows need an identifier; the entries without one are reported above.
            configuration.Origins.RemoveAll(o => o == null || String.IsNullOrWhiteSpace(o.Identifier));
            configuration.Endpoints.RemoveAll(e => e == null || String.IsNullOrWhiteSpace(e.Identifier));
            configuration.TcpEndpoints.RemoveAll(t => t == null || String.IsNullOrWhiteSpace(t.Identifier));
            ConfigurationReplacement rows = ConfigurationProjection.ToRows(configuration, DateTime.UtcNow);
            issues.AddRange(ConfigurationValidator.Validate(
                rows.Endpoints, rows.Origins, rows.Routes, rows.Mappings, rows.TcpEndpoints, settings, callbacks));

            foreach (string problem in PolicyValidator.ValidateGlobal(settings.Forwarding, settings.Cors, settings.ErrorResponses))
                issues.Add(new ConfigurationIssue(CodeInvalidGlobalPolicy, problem, false));
            foreach (string problem in PolicyValidator.ValidateAcme(settings.Acme))
                issues.Add(new ConfigurationIssue(CodeInvalidAcmeSettings, problem, false));
            foreach (string problem in PolicyValidator.ValidateAcmeDns(settings.Acme))
                issues.Add(new ConfigurationIssue(CodeInvalidAcmeSettings, problem, false));
            issues.AddRange(ScriptingSettingsValidator.Validate(settings.Scripting));

            return issues;
        }

        #endregion
    }
}
