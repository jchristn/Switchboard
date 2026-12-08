namespace Switchboard.Core.Analytics
{
    /// <summary>
    /// The windowed analytics route a query is parsed for; each takes a different set of parameters.
    /// </summary>
    public enum AnalyticsViewEnum
    {
        /// <summary>
        /// <c>GET /analytics/series</c>.
        /// </summary>
        Series,

        /// <summary>
        /// <c>GET /analytics/breakdown</c>.
        /// </summary>
        Breakdown,

        /// <summary>
        /// <c>GET /analytics/histogram</c>.
        /// </summary>
        Histogram,

        /// <summary>
        /// <c>GET /analytics/gauges</c>.
        /// </summary>
        Gauges,

        /// <summary>
        /// <c>GET /analytics/catalog</c>.
        /// </summary>
        Catalog
    }
}
