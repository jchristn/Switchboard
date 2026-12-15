#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Switchboard.Core.Scripting;
    using Switchboard.Core.Settings;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Management API for scripts (7.5.0): the state of the interpreters and scripts. Read only: scripts and their settings
    /// come from the server's disk, because they run with the permissions of the server.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// What runs the scripts. Null when nothing does; the status route then lists the configured scripts as not loaded.
        /// </summary>
        public IScriptHost? ScriptHost { get; set; } = null;

        #endregion

        #region Private-Methods-ScriptRoutes

        private void InitializeScriptRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/scripts", GetScriptsAsync);
        }

        private async Task GetScriptsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                ScriptingStatus? status = ScriptHost?.GetStatus();
                if (status == null)
                {
                    status = new ScriptingStatus();
                    if (_SwitchboardSettings != null)
                        foreach (ScriptSettings script in _SwitchboardSettings.Scripting.Scripts.Where(s => s != null))
                            status.Scripts.Add(new ScriptStatus(script));
                }

                await SendOk(ctx, status).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private bool IsCurrentScripting(ScriptingSettings incoming)
        {
            string current = JsonSerializer.Serialize(BuildSettingsView().Scripting, _JsonOptions);
            return String.Equals(current, JsonSerializer.Serialize(incoming, _JsonOptions), StringComparison.Ordinal);
        }

        private static void MaskScriptingVariables(ScriptingSettings scripting)
        {
            foreach (ScriptLanguageSettings language in new ScriptLanguageSettings[] { scripting.Python, scripting.JavaScript, scripting.CSharp })
                foreach (string name in language.EnvironmentVariables.Keys.ToList())
                    if (language.EnvironmentVariables[name] != null) language.EnvironmentVariables[name] = MaskValue;
        }

        #endregion
    }
}
