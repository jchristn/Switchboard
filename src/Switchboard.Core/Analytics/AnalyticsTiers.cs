#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;

    /// <summary>
    /// The four rollup tiers: 1, 15, 60, and 360-minute buckets, aligned to UTC multiples of their width,
    /// serving the hour, day, week, and month ranges, each with its own retention.
    /// </summary>
    public static class AnalyticsTiers
    {
        #region Public-Members

        /// <summary>
        /// Bucket widths in minutes, finest first.
        /// </summary>
        public static IReadOnlyList<int> Minutes { get; } = new int[] { 1, 15, 60, 360 };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a bucket width is a tier.
        /// </summary>
        /// <param name="minutes">Bucket width in minutes.</param>
        /// <returns>True for 1, 15, 60, or 360.</returns>
        public static bool IsTier(int minutes)
        {
            return minutes == 1 || minutes == 15 || minutes == 60 || minutes == 360;
        }

        /// <summary>
        /// Index of a tier in <see cref="Minutes"/>.
        /// </summary>
        /// <param name="minutes">Bucket width in minutes.</param>
        /// <returns>0 to 3.</returns>
        public static int IndexOf(int minutes)
        {
            switch (minutes)
            {
                case 1: return 0;
                case 15: return 1;
                case 60: return 2;
                case 360: return 3;
                default: throw new ArgumentOutOfRangeException(nameof(minutes), "Bucket width must be 1, 15, 60, or 360 minutes.");
            }
        }

        /// <summary>
        /// Start of the bucket of a tier that contains a time.
        /// </summary>
        /// <param name="value">Time; unspecified is treated as UTC.</param>
        /// <param name="minutes">Bucket width in minutes.</param>
        /// <returns>Bucket start, UTC.</returns>
        public static DateTime Floor(DateTime value, int minutes)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
            long width = minutes * TimeSpan.TicksPerMinute;
            return new DateTime(utc.Ticks - (utc.Ticks % width), DateTimeKind.Utc);
        }

        /// <summary>
        /// Smallest bucket boundary of a tier at or after a time.
        /// </summary>
        /// <param name="value">Time.</param>
        /// <param name="minutes">Bucket width in minutes.</param>
        /// <returns>Boundary, UTC.</returns>
        public static DateTime Ceiling(DateTime value, int minutes)
        {
            DateTime floor = Floor(value, minutes);
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
            return floor.Ticks == utc.Ticks ? floor : floor.AddMinutes(minutes);
        }

        /// <summary>
        /// Resolution name of a tier.
        /// </summary>
        /// <param name="minutes">Bucket width in minutes.</param>
        /// <returns>Resolution.</returns>
        public static AnalyticsResolutionEnum Resolution(int minutes)
        {
            return (AnalyticsResolutionEnum)minutes;
        }

        /// <summary>
        /// Retention of a tier under the given settings.
        /// </summary>
        /// <param name="settings">Analytics settings.</param>
        /// <param name="minutes">Bucket width in minutes.</param>
        /// <returns>Retention.</returns>
        public static TimeSpan Retention(AnalyticsSettings settings, int minutes)
        {
            ArgumentNullException.ThrowIfNull(settings);
            switch (minutes)
            {
                case 1: return TimeSpan.FromHours(settings.MinuteRetentionHours);
                case 15: return TimeSpan.FromDays(settings.QuarterHourRetentionDays);
                case 60: return TimeSpan.FromDays(settings.HourRetentionDays);
                case 360: return TimeSpan.FromDays(settings.SixHourRetentionDays);
                default: throw new ArgumentOutOfRangeException(nameof(minutes));
            }
        }

        #endregion
    }
}
