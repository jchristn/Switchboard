namespace Switchboard.Server
{
    using System;
    using System.IO;
    using SerializationHelper;
    using Switchboard.Core;

    /// <summary>
    /// Reads the standalone server's settings file: the serializer with the certificate converters, and the check for
    /// database types removed in v6.0.0. Shared by the run and <c>validate</c> commands (7.4.0). Thread safe.
    /// </summary>
    public static class SettingsFileLoader
    {
        #region Public-Methods

        /// <summary>
        /// Create the serializer settings files are read and written with.
        /// </summary>
        /// <returns>Serializer. Never null.</returns>
        public static Serializer CreateSerializer()
        {
            Serializer serializer = new Serializer();
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateJsonConverter());
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateCollectionJsonConverter());
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateSelectorJsonConverter());
            return serializer;
        }

        /// <summary>
        /// Read and parse a settings file.
        /// </summary>
        /// <param name="path">File path. Cannot be null.</param>
        /// <returns>Settings. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="path"/> is null.</exception>
        /// <exception cref="SettingsFileException">Thrown when the file cannot be read or parsed, or names a removed
        /// database type; the message says which.</exception>
        public static SwitchboardSettings Load(string path)
        {
            ArgumentNullException.ThrowIfNull(path);

            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                throw new SettingsFileException("Settings file " + path + " cannot be read: " + e.Message, e);
            }

            string unsupported = UnsupportedDatabaseType(json);
            if (unsupported != null)
                throw new SettingsFileException("Database type '" + unsupported + "' in " + path + " is no longer supported. "
                    + "Switchboard supports Sqlite and Postgres; MySQL and SQL Server were removed in v6.0.0.");

            SwitchboardSettings settings;
            try
            {
                settings = CreateSerializer().DeserializeJson<SwitchboardSettings>(json);
            }
            catch (Exception e) when (e is System.Text.Json.JsonException || e is ArgumentException || e is InvalidOperationException || e is NotSupportedException || e is FormatException)
            {
                throw new SettingsFileException("Settings file " + path + " is not valid settings JSON: " + Describe(e), e);
            }

            if (settings == null) throw new SettingsFileException("Settings file " + path + " is empty or holds no settings object.");
            return settings;
        }

        /// <summary>
        /// Return the configured database type when it names a removed provider (Mysql or SqlServer, by name or by
        /// their old numeric values 1 and 3), so startup can explain the problem instead of failing to deserialize.
        /// </summary>
        /// <param name="json">Settings file contents.</param>
        /// <returns>The unsupported type as written, or null when the type is supported or absent.</returns>
        public static string UnsupportedDatabaseType(string json)
        {
            try
            {
                System.Text.Json.Nodes.JsonNode type = System.Text.Json.Nodes.JsonNode.Parse(json ?? "")?["Database"]?["Type"];
                if (type == null) return null;
                string value = type.ToString();
                if (value.Equals("Mysql", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
                    || value == "1"
                    || value == "3")
                    return value;
                return null;
            }
            catch (Exception e) when (e is System.Text.Json.JsonException || e is InvalidOperationException)
            {
                return null;
            }
        }

        #endregion

        #region Private-Methods

        private static string Describe(Exception e)
        {
            // A setter that rejects a value (for example a negative port) surfaces wrapped; its message is the useful one.
            if (e is System.Text.Json.JsonException) return e.Message;
            Exception inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            return inner == e ? e.Message : e.Message + " (" + inner.Message + ")";
        }

        #endregion
    }
}
