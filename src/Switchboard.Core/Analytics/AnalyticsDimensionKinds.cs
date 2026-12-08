#nullable enable

namespace Switchboard.Core.Analytics
{
    /// <summary>
    /// Kinds of dimension counts kept in <c>analytics_dimension_counts</c>: values that are not part of the series key
    /// but can be grouped by, counted per listener and endpoint.
    /// </summary>
    public static class AnalyticsDimensionKinds
    {
        #region Public-Members

        /// <summary>
        /// The <c>grpc-status</c> of a gRPC call, from the response trailers (or the headers of a Trailers-Only
        /// response). The value is the status number, for example <c>0</c> or <c>14</c>.
        /// </summary>
        public const string GrpcStatus = "GrpcStatus";

        #endregion
    }
}
