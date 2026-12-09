namespace SampleGateway
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core;

    /// <summary>
    /// Per-tenant usage, fed by the completion callbacks (<see cref="SwitchboardCallbacks.RequestCompleted"/> and
    /// <see cref="SwitchboardCallbacks.TcpSessionCompleted"/>). The tenant comes from the decision's or the TCP
    /// handler's <c>State</c>, so nothing is looked up again. Requests no tenant was resolved for (a missing token)
    /// count under <see cref="Anonymous"/>. Thread safe.
    /// </summary>
    public sealed class UsageMeter
    {
        #region Public-Members

        /// <summary>
        /// The key for requests and sessions without a tenant.
        /// </summary>
        public const string Anonymous = "(anonymous)";

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, TenantUsage> _Usage = new ConcurrentDictionary<string, TenantUsage>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one finished HTTP request. Assign to <see cref="SwitchboardCallbacks.RequestCompleted"/>. Runs on
        /// Switchboard's completion queue, never on the request path, so it must stay cheap.
        /// </summary>
        /// <param name="summary">The request's summary.</param>
        // guide:begin completion-request
        public void OnRequestCompleted(GatewayRequestSummary summary)
        {
            string key = (summary.State as Tenant)?.Id ?? Anonymous;
            _Usage.GetOrAdd(key, _ => new TenantUsage()).AddRequest(summary.StatusCode, summary.BytesIn, summary.BytesOut);
        }
        // guide:end completion-request

        /// <summary>
        /// Count one finished TCP session. Assign to <see cref="SwitchboardCallbacks.TcpSessionCompleted"/>.
        /// </summary>
        /// <param name="summary">The session's summary.</param>
        // guide:begin completion-tcp
        public void OnTcpSessionCompleted(TcpSessionSummary summary)
        {
            string key = (summary.State as Tenant)?.Id ?? Anonymous;
            _Usage.GetOrAdd(key, _ => new TenantUsage()).AddTcpSession(summary.BytesFromClient + summary.BytesToClient);
        }
        // guide:end completion-tcp

        /// <summary>
        /// The counters of one tenant.
        /// </summary>
        /// <param name="key">Tenant identifier, or <see cref="Anonymous"/>.</param>
        /// <returns>The counters, or null when nothing was counted for the key yet.</returns>
        public TenantUsage? Get(string key)
        {
            return _Usage.TryGetValue(key, out TenantUsage? usage) ? usage : null;
        }

        /// <summary>
        /// Every tenant's counters, ordered by key. A copy of the key set; the counters are live.
        /// </summary>
        /// <returns>Counters by tenant. Never null.</returns>
        public SortedDictionary<string, TenantUsage> Snapshot()
        {
            return new SortedDictionary<string, TenantUsage>(_Usage.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal), StringComparer.Ordinal);
        }

        #endregion
    }
}
