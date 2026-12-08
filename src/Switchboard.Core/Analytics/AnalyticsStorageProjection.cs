#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Builds the <c>GET /analytics/storage</c> response from a measurement and the live settings (ANALYTICS.md): the
    /// steady-state projection at the configured retention, the warnings, and the tips with their savings. Pure and
    /// thread-safe.
    /// </summary>
    public static class AnalyticsStorageProjection
    {
        #region Public-Members

        /// <summary>
        /// Days a group without a retention limit is projected ahead.
        /// </summary>
        public const int UnboundedDays = 365;

        /// <summary>
        /// Most tips in a response.
        /// </summary>
        public const int MaxTips = 12;

        /// <summary>
        /// Series below which no <c>MaxSeries</c> tip is given.
        /// </summary>
        public const int MaxSeriesTipFloor = 200;

        /// <summary>
        /// Share of the free disk past which the projected growth is a warning.
        /// </summary>
        public const double NearFreeDiskShare = 0.8;

        /// <summary>
        /// Free disk below which <see cref="StorageWarningEnum.LowFreeDisk"/> is raised: 1 GiB.
        /// </summary>
        public const long LowFreeDiskBytes = 1073741824;

        /// <summary>
        /// Share of the volume below which its free space raises <see cref="StorageWarningEnum.LowFreeDisk"/>: 5%.
        /// </summary>
        public const double LowFreeDiskShare = 0.05;

        /// <summary>
        /// Suggested <c>History.SampleRate</c>.
        /// </summary>
        public const double SuggestedSampleRate = 0.1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The category of a group.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <returns>Category.</returns>
        public static StorageCategoryEnum Category(StorageGroupEnum group)
        {
            switch (group)
            {
                case StorageGroupEnum.RequestHistory:
                case StorageGroupEnum.TcpSessionHistory:
                case StorageGroupEnum.ManagementHistory:
                    return StorageCategoryEnum.History;
                case StorageGroupEnum.Other:
                    return StorageCategoryEnum.Other;
                default:
                    return StorageCategoryEnum.Analytics;
            }
        }

        /// <summary>
        /// Whether a group is one of the bucketed analytics tables (rollups, setup rollups, counters, dimension counts,
        /// samples).
        /// </summary>
        /// <param name="group">Group.</param>
        /// <returns>True when bucketed.</returns>
        public static bool IsBucketed(StorageGroupEnum group)
        {
            return group == StorageGroupEnum.AnalyticsRollups
                || group == StorageGroupEnum.SetupRollups
                || group == StorageGroupEnum.Counters
                || group == StorageGroupEnum.DimensionCounts
                || group == StorageGroupEnum.Samples;
        }

        /// <summary>
        /// Bytes per row (indexes included) used when a group or tier holds no rows to measure: the figures of
        /// ANALYTICS.md, Storage sizing.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <param name="bucketMinutes">Tier of a bucketed group; ignored otherwise.</param>
        /// <returns>Bytes.</returns>
        public static double FallbackBytesPerRow(StorageGroupEnum group, int bucketMinutes)
        {
            switch (group)
            {
                case StorageGroupEnum.AnalyticsRollups: return bucketMinutes <= 1 ? 550 : 1250;
                case StorageGroupEnum.SetupRollups: return 150;
                case StorageGroupEnum.Counters: return 140;
                case StorageGroupEnum.DimensionCounts: return 150;
                case StorageGroupEnum.Samples: return 150;
                case StorageGroupEnum.SlowRequests: return 405;
                case StorageGroupEnum.RequestHistory: return 1000;
                case StorageGroupEnum.TcpSessionHistory: return 350;
                case StorageGroupEnum.ManagementHistory: return 400;
                default: return 200;
            }
        }

        /// <summary>
        /// Build the response.
        /// </summary>
        /// <param name="measurement">Measurement.</param>
        /// <param name="settings">Live settings.</param>
        /// <param name="activeSeries">Series this instance holds in memory now.</param>
        /// <returns>Response.</returns>
        /// <exception cref="ArgumentNullException">Thrown when measurement or settings is null.</exception>
        public static AnalyticsStorageResponse Build(AnalyticsStorageMeasurement measurement, SwitchboardSettings settings, int activeSeries)
        {
            ArgumentNullException.ThrowIfNull(measurement);
            ArgumentNullException.ThrowIfNull(settings);
            AnalyticsSettings a = settings.Analytics;

            AnalyticsStorageResponse response = new AnalyticsStorageResponse
            {
                MeasuredUtc = measurement.MeasuredUtc,
                MeasureMs = measurement.MeasureMs,
                DatabaseType = measurement.DatabaseType,
                DatabaseBytes = measurement.DatabaseBytes,
                UnusedBytes = measurement.UnusedBytes,
                FreeDiskBytes = measurement.FreeDiskBytes,
                DiskBytes = measurement.DiskBytes,
                Estimated = measurement.Estimated,
                ActiveSeries = Math.Max(0, activeSeries),
                MaxSeries = a.MaxSeries,
                CaptureClients = a.CaptureClients
            };

            Dictionary<int, AnalyticsStorageTier> tiers = new Dictionary<int, AnalyticsStorageTier>();
            foreach (int t in AnalyticsTiers.Minutes)
            {
                AnalyticsStorageTier tier = new AnalyticsStorageTier
                {
                    Resolution = AnalyticsTiers.Resolution(t),
                    BucketMinutes = t,
                    RetentionHours = (int)AnalyticsTiers.Retention(a, t).TotalHours
                };
                tiers[t] = tier;
                response.Tiers.Add(tier);
            }

            double clientSavings = 0;
            double seriesProjected = 0;
            foreach (AnalyticsStorageGroupMeasurement m in measurement.Groups)
            {
                AnalyticsStorageGroup g = new AnalyticsStorageGroup
                {
                    Group = m.Group,
                    Category = Category(m.Group),
                    Tables = m.Tables.Take(64).ToList(),
                    Rows = m.Rows,
                    Bytes = m.Bytes,
                    BytesPerRow = Round(m.BytesPerRow > 0 ? m.BytesPerRow : (m.Rows > 0 && m.Bytes > 0 ? (double)m.Bytes / m.Rows : FallbackBytesPerRow(m.Group, 1)))
                };

                if (IsBucketed(m.Group))
                {
                    double rowsPerDay = 0;
                    double bytesPerDay = 0;
                    double projectedRows = 0;
                    double projectedBytes = 0;
                    foreach (AnalyticsStorageTierMeasurement tm in m.Tiers)
                    {
                        if (!tiers.TryGetValue(tm.BucketMinutes, out AnalyticsStorageTier? tier)) continue;
                        double bpr = tm.BytesPerRow > 0 ? tm.BytesPerRow : FallbackBytesPerRow(m.Group, tm.BucketMinutes);
                        double buckets = RetentionBuckets(a, tm.BucketMinutes);
                        double tierRows = tm.RowsPerBucket * buckets;
                        double tierBytes = tierRows * bpr;
                        double perDay = tm.RowsPerBucket * (1440.0 / tm.BucketMinutes);
                        rowsPerDay += perDay;
                        bytesPerDay += perDay * bpr;
                        projectedRows += tierRows;
                        projectedBytes += tierBytes;

                        tier.Rows += tm.Rows;
                        tier.Bytes += tm.Bytes;
                        tier.RowsPerBucket += tm.RowsPerBucket;
                        tier.BytesPerBucket += Round(tm.RowsPerBucket * bpr);
                        tier.ProjectedRows += Round(tierRows);
                        tier.ProjectedBytes += Round(tierBytes);

                        if (m.Group == StorageGroupEnum.DimensionCounts) clientSavings += tierBytes * Math.Clamp(tm.ClientShare, 0, 1);
                    }
                    g.RowsPerDay = Round(rowsPerDay);
                    g.GrowthBytesPerDay = Round(bytesPerDay);
                    g.ProjectedRows = Round(projectedRows);
                    g.ProjectedBytes = Round(projectedBytes);
                    if (m.Group != StorageGroupEnum.Samples) seriesProjected += projectedBytes;
                }
                else if (m.Group == StorageGroupEnum.Other)
                {
                    g.ProjectedRows = m.Rows;
                    g.ProjectedBytes = m.Bytes;
                }
                else
                {
                    int retention = RetentionDays(settings, m.Group);
                    long? maxRows = MaxRows(settings, m.Group);
                    double bpr = g.BytesPerRow;
                    g.RetentionDays = retention;
                    g.MaxRows = maxRows;
                    g.RowsPerDay = Round(m.RowsPerDay);
                    g.GrowthBytesPerDay = Round(m.RowsPerDay * bpr);
                    HistoryProjection p = ProjectHistory(settings, m.Group, m.Rows, m.RowsPerDay, retention, maxRows);
                    g.ProjectedRows = Round(p.Rows);
                    g.ProjectedBytes = Round(p.Rows * bpr);
                    g.Unbounded = p.Unbounded;
                }
                response.Groups.Add(g);
            }

            response.Rows = response.Groups.Sum(g => g.Rows);
            response.GrowthBytesPerDay = response.Groups.Sum(g => g.GrowthBytesPerDay);
            response.ProjectedBytes = response.Groups.Sum(g => g.ProjectedBytes);
            response.Unbounded = response.Groups.Any(g => g.Unbounded);

            if (response.FreeDiskBytes.HasValue)
            {
                long growth = response.ProjectedBytes - response.DatabaseBytes;
                if (growth > response.FreeDiskBytes.Value) response.Warnings.Add(StorageWarningEnum.ProjectedExceedsFreeDisk);
                else if (growth > response.FreeDiskBytes.Value * NearFreeDiskShare) response.Warnings.Add(StorageWarningEnum.ProjectedNearFreeDisk);
            }
            if (response.Unbounded) response.Warnings.Add(StorageWarningEnum.UnboundedGrowth);
            if (IsLowFreeDisk(response.FreeDiskBytes, response.DiskBytes)) response.Warnings.Add(StorageWarningEnum.LowFreeDisk);

            response.Tips = Tips(measurement, settings, response, tiers, clientSavings, seriesProjected);
            return response;
        }

        /// <summary>
        /// Whether the free disk is low now, without any projection: less than <see cref="LowFreeDiskBytes"/>, or less
        /// than <see cref="LowFreeDiskShare"/> of the volume when its size is known.
        /// </summary>
        /// <param name="freeDiskBytes">Free bytes on the volume; null when unknown (then false).</param>
        /// <param name="diskBytes">Size of the volume; null when unknown.</param>
        /// <returns>True when low.</returns>
        public static bool IsLowFreeDisk(long? freeDiskBytes, long? diskBytes)
        {
            if (!freeDiskBytes.HasValue) return false;
            long free = freeDiskBytes.Value;
            if (free < LowFreeDiskBytes) return true;
            return diskBytes.HasValue && diskBytes.Value > 0 && free < diskBytes.Value * LowFreeDiskShare;
        }

        #endregion

        #region Private-Methods

        private static List<AnalyticsStorageTip> Tips(
            AnalyticsStorageMeasurement measurement,
            SwitchboardSettings settings,
            AnalyticsStorageResponse response,
            Dictionary<int, AnalyticsStorageTier> tiers,
            double clientSavings,
            double seriesProjected)
        {
            AnalyticsSettings a = settings.Analytics;
            AnalyticsSettings defaults = new AnalyticsSettings();
            List<AnalyticsStorageTip> tips = new List<AnalyticsStorageTip>();

            if (a.CaptureClients)
                Add(tips, StorageTipEnum.CaptureClients, "Analytics.CaptureClients", "true", "false", clientSavings);

            AddTier(tips, tiers[1], StorageTipEnum.MinuteRetentionHours, "Analytics.MinuteRetentionHours", a.MinuteRetentionHours, defaults.MinuteRetentionHours, 60);
            AddTier(tips, tiers[15], StorageTipEnum.QuarterHourRetentionDays, "Analytics.QuarterHourRetentionDays", a.QuarterHourRetentionDays, defaults.QuarterHourRetentionDays, 1440);
            AddTier(tips, tiers[60], StorageTipEnum.HourRetentionDays, "Analytics.HourRetentionDays", a.HourRetentionDays, defaults.HourRetentionDays, 1440);
            AddTier(tips, tiers[360], StorageTipEnum.SixHourRetentionDays, "Analytics.SixHourRetentionDays", a.SixHourRetentionDays, defaults.SixHourRetentionDays, 1440);

            foreach (AnalyticsStorageGroupMeasurement m in measurement.Groups)
            {
                if (m.Group != StorageGroupEnum.RequestHistory && m.Group != StorageGroupEnum.TcpSessionHistory && m.Group != StorageGroupEnum.ManagementHistory) continue;
                AnalyticsStorageGroup? g = response.Groups.FirstOrDefault(x => x.Group == m.Group);
                if (g == null) continue;
                int retention = RetentionDays(settings, m.Group);
                long? maxRows = MaxRows(settings, m.Group);
                double bpr = g.BytesPerRow;
                double now = ProjectHistory(settings, m.Group, m.Rows, m.RowsPerDay, retention, maxRows).Rows * bpr;

                if (m.Group == StorageGroupEnum.RequestHistory && m.RowsPerDay > 0)
                {
                    double err = Math.Clamp(m.ErrorShare, 0, 1);
                    double sampledRate = m.RowsPerDay * (err + (1 - err) * SuggestedSampleRate);
                    double sampled = ProjectHistory(settings, m.Group, m.Rows, sampledRate, retention, maxRows).Rows * bpr;
                    Add(tips, StorageTipEnum.RequestHistorySampleRate, "History.SampleRate", null, SuggestedSampleRate.ToString(CultureInfo.InvariantCulture), now - sampled);
                }

                int def;
                StorageTipEnum tip;
                string setting;
                switch (m.Group)
                {
                    case StorageGroupEnum.RequestHistory: def = 7; tip = StorageTipEnum.RequestHistoryRetentionDays; setting = "RequestHistory.RetentionDays"; break;
                    case StorageGroupEnum.TcpSessionHistory: def = 7; tip = StorageTipEnum.TcpSessionHistoryRetentionDays; setting = "TcpSessionHistory.RetentionDays"; break;
                    default: def = 30; tip = StorageTipEnum.ManagementHistoryRetentionDays; setting = "ManagementHistory.RetentionDays"; break;
                }
                int suggested = Suggest(retention, def, true);
                if (suggested <= 0 || (retention > 0 && suggested >= retention)) continue;
                double after = ProjectHistory(settings, m.Group, m.Rows, m.RowsPerDay, suggested, maxRows).Rows * bpr;
                Add(tips, tip, setting, retention.ToString(CultureInfo.InvariantCulture), suggested.ToString(CultureInfo.InvariantCulture), now - after);
            }

            int active = response.ActiveSeries;
            if (active > MaxSeriesTipFloor)
            {
                int suggested = Math.Max(100, active / 2 / 100 * 100);
                if (suggested < active && suggested < a.MaxSeries)
                    Add(tips, StorageTipEnum.MaxSeries, "Analytics.MaxSeries", a.MaxSeries.ToString(CultureInfo.InvariantCulture), suggested.ToString(CultureInfo.InvariantCulture),
                        seriesProjected * (1 - (double)suggested / active));
            }

            foreach (AnalyticsStorageTip t in tips)
                t.SavingsPercent = response.ProjectedBytes > 0 ? Math.Round(100.0 * t.SavingsBytes / response.ProjectedBytes, 1) : 0;
            return tips.OrderByDescending(t => t.SavingsBytes).ThenBy(t => (int)t.Tip).Take(MaxTips).ToList();
        }

        private static void AddTier(List<AnalyticsStorageTip> tips, AnalyticsStorageTier tier, StorageTipEnum tip, string setting, int current, int def, int minutesPerUnit)
        {
            int suggested = Suggest(current, def, false);
            if (suggested >= current) return;
            double fewerBuckets = (double)(current - suggested) * minutesPerUnit / tier.BucketMinutes;
            Add(tips, tip, setting, current.ToString(CultureInfo.InvariantCulture), suggested.ToString(CultureInfo.InvariantCulture), tier.BytesPerBucket * fewerBuckets);
        }

        private static void Add(List<AnalyticsStorageTip> tips, StorageTipEnum tip, string setting, string? current, string suggested, double savings)
        {
            long bytes = Round(savings);
            if (bytes <= 0) return;
            tips.Add(new AnalyticsStorageTip
            {
                Tip = tip,
                Setting = setting,
                CurrentValue = current,
                SuggestedValue = suggested,
                SavingsBytes = bytes
            });
        }

        // The default when the value is above it (or unlimited, for a history), else half, at least 1.
        private static int Suggest(int current, int def, bool zeroIsUnlimited)
        {
            if (zeroIsUnlimited && current == 0) return def;
            if (current > def) return def;
            return Math.Max(1, current / 2);
        }

        private static double RetentionBuckets(AnalyticsSettings a, int bucketMinutes)
        {
            return AnalyticsTiers.Retention(a, bucketMinutes).TotalMinutes / bucketMinutes;
        }

        private static int RetentionDays(SwitchboardSettings settings, StorageGroupEnum group)
        {
            switch (group)
            {
                case StorageGroupEnum.RequestHistory: return settings.RequestHistory.RetentionDays;
                case StorageGroupEnum.TcpSessionHistory: return settings.TcpSessionHistory.RetentionDays;
                case StorageGroupEnum.ManagementHistory: return settings.ManagementHistory.RetentionDays;
                case StorageGroupEnum.SlowRequests: return settings.Analytics.SlowRequestRetentionDays;
                default: return 0;
            }
        }

        private static long? MaxRows(SwitchboardSettings settings, StorageGroupEnum group)
        {
            if (group == StorageGroupEnum.RequestHistory && settings.RequestHistory.MaxRecords > 0) return settings.RequestHistory.MaxRecords;
            return null;
        }

        private static HistoryProjection ProjectHistory(SwitchboardSettings settings, StorageGroupEnum group, long rows, double rowsPerDay, int retentionDays, long? maxRows)
        {
            // The row cap is enforced by the periodic cleanup, so between runs the table grows past it by one
            // cleanup interval of rows: the peak, which is what the disk has to hold, is the cap plus that.
            if (maxRows.HasValue && rowsPerDay > 0)
            {
                int interval = group == StorageGroupEnum.RequestHistory ? settings.RequestHistory.CleanupIntervalSeconds : 0;
                if (interval > 0) maxRows = maxRows.Value + (long)Math.Ceiling(rowsPerDay * interval / 86400.0);
            }

            HistoryProjection p = new HistoryProjection();
            if (retentionDays > 0) p.Rows = rowsPerDay * retentionDays;
            else if (rowsPerDay <= 0) p.Rows = rows;
            else if (maxRows.HasValue) p.Rows = maxRows.Value;
            else
            {
                p.Rows = rows + rowsPerDay * UnboundedDays;
                p.Unbounded = true;
            }
            if (maxRows.HasValue && p.Rows > maxRows.Value) p.Rows = maxRows.Value;
            return p;
        }

        private static long Round(double value)
        {
            if (Double.IsNaN(value) || value <= 0) return 0;
            if (value >= Int64.MaxValue) return Int64.MaxValue;
            return (long)Math.Round(value);
        }

        #endregion

        #region Private-Classes

        private sealed class HistoryProjection
        {
            public double Rows { get; set; } = 0;

            public bool Unbounded { get; set; } = false;
        }

        #endregion
    }
}
