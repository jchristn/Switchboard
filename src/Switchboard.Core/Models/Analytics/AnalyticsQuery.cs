#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Switchboard.Core.Analytics;

    /// <summary>
    /// The parsed parameters of a windowed analytics route (ANALYTICS.md, Common parameters and the route tables). Every
    /// rule that does not depend on the clock or the stored data is checked by <see cref="Parse"/>, which throws
    /// <see cref="AnalyticsQueryException"/> naming the parameter. Window rules that do (a <c>toUtc</c> too far ahead, too
    /// many points, a bucket finer than retention allows) are checked when the window is resolved.
    /// </summary>
    public class AnalyticsQuery
    {
        #region Public-Members

        /// <summary>
        /// Most gauges one gauges query may name.
        /// </summary>
        public const int MaxGauges = 10;

        /// <summary>
        /// Smallest <c>top</c>.
        /// </summary>
        public const int MinTop = 1;

        /// <summary>
        /// Largest <c>top</c>.
        /// </summary>
        public const int MaxTop = 50;

        /// <summary>
        /// The route the query was parsed for.
        /// </summary>
        public AnalyticsViewEnum View { get; set; } = AnalyticsViewEnum.Series;

        /// <summary>
        /// Named window; null with a custom window. Defaults to <see cref="AnalyticsRangeEnum.Day"/>.
        /// </summary>
        public AnalyticsRangeEnum? Range { get; set; } = null;

        /// <summary>
        /// Custom window start, UTC.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Custom window end, UTC.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>
        /// Bucket width override.
        /// </summary>
        public int? BucketMinutes { get; set; } = null;

        /// <summary>
        /// Instance filter (exact).
        /// </summary>
        public List<string> Instances { get; } = new List<string>();

        /// <summary>
        /// Listener filter (case-insensitive).
        /// </summary>
        public List<string> Listeners { get; } = new List<string>();

        /// <summary>
        /// Protocol filter.
        /// </summary>
        public HashSet<AnalyticsProtocolEnum> Protocols { get; } = new HashSet<AnalyticsProtocolEnum>();

        /// <summary>
        /// Client HTTP version filter.
        /// </summary>
        public HashSet<ClientHttpVersionEnum> ClientHttpVersions { get; } = new HashSet<ClientHttpVersionEnum>();

        /// <summary>
        /// Endpoint filter (exact; <c>(none)</c> matches records with no endpoint).
        /// </summary>
        public List<string> Endpoints { get; } = new List<string>();

        /// <summary>
        /// TCP endpoint filter (exact).
        /// </summary>
        public List<string> TcpEndpoints { get; } = new List<string>();

        /// <summary>
        /// Origin filter (exact).
        /// </summary>
        public List<string> Origins { get; } = new List<string>();

        /// <summary>
        /// Origin protocol filter.
        /// </summary>
        public HashSet<ClientHttpVersionEnum> OriginProtocols { get; } = new HashSet<ClientHttpVersionEnum>();

        /// <summary>
        /// Status class filter.
        /// </summary>
        public HashSet<StatusClassEnum> StatusClasses { get; } = new HashSet<StatusClassEnum>();

        /// <summary>
        /// Response source filter (HTTP records only).
        /// </summary>
        public HashSet<ResponseSourceEnum> Sources { get; } = new HashSet<ResponseSourceEnum>();

        /// <summary>
        /// TCP close reason filter (TCP records only).
        /// </summary>
        public HashSet<TcpCloseReasonEnum> CloseReasons { get; } = new HashSet<TcpCloseReasonEnum>();

        /// <summary>
        /// TCP outcome filter (TCP records only).
        /// </summary>
        public HashSet<TcpOutcomeEnum> Outcomes { get; } = new HashSet<TcpOutcomeEnum>();

        /// <summary>
        /// HTTP status codes left out before aggregation.
        /// </summary>
        public HashSet<int> ExcludeStatus { get; } = new HashSet<int>();

        /// <summary>
        /// Certificate filter (gauges only).
        /// </summary>
        public List<string> Certificates { get; } = new List<string>();

        /// <summary>
        /// The filter parameters the request gave, by contract name (for example <c>listener</c>).
        /// </summary>
        public HashSet<string> GivenFilters { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Series metric.
        /// </summary>
        public AnalyticsMetricEnum Metric { get; set; } = AnalyticsMetricEnum.Requests;

        /// <summary>
        /// Latency kind (series with metric=latency, breakdown).
        /// </summary>
        public LatencyKindEnum Latency { get; set; } = LatencyKindEnum.Total;

        /// <summary>
        /// Percentile fields filled by a latency series, in canonical order.
        /// </summary>
        public List<PercentileEnum> Percentiles { get; } = new List<PercentileEnum>();

        /// <summary>
        /// Counter name with metric=counter, as the catalog spells it.
        /// </summary>
        public string? Counter { get; set; } = null;

        /// <summary>
        /// Grouping dimension.
        /// </summary>
        public AnalyticsDimensionEnum GroupBy { get; set; } = AnalyticsDimensionEnum.None;

        /// <summary>
        /// Groups kept before the rest merge into <c>(other)</c> (or, for gauges, are dropped).
        /// </summary>
        public int Top { get; set; } = 8;

        /// <summary>
        /// Breakdown order.
        /// </summary>
        public AnalyticsOrderByEnum OrderBy { get; set; } = AnalyticsOrderByEnum.Count;

        /// <summary>
        /// Histogram measure.
        /// </summary>
        public HistogramMeasureEnum Measure { get; set; } = HistogramMeasureEnum.Total;

        /// <summary>
        /// Gauge names, as the catalog spells them.
        /// </summary>
        public List<string> Gauges { get; } = new List<string>();

        /// <summary>
        /// The <c>groupBy</c> values each route takes (ANALYTICS.md, Common parameters).
        /// </summary>
        public static IReadOnlyList<AnalyticsDimensionEnum> SeriesGroupBy { get; } = new AnalyticsDimensionEnum[]
        {
            AnalyticsDimensionEnum.None, AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol,
            AnalyticsDimensionEnum.ClientHttpVersion, AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.TcpEndpoint, AnalyticsDimensionEnum.Origin,
            AnalyticsDimensionEnum.OriginProtocol, AnalyticsDimensionEnum.StatusClass, AnalyticsDimensionEnum.StatusCode, AnalyticsDimensionEnum.Source,
            AnalyticsDimensionEnum.CloseReason, AnalyticsDimensionEnum.Outcome, AnalyticsDimensionEnum.TlsVersion
        };

        /// <summary>
        /// The <c>groupBy</c> values of <c>GET /analytics/breakdown</c>.
        /// </summary>
        public static IReadOnlyList<AnalyticsDimensionEnum> BreakdownGroupBy { get; } = new AnalyticsDimensionEnum[]
        {
            AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol, AnalyticsDimensionEnum.ClientHttpVersion,
            AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.TcpEndpoint, AnalyticsDimensionEnum.Origin, AnalyticsDimensionEnum.OriginProtocol,
            AnalyticsDimensionEnum.StatusClass, AnalyticsDimensionEnum.StatusCode, AnalyticsDimensionEnum.Source, AnalyticsDimensionEnum.CloseReason,
            AnalyticsDimensionEnum.Outcome, AnalyticsDimensionEnum.TlsVersion, AnalyticsDimensionEnum.CipherSuite, AnalyticsDimensionEnum.GrpcStatus,
            AnalyticsDimensionEnum.Host, AnalyticsDimensionEnum.ClientIp, AnalyticsDimensionEnum.UserAgent, AnalyticsDimensionEnum.Credential
        };

        /// <summary>
        /// The <c>groupBy</c> values of <c>GET /analytics/gauges</c>.
        /// </summary>
        public static IReadOnlyList<AnalyticsDimensionEnum> GaugesGroupBy { get; } = new AnalyticsDimensionEnum[]
        {
            AnalyticsDimensionEnum.None, AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol,
            AnalyticsDimensionEnum.Endpoint, AnalyticsDimensionEnum.Origin, AnalyticsDimensionEnum.Certificate
        };

        /// <summary>
        /// The filter parameters of the series, breakdown, and histogram routes, in contract order.
        /// </summary>
        public static IReadOnlyList<string> FilterParameters { get; } = new string[]
        {
            "instance", "listener", "protocol", "clientHttpVersion", "endpoint", "tcpEndpoint", "origin", "originProtocol",
            "statusClass", "source", "closeReason", "outcome", "excludeStatus"
        };

        /// <summary>
        /// The filter parameters of the gauges route.
        /// </summary>
        public static IReadOnlyList<string> GaugeFilterParameters { get; } = new string[] { "instance", "listener", "protocol", "endpoint", "origin", "certificate" };

        #endregion

        #region Private-Members

        private static readonly AnalyticsRangeEnum[] _Ranges = (AnalyticsRangeEnum[])Enum.GetValues(typeof(AnalyticsRangeEnum));
        private static readonly AnalyticsMetricEnum[] _Metrics = (AnalyticsMetricEnum[])Enum.GetValues(typeof(AnalyticsMetricEnum));
        private static readonly LatencyKindEnum[] _LatencyKinds = (LatencyKindEnum[])Enum.GetValues(typeof(LatencyKindEnum));
        private static readonly PercentileEnum[] _Percentiles = (PercentileEnum[])Enum.GetValues(typeof(PercentileEnum));
        private static readonly AnalyticsOrderByEnum[] _OrderBys = (AnalyticsOrderByEnum[])Enum.GetValues(typeof(AnalyticsOrderByEnum));
        private static readonly HistogramMeasureEnum[] _Measures = (HistogramMeasureEnum[])Enum.GetValues(typeof(HistogramMeasureEnum));
        private static readonly AnalyticsProtocolEnum[] _Protocols = (AnalyticsProtocolEnum[])Enum.GetValues(typeof(AnalyticsProtocolEnum));
        private static readonly ClientHttpVersionEnum[] _Versions = (ClientHttpVersionEnum[])Enum.GetValues(typeof(ClientHttpVersionEnum));
        private static readonly StatusClassEnum[] _StatusClasses = (StatusClassEnum[])Enum.GetValues(typeof(StatusClassEnum));
        private static readonly ResponseSourceEnum[] _Sources = (ResponseSourceEnum[])Enum.GetValues(typeof(ResponseSourceEnum));
        private static readonly TcpCloseReasonEnum[] _CloseReasons = (TcpCloseReasonEnum[])Enum.GetValues(typeof(TcpCloseReasonEnum));
        private static readonly TcpOutcomeEnum[] _Outcomes = (TcpOutcomeEnum[])Enum.GetValues(typeof(TcpOutcomeEnum));
        private static readonly AnalyticsDimensionEnum[] _Dimensions = (AnalyticsDimensionEnum[])Enum.GetValues(typeof(AnalyticsDimensionEnum));

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults of the series route.
        /// </summary>
        public AnalyticsQuery()
        {
        }

        /// <summary>
        /// Parse the query parameters of a windowed route.
        /// </summary>
        /// <param name="view">The route.</param>
        /// <param name="get">Reads a query parameter by name; null when absent.</param>
        /// <returns>Parsed query.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="get"/> is null.</exception>
        /// <exception cref="AnalyticsQueryException">Thrown when a parameter is invalid; the message names it.</exception>
        public static AnalyticsQuery Parse(AnalyticsViewEnum view, Func<string, string?> get)
        {
            ArgumentNullException.ThrowIfNull(get);
            AnalyticsQuery q = new AnalyticsQuery { View = view };
            q.ParseWindow(get);
            if (view == AnalyticsViewEnum.Catalog) return q;

            q.ParseFilters(get);
            switch (view)
            {
                case AnalyticsViewEnum.Series: q.ParseSeries(get); break;
                case AnalyticsViewEnum.Breakdown: q.ParseBreakdown(get); break;
                case AnalyticsViewEnum.Histogram: q.ParseHistogram(get); break;
                case AnalyticsViewEnum.Gauges: q.ParseGauges(get); break;
            }
            return q;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a latency kind is a connection setup kind (filters and groupBy limited to its dimensions).
        /// </summary>
        /// <param name="kind">Latency kind.</param>
        /// <returns>True for the setup kinds.</returns>
        public static bool IsSetupKind(LatencyKindEnum kind)
        {
            return kind != LatencyKindEnum.Total && kind != LatencyKindEnum.Ttfb && kind != LatencyKindEnum.Origin && kind != LatencyKindEnum.Overhead;
        }

        /// <summary>
        /// The dimensions a setup kind is kept by (ANALYTICS.md, Connection setup); instance always.
        /// </summary>
        /// <param name="kind">Setup kind.</param>
        /// <returns>Dimensions.</returns>
        public static IReadOnlyList<AnalyticsDimensionEnum> SetupDimensions(LatencyKindEnum kind)
        {
            switch (kind)
            {
                case LatencyKindEnum.ClientTls:
                    return new[] { AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.TlsVersion, AnalyticsDimensionEnum.CipherSuite };
                case LatencyKindEnum.ClientFirstRequest:
                    return new[] { AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.ClientHttpVersion };
                case LatencyKindEnum.OriginPoolWait:
                case LatencyKindEnum.OriginTls:
                    return new[] { AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Origin, AnalyticsDimensionEnum.OriginProtocol };
                case LatencyKindEnum.OriginDns:
                case LatencyKindEnum.OriginConnect:
                    return new[] { AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Origin };
                case LatencyKindEnum.TcpOriginConnect:
                    return new[] { AnalyticsDimensionEnum.Instance, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.TcpEndpoint, AnalyticsDimensionEnum.Origin, AnalyticsDimensionEnum.Protocol };
                default:
                    return _Dimensions;
            }
        }

        /// <summary>
        /// The latency kind of a histogram measure, or null for a size.
        /// </summary>
        /// <param name="measure">Measure.</param>
        /// <returns>Latency kind, or null.</returns>
        public static LatencyKindEnum? LatencyOf(HistogramMeasureEnum measure)
        {
            if (measure == HistogramMeasureEnum.RequestBytes || measure == HistogramMeasureEnum.ResponseBytes) return null;
            return Enum.Parse<LatencyKindEnum>(measure.ToString());
        }

        /// <summary>
        /// The query parameter spelling of a value: the enum name with its first letter lower-cased (<c>tcpEndpoint</c>).
        /// </summary>
        /// <param name="value">Enum value.</param>
        /// <returns>Parameter spelling.</returns>
        public static string Camel(Enum value)
        {
            string name = value.ToString();
            return name.Length == 0 ? name : Char.ToLowerInvariant(name[0]) + name.Substring(1);
        }

        #endregion

        #region Private-Methods

        private void ParseWindow(Func<string, string?> get)
        {
            string? range = Value(get, "range");
            string? from = Value(get, "fromUtc");
            string? to = Value(get, "toUtc");
            if (range != null && (from != null || to != null))
                throw new AnalyticsQueryException("range", "Invalid 'range': give either 'range' or 'fromUtc' and 'toUtc', not both.");
            if (range != null)
            {
                Range = ParseEnum("range", range, _Ranges, true);
            }
            else if (from != null || to != null)
            {
                if (from == null) throw new AnalyticsQueryException("fromUtc", "Invalid 'fromUtc': it is required with 'toUtc'.");
                if (to == null) throw new AnalyticsQueryException("toUtc", "Invalid 'toUtc': it is required with 'fromUtc'.");
                FromUtc = ParseTime("fromUtc", from);
                ToUtc = ParseTime("toUtc", to);
                if (FromUtc.Value >= ToUtc.Value) throw new AnalyticsQueryException("fromUtc", "Invalid 'fromUtc': it must be before 'toUtc'.");
            }
            else
            {
                Range = AnalyticsRangeEnum.Day;
            }

            string? bucket = Value(get, "bucketMinutes");
            if (bucket != null)
            {
                int minutes;
                if (!Int32.TryParse(bucket, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) || !AnalyticsTiers.IsTier(minutes))
                    throw new AnalyticsQueryException("bucketMinutes", "Invalid 'bucketMinutes': '" + bucket + "' is not one of 1, 15, 60, 360.");
                BucketMinutes = minutes;
            }
        }

        private void ParseFilters(Func<string, string?> get)
        {
            IReadOnlyList<string> allowed = View == AnalyticsViewEnum.Gauges ? GaugeFilterParameters : FilterParameters;
            if (View == AnalyticsViewEnum.Gauges)
            {
                foreach (string name in FilterParameters)
                {
                    if (!GaugeFilterParameters.Contains(name) && Value(get, name) != null)
                        throw new AnalyticsQueryException(name, "Invalid '" + name + "': the gauges route filters only by " + String.Join(", ", GaugeFilterParameters) + ".");
                }
            }

            foreach (string name in allowed)
            {
                string? raw = Value(get, name);
                if (raw == null) continue;
                List<string> parts = Split(raw);
                if (parts.Count == 0) continue;
                GivenFilters.Add(name);
                foreach (string part in parts)
                {
                    switch (name)
                    {
                        case "instance": AddDistinct(Instances, part, StringComparer.Ordinal); break;
                        case "listener": AddDistinct(Listeners, part, StringComparer.OrdinalIgnoreCase); break;
                        case "protocol": Protocols.Add(ParseEnum(name, part, _Protocols, false)); break;
                        case "clientHttpVersion": ClientHttpVersions.Add(ParseEnum(name, part, _Versions, false)); break;
                        case "endpoint": AddDistinct(Endpoints, part, StringComparer.Ordinal); break;
                        case "tcpEndpoint": AddDistinct(TcpEndpoints, part, StringComparer.Ordinal); break;
                        case "origin":
                            if (part.IndexOf('@') >= 0)
                                throw new AnalyticsQueryException(name, "Invalid 'origin': '" + part + "' names a DNS instance; use the origin it was expanded from.");
                            AddDistinct(Origins, part, StringComparer.Ordinal);
                            break;
                        case "originProtocol": OriginProtocols.Add(ParseEnum(name, part, _Versions, false)); break;
                        case "statusClass": StatusClasses.Add(ParseEnum(name, part, _StatusClasses, false)); break;
                        case "source": Sources.Add(ParseEnum(name, part, _Sources, false)); break;
                        case "closeReason": CloseReasons.Add(ParseEnum(name, part, _CloseReasons, false)); break;
                        case "outcome": Outcomes.Add(ParseEnum(name, part, _Outcomes, false)); break;
                        case "excludeStatus":
                            int code;
                            if (!Int32.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out code) || code < 400 || code > 599)
                                throw new AnalyticsQueryException(name, "Invalid 'excludeStatus': '" + part + "' is not a status code from 400 to 599.");
                            ExcludeStatus.Add(code);
                            break;
                        case "certificate": AddDistinct(Certificates, part, StringComparer.OrdinalIgnoreCase); break;
                    }
                }
            }
        }

        private void ParseSeries(Func<string, string?> get)
        {
            string? metric = Value(get, "metric");
            if (metric != null) Metric = ParseEnum("metric", metric, _Metrics, true);

            string? latency = Value(get, "latency");
            if (latency != null) Latency = ParseEnum("latency", latency, _LatencyKinds, true);

            string? percentiles = Value(get, "percentiles");
            HashSet<PercentileEnum> chosen = new HashSet<PercentileEnum>();
            if (percentiles != null)
            {
                foreach (string part in Split(percentiles)) chosen.Add(ParseEnum("percentiles", part, _Percentiles, true));
            }
            if (chosen.Count == 0)
            {
                chosen.Add(PercentileEnum.P50);
                chosen.Add(PercentileEnum.P95);
                chosen.Add(PercentileEnum.P99);
                chosen.Add(PercentileEnum.P999);
                chosen.Add(PercentileEnum.Avg);
            }
            foreach (PercentileEnum p in _Percentiles)
            {
                if (chosen.Contains(p)) Percentiles.Add(p);
            }

            string? counter = Value(get, "counter");
            if (Metric == AnalyticsMetricEnum.Counter)
            {
                if (counter == null) throw new AnalyticsQueryException("counter", "Invalid 'counter': it is required with metric=counter.");
                Counter = AnalyticsCounterNames.Find(counter);
                if (Counter == null) throw new AnalyticsQueryException("counter", "Invalid 'counter': '" + counter + "' is not a counter name (see Counters in GET /analytics/catalog).");
            }
            else if (counter != null)
            {
                throw new AnalyticsQueryException("counter", "Invalid 'counter': it is used only with metric=counter.");
            }

            Top = ParseTop(get, 8);
            GroupBy = ParseGroupBy(get, AnalyticsDimensionEnum.None, SeriesGroupBy, "series");

            if (Metric == AnalyticsMetricEnum.Counter)
            {
                AnalyticsCounterDefinition definition = AnalyticsCounterNames.FindDefinition(Counter)!;
                List<AnalyticsDimensionEnum> dims = new List<AnalyticsDimensionEnum> { AnalyticsDimensionEnum.Instance };
                dims.AddRange(definition.Dimensions);
                CheckDimensions(dims, "counter " + Counter);
            }
            else if (Metric == AnalyticsMetricEnum.Latency && IsSetupKind(Latency))
            {
                CheckDimensions(SetupDimensions(Latency), "latency=" + Camel(Latency));
            }
            else
            {
                CheckTlsGroupBy(Metric == AnalyticsMetricEnum.Latency ? Latency : LatencyKindEnum.Total);
            }
        }

        private void ParseBreakdown(Func<string, string?> get)
        {
            string? latency = Value(get, "latency");
            if (latency != null) Latency = ParseEnum("latency", latency, _LatencyKinds, true);
            string? orderBy = Value(get, "orderBy");
            if (orderBy != null) OrderBy = ParseEnum("orderBy", orderBy, _OrderBys, true);
            Top = ParseTop(get, 20);
            GroupBy = ParseGroupBy(get, AnalyticsDimensionEnum.Endpoint, BreakdownGroupBy, "breakdown");
            if (IsSetupKind(Latency)) CheckDimensions(SetupDimensions(Latency), "latency=" + Camel(Latency));
            else CheckTlsGroupBy(Latency);
        }

        private void ParseHistogram(Func<string, string?> get)
        {
            if (Value(get, "groupBy") != null) throw new AnalyticsQueryException("groupBy", "Invalid 'groupBy': the histogram route takes no groupBy.");
            if (Value(get, "top") != null) throw new AnalyticsQueryException("top", "Invalid 'top': the histogram route takes no top.");
            string? measure = Value(get, "measure");
            if (measure != null) Measure = ParseEnum("measure", measure, _Measures, true);
            LatencyKindEnum? kind = LatencyOf(Measure);
            if (kind.HasValue && IsSetupKind(kind.Value)) CheckDimensions(SetupDimensions(kind.Value), "measure=" + Camel(Measure));
        }

        private void ParseGauges(Func<string, string?> get)
        {
            string? metric = Value(get, "metric");
            if (metric == null) throw new AnalyticsQueryException("metric", "Invalid 'metric': one to " + MaxGauges + " gauge names are required (see Gauges in GET /analytics/catalog).");
            foreach (string part in Split(metric))
            {
                AnalyticsGaugeDefinition? definition = AnalyticsGaugeNames.Find(part);
                if (definition == null) throw new AnalyticsQueryException("metric", "Invalid 'metric': '" + part + "' is not a gauge name (see Gauges in GET /analytics/catalog).");
                if (!Gauges.Contains(definition.Name)) Gauges.Add(definition.Name);
            }
            if (Gauges.Count == 0) throw new AnalyticsQueryException("metric", "Invalid 'metric': one to " + MaxGauges + " gauge names are required (see Gauges in GET /analytics/catalog).");
            if (Gauges.Count > MaxGauges) throw new AnalyticsQueryException("metric", "Invalid 'metric': " + Gauges.Count + " gauges were named; at most " + MaxGauges + " are allowed.");

            Top = ParseTop(get, 10);
            GroupBy = ParseGroupBy(get, AnalyticsDimensionEnum.None, GaugesGroupBy, "gauges");
            if (GroupBy != AnalyticsDimensionEnum.None && GroupBy != AnalyticsDimensionEnum.Instance)
            {
                bool any = false;
                foreach (string gauge in Gauges)
                {
                    if (AnalyticsGaugeNames.Find(gauge)!.Dimensions.Contains(GroupBy)) any = true;
                }
                if (!any) throw new AnalyticsQueryException("groupBy", "Invalid 'groupBy': none of the requested gauges is kept by " + Camel(GroupBy) + ".");
            }
        }

        private int ParseTop(Func<string, string?> get, int defaultValue)
        {
            string? top = Value(get, "top");
            if (top == null) return defaultValue;
            int parsed;
            if (!Int32.TryParse(top, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < MinTop || parsed > MaxTop)
                throw new AnalyticsQueryException("top", "Invalid 'top': '" + top + "' is not an integer from " + MinTop + " to " + MaxTop + ".");
            return parsed;
        }

        private static AnalyticsDimensionEnum ParseGroupBy(Func<string, string?> get, AnalyticsDimensionEnum defaultValue, IReadOnlyList<AnalyticsDimensionEnum> allowed, string route)
        {
            string? groupBy = Value(get, "groupBy");
            if (groupBy == null) return defaultValue;
            AnalyticsDimensionEnum parsed = ParseEnum("groupBy", groupBy, _Dimensions, true);
            if (!allowed.Contains(parsed))
            {
                throw new AnalyticsQueryException("groupBy", "Invalid 'groupBy': the " + route + " route does not take '" + groupBy + "'; it takes "
                    + String.Join(", ", allowed.Select(d => Camel(d))) + ".");
            }
            return parsed;
        }

        // Filters and groupBy on dimensions a setup kind or a counter does not carry are 400.
        private void CheckDimensions(IReadOnlyList<AnalyticsDimensionEnum> dimensions, string what)
        {
            foreach (string name in GivenFilters)
            {
                AnalyticsDimensionEnum dimension = FilterDimension(name);
                if (!dimensions.Contains(dimension))
                    throw new AnalyticsQueryException(name, "Invalid '" + name + "': " + what + " is not kept by " + Camel(dimension) + "; it is kept by " + String.Join(", ", dimensions.Select(d => Camel(d))) + ".");
            }
            if (GroupBy != AnalyticsDimensionEnum.None && !dimensions.Contains(GroupBy))
                throw new AnalyticsQueryException("groupBy", "Invalid 'groupBy': " + what + " is not kept by " + Camel(GroupBy) + "; it is kept by " + String.Join(", ", dimensions.Select(d => Camel(d))) + ".");
        }

        private void CheckTlsGroupBy(LatencyKindEnum kind)
        {
            if ((GroupBy == AnalyticsDimensionEnum.TlsVersion || GroupBy == AnalyticsDimensionEnum.CipherSuite) && kind != LatencyKindEnum.ClientTls)
                throw new AnalyticsQueryException("groupBy", "Invalid 'groupBy': " + Camel(GroupBy) + " needs latency=clientTls.");
        }

        private static AnalyticsDimensionEnum FilterDimension(string parameter)
        {
            switch (parameter)
            {
                case "instance": return AnalyticsDimensionEnum.Instance;
                case "listener": return AnalyticsDimensionEnum.Listener;
                case "protocol": return AnalyticsDimensionEnum.Protocol;
                case "clientHttpVersion": return AnalyticsDimensionEnum.ClientHttpVersion;
                case "endpoint": return AnalyticsDimensionEnum.Endpoint;
                case "tcpEndpoint": return AnalyticsDimensionEnum.TcpEndpoint;
                case "origin": return AnalyticsDimensionEnum.Origin;
                case "originProtocol": return AnalyticsDimensionEnum.OriginProtocol;
                case "statusClass": return AnalyticsDimensionEnum.StatusClass;
                case "source": return AnalyticsDimensionEnum.Source;
                case "closeReason": return AnalyticsDimensionEnum.CloseReason;
                case "outcome": return AnalyticsDimensionEnum.Outcome;
                case "excludeStatus": return AnalyticsDimensionEnum.StatusCode;
                case "certificate": return AnalyticsDimensionEnum.Certificate;
                default: return AnalyticsDimensionEnum.None;
            }
        }

        // Query values can arrive percent-encoded (URLSearchParams sends a comma as %2C and a colon as %3A), so they
        // are decoded as EnumerationQueryParser does; a value that does not decode is kept as given.
        private static string? Value(Func<string, string?> get, string name)
        {
            string? value = get(name);
            if (value == null) return null;
            if (value.IndexOf('%') >= 0)
            {
                try
                {
                    value = Uri.UnescapeDataString(value);
                }
                catch (UriFormatException)
                {
                }
            }
            value = value.Trim();
            return value.Length == 0 ? null : value;
        }

        private static List<string> Split(string value)
        {
            return new List<string>(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        private static void AddDistinct(List<string> list, string value, StringComparer comparer)
        {
            foreach (string existing in list)
            {
                if (comparer.Equals(existing, value)) return;
            }
            list.Add(value);
        }

        private static DateTime ParseTime(string name, string value)
        {
            DateTime parsed;
            if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
                throw new AnalyticsQueryException(name, "Invalid '" + name + "': '" + value + "' is not an ISO 8601 time (for example 2026-12-07T10:00:00Z).");
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        // Values match the enum names case-insensitively; numbers are refused. The error lists the accepted values in the
        // query spelling: camelCase for words the client picks (range, metric, groupBy), the enum name for data values.
        private static T ParseEnum<T>(string name, string value, T[] allowed, bool camel) where T : struct, Enum
        {
            foreach (T candidate in allowed)
            {
                if (String.Equals(candidate.ToString(), value, StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            throw new AnalyticsQueryException(name, "Invalid '" + name + "': '" + value + "' is not one of "
                + String.Join(", ", allowed.Select(a => camel ? Camel(a) : a.ToString())) + ".");
        }

        #endregion
    }
}
