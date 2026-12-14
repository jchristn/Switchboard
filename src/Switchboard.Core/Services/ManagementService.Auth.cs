#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Telemetry;
    using SwitchboardApiErrorResponse = Switchboard.Core.ApiErrorResponse;

    /// <summary>
    /// Management API sign-in, sessions, user passwords, and credential token reveal.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// Sign-in sessions created by <c>POST /login</c>. Exposed so hosts and tests can inspect sessions or replace
        /// the clock. Never null.
        /// </summary>
        public ManagementSessionStore Sessions
        {
            get => _Sessions;
        }

        /// <summary>
        /// Failed sign-in throttle (per client address and per username). Exposed so hosts and tests can tune the
        /// limits or replace the clock. Never null.
        /// </summary>
        public LoginThrottle LoginThrottle
        {
            get => _LoginThrottle;
        }

        #endregion

        #region Private-Members

        private readonly ManagementSessionStore _Sessions = new ManagementSessionStore();
        private readonly LoginThrottle _LoginThrottle = new LoginThrottle();
        private string _AuthBasePath = "/_sb/v1.0";

        private const string InvalidSignInMessage = "The username or password is incorrect.";

        #endregion

        #region Private-Methods-AuthRoutes

        private void InitializeAuthRoutes(Webserver webserver, string basePath)
        {
            _AuthBasePath = basePath;

            // Sign-in and sessions. Login is unauthenticated; OPTIONS preflight and CORS headers come from the same
            // infrastructure-path handling as every other management route.
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/login", LoginAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/logout", LogoutAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.PUT, basePath + "/me/password", ChangeOwnPasswordAsync);

            // User passwords (administrators)
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/users/{guid}/password", SetUserPasswordAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.POST, basePath + "/users/{guid}/password/reset", ResetUserPasswordAsync);

            // Credential token reveal (administrators)
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.POST, basePath + "/credentials/{guid}/reveal", RevealCredentialAsync);

            // 7.4.0: hash a password for an endpoint's HTTP Basic users (anyone who may change endpoints)
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/auth/basic/hash", HashBasicPasswordAsync);
        }

        #endregion

        #region Private-Methods-Sessions

        private async Task LoginAsync(HttpContextBase ctx)
        {
            try
            {
                LoginRequest? body = await ReadBody<LoginRequest>(ctx).ConfigureAwait(false);
                if (body == null || String.IsNullOrWhiteSpace(body.Username) || String.IsNullOrEmpty(body.Password))
                {
                    SwitchboardTelemetry.RecordManagementLogin(TelemetryLabels.LoginResult.BadRequest);
                    await SendBadRequest(ctx, "Send a JSON body with Username (or email address) and Password.").ConfigureAwait(false);
                    return;
                }

                string username = body.Username.Trim();
                string clientIp = ClientIp(ctx);
                string ipKey = "ip:" + clientIp;
                string userKey = "user:" + username.ToLowerInvariant();

                if (IsSignInThrottled(ipKey, userKey, out int retryAfter))
                {
                    SwitchboardTelemetry.RecordManagementLogin(TelemetryLabels.LoginResult.Throttled);
                    _Logging.Warn(_Header + "sign-in throttled for '" + username + "' from " + clientIp);
                    await SendThrottled(ctx, retryAfter).ConfigureAwait(false);
                    return;
                }

                UserMaster? user = await FindUserForSignInAsync(username, ctx.Token).ConfigureAwait(false);

                // Equal work whether or not the user exists or has a password, so timing does not reveal accounts.
                bool verified = user != null && user.HasPassword
                    ? PasswordHasher.Verify(body.Password, user.PasswordHash)
                    : PasswordHasher.VerifyDummy(body.Password);

                if (!verified || user == null)
                {
                    _LoginThrottle.RecordFailure(ipKey);
                    _LoginThrottle.RecordFailure(userKey);
                    SwitchboardTelemetry.RecordManagementLogin(TelemetryLabels.LoginResult.Failure);
                    AnalyticsRecorder?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.ManagementLoginFailures, null, null, null, null));
                    _Logging.Warn(_Header + "failed sign-in for '" + username + "' from " + clientIp);
                    await SendError(ctx, 401, ApiErrorEnum.AuthenticationFailed, InvalidSignInMessage).ConfigureAwait(false);
                    return;
                }

                if (!user.Active)
                {
                    SwitchboardTelemetry.RecordManagementLogin(TelemetryLabels.LoginResult.Inactive);
                    AnalyticsRecorder?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.ManagementLoginFailures, null, null, null, null));
                    _Logging.Warn(_Header + "sign-in refused for inactive user " + user.Username + " from " + clientIp);
                    await SendError(ctx, 403, ApiErrorEnum.Inactive, "This user is inactive and cannot sign in.").ConfigureAwait(false);
                    return;
                }

                _LoginThrottle.Reset(userKey);

                TimeSpan lifetime = TimeSpan.FromMinutes(_Settings.SessionLifetimeMinutes);
                string token = _Sessions.Create(user.GUID, lifetime, clientIp, out ManagementSession session);

                user.LastLoginUtc = DateTime.UtcNow;
                user = await _Client.Users.UpdateAsync(user, ctx.Token).ConfigureAwait(false);

                SwitchboardTelemetry.RecordManagementLogin(TelemetryLabels.LoginResult.Success);
                AnalyticsRecorder?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.ManagementLogins, null, null, null, null));
                _Logging.Info(_Header + "user " + user.Username + " signed in from " + clientIp + (user.MustChangePassword ? " (password change required)" : ""));

                LoginResponse response = new LoginResponse
                {
                    Token = token,
                    ExpiresUtc = session.ExpiresUtc,
                    MustChangePassword = user.MustChangePassword,
                    UsingDefaultPassword = String.Equals(body.Password, Constants.DefaultAdminPassword, StringComparison.Ordinal),
                    User = user
                };

                AddNoStoreHeaders(ctx);
                await SendOk(ctx, response).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task LogoutAsync(HttpContextBase ctx)
        {
            try
            {
                string? token = ReadBearerToken(ctx);
                ManagementSession? session = token == null ? null : _Sessions.Get(token);
                if (session != null)
                {
                    _Sessions.Revoke(token);
                    _Logging.Info(_Header + "session ended by logout for user " + session.UserGUID);
                    await SendNoContent(ctx).ConfigureAwait(false);
                    return;
                }

                // The admin token and credentials have no session to end.
                ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx).ConfigureAwait(false);
                if (principal == null) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task ChangeOwnPasswordAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx).ConfigureAwait(false);
                if (principal == null) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (principal.AuthMethod != ManagementAuthMethodEnum.Session || principal.User == null || principal.Session == null)
                {
                    await SendForbidden(ctx, "Only a signed-in session (POST " + _AuthBasePath + "/login) can change its own password. Administrators set passwords with PUT " + _AuthBasePath + "/users/{guid}/password.").ConfigureAwait(false);
                    return;
                }

                ChangePasswordRequest? body = await ReadBody<ChangePasswordRequest>(ctx).ConfigureAwait(false);
                if (body == null || String.IsNullOrEmpty(body.CurrentPassword))
                {
                    await SendBadRequest(ctx, "Send a JSON body with CurrentPassword and NewPassword.").ConfigureAwait(false);
                    return;
                }

                UserMaster user = principal.User;
                string clientIp = ClientIp(ctx);
                string ipKey = "ip:" + clientIp;
                string userKey = "user:" + user.Username.ToLowerInvariant();

                if (IsSignInThrottled(ipKey, userKey, out int retryAfter))
                {
                    await SendThrottled(ctx, retryAfter).ConfigureAwait(false);
                    return;
                }

                if (!PasswordHasher.Verify(body.CurrentPassword, user.PasswordHash))
                {
                    _LoginThrottle.RecordFailure(ipKey);
                    _LoginThrottle.RecordFailure(userKey);
                    _Logging.Warn(_Header + "password change for user " + user.Username + " refused: wrong current password");
                    await SendBadRequest(ctx, "The current password is incorrect.").ConfigureAwait(false);
                    return;
                }

                string? problem = PasswordHasher.ValidatePolicy(body.NewPassword);
                if (problem != null) { await SendBadRequest(ctx, problem).ConfigureAwait(false); return; }

                if (PasswordHasher.Verify(body.NewPassword, user.PasswordHash))
                {
                    await SendBadRequest(ctx, "The new password must differ from the current password.").ConfigureAwait(false);
                    return;
                }

                user.PasswordHash = PasswordHasher.Hash(body.NewPassword!);
                user.MustChangePassword = false;
                user.PasswordChangedUtc = DateTime.UtcNow;
                await _Client.Users.UpdateAsync(user, ctx.Token).ConfigureAwait(false);

                // Other sessions of this user end; the session that changed the password stays signed in.
                int ended = _Sessions.RevokeUser(user.GUID, principal.Session.TokenHash);
                _Logging.Info(_Header + "user " + user.Username + " changed their password" + (ended > 0 ? "; ended " + ended + " other session(s)" : ""));
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Passwords

        private async Task SetUserPasswordAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await RequireAdminAsync(ctx, "set user passwords").ConfigureAwait(false);
                if (principal == null) return;

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                SetPasswordRequest? body = await ReadBody<SetPasswordRequest>(ctx).ConfigureAwait(false);
                if (body == null) { await SendBadRequest(ctx, "Send a JSON body with Password and, optionally, MustChangePassword.").ConfigureAwait(false); return; }

                string? problem = PasswordHasher.ValidatePolicy(body.Password);
                if (problem != null) { await SendBadRequest(ctx, problem).ConfigureAwait(false); return; }

                UserMaster? user = await _Client.Users.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (user == null) { await SendNotFound(ctx, "User not found").ConfigureAwait(false); return; }

                user.PasswordHash = PasswordHasher.Hash(body.Password!);
                user.MustChangePassword = body.MustChangePassword;
                user.PasswordChangedUtc = DateTime.UtcNow;
                await _Client.Users.UpdateAsync(user, ctx.Token).ConfigureAwait(false);

                EndUserSessions(user.GUID, "password set");
                _Logging.Info(_Header + "password set for user " + user.Username + " by " + principal.Describe + (user.MustChangePassword ? " (must change at sign-in)" : ""));
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task ResetUserPasswordAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await RequireAdminAsync(ctx, "reset user passwords").ConfigureAwait(false);
                if (principal == null) return;

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                UserMaster? user = await _Client.Users.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (user == null) { await SendNotFound(ctx, "User not found").ConfigureAwait(false); return; }

                string temporary = PasswordGenerator.Generate();
                user.PasswordHash = PasswordHasher.Hash(temporary);
                user.MustChangePassword = true;
                user.PasswordChangedUtc = DateTime.UtcNow;
                await _Client.Users.UpdateAsync(user, ctx.Token).ConfigureAwait(false);

                EndUserSessions(user.GUID, "password reset");
                _Logging.Info(_Header + "password reset for user " + user.Username + " by " + principal.Describe);

                AddNoStoreHeaders(ctx);
                await SendOk(ctx, new PasswordResetResponse
                {
                    UserGUID = user.GUID,
                    TemporaryPassword = temporary,
                    MustChangePassword = true
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Reveal

        private async Task RevealCredentialAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await RequireAdminAsync(ctx, "reveal credential tokens").ConfigureAwait(false);
                if (principal == null) return;

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                Credential? credential = await _Client.Credentials.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (credential == null) { await SendNotFound(ctx, "Credential not found").ConfigureAwait(false); return; }

                if (String.IsNullOrEmpty(credential.BearerTokenEncrypted))
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "This credential's token cannot be recovered because it was created before tokens were stored encrypted. Regenerate the credential to get a new token that can be revealed.").ConfigureAwait(false);
                    return;
                }

                TokenCipher? cipher = _Client.TokenCipher;
                if (cipher == null)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "This credential's token cannot be recovered because no valid Management.SecretEncryptionKey is configured. Restore the key, or regenerate the credential.").ConfigureAwait(false);
                    return;
                }

                string token;
                try
                {
                    token = cipher.Decrypt(credential.BearerTokenEncrypted, credential.GUID);
                }
                catch (CryptographicException)
                {
                    _Logging.Warn(_Header + "credential " + credential.GUID + " token could not be decrypted; the secret encryption key has changed");
                    await SendError(ctx, 409, ApiErrorEnum.Conflict, "This credential's token cannot be recovered because Management.SecretEncryptionKey changed since it was stored. Restore the previous key, or regenerate the credential.").ConfigureAwait(false);
                    return;
                }

                _Logging.Info(_Header + "credential " + credential.GUID + " (" + (credential.Name ?? "unnamed") + ") token revealed by " + principal.Describe);

                AddNoStoreHeaders(ctx);
                await SendOk(ctx, new CredentialRevealResponse
                {
                    CredentialGUID = credential.GUID,
                    BearerToken = token,
                    RevealedUtc = DateTime.UtcNow
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task HashBasicPasswordAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot hash passwords").ConfigureAwait(false); return; }

                BasicPasswordHashRequest? body = await ReadBody<BasicPasswordHashRequest>(ctx).ConfigureAwait(false);
                if (body == null) { await SendBadRequest(ctx, "Send a JSON body with Password.").ConfigureAwait(false); return; }

                string? problem = PasswordHasher.ValidatePolicy(body.Password);
                if (problem != null) { await SendBadRequest(ctx, problem).ConfigureAwait(false); return; }

                string hash = BasicAuthenticator.HashPassword(body.Password!);
                AddNoStoreHeaders(ctx);
                await SendOk(ctx, new BasicPasswordHashResponse
                {
                    PasswordHash = hash,
                    Algorithm = "pbkdf2-sha256",
                    Iterations = PasswordHasher.DefaultIterations
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Principal

        private static string? ReadBearerToken(HttpContextBase ctx)
        {
            string? authHeader = ctx.Request.Headers.Get("Authorization");
            if (String.IsNullOrWhiteSpace(authHeader)) return null;
            if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
            string token = authHeader.Substring(7).Trim();
            return String.IsNullOrWhiteSpace(token) ? null : token;
        }

        private bool IsAdminToken(string token)
        {
            string? adminToken = _Settings.AdminToken;
            return !String.IsNullOrWhiteSpace(adminToken) && PasswordHasher.FixedTimeEquals(token, adminToken);
        }

        private Task<ManagementPrincipal?> ResolvePrincipalAsync(HttpContextBase ctx)
        {
            return ResolvePrincipalAsync(ctx, ctx.Token);
        }

        private async Task<ManagementPrincipal?> ResolvePrincipalAsync(HttpContextBase ctx, CancellationToken cancel)
        {
            string? token = ReadBearerToken(ctx);
            if (token != null)
            {
                if (IsAdminToken(token))
                    return new ManagementPrincipal { AuthMethod = ManagementAuthMethodEnum.AdminToken, IsAdmin = true };

                ManagementSession? session = token.StartsWith(ManagementSessionStore.TokenPrefix, StringComparison.Ordinal) ? _Sessions.Get(token) : null;
                if (session != null)
                {
                    UserMaster? user = await _Client.Users.GetByGuidAsync(session.UserGUID, cancel).ConfigureAwait(false);
                    if (user != null && user.Active)
                    {
                        return new ManagementPrincipal
                        {
                            AuthMethod = ManagementAuthMethodEnum.Session,
                            User = user,
                            Session = session,
                            IsAdmin = user.IsAdmin
                        };
                    }

                    EndUserSessions(session.UserGUID, user == null ? "deleted" : "deactivated");
                }
                else
                {
                    // A credential scoped as a gateway API key (ApiKeyEndpoints) never grants management access.
                    Credential? credential = await _Client.Credentials.ValidateBearerTokenAsync(token, cancel).ConfigureAwait(false);
                    if (credential != null && credential.ApiKeyEndpoints.Count == 0)
                    {
                        UserMaster? owner = await _Client.Users.GetByGuidAsync(credential.UserGUID, cancel).ConfigureAwait(false);
                        if (owner != null && owner.Active)
                        {
                            return new ManagementPrincipal
                            {
                                AuthMethod = ManagementAuthMethodEnum.Credential,
                                User = owner,
                                Credential = credential,
                                IsAdmin = owner.IsAdmin,
                                IsReadOnly = credential.IsReadOnly
                            };
                        }
                    }
                }
            }

            if (!_Settings.RequireAuthentication)
                return new ManagementPrincipal { AuthMethod = ManagementAuthMethodEnum.None, IsAdmin = true };

            return null;
        }

        private async Task<ManagementPrincipal?> RequireAdminAsync(HttpContextBase ctx, string action)
        {
            ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx).ConfigureAwait(false);
            if (principal == null)
            {
                await SendUnauthorized(ctx).ConfigureAwait(false);
                return null;
            }

            if (principal.MustChangePassword)
            {
                await SendPasswordChangeRequired(ctx).ConfigureAwait(false);
                return null;
            }

            if (principal.IsReadOnly)
            {
                await SendForbidden(ctx, "Read-only credentials cannot " + action + ".").ConfigureAwait(false);
                return null;
            }

            if (!principal.IsAdmin)
            {
                await SendForbidden(ctx, "Only administrators can " + action + ".").ConfigureAwait(false);
                return null;
            }

            return principal;
        }

        private bool TryAuthenticateSession(HttpContextBase ctx, string token, out bool allowed)
        {
            allowed = false;
            if (!token.StartsWith(ManagementSessionStore.TokenPrefix, StringComparison.Ordinal)) return false;

            ManagementSession? session = _Sessions.Get(token);
            if (session == null) return false;

            UserMaster? user = _Client.Users.GetByGuidAsync(session.UserGUID, ctx.Token).GetAwaiter().GetResult();
            if (user == null || !user.Active)
            {
                EndUserSessions(session.UserGUID, user == null ? "deleted" : "deactivated");
                return true;
            }

            allowed = !user.MustChangePassword || IsPasswordChangeExempt(ctx);
            return true;
        }

        private bool IsPasswordChangeBlocked(HttpContextBase ctx)
        {
            string? token = ReadBearerToken(ctx);
            if (token == null || !token.StartsWith(ManagementSessionStore.TokenPrefix, StringComparison.Ordinal)) return false;

            ManagementSession? session = _Sessions.Get(token);
            if (session == null) return false;

            UserMaster? user = _Client.Users.GetByGuidAsync(session.UserGUID, ctx.Token).GetAwaiter().GetResult();
            return user != null && user.Active && user.MustChangePassword && !IsPasswordChangeExempt(ctx);
        }

        private bool IsPasswordChangeExempt(HttpContextBase ctx)
        {
            string path = (ctx.Request.Url?.RawWithoutQuery ?? "").TrimEnd('/');
            HttpMethod method = ctx.Request.Method;
            if (method == HttpMethod.GET && path.Equals(_AuthBasePath + "/me", StringComparison.OrdinalIgnoreCase)) return true;
            if (method == HttpMethod.PUT && path.Equals(_AuthBasePath + "/me/password", StringComparison.OrdinalIgnoreCase)) return true;
            if (method == HttpMethod.POST && path.Equals(_AuthBasePath + "/logout", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private string? DescribeSessionFailure(string token)
        {
            if (!token.StartsWith(ManagementSessionStore.TokenPrefix, StringComparison.Ordinal)) return null;
            if (_Sessions.Get(token) != null) return null;
            return "The sign-in session has expired or was ended. Sign in again.";
        }

        #endregion

        #region Private-Methods-AuthHelpers

        private async Task<UserMaster?> FindUserForSignInAsync(string username, CancellationToken token)
        {
            UserMaster? user = await _Client.Users.GetByUsernameAsync(username, token).ConfigureAwait(false);
            if (user != null) return user;
            return await _Client.Users.GetByEmailAsync(username, token).ConfigureAwait(false);
        }

        private bool IsSignInThrottled(string ipKey, string userKey, out int retryAfterSeconds)
        {
            bool ipBlocked = _LoginThrottle.IsBlocked(ipKey, out int ipRetry);
            bool userBlocked = _LoginThrottle.IsBlocked(userKey, out int userRetry);
            retryAfterSeconds = Math.Max(ipRetry, userRetry);
            return ipBlocked || userBlocked;
        }

        private string ClientIp(HttpContextBase ctx)
        {
            string? peer = ctx.Request.Source?.IpAddress;
            if (_SwitchboardSettings?.Forwarding != null)
            {
                ResolvedClient client = ClientAddressResolver.Resolve(
                    peer,
                    "http",
                    ctx.Request.Headers,
                    _SwitchboardSettings.Forwarding,
                    new IpAddressMatcher(_SwitchboardSettings.Forwarding.TrustedProxies));
                if (!String.IsNullOrEmpty(client.ClientIp)) return client.ClientIp;
            }

            return String.IsNullOrEmpty(peer) ? "unknown" : peer;
        }

        private void EndUserSessions(Guid userGuid, string reason)
        {
            int ended = _Sessions.RevokeUser(userGuid);
            if (ended > 0) _Logging.Info(_Header + "ended " + ended + " session(s) for user " + userGuid + " (" + reason + ")");
        }

        private static void ClearPasswordFields(UserMaster user)
        {
            user.PasswordHash = null;
            user.MustChangePassword = false;
            user.PasswordChangedUtc = null;
        }

        private async Task PreservePasswordFieldsAsync(UserMaster user, CancellationToken token)
        {
            // Passwords change only through the password routes; a user update keeps the stored password state.
            UserMaster? existing = await _Client.Users.GetByGuidAsync(user.GUID, token).ConfigureAwait(false);
            if (existing == null)
            {
                ClearPasswordFields(user);
                return;
            }

            user.PasswordHash = existing.PasswordHash;
            user.MustChangePassword = existing.MustChangePassword;
            user.PasswordChangedUtc = existing.PasswordChangedUtc;
        }

        private void PreserveCredentialToken(Credential credential, Credential existing)
        {
            // An update without a BearerToken keeps the stored token. One with a token sets it (and stores it
            // encrypted when a key is available, so it can be revealed).
            if (String.IsNullOrEmpty(credential.BearerToken))
            {
                credential.BearerTokenHash = existing.BearerTokenHash;
                credential.BearerTokenEncrypted = existing.BearerTokenEncrypted;
                return;
            }

            string hash = Credential.ComputeTokenHash(credential.BearerToken);
            credential.BearerTokenHash = hash;
            TokenCipher? cipher = _Client.TokenCipher;
            if (cipher != null)
                credential.BearerTokenEncrypted = cipher.Encrypt(credential.BearerToken, credential.GUID);
            else if (String.Equals(hash, existing.BearerTokenHash, StringComparison.Ordinal))
                credential.BearerTokenEncrypted = existing.BearerTokenEncrypted;
            else
                credential.BearerTokenEncrypted = null;
        }

        private static void AddNoStoreHeaders(HttpContextBase ctx)
        {
            ctx.Response.Headers.Set("Cache-Control", "no-store");
            ctx.Response.Headers.Add("Pragma", "no-cache");
        }

        private async Task SendError(HttpContextBase ctx, int statusCode, ApiErrorEnum error, string description)
        {
            SwitchboardApiErrorResponse body = new SwitchboardApiErrorResponse(error, description: description);
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.Send(JsonSerializer.Serialize(body, _JsonOptions)).ConfigureAwait(false);
        }

        private Task SendPasswordChangeRequired(HttpContextBase ctx)
        {
            return SendError(ctx, 403, ApiErrorEnum.PasswordChangeRequired, "Change your password with PUT " + _AuthBasePath + "/me/password before using the management API.");
        }

        private async Task SendThrottled(HttpContextBase ctx, int retryAfterSeconds)
        {
            ctx.Response.Headers.Add("Retry-After", retryAfterSeconds.ToString(CultureInfo.InvariantCulture));
            await SendError(ctx, 429, ApiErrorEnum.SlowDown, "Too many failed sign-in attempts. Try again in " + retryAfterSeconds + " seconds.").ConfigureAwait(false);
        }

        #endregion
    }
}
