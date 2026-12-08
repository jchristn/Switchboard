#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Groups management history rows by route group, route template, or principal one row at a time, so the management
    /// API usage breakdown (<c>GET /management-history/breakdown</c>) can be built while streaming pages from the
    /// database, as <see cref="TimeSeriesAggregator"/> does for the activity chart. Memory is bounded by the number of
    /// distinct keys, which the management API's routes and principals keep small. Not thread-safe; use one instance per
    /// aggregation.
    /// </summary>
    public class ManagementHistoryBreakdownAggregator
    {
        #region Public-Members

        /// <summary>
        /// Key of calls with no principal (unauthenticated), and the route group of the base path itself.
        /// </summary>
        public const string NoneKey = "(none)";

        /// <summary>
        /// Key of the row the groups past <c>top</c> fold into.
        /// </summary>
        public const string OtherKey = "(other)";

        /// <summary>
        /// Smallest <c>top</c>.
        /// </summary>
        public const int MinTop = 1;

        /// <summary>
        /// Largest <c>top</c>.
        /// </summary>
        public const int MaxTop = 50;

        /// <summary>
        /// Default <c>top</c>.
        /// </summary>
        public const int DefaultTop = 10;

        /// <summary>
        /// Group by the first segment of the route template after the base path.
        /// </summary>
        public const string GroupByRouteGroup = "routeGroup";

        /// <summary>
        /// Group by route template.
        /// </summary>
        public const string GroupByRoute = "route";

        /// <summary>
        /// Group by principal (user or credential name).
        /// </summary>
        public const string GroupByPrincipal = "principal";

        /// <summary>
        /// The accepted <c>groupBy</c> values, in their documented spelling.
        /// </summary>
        public static IReadOnlyList<string> GroupByValues { get; } = new List<string> { GroupByRouteGroup, GroupByRoute, GroupByPrincipal };

        /// <summary>
        /// The <c>groupBy</c> in effect, in its documented spelling.
        /// </summary>
        public string GroupBy { get; }

        /// <summary>
        /// Calls added.
        /// </summary>
        public long Total
        {
            get => _Total;
        }

        /// <summary>
        /// Calls added with a status of 400 or more.
        /// </summary>
        public long Failure
        {
            get => _Failure;
        }

        #endregion

        #region Private-Members

        private readonly string _BasePath;
        private readonly Dictionary<string, ManagementHistoryBreakdownRow> _Rows = new Dictionary<string, ManagementHistoryBreakdownRow>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _DurationSums = new Dictionary<string, double>(StringComparer.Ordinal);
        private long _Total = 0;
        private long _Failure = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="groupBy">One of <see cref="GroupByValues"/>, case-insensitive.</param>
        /// <param name="basePath">The management base path (<c>/_sb/v1.0</c>), removed from a route template before its
        /// first segment is taken as the route group.</param>
        /// <exception cref="ArgumentException">Thrown when groupBy is not one of <see cref="GroupByValues"/>.</exception>
        public ManagementHistoryBreakdownAggregator(string? groupBy, string? basePath)
        {
            string? found = FindGroupBy(groupBy);
            GroupBy = found ?? throw new ArgumentException("groupBy must be one of " + String.Join(", ", GroupByValues) + ".", nameof(groupBy));
            _BasePath = String.IsNullOrEmpty(basePath) ? "" : basePath.TrimEnd('/');
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The documented spelling of a <c>groupBy</c> value, matched case-insensitively.
        /// </summary>
        /// <param name="groupBy">Value to look up.</param>
        /// <returns>The documented spelling, or null when unknown.</returns>
        public static string? FindGroupBy(string? groupBy)
        {
            if (String.IsNullOrEmpty(groupBy)) return null;
            foreach (string candidate in GroupByValues)
            {
                if (String.Equals(candidate, groupBy, StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            return null;
        }

        /// <summary>
        /// The route group of a route template: its first segment after the base path (<c>origins</c> for
        /// <c>/_sb/v1.0/origins/{guid}</c>), <see cref="ManagementHistoryRecord.UnmatchedRoute"/> for an unmatched path,
        /// or <see cref="NoneKey"/> for the base path itself.
        /// </summary>
        /// <param name="routeTemplate">Route template.</param>
        /// <param name="basePath">Management base path.</param>
        /// <returns>Route group.</returns>
        public static string RouteGroupOf(string? routeTemplate, string? basePath)
        {
            if (String.IsNullOrEmpty(routeTemplate) || routeTemplate == ManagementHistoryRecord.UnmatchedRoute) return ManagementHistoryRecord.UnmatchedRoute;
            string prefix = String.IsNullOrEmpty(basePath) ? "" : basePath.TrimEnd('/');
            string rest = routeTemplate;
            if (prefix.Length > 0 && rest.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) rest = rest.Substring(prefix.Length);
            else if (prefix.Length > 0 && String.Equals(rest, prefix, StringComparison.OrdinalIgnoreCase)) rest = "";
            rest = rest.TrimStart('/');
            if (rest.Length == 0) return NoneKey;
            int slash = rest.IndexOf('/');
            return slash < 0 ? rest : rest.Substring(0, slash);
        }

        /// <summary>
        /// Add one row.
        /// </summary>
        /// <param name="record">Row. Null is ignored.</param>
        public void Add(ManagementHistoryRecord? record)
        {
            if (record == null) return;
            AddGroup(record.RouteTemplate, record.Principal, record.Success, 1, record.DurationMs, record.TimestampUtc);
        }

        /// <summary>
        /// Add a group of calls counted by the database that share a route template, a principal, and a result.
        /// Equivalent to calling <see cref="Add"/> for each of them. A count below 1 is ignored.
        /// </summary>
        /// <param name="routeTemplate">Route template of the calls; may be null.</param>
        /// <param name="principal">Principal of the calls; null or empty for unauthenticated calls.</param>
        /// <param name="success">Whether the calls succeeded.</param>
        /// <param name="count">Calls in the group.</param>
        /// <param name="durationSumMs">Summed duration of the calls in milliseconds.</param>
        /// <param name="lastUtc">Time of the latest call in the group; may be null.</param>
        public void AddGroup(string? routeTemplate, string? principal, bool success, long count, double durationSumMs, DateTime? lastUtc)
        {
            if (count < 1) return;
            string key;
            if (GroupBy == GroupByRouteGroup) key = RouteGroupOf(routeTemplate, _BasePath);
            else if (GroupBy == GroupByRoute) key = routeTemplate ?? "";
            else key = String.IsNullOrEmpty(principal) ? NoneKey : principal;

            if (!_Rows.TryGetValue(key, out ManagementHistoryBreakdownRow? row))
            {
                row = new ManagementHistoryBreakdownRow { Key = key };
                _Rows[key] = row;
                _DurationSums[key] = 0;
            }

            row.Total += count;
            if (success) row.Success += count;
            else row.Failure += count;
            _DurationSums[key] += durationSumMs;
            if (lastUtc.HasValue && (row.LastUtc == null || lastUtc.Value > row.LastUtc.Value)) row.LastUtc = lastUtc.Value;

            _Total += count;
            if (!success) _Failure += count;
        }

        /// <summary>
        /// The rows, most calls first (ties by key), at most <paramref name="top"/> plus an <see cref="OtherKey"/> row
        /// for the rest.
        /// </summary>
        /// <param name="top">Rows to keep, clamped to <see cref="MinTop"/> to <see cref="MaxTop"/>.</param>
        /// <returns>Rows.</returns>
        public List<ManagementHistoryBreakdownRow> Build(int top)
        {
            int keep = Math.Clamp(top, MinTop, MaxTop);
            List<ManagementHistoryBreakdownRow> ordered = _Rows.Values
                .OrderByDescending(r => r.Total)
                .ThenBy(r => r.Key, StringComparer.Ordinal)
                .ToList();

            List<ManagementHistoryBreakdownRow> rows = new List<ManagementHistoryBreakdownRow>();
            ManagementHistoryBreakdownRow? other = null;
            double otherDuration = 0;
            foreach (ManagementHistoryBreakdownRow source in ordered)
            {
                double durationSum = _DurationSums[source.Key];
                if (rows.Count < keep)
                {
                    rows.Add(Finish(source, durationSum));
                    continue;
                }

                other ??= new ManagementHistoryBreakdownRow { Key = OtherKey };
                other.Total += source.Total;
                other.Success += source.Success;
                other.Failure += source.Failure;
                otherDuration += durationSum;
                if (source.LastUtc != null && (other.LastUtc == null || source.LastUtc.Value > other.LastUtc.Value)) other.LastUtc = source.LastUtc;
            }

            if (other != null) rows.Add(Finish(other, otherDuration));
            return rows;
        }

        #endregion

        #region Private-Methods

        private static ManagementHistoryBreakdownRow Finish(ManagementHistoryBreakdownRow source, double durationSum)
        {
            return new ManagementHistoryBreakdownRow
            {
                Key = source.Key,
                Total = source.Total,
                Success = source.Success,
                Failure = source.Failure,
                AvgDurationMs = source.Total > 0 ? Math.Round(durationSum / source.Total, 2) : 0,
                LastUtc = source.LastUtc
            };
        }

        #endregion
    }
}
