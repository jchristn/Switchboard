namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Logging settings.
    /// </summary>
    public class LoggingSettings
    {
        #region Public-Members

        /// <summary>
        /// List of syslog servers.
        /// </summary>
        public List<SyslogServer> Servers
        {
            get
            {
                return _Servers;
            }
            set
            {
                if (value == null) _Servers = new List<SyslogServer>();
                else _Servers = value;
            }
        }

        /// <summary>
        /// Log directory.
        /// </summary>
        public string LogDirectory { get; set; } = Constants.LogDirectory;

        /// <summary>
        /// Log filename, relative to <see cref="LogDirectory"/> when one is set. Kept as configured: the path the log is
        /// written to is <see cref="ResolveLogFilename"/>, so a settings save writes back this value, not the joined path.
        /// </summary>
        public string LogFilename { get; set; } = Constants.LogFilename;

        /// <summary>
        /// Enable or disable console logging.
        /// </summary>
        public bool ConsoleLogging { get; set; } = true;

        /// <summary>
        /// Enable colors in logging.
        /// </summary>
        public bool EnableColors { get; set; } = true;

        /// <summary>
        /// Minimum severity.
        /// </summary>
        public int MinimumSeverity
        {
            get
            {
                return _MinimumSeverity;
            }
            set
            {
                if (value < 0 || value > 7) throw new ArgumentOutOfRangeException(nameof(MinimumSeverity));
                _MinimumSeverity = value;
            }
        }

        #endregion

        #region Private-Members

        private int _MinimumSeverity = 0;
        private List<SyslogServer> _Servers = new List<SyslogServer>
        {
            new SyslogServer("127.0.0.1", 514)
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LoggingSettings()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The path the log file is written to: <see cref="LogDirectory"/> followed by <see cref="LogFilename"/>, or
        /// <see cref="LogFilename"/> alone when no directory is set.
        /// </summary>
        /// <returns>The log file path; null or empty when <see cref="LogFilename"/> is.</returns>
        public string ResolveLogFilename()
        {
            if (String.IsNullOrEmpty(LogFilename)) return LogFilename;
            if (String.IsNullOrEmpty(LogDirectory)) return LogFilename;
            return LogDirectory + LogFilename;
        }

        /// <summary>
        /// Remove leading copies of <see cref="LogDirectory"/> from <see cref="LogFilename"/>. Before v7 every settings
        /// save wrote the joined path back as the file name, so each save added one more copy of the directory
        /// (<c>./logs/./logs/./switchboard.log</c>). A directory that is only dots and slashes (such as <c>./</c>) is
        /// left alone, since a file name may start with it on purpose.
        /// </summary>
        /// <returns>True when <see cref="LogFilename"/> was changed.</returns>
        public bool RepairLogFilename()
        {
            string repaired = CollapseDirectoryPrefix(LogDirectory, LogFilename);
            if (repaired == null || String.Equals(repaired, LogFilename, StringComparison.Ordinal)) return false;
            LogFilename = repaired;
            return true;
        }

        /// <summary>
        /// Remove every leading copy of a directory from a file name, keeping at least one character of the name.
        /// </summary>
        /// <param name="directory">Log directory; null, empty, or only dots and slashes changes nothing.</param>
        /// <param name="filename">Log file name; null returns null.</param>
        /// <returns>The file name without the leading copies.</returns>
        public static string CollapseDirectoryPrefix(string directory, string filename)
        {
            if (filename == null) return null;
            if (String.IsNullOrEmpty(directory) || directory.Trim('.', '/', '\\').Length == 0) return filename;
            string result = filename;
            while (result.Length > directory.Length && result.StartsWith(directory, StringComparison.Ordinal))
                result = result.Substring(directory.Length);
            return result;
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}