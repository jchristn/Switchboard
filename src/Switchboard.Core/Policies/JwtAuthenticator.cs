#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Claims;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.IdentityModel.JsonWebTokens;
    using Microsoft.IdentityModel.Tokens;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Validates JWT bearer tokens: signature (JWKS and/or HMAC secret), lifetime, issuer, audience, and
    /// required claims. JWKS documents are cached per URL, refreshed on schedule, and refreshed early (at most
    /// every 30 seconds) when a token names an unknown key. Thread-safe.
    /// </summary>
    public class JwtAuthenticator : IDisposable
    {
        #region Private-Members

        private readonly Func<string, CancellationToken, Task<string>> _JwksFetcher;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, JwksEntry> _Jwks = new ConcurrentDictionary<string, JwksEntry>(StringComparer.Ordinal);
        private readonly JsonWebTokenHandler _Handler = new JsonWebTokenHandler();
        private HttpClient? _HttpClient = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, fetching JWKS documents over HTTP.
        /// </summary>
        public JwtAuthenticator()
        {
            _HttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            HttpClient client = _HttpClient;
            _JwksFetcher = (url, token) => client.GetStringAsync(url, token);
            _Clock = () => DateTime.UtcNow;
        }

        /// <summary>
        /// Instantiate with a custom JWKS fetcher and clock, for testing.
        /// </summary>
        /// <param name="jwksFetcher">Returns the JWKS JSON for a URL.</param>
        /// <param name="clock">Returns the current UTC time; may be null for the system clock.</param>
        /// <exception cref="ArgumentNullException">Thrown when jwksFetcher is null.</exception>
        public JwtAuthenticator(Func<string, CancellationToken, Task<string>> jwksFetcher, Func<DateTime>? clock = null)
        {
            _JwksFetcher = jwksFetcher ?? throw new ArgumentNullException(nameof(jwksFetcher));
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a bearer token from the <c>Authorization</c> header.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <returns>The token, or null.</returns>
        public static string? ReadBearerToken(RequestFacts? facts)
        {
            string? auth = facts?.Headers.Get("authorization");
            if (String.IsNullOrWhiteSpace(auth)) return null;
            string a = auth.Trim();
            if (!a.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
            string token = a.Substring(7).Trim();
            return token.Length == 0 ? null : token;
        }

        /// <summary>
        /// Decode a signing secret: <c>base64:</c> prefixed values are Base64, others UTF-8.
        /// </summary>
        /// <param name="secret">Secret; may be null.</param>
        /// <returns>Key bytes, or null when the secret is empty or malformed.</returns>
        public static byte[]? DecodeSecret(string? secret)
        {
            if (String.IsNullOrEmpty(secret)) return null;
            if (secret.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return Convert.FromBase64String(secret.Substring(7));
                }
                catch (FormatException)
                {
                    return null;
                }
            }
            return Encoding.UTF8.GetBytes(secret);
        }

        /// <summary>
        /// Validate the bearer token on a request.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="settings">JWT settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcome; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public async Task<AuthenticationOutcome> AuthenticateAsync(RequestFacts? facts, JwtAuthSettings settings, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            string? jwt = ReadBearerToken(facts);
            if (jwt == null) return AuthenticationOutcome.Fail("Bearer token is missing.", "Bearer", TelemetryLabels.AuthReason.Missing);
            return await ValidateAsync(jwt, settings, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Validate a token.
        /// </summary>
        /// <param name="jwt">Compact JWT.</param>
        /// <param name="settings">JWT settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcome; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public async Task<AuthenticationOutcome> ValidateAsync(string? jwt, JwtAuthSettings settings, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (String.IsNullOrWhiteSpace(jwt)) return AuthenticationOutcome.Fail("Bearer token is missing.", "Bearer", TelemetryLabels.AuthReason.Missing);

            TokenValidationResult result = await ValidateOnceAsync(jwt, settings, false, token).ConfigureAwait(false);
            if (!result.IsValid
                && result.Exception is SecurityTokenSignatureKeyNotFoundException
                && !String.IsNullOrWhiteSpace(settings.JwksUrl))
            {
                result = await ValidateOnceAsync(jwt, settings, true, token).ConfigureAwait(false);
            }

            if (!result.IsValid)
            {
                bool expired = result.Exception is SecurityTokenExpiredException;
                string reason = expired ? "Token has expired." : DescribeFailure(result.Exception);
                AuthenticationOutcome fail = AuthenticationOutcome.Fail(reason, "Bearer error=\"invalid_token\", error_description=\"" + reason.Replace("\"", "'") + "\"", FailureCode(result.Exception));
                fail.Expired = expired;
                return fail;
            }

            Dictionary<string, string> claims = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (IGrouping<string, Claim> group in result.ClaimsIdentity.Claims.GroupBy(c => c.Type))
                claims[group.Key] = String.Join(",", group.Select(c => c.Value));

            foreach (KeyValuePair<string, string> required in settings.RequiredClaims)
            {
                if (String.IsNullOrWhiteSpace(required.Key)) continue;
                List<string> values = result.ClaimsIdentity.Claims.Where(c => c.Type == required.Key).Select(c => c.Value).ToList();
                if (values.Count == 0)
                    return AuthenticationOutcome.Fail("Required claim '" + required.Key + "' is missing.", "Bearer error=\"insufficient_scope\"", TelemetryLabels.AuthReason.Claim);
                string expected = required.Value ?? "*";
                if (expected != "*" && !values.Any(v => v == expected || v.Split(' ').Contains(expected)))
                    return AuthenticationOutcome.Fail("Required claim '" + required.Key + "' does not have the expected value.", "Bearer error=\"insufficient_scope\"", TelemetryLabels.AuthReason.Claim);
            }

            claims.TryGetValue(settings.IdentityClaim, out string? identity);
            return AuthenticationOutcome.Succeed(identity, "Jwt", claims);
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">True when disposing managed resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;
            if (disposing)
            {
                _HttpClient?.Dispose();
                _HttpClient = null;
            }
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private async Task<TokenValidationResult> ValidateOnceAsync(string jwt, JwtAuthSettings settings, bool forceRefresh, CancellationToken token)
        {
            List<SecurityKey> keys = new List<SecurityKey>();

            byte[]? secret = DecodeSecret(settings.SigningKey);
            if (secret != null && secret.Length > 0) keys.Add(new SymmetricSecurityKey(secret));

            if (!String.IsNullOrWhiteSpace(settings.JwksUrl))
            {
                IList<SecurityKey>? jwksKeys = await GetJwksKeysAsync(settings.JwksUrl.Trim(), settings.JwksRefreshSeconds, forceRefresh, token).ConfigureAwait(false);
                if (jwksKeys != null) keys.AddRange(jwksKeys);
            }

            TokenValidationParameters parameters = new TokenValidationParameters
            {
                ValidateIssuer = settings.ValidIssuers.Count > 0,
                ValidIssuers = settings.ValidIssuers,
                ValidateAudience = settings.ValidAudiences.Count > 0,
                ValidAudiences = settings.ValidAudiences,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = keys,
                ClockSkew = TimeSpan.FromSeconds(settings.ClockSkewSeconds),
                LifetimeValidator = (notBefore, expires, securityToken, p) =>
                {
                    DateTime now = _Clock();
                    TimeSpan skew = TimeSpan.FromSeconds(settings.ClockSkewSeconds);
                    if (!expires.HasValue) throw new SecurityTokenNoExpirationException("Token has no expiration.");
                    if (notBefore.HasValue && now + skew < notBefore.Value.ToUniversalTime())
                        throw new SecurityTokenNotYetValidException("Token is not yet valid.");
                    if (expires.HasValue && now - skew >= expires.Value.ToUniversalTime())
                        throw new SecurityTokenExpiredException("Token has expired.");
                    return true;
                }
            };

            if (settings.AllowedAlgorithms.Count > 0) parameters.ValidAlgorithms = settings.AllowedAlgorithms;

            try
            {
                return await _Handler.ValidateTokenAsync(jwt, parameters).ConfigureAwait(false);
            }
            catch (Exception e) when (e is ArgumentException || e is SecurityTokenException)
            {
                return new TokenValidationResult { IsValid = false, Exception = e };
            }
        }

        private async Task<IList<SecurityKey>?> GetJwksKeysAsync(string url, int refreshSeconds, bool forceRefresh, CancellationToken token)
        {
            DateTime now = _Clock();
            JwksEntry entry = _Jwks.GetOrAdd(url, _ => new JwksEntry());

            bool stale = entry.Keys == null || (now - entry.FetchedUtc).TotalSeconds >= refreshSeconds;
            bool earlyRefreshAllowed = (now - entry.LastAttemptUtc).TotalSeconds >= 30;
            if (!stale && !(forceRefresh && earlyRefreshAllowed)) return entry.Keys;
            if (entry.Keys != null && !earlyRefreshAllowed) return entry.Keys;

            await entry.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                now = _Clock();
                stale = entry.Keys == null || (now - entry.FetchedUtc).TotalSeconds >= refreshSeconds;
                earlyRefreshAllowed = (now - entry.LastAttemptUtc).TotalSeconds >= 30;
                if (!stale && !(forceRefresh && earlyRefreshAllowed)) return entry.Keys;
                if (entry.Keys != null && !earlyRefreshAllowed) return entry.Keys;

                entry.LastAttemptUtc = now;
                try
                {
                    string json = await _JwksFetcher(url, token).ConfigureAwait(false);
                    JsonWebKeySet set = new JsonWebKeySet(json);
                    entry.Keys = set.GetSigningKeys();
                    entry.FetchedUtc = now;
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is ArgumentException || e is System.Text.Json.JsonException || e is InvalidOperationException)
                {
                    // Keep serving the last good key set when a refresh fails.
                }
                return entry.Keys;
            }
            finally
            {
                entry.Gate.Release();
            }
        }

        private static string FailureCode(Exception? e)
        {
            switch (e)
            {
                case SecurityTokenExpiredException:
                    return TelemetryLabels.AuthReason.Expired;
                case SecurityTokenNotYetValidException:
                    return TelemetryLabels.AuthReason.NotYetValid;
                case SecurityTokenInvalidIssuerException:
                    return TelemetryLabels.AuthReason.Issuer;
                case SecurityTokenInvalidAudienceException:
                    return TelemetryLabels.AuthReason.Audience;
                case SecurityTokenSignatureKeyNotFoundException:
                case SecurityTokenInvalidSignatureException:
                case SecurityTokenInvalidAlgorithmException:
                    return TelemetryLabels.AuthReason.Signature;
                case SecurityTokenMalformedException:
                    return TelemetryLabels.AuthReason.Malformed;
                default:
                    return TelemetryLabels.AuthReason.Invalid;
            }
        }

        private static string DescribeFailure(Exception? e)
        {
            switch (e)
            {
                case SecurityTokenInvalidIssuerException:
                    return "Token issuer is not accepted.";
                case SecurityTokenInvalidAudienceException:
                    return "Token audience is not accepted.";
                case SecurityTokenNotYetValidException:
                    return "Token is not yet valid.";
                case SecurityTokenInvalidLifetimeException:
                    return "Token lifetime is not valid.";
                case SecurityTokenNoExpirationException:
                    return "Token has no expiration.";
                case SecurityTokenSignatureKeyNotFoundException:
                    return "Token signing key is not recognized.";
                case SecurityTokenInvalidSignatureException:
                    return "Token signature is not valid.";
                case SecurityTokenInvalidAlgorithmException:
                    return "Token signing algorithm is not accepted.";
                case SecurityTokenMalformedException:
                    return "Token is malformed.";
                default:
                    return "Token is not valid.";
            }
        }

        private class JwksEntry
        {
            public IList<SecurityKey>? Keys = null;
            public DateTime FetchedUtc = DateTime.MinValue;
            public DateTime LastAttemptUtc = DateTime.MinValue;
            public SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        }

        #endregion
    }
}
