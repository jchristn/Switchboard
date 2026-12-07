#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.IO;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using Switchboard.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Resolves the management secret encryption key at startup. A configured key is used as is. When none is
    /// configured, a random 32-byte key is generated, set on the live settings, and written into the settings file
    /// (only the <c>Management.SecretEncryptionKey</c> property is changed) so it survives restarts.
    /// </summary>
    public static class SecretEncryptionKeyLoader
    {
        #region Private-Members

        private static readonly string _Header = "[SecretEncryptionKeyLoader] ";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Resolve the token cipher.
        /// </summary>
        /// <param name="settings">Management settings; a generated key is stored on it.</param>
        /// <param name="settingsFilePath">Settings file to persist a generated key into; may be null.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="generateIfMissing">True to generate (and persist) a key when none is configured.</param>
        /// <returns>The cipher, or null when the configured key is invalid, or missing and not generated.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings or logging is null.</exception>
        public static TokenCipher? Resolve(ManagementSettings settings, string? settingsFilePath, LoggingModule logging, bool generateIfMissing = true)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(logging);

            if (!String.IsNullOrWhiteSpace(settings.SecretEncryptionKey))
            {
                if (TokenCipher.TryCreate(settings.SecretEncryptionKey, out TokenCipher? configured))
                {
                    if (IsDemoKey(settings.SecretEncryptionKey))
                        logging.Warn(_Header + "Management.SecretEncryptionKey is the all-zero demo value from the sample settings; anyone with that value can decrypt stored credential tokens. Replace it (for example with the output of 'openssl rand -base64 32') before storing real credentials");
                    return configured;
                }
                logging.Warn(_Header + "Management.SecretEncryptionKey is not base64 of at least 32 bytes; credential tokens will not be stored encrypted and cannot be revealed");
                return null;
            }

            if (!generateIfMissing) return null;

            string key = TokenCipher.GenerateKey();
            settings.SecretEncryptionKey = key;
            logging.Info(_Header + "no Management.SecretEncryptionKey was configured; generated a new key for encrypting credential tokens");

            if (TryPersist(settingsFilePath, key, logging))
                logging.Info(_Header + "saved the generated Management.SecretEncryptionKey to " + settingsFilePath);
            else
                logging.Warn(_Header + "could not save the generated Management.SecretEncryptionKey to a settings file; tokens stored now cannot be revealed after a restart. Set Management.SecretEncryptionKey to keep them recoverable");

            TokenCipher.TryCreate(key, out TokenCipher? generated);
            return generated;
        }

        /// <summary>
        /// Whether a key is the all-zero demo value shipped in the sample settings files.
        /// </summary>
        /// <param name="base64Key">Base64 key.</param>
        /// <returns>True when the key decodes to bytes that are all zero.</returns>
        public static bool IsDemoKey(string? base64Key)
        {
            if (String.IsNullOrWhiteSpace(base64Key)) return false;
            try
            {
                byte[] bytes = Convert.FromBase64String(base64Key.Trim());
                if (bytes.Length == 0) return false;
                foreach (byte b in bytes)
                {
                    if (b != 0) return false;
                }
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        #endregion

        #region Private-Methods

        private static bool TryPersist(string? settingsFilePath, string key, LoggingModule logging)
        {
            if (String.IsNullOrEmpty(settingsFilePath) || !File.Exists(settingsFilePath)) return false;

            try
            {
                JsonObject? root = JsonNode.Parse(File.ReadAllText(settingsFilePath)) as JsonObject;
                if (root == null) return false;

                JsonObject? management = root["Management"] as JsonObject;
                if (management == null)
                {
                    management = new JsonObject();
                    root["Management"] = management;
                }

                management["SecretEncryptionKey"] = key;
                File.WriteAllText(settingsFilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
            {
                logging.Warn(_Header + "failed to update " + settingsFilePath + ": " + e.Message);
                return false;
            }
        }

        #endregion
    }
}
