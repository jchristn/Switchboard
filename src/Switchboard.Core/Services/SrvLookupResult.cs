#nullable enable

namespace Switchboard.Core.Services
{
    using System.Collections.Generic;

    /// <summary>
    /// The result of an SRV lookup (<see cref="IOriginSrvResolver"/>, 7.4.0).
    /// </summary>
    public class SrvLookupResult
    {
        #region Public-Members

        /// <summary>
        /// The SRV records, in the order received. A record whose target is "." (the service is not offered) is left out.
        /// Never null.
        /// </summary>
        public List<SrvTargetRecord> Records { get; set; } = new List<SrvTargetRecord>();

        /// <summary>
        /// The smallest time to live, in seconds, of the records used (the SRV records and the address records of their
        /// targets); null when unknown, for example with no records.
        /// </summary>
        public int? TtlSeconds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SrvLookupResult()
        {
        }

        #endregion
    }
}
