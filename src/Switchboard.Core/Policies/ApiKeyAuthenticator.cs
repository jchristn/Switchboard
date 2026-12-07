#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Validates API keys against keys declared in configuration and, optionally, against endpoint-scoped
    /// credentials in the credential store. Comparisons are constant-time over SHA-256 hashes. Stateless and
    /// thread-safe.
    /// </summary>
    public static class ApiKeyAuthenticator
    {
        #region Public-Methods

        /// <summary>
        /// Read the API key from a request: the configured header, then the query parameter when configured.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="settings">API key settings.</param>
        /// <returns>The key, or null when absent.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public static string? ReadKey(RequestFacts? facts, ApiKeyAuthSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (facts == null) return null;

            string? key = facts.Headers.Get(settings.HeaderName);
            if (String.IsNullOrWhiteSpace(key) && !String.IsNullOrWhiteSpace(settings.QueryParameter))
                key = facts.Query.Get(settings.QueryParameter.Trim());

            return String.IsNullOrWhiteSpace(key) ? null : key.Trim();
        }

        /// <summary>
        /// Authenticate a request.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="settings">API key settings.</param>
        /// <param name="endpointId">Endpoint identifier used for credential scoping.</param>
        /// <param name="credentialLookup">Looks up a valid credential by plaintext key; may be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcome; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public static async Task<AuthenticationOutcome> AuthenticateAsync(
            RequestFacts? facts,
            ApiKeyAuthSettings settings,
            string endpointId,
            Func<string, CancellationToken, Task<Credential?>>? credentialLookup,
            CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(settings);

            string? key = ReadKey(facts, settings);
            if (key == null) return AuthenticationOutcome.Fail("API key is missing.", null, TelemetryLabels.AuthReason.Missing);

            byte[] presented = SHA256.HashData(Encoding.UTF8.GetBytes(key));

            // An inactive key never authenticates; matching one only refines the failure code for metrics.
            string code = TelemetryLabels.AuthReason.Invalid;
            foreach (StaticApiKey candidate in settings.Keys)
            {
                if (candidate == null) continue;
                byte[]? expected = ExpectedHash(candidate);
                if (expected == null) continue;
                if (CryptographicOperations.FixedTimeEquals(presented, expected))
                {
                    if (candidate.Active) return AuthenticationOutcome.Succeed(candidate.Name, "ApiKey");
                    code = TelemetryLabels.AuthReason.Inactive;
                }
            }

            if (settings.UseCredentialStore && credentialLookup != null)
            {
                Credential? credential = await credentialLookup(key, token).ConfigureAwait(false);
                if (credential != null && credential.IsValid && IsScopedTo(credential, endpointId))
                {
                    string identity = !String.IsNullOrWhiteSpace(credential.Name) ? credential.Name! : credential.GUID.ToString();
                    return AuthenticationOutcome.Succeed(identity, "Credential");
                }

                if (credential != null)
                {
                    if (!credential.Active) code = TelemetryLabels.AuthReason.Inactive;
                    else if (credential.IsExpired) code = TelemetryLabels.AuthReason.Expired;
                    else code = TelemetryLabels.AuthReason.EndpointNotAllowed;
                }
            }

            return AuthenticationOutcome.Fail("API key is not valid for this endpoint.", null, code);
        }

        /// <summary>
        /// Determine whether a credential may be used as an API key for an endpoint.
        /// </summary>
        /// <param name="credential">Credential; may be null.</param>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <returns>True when the credential lists the endpoint or <c>*</c>.</returns>
        public static bool IsScopedTo(Credential? credential, string? endpointId)
        {
            if (credential == null || credential.ApiKeyEndpoints.Count == 0) return false;
            foreach (string scope in credential.ApiKeyEndpoints)
            {
                if (String.IsNullOrWhiteSpace(scope)) continue;
                string s = scope.Trim();
                if (s == "*") return true;
                if (endpointId != null && String.Equals(s, endpointId, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Compute the SHA-256 hash of a key as 64 lowercase hexadecimal characters.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Hash.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        public static string HashKey(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        }

        /// <summary>
        /// Determine whether text is a valid SHA-256 hex digest.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>True when 64 hexadecimal characters.</returns>
        public static bool IsSha256Hex(string? value)
        {
            if (value == null || value.Trim().Length != 64) return false;
            foreach (char c in value.Trim())
            {
                if (!Uri.IsHexDigit(c)) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static byte[]? ExpectedHash(StaticApiKey candidate)
        {
            if (!String.IsNullOrEmpty(candidate.KeySha256) && IsSha256Hex(candidate.KeySha256))
                return Convert.FromHexString(candidate.KeySha256.Trim());
            if (!String.IsNullOrEmpty(candidate.Key))
                return SHA256.HashData(Encoding.UTF8.GetBytes(candidate.Key));
            return null;
        }

        #endregion
    }
}
