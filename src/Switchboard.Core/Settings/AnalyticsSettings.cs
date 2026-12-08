#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Settings for traffic analytics (ANALYTICS.md, Settings). Out-of-range numbers are clamped into range.
    /// </summary>
    public class AnalyticsSettings
    {
        #region Public-Members

        /// <summary>
        /// Enable or disable recording. Off, recording is one volatile read and a return; stored data stays readable.
        /// Default is true. Applies at once.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Name of this instance in the analytics tables. Null (the default) uses the machine name and the management
        /// port, for example <c>host-a:9000</c>. 1 to 64 characters: letters, digits, '.', '-', '_', ':'; any other
        /// value falls back to the default. Applies at restart.
        /// </summary>
        public string? InstanceId
        {
            get => _InstanceId;
            set => _InstanceId = IsValidInstanceId(value) ? value : null;
        }

        /// <summary>
        /// Seconds between flushes of the recorder to the database. Default is 15. Range 5 to 60.
        /// </summary>
        public int FlushIntervalSeconds
        {
            get => _FlushIntervalSeconds;
            set => _FlushIntervalSeconds = Clamp(value, 5, 60);
        }

        /// <summary>
        /// Seconds between gauge samples. Default is 60. Range 10 to 3600.
        /// </summary>
        public int SampleIntervalSeconds
        {
            get => _SampleIntervalSeconds;
            set => _SampleIntervalSeconds = Clamp(value, 10, 3600);
        }

        /// <summary>
        /// Retention of the one-minute tier in hours. Default is 26. Range 1 to 168.
        /// </summary>
        public int MinuteRetentionHours
        {
            get => _MinuteRetentionHours;
            set => _MinuteRetentionHours = Clamp(value, 1, 168);
        }

        /// <summary>
        /// Retention of the fifteen-minute tier in days. Default is 8. Range 1 to 90.
        /// </summary>
        public int QuarterHourRetentionDays
        {
            get => _QuarterHourRetentionDays;
            set => _QuarterHourRetentionDays = Clamp(value, 1, 90);
        }

        /// <summary>
        /// Retention of the one-hour tier in days. Default is 35. Range 1 to 400.
        /// </summary>
        public int HourRetentionDays
        {
            get => _HourRetentionDays;
            set => _HourRetentionDays = Clamp(value, 1, 400);
        }

        /// <summary>
        /// Retention of the six-hour tier in days. Default is 90. Range 1 to 3650.
        /// </summary>
        public int SixHourRetentionDays
        {
            get => _SixHourRetentionDays;
            set => _SixHourRetentionDays = Clamp(value, 1, 3650);
        }

        /// <summary>
        /// Most series the recorder keeps. Past it, a new series folds into <c>(other)</c> for its endpoint, TCP
        /// endpoint, and origin. Default is 2000. Range 100 to 100000.
        /// </summary>
        public int MaxSeries
        {
            get => _MaxSeries;
            set => _MaxSeries = Clamp(value, 100, 100000);
        }

        /// <summary>
        /// Recorder stripes per series. 0 (the default) uses one per core, at most 8; otherwise 1 to 64, rounded up to
        /// a power of two. Applies at restart.
        /// </summary>
        public int RecorderStripes
        {
            get => _RecorderStripes;
            set => _RecorderStripes = value <= 0 ? 0 : Clamp(value, 1, 64);
        }

        /// <summary>
        /// Gateway paths not recorded: at most 64 globs ('*' matches any characters), matched case-insensitively
        /// against the request path without the query. Default is empty.
        /// </summary>
        public List<string> ExcludePaths
        {
            get => _ExcludePaths;
            set
            {
                List<string> list = new List<string>();
                if (value != null)
                {
                    foreach (string path in value)
                    {
                        if (String.IsNullOrWhiteSpace(path)) continue;
                        if (list.Count >= 64) break;
                        list.Add(path.Trim());
                    }
                }
                _ExcludePaths = list;
            }
        }

        /// <summary>
        /// Requests at or over this total time in milliseconds are slow requests. Default is 1000. Range 1 to 600000.
        /// </summary>
        public int SlowRequestThresholdMs
        {
            get => _SlowRequestThresholdMs;
            set => _SlowRequestThresholdMs = Clamp(value, 1, 600000);
        }

        /// <summary>
        /// Most slow requests stored per minute by this instance; 0 turns slow requests off. Default is 60. Range 0 to
        /// 10000.
        /// </summary>
        public int SlowRequestMaxPerMinute
        {
            get => _SlowRequestMaxPerMinute;
            set => _SlowRequestMaxPerMinute = Clamp(value, 0, 10000);
        }

        /// <summary>
        /// Retention of slow requests in days. Default is 7. Range 1 to 90.
        /// </summary>
        public int SlowRequestRetentionDays
        {
            get => _SlowRequestRetentionDays;
            set => _SlowRequestRetentionDays = Clamp(value, 1, 90);
        }

        /// <summary>
        /// Capture client identities (client address, user agent, credential) for the client breakdowns and slow
        /// requests. Default is true.
        /// </summary>
        public bool CaptureClients { get; set; } = true;

        /// <summary>
        /// Bodies of at least this many bytes are counted as large. Default is 104857600 (100 MiB). Range 1048576 to
        /// 1099511627776.
        /// </summary>
        public long LargeBodyThresholdBytes
        {
            get => _LargeBodyThresholdBytes;
            set
            {
                if (value < 1048576L) value = 1048576L;
                if (value > 1099511627776L) value = 1099511627776L;
                _LargeBodyThresholdBytes = value;
            }
        }

        #endregion

        #region Private-Members

        private string? _InstanceId = null;
        private int _FlushIntervalSeconds = 15;
        private int _SampleIntervalSeconds = 60;
        private int _MinuteRetentionHours = 26;
        private int _QuarterHourRetentionDays = 8;
        private int _HourRetentionDays = 35;
        private int _SixHourRetentionDays = 90;
        private int _MaxSeries = 2000;
        private int _RecorderStripes = 0;
        private List<string> _ExcludePaths = new List<string>();
        private int _SlowRequestThresholdMs = 1000;
        private int _SlowRequestMaxPerMinute = 60;
        private int _SlowRequestRetentionDays = 7;
        private long _LargeBodyThresholdBytes = 104857600L;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public AnalyticsSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a value is a valid instance identifier: 1 to 64 characters, each a letter, a digit, '.', '-', '_',
        /// or ':'.
        /// </summary>
        /// <param name="value">Value to check.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidInstanceId(string? value)
        {
            if (String.IsNullOrEmpty(value) || value.Length > 64) return false;
            foreach (char c in value)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_' || c == ':';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>
        /// The instance identifier in effect: <see cref="InstanceId"/> when set, otherwise the machine name and the
        /// management port. Characters not allowed in an identifier are replaced with '-'.
        /// </summary>
        /// <param name="managementPort">Management listener port.</param>
        /// <returns>Instance identifier.</returns>
        public string ResolveInstanceId(int managementPort)
        {
            if (_InstanceId != null) return _InstanceId;
            string suffix = ":" + managementPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string machine = Environment.MachineName ?? "switchboard";
            char[] chars = machine.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                if (!ok) chars[i] = '-';
            }
            string host = new string(chars);
            if (host.Length == 0) host = "switchboard";
            if (host.Length + suffix.Length > 64) host = host.Substring(0, 64 - suffix.Length);
            return host + suffix;
        }

        /// <summary>
        /// The recorder stripe count in effect: <see cref="RecorderStripes"/> rounded up to a power of two, or one per
        /// core (at most 8) when it is 0.
        /// </summary>
        /// <returns>Stripe count, a power of two from 1 to 64.</returns>
        public int ResolveStripes()
        {
            int wanted = _RecorderStripes > 0 ? _RecorderStripes : Math.Min(8, Math.Max(1, Environment.ProcessorCount));
            int stripes = 1;
            while (stripes < wanted) stripes <<= 1;
            return Math.Min(stripes, 64);
        }

        #endregion

        #region Private-Methods

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        #endregion
    }
}
