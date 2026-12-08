#nullable enable

namespace Switchboard.Core
{
    using System;

    /// <summary>
    /// Passive ejection state changes on an origin's state owner (the <c>HealthFrom</c> source, or the origin
    /// itself): ejection after <c>MaxFailures</c> consecutive failures, backoff for an origin ejected again within
    /// <c>EjectionBackoffWindowMs</c> of returning (the ejection time doubles each time, up to
    /// <c>MaxEjectionDurationMs</c>), and early return once the owner's active health check passes
    /// <c>HealthyThreshold</c> consecutive checks begun after the ejection. Only the health check service reports
    /// checks, so an origin without an active health check never returns early. Every method requires the caller
    /// to hold the owner's <c>Lock</c>.
    /// </summary>
    internal static class PassiveEjection
    {
        #region Internal-Members

        /// <summary>
        /// Largest backoff level kept. The duration reaches its cap long before this.
        /// </summary>
        internal const int MaxBackoffLevel = 30;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Record a proxied request or connection outcome on the state owner. A success clears the consecutive
        /// failure count and any ejection. A failure counts toward <c>MaxFailures</c>; reaching it ejects the owner,
        /// for <c>EjectionDurationMs</c>, or with backoff when the last ejection ended within
        /// <c>EjectionBackoffWindowMs</c>. A failure while the owner is still ejected (a request already in flight)
        /// renews the ejection at the same backoff level. Caller must hold <c>owner.Lock</c>.
        /// </summary>
        /// <param name="owner">State owner. Cannot be null.</param>
        /// <param name="failure">True for a failure.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <param name="durationMs">Ejection time applied, in milliseconds, when this call ejected the owner; else 0.</param>
        /// <param name="backedOff">True when this ejection was lengthened by backoff.</param>
        /// <returns>True when this call ejected the owner.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="owner"/> is null.</exception>
        internal static bool RecordOutcome(OriginServer owner, bool failure, DateTime nowUtc, out int durationMs, out bool backedOff)
        {
            ArgumentNullException.ThrowIfNull(owner);
            durationMs = 0;
            backedOff = false;

            if (!failure)
            {
                owner.ConsecutiveProxyFailures = 0;
                if (owner.EjectedUntilUtc.HasValue && nowUtc < owner.EjectedUntilUtc.Value) owner.EjectionEndedUtc = nowUtc;
                owner.EjectedUntilUtc = null;
                owner.EjectionChecksPassed = 0;
                return false;
            }

            owner.ConsecutiveProxyFailures++;
            if (owner.MaxFailures <= 0 || owner.ConsecutiveProxyFailures < owner.MaxFailures) return false;

            bool stillEjected = owner.EjectedUntilUtc.HasValue && nowUtc < owner.EjectedUntilUtc.Value;
            int level;
            if (stillEjected)
            {
                level = owner.EjectionBackoffLevel;
            }
            else if (owner.EjectionBackoffWindowMs > 0
                && owner.EjectionEndedUtc.HasValue
                && nowUtc >= owner.EjectionEndedUtc.Value
                && (nowUtc - owner.EjectionEndedUtc.Value).TotalMilliseconds <= owner.EjectionBackoffWindowMs)
            {
                level = Math.Min(owner.EjectionBackoffLevel + 1, MaxBackoffLevel);
                backedOff = true;
            }
            else
            {
                level = 0;
            }

            durationMs = Duration(owner.EjectionDurationMs, owner.MaxEjectionDurationMs, level);
            owner.ConsecutiveProxyFailures = 0;
            owner.EjectionBackoffLevel = level;
            owner.EjectedAtUtc = nowUtc;
            owner.EjectedUntilUtc = nowUtc.AddMilliseconds(durationMs);
            owner.EjectionEndedUtc = owner.EjectedUntilUtc;
            owner.EjectionChecksPassed = 0;
            return true;
        }

        /// <summary>
        /// Record an active health check result on the state owner. While the owner is ejected, each passing check
        /// that began after the ejection started counts; a failing check resets the count. When the count reaches
        /// the owner's <c>HealthyThreshold</c>, the ejection ends early and slow start (when configured) begins.
        /// Caller must hold <c>owner.Lock</c>.
        /// </summary>
        /// <param name="owner">State owner whose own health check produced the result. Cannot be null.</param>
        /// <param name="success">True when the check passed.</param>
        /// <param name="probeStartUtc">When the check began (UTC).</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <returns>True when this check ended the ejection early.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="owner"/> is null.</exception>
        internal static bool RecordHealthCheck(OriginServer owner, bool success, DateTime probeStartUtc, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(owner);

            if (!owner.EjectedUntilUtc.HasValue || nowUtc >= owner.EjectedUntilUtc.Value)
            {
                owner.EjectionChecksPassed = 0;
                return false;
            }

            if (!success)
            {
                owner.EjectionChecksPassed = 0;
                return false;
            }

            // A check that began before the ejection says nothing about the origin since.
            if (owner.EjectedAtUtc.HasValue && probeStartUtc < owner.EjectedAtUtc.Value) return false;

            owner.EjectionChecksPassed++;
            if (owner.EjectionChecksPassed < owner.HealthyThreshold) return false;

            owner.EjectedUntilUtc = null;
            owner.EjectionEndedUtc = nowUtc;
            owner.EjectionReturnedUtc = nowUtc;
            owner.EjectionChecksPassed = 0;
            return true;
        }

        /// <summary>
        /// Ejection time for a backoff level: <paramref name="baseMs"/> doubled <paramref name="level"/> times, never
        /// more than the larger of <paramref name="capMs"/> and <paramref name="baseMs"/>.
        /// </summary>
        /// <param name="baseMs">Base ejection time (<c>EjectionDurationMs</c>).</param>
        /// <param name="capMs">Cap (<c>MaxEjectionDurationMs</c>).</param>
        /// <param name="level">Number of doublings; negative is treated as 0.</param>
        /// <returns>Ejection time in milliseconds.</returns>
        internal static int Duration(int baseMs, int capMs, int level)
        {
            long cap = Math.Max(capMs, baseMs);
            long duration = baseMs;
            for (int i = 0; i < level && duration < cap; i++) duration *= 2;
            if (duration > cap) duration = cap;
            return (int)duration;
        }

        #endregion
    }
}
