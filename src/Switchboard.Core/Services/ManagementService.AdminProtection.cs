#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using WatsonWebserver.Core;

    /// <summary>
    /// Keeps a caller who is not an administrator from becoming one (7.4.1): granting administrator rights, changing an
    /// administrator's user record, and changing an administrator's credentials need an administrator.
    /// </summary>
    public partial class ManagementService
    {
        #region Private-Methods-AdminProtection

        // True when the caller is an administrator. Otherwise answers 403 and returns false. The caller has already been
        // authenticated and has write access.
        private async Task<bool> RequireAdminRightsAsync(HttpContextBase ctx, string action)
        {
            ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx).ConfigureAwait(false);
            if (principal != null && principal.IsAdmin) return true;
            _Logging.Warn(_Header + "refused: " + (principal == null ? "caller" : principal.Describe) + " is not an administrator and cannot " + action);
            await SendForbidden(ctx, "Only administrators can " + action + ".").ConfigureAwait(false);
            return false;
        }

        // True when the user exists and is an administrator, active or not: an inactive one can be made active again.
        private async Task<bool> IsAdminUserAsync(HttpContextBase ctx, Guid userGuid)
        {
            UserMaster? user = await _Client.Users.GetByGuidAsync(userGuid, ctx.Token).ConfigureAwait(false);
            return user != null && user.IsAdmin;
        }

        // Whether the body is an object with this section, and the section has this property.
        private static bool BodySectionHas(HttpContextBase ctx, string section, string name)
        {
            byte[]? data = ctx.Request.DataAsBytes;
            if (data == null || data.Length < 1) return false;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(data))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                    foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                    {
                        if (!String.Equals(p.Name, section, StringComparison.OrdinalIgnoreCase)) continue;
                        if (p.Value.ValueKind != JsonValueKind.Object) return false;
                        foreach (JsonProperty inner in p.Value.EnumerateObject())
                        {
                            if (String.Equals(inner.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                return false;
            }
            return false;
        }

        #endregion
    }
}
