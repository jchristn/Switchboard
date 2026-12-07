#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// The outcome of deciding whether to compress one response.
    /// </summary>
    public class CompressionDecision
    {
        #region Public-Members

        /// <summary>
        /// The encoding to apply, or null to relay the response unchanged.
        /// </summary>
        public CompressionEncodingEnum? Encoding { get; set; } = null;

        /// <summary>
        /// Why the response is not compressed (a <c>TelemetryLabels.CompressionSkip</c> value), or null when it
        /// is compressed or compression is disabled for the endpoint.
        /// </summary>
        public string? SkipReason { get; set; } = null;

        /// <summary>
        /// True when the response's representation depends on <c>Accept-Encoding</c>, so caches must be told
        /// with <c>Vary: Accept-Encoding</c>. Set for every eligible response, compressed or not.
        /// </summary>
        public bool AddVary { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CompressionDecision()
        {
        }

        #endregion
    }
}
