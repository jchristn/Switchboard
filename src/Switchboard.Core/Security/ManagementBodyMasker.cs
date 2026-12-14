#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// Masks the secrets in a management API request body before it is stored in management history, the way the
    /// settings view masks stored secrets: the value of every secret field becomes <see cref="Mask"/>. A field is
    /// secret when its name (any case) contains <c>password</c>, <c>secret</c>, <c>token</c>, <c>hmackey</c>,
    /// <c>hashkey</c>, <c>signingkey</c>, <c>apikey</c>, <c>privatekey</c>, or <c>connectionstring</c>, or is <c>Key</c>,
    /// <c>KeySha256</c>, <c>Authorization</c>, or <c>Cookie</c>; a string field named <c>Headers</c> (OTLP exporter
    /// headers, which carry credentials) is masked too. This covers user and sign-in passwords, <c>AdminToken</c>,
    /// <c>SecretEncryptionKey</c>, <c>PfxCertificatePassword</c>, <c>AffinityCookieSecret</c>, <c>RequestHistory.Redaction.HashKey</c>, ACME and JWT keys, static
    /// API keys, and credential tokens. Only JSON objects and arrays are kept; any other body is not stored, because its
    /// secrets cannot be found. Thread-safe.
    /// </summary>
    public static class ManagementBodyMasker
    {
        #region Public-Members

        /// <summary>
        /// Replacement written in place of a secret value; the same literal the settings view uses.
        /// </summary>
        public const string Mask = "********";

        #endregion

        #region Private-Members

        private static readonly string[] _SecretFragments = new string[]
        {
            "password",
            "secret",
            "token",
            "hmackey",
            "hashkey",
            "signingkey",
            "apikey",
            "privatekey",
            "connectionstring"
        };

        private static readonly HashSet<string> _SecretNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Key",
            "KeySha256",
            "Authorization",
            "Cookie"
        };

        private static readonly JsonSerializerOptions _WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a JSON property name names a secret.
        /// </summary>
        /// <param name="name">Property name; may be null.</param>
        /// <returns>True when the property's value must not be stored.</returns>
        public static bool IsSecretName(string? name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            if (_SecretNames.Contains(name)) return true;
            for (int i = 0; i < _SecretFragments.Length; i++)
            {
                if (name.IndexOf(_SecretFragments[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Copy a JSON body with every secret value replaced by <see cref="Mask"/>.
        /// </summary>
        /// <param name="body">Request body text; may be null.</param>
        /// <returns>The masked JSON, compact, or null when the body is empty or is not a JSON object or array.</returns>
        public static string? MaskJson(string? body)
        {
            if (String.IsNullOrWhiteSpace(body)) return null;

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                return null;
            }

            if (root == null || (root is not JsonObject && root is not JsonArray)) return null;
            MaskNode(root);
            return root.ToJsonString(_WriteOptions);
        }

        #endregion

        #region Private-Methods

        private static void MaskNode(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach (string name in obj.Select(p => p.Key).ToList())
                {
                    JsonNode? value = obj[name];
                    if (value == null) continue;
                    bool headers = String.Equals(name, "Headers", StringComparison.OrdinalIgnoreCase)
                        && value is JsonValue headerValue
                        && headerValue.GetValueKind() == JsonValueKind.String;
                    if (IsSecretName(name) || headers)
                    {
                        obj[name] = Mask;
                        continue;
                    }
                    MaskNode(value);
                }
            }
            else if (node is JsonArray array)
            {
                foreach (JsonNode? item in array) MaskNode(item);
            }
        }

        #endregion
    }
}
