namespace Switchboard.Server
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using Switchboard.Core;
    using Switchboard.Core.Models;

    /// <summary>
    /// The <c>validate</c> command (7.4.0): load a settings file, run <see cref="SwitchboardSettingsValidator"/> (listener
    /// rules, identifiers, <c>/config/validate</c> checks, global policies; no port is bound or probed, no database is
    /// opened), print the errors and warnings, and return the exit code. Thread safe.
    /// </summary>
    public static class ValidateCommand
    {
        #region Public-Members

        /// <summary>
        /// Exit code when the file is valid (warnings allowed): 0.
        /// </summary>
        public const int ExitValid = 0;

        /// <summary>
        /// Exit code when the file has at least one error: 1.
        /// </summary>
        public const int ExitErrors = 1;

        /// <summary>
        /// Exit code when the file cannot be read or parsed: 2.
        /// </summary>
        public const int ExitUnreadable = 2;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the command.
        /// </summary>
        /// <param name="path">Settings file path. Cannot be null.</param>
        /// <param name="json">True to write one JSON document to <paramref name="output"/> instead of text.</param>
        /// <param name="output">Where the result goes. Cannot be null.</param>
        /// <param name="error">Where a read or parse failure goes in text mode. Cannot be null.</param>
        /// <returns><see cref="ExitValid"/>, <see cref="ExitErrors"/>, or <see cref="ExitUnreadable"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static int Run(string path, bool json, TextWriter output, TextWriter error)
        {
            ArgumentNullException.ThrowIfNull(path);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(error);

            SwitchboardSettings settings;
            try
            {
                settings = SettingsFileLoader.Load(path);
            }
            catch (SettingsFileException e)
            {
                if (json) output.WriteLine(ReadFailureJson(path, e.Message));
                else error.WriteLine(e.Message);
                return ExitUnreadable;
            }

            List<ConfigurationIssue> issues = SwitchboardSettingsValidator.Validate(settings);
            List<ConfigurationIssue> errors = issues.Where(i => !i.IsWarning).ToList();
            List<ConfigurationIssue> warnings = issues.Where(i => i.IsWarning).ToList();

            if (json)
            {
                output.WriteLine(ResultJson(path, errors, warnings));
            }
            else
            {
                foreach (ConfigurationIssue issue in errors) output.WriteLine("error   " + issue.Code + ": " + issue.Message);
                foreach (ConfigurationIssue issue in warnings) output.WriteLine("warning " + issue.Code + ": " + issue.Message);
                output.WriteLine(path + ": " + (errors.Count == 0 ? "valid" : "not valid") + ", "
                    + errors.Count + " error(s), " + warnings.Count + " warning(s)");
            }

            return errors.Count == 0 ? ExitValid : ExitErrors;
        }

        #endregion

        #region Private-Methods

        private static string ResultJson(string path, List<ConfigurationIssue> errors, List<ConfigurationIssue> warnings)
        {
            using MemoryStream stream = new MemoryStream();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartObject();
                writer.WriteString("file", path);
                writer.WriteBoolean("valid", errors.Count == 0);
                writer.WriteNumber("errorCount", errors.Count);
                writer.WriteNumber("warningCount", warnings.Count);
                WriteIssues(writer, "errors", errors);
                WriteIssues(writer, "warnings", warnings);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static string ReadFailureJson(string path, string message)
        {
            using MemoryStream stream = new MemoryStream();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartObject();
                writer.WriteString("file", path);
                writer.WriteBoolean("valid", false);
                writer.WriteString("readError", message);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteIssues(Utf8JsonWriter writer, string name, List<ConfigurationIssue> issues)
        {
            writer.WriteStartArray(name);
            foreach (ConfigurationIssue issue in issues)
            {
                writer.WriteStartObject();
                writer.WriteString("code", issue.Code);
                writer.WriteString("message", issue.Message);
                if (issue.Endpoint != null) writer.WriteString("endpoint", issue.Endpoint);
                if (issue.Origin != null) writer.WriteString("origin", issue.Origin);
                if (issue.Listener != null) writer.WriteString("listener", issue.Listener);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        #endregion
    }
}
