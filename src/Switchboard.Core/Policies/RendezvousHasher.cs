#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Weighted rendezvous (highest random weight) hashing. Each candidate scores
    /// <c>-weight / ln(u)</c>, where <c>u</c> is a uniform value in (0, 1) derived from a stable 64-bit
    /// FNV-1a hash of the key and the candidate identifier; the highest score wins. Removing or adding a
    /// candidate only remaps keys owned by that candidate, and a candidate's share of keys is proportional
    /// to its weight. Results are stable across processes and restarts. Stateless and thread-safe.
    /// </summary>
    public static class RendezvousHasher
    {
        #region Public-Methods

        /// <summary>
        /// Pick the candidate index for a key.
        /// </summary>
        /// <param name="key">Affinity key; may be null (treated as empty).</param>
        /// <param name="identifiers">Candidate identifiers.</param>
        /// <param name="weights">Candidate weights (same length); non-positive weights are never chosen
        /// unless every weight is non-positive, in which case all weigh equally. May be null (equal weights).</param>
        /// <returns>Index of the chosen candidate, or -1 when there are none.</returns>
        /// <exception cref="ArgumentNullException">Thrown when identifiers is null.</exception>
        /// <exception cref="ArgumentException">Thrown when weights has a different length.</exception>
        public static int Pick(string? key, IReadOnlyList<string> identifiers, IReadOnlyList<double>? weights = null)
        {
            ArgumentNullException.ThrowIfNull(identifiers);
            if (weights != null && weights.Count != identifiers.Count)
                throw new ArgumentException("Weights must have one entry per identifier.", nameof(weights));
            if (identifiers.Count == 0) return -1;

            bool anyPositive = false;
            if (weights != null)
            {
                for (int i = 0; i < weights.Count; i++) if (weights[i] > 0) { anyPositive = true; break; }
            }

            int best = -1;
            double bestScore = Double.NegativeInfinity;
            string k = key ?? "";

            for (int i = 0; i < identifiers.Count; i++)
            {
                double w = (weights == null || !anyPositive) ? 1.0 : weights[i];
                if (w <= 0) continue;

                double score = Score(k, identifiers[i] ?? "", w);
                if (score > bestScore || (score == bestScore && best >= 0 && String.CompareOrdinal(identifiers[i], identifiers[best]) < 0))
                {
                    bestScore = score;
                    best = i;
                }
            }

            return best;
        }

        /// <summary>
        /// Rank every candidate for a key, best first: the order in which the candidates would be picked as each better one
        /// is removed (7.4.0). The first index is the one <see cref="Pick"/> returns. Candidates with a non-positive weight
        /// come last unless every weight is non-positive, in which case all weigh equally.
        /// </summary>
        /// <param name="key">Key; may be null (treated as empty).</param>
        /// <param name="identifiers">Candidate identifiers.</param>
        /// <param name="weights">Candidate weights (same length), or null for equal weights.</param>
        /// <returns>Candidate indexes, best first. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when identifiers is null.</exception>
        /// <exception cref="ArgumentException">Thrown when weights has a different length.</exception>
        public static List<int> Rank(string? key, IReadOnlyList<string> identifiers, IReadOnlyList<double>? weights = null)
        {
            ArgumentNullException.ThrowIfNull(identifiers);
            if (weights != null && weights.Count != identifiers.Count)
                throw new ArgumentException("Weights must have one entry per identifier.", nameof(weights));

            bool anyPositive = false;
            if (weights != null)
            {
                for (int i = 0; i < weights.Count; i++) if (weights[i] > 0) { anyPositive = true; break; }
            }

            string k = key ?? "";
            double[] scores = new double[identifiers.Count];
            List<int> order = new List<int>(identifiers.Count);
            for (int i = 0; i < identifiers.Count; i++)
            {
                double w = (weights == null || !anyPositive) ? 1.0 : weights[i];
                scores[i] = w > 0 ? Score(k, identifiers[i] ?? "", w) : Double.NegativeInfinity;
                order.Add(i);
            }

            order.Sort((a, b) =>
            {
                int byScore = scores[b].CompareTo(scores[a]);
                if (byScore != 0) return byScore;
                return String.CompareOrdinal(identifiers[a], identifiers[b]);
            });
            return order;
        }

        /// <summary>
        /// Compute the weighted rendezvous score of a key for one candidate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="identifier">Candidate identifier.</param>
        /// <param name="weight">Positive weight.</param>
        /// <returns>Score; higher wins.</returns>
        public static double Score(string key, string identifier, double weight)
        {
            ulong h = Mix(Fnv1a64(key + "\u0000" + identifier));
            // Map to (0, 1): use the top 53 bits and offset by half a step so u is never 0 or 1.
            double u = ((h >> 11) + 0.5) / 9007199254740992.0;
            return -weight / Math.Log(u);
        }

        /// <summary>
        /// 64-bit FNV-1a hash of the UTF-8 bytes of a string.
        /// </summary>
        /// <param name="value">Value; null hashes as empty.</param>
        /// <returns>Hash.</returns>
        public static ulong Fnv1a64(string? value)
        {
            const ulong offset = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offset;
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
            foreach (byte b in bytes)
            {
                hash ^= b;
                hash *= prime;
            }
            return hash;
        }

        #endregion

        #region Private-Methods

        private static ulong Mix(ulong x)
        {
            // SplitMix64 finalizer: spreads FNV's weak low-order avalanche across all bits.
            x ^= x >> 30;
            x *= 0xbf58476d1ce4e5b9UL;
            x ^= x >> 27;
            x *= 0x94d049bb133111ebUL;
            x ^= x >> 31;
            return x;
        }

        #endregion
    }
}
