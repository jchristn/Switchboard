#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Resolves which origin owns the health, passive ejection, and drain state of each origin. An origin with
    /// a valid <see cref="OriginServer.HealthFrom"/> uses its source's state; every other origin owns its own.
    /// Code that decides whether an origin can take traffic reads <see cref="OriginServer.StateOwner"/>, so a
    /// new kind of state (such as draining) only needs to live on the owner. Stateless and thread-safe; the
    /// resolved source is published to each origin with a volatile write.
    /// </summary>
    public static class OriginStateResolver
    {
        #region Public-Methods

        /// <summary>
        /// Resolve <see cref="OriginServer.StateOwner"/> for every origin in the list. A <c>HealthFrom</c> that
        /// names a missing origin, the origin itself, or an origin with a <c>HealthFrom</c> of its own is not
        /// followed: that origin owns its state and runs its own health check, and the problem is returned.
        /// Call this whenever the origin list changes.
        /// </summary>
        /// <param name="origins">All configured origins; null entries are skipped. Cannot be null.</param>
        /// <returns>Identifiers of origins whose <c>HealthFrom</c> could not be followed. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="origins"/> is null.</exception>
        public static List<string> Resolve(IEnumerable<OriginServer> origins)
        {
            ArgumentNullException.ThrowIfNull(origins);

            Dictionary<string, OriginServer> byId = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
            List<OriginServer> list = new List<OriginServer>();
            foreach (OriginServer origin in origins)
            {
                if (origin == null || String.IsNullOrEmpty(origin.Identifier)) continue;
                list.Add(origin);
                byId[origin.Identifier] = origin;
            }

            List<string> unresolved = new List<string>();
            foreach (OriginServer origin in list)
            {
                OriginServer? source = FindSource(origin, byId);
                origin.HealthSource = source;
                if (source == null && !String.IsNullOrEmpty(origin.HealthFrom)) unresolved.Add(origin.Identifier);
            }

            return unresolved;
        }

        /// <summary>
        /// Find the origin that owns the state of <paramref name="origin"/> by looking its <c>HealthFrom</c> up
        /// in <paramref name="originsById"/> now, without using the resolved <see cref="OriginServer.StateOwner"/>.
        /// </summary>
        /// <param name="origin">Origin. Cannot be null.</param>
        /// <param name="originsById">All configured origins keyed by identifier (ordinal). Cannot be null.</param>
        /// <returns>The source origin when <c>HealthFrom</c> is valid, otherwise <paramref name="origin"/>. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static OriginServer ResolveStateOwner(OriginServer origin, IReadOnlyDictionary<string, OriginServer> originsById)
        {
            ArgumentNullException.ThrowIfNull(origin);
            ArgumentNullException.ThrowIfNull(originsById);
            return FindSource(origin, originsById) ?? origin;
        }

        /// <summary>
        /// Resolve <see cref="OriginServer.StateOwner"/> for the DNS-expanded instances of one origin (D1), after
        /// <see cref="Resolve"/> has resolved the origin itself. When the origin has no <c>HealthFrom</c> source,
        /// each instance owns its state. When the source is expanded too, each instance follows the source's
        /// instance with the same address, so a node's instances follow the same node's instance; an instance with
        /// no partner owns its state. When the source is not expanded, every instance follows the source.
        /// </summary>
        /// <param name="parent">The expanded origin. Cannot be null.</param>
        /// <returns>Identifiers of instances that have a <c>HealthFrom</c> source but no instance at the same address. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="parent"/> is null.</exception>
        public static List<string> ResolveInstances(OriginServer parent)
        {
            ArgumentNullException.ThrowIfNull(parent);
            List<string> unpaired = new List<string>();
            OriginServer? source = parent.HealthSource;
            IReadOnlyList<OriginServer> sourceInstances = source != null ? source.Instances : Array.Empty<OriginServer>();
            foreach (OriginServer instance in parent.Instances)
            {
                if (instance == null) continue;
                if (source == null)
                {
                    instance.HealthSource = null;
                    continue;
                }

                if (sourceInstances.Count == 0)
                {
                    instance.HealthSource = source;
                    continue;
                }

                // Same address; among several (SRV instances on one address with different ports, 7.4.0) the one on the
                // same port is preferred.
                OriginServer? partner = null;
                foreach (OriginServer candidate in sourceInstances)
                {
                    if (candidate != null && candidate.Address != null && candidate.Address.Equals(instance.Address))
                    {
                        if (partner == null) partner = candidate;
                        if (candidate.Port == instance.Port)
                        {
                            partner = candidate;
                            break;
                        }
                    }
                }
                instance.HealthSource = partner;
                if (partner == null) unpaired.Add(instance.Identifier);
            }
            return unpaired;
        }

        #endregion

        #region Private-Methods

        private static OriginServer? FindSource(OriginServer origin, IReadOnlyDictionary<string, OriginServer> byId)
        {
            string? healthFrom = origin.HealthFrom;
            if (String.IsNullOrEmpty(healthFrom)) return null;
            if (String.Equals(healthFrom, origin.Identifier, StringComparison.Ordinal)) return null;
            if (!byId.TryGetValue(healthFrom, out OriginServer? source) || source == null) return null;
            if (ReferenceEquals(source, origin)) return null;
            if (!String.IsNullOrEmpty(source.HealthFrom)) return null;
            return source;
        }

        #endregion
    }
}
