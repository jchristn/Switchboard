#nullable enable

namespace Switchboard.Core.Caching
{
    /// <summary>
    /// Whether a response may be stored, and for how long it is fresh.
    /// </summary>
    public sealed class StoreDecision
    {
        #region Public-Members

        /// <summary>
        /// True when the response may be stored.
        /// </summary>
        public bool Storable { get; set; } = false;

        /// <summary>
        /// Freshness lifetime in seconds; 0 when it must be revalidated before every use.
        /// </summary>
        public double FreshnessSeconds { get; set; } = 0;

        /// <summary>
        /// Why it may not be stored (a telemetry label such as <c>no_store</c>), or null.
        /// </summary>
        public string? Reason { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StoreDecision()
        {
        }

        /// <summary>
        /// A decision not to store.
        /// </summary>
        /// <param name="reason">Reason label.</param>
        /// <returns>Decision.</returns>
        public static StoreDecision No(string reason)
        {
            return new StoreDecision { Storable = false, Reason = reason };
        }

        #endregion
    }
}
