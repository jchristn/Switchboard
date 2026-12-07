#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Snapshot of the configured origins keyed by identifier, used to find an origin's labels when a metric is
    /// recorded with only the origin identifier. Rebuilt when the settings' origin list is replaced or changes
    /// size. Immutable once built, so it can be shared between threads.
    /// </summary>
    internal sealed class OriginLabelIndex
    {
        #region Internal-Members

        /// <summary>
        /// The origin list this snapshot was built from.
        /// </summary>
        internal List<OriginServer>? Source { get; }

        /// <summary>
        /// Number of entries in <see cref="Source"/> when the snapshot was built.
        /// </summary>
        internal int Count { get; }

        /// <summary>
        /// Origins keyed by identifier (ordinal).
        /// </summary>
        internal IReadOnlyDictionary<string, OriginServer> ById { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Build a snapshot of the given origin list.
        /// </summary>
        /// <param name="origins">Origins; null builds an empty snapshot.</param>
        internal OriginLabelIndex(List<OriginServer>? origins)
        {
            Source = origins;
            Dictionary<string, OriginServer> byId = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
            int count = 0;
            if (origins != null)
            {
                try
                {
                    count = origins.Count;
                    foreach (OriginServer origin in origins)
                    {
                        if (origin != null && !String.IsNullOrEmpty(origin.Identifier)) byId[origin.Identifier] = origin;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The list changed while it was read; the count mismatch makes the next lookup rebuild.
                    count = -1;
                }
            }

            Count = count;
            ById = byId;
        }

        #endregion
    }
}
