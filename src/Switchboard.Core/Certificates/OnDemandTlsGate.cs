#nullable enable

namespace Switchboard.Core.Certificates
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Settings;

    /// <summary>
    /// The gates in front of on-demand issuance (7.4.0): the allow-list, the ask URL, and the host's hook (every
    /// configured gate must allow a name; with none configured, only names an issuer rule explicitly sends to the
    /// internal CA pass), plus the per-minute issuance limit, the concurrency limit, and the negative cache of refused and
    /// failed names. Fails closed: an error or a timeout in any gate refuses. Thread-safe.
    /// </summary>
    internal sealed class OnDemandTlsGate : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// Most names kept in the negative cache; when full, expired entries are dropped, then the whole cache if needed.
        /// </summary>
        internal const int MaxNegativeEntries = 10000;

        /// <summary>
        /// Limits concurrent issuances to <see cref="OnDemandTlsSettings.MaxConcurrentIssuances"/>.
        /// </summary>
        internal SemaphoreSlim Concurrency { get; }

        /// <summary>
        /// Names in the negative cache now (expired entries included until they are pruned).
        /// </summary>
        internal int NegativeCount => _Negative.Count;

        #endregion

        #region Private-Members

        private readonly CertificatesSettings _Settings;
        private readonly Func<string, CancellationToken, Task<bool>>? _Hook;
        private readonly Func<DateTime> _Clock;
        private readonly HttpClient _Http;
        private readonly bool _OwnsHttp;
        private readonly ConcurrentDictionary<string, DateTime> _Negative = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly object _RateLock = new object();
        private long _RateWindow = -1;
        private int _RateCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Certificate settings (read at each check; restart-required, so effectively fixed).</param>
        /// <param name="hook">Host hook (<c>SwitchboardHostOptions.OnDemandTlsAllowed</c>); null for none.</param>
        /// <param name="clock">Clock; null for <see cref="DateTime.UtcNow"/>.</param>
        /// <param name="http">HTTP client for the ask URL; null creates one (no redirects, no cookies).</param>
        internal OnDemandTlsGate(CertificatesSettings settings, Func<string, CancellationToken, Task<bool>>? hook, Func<DateTime>? clock = null, HttpClient? http = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Hook = hook;
            _Clock = clock ?? (() => DateTime.UtcNow);
            if (http != null)
            {
                _Http = http;
            }
            else
            {
                _Http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
                _Http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
                _OwnsHttp = true;
            }
            Concurrency = new SemaphoreSlim(settings.OnDemand.MaxConcurrentIssuances, settings.OnDemand.MaxConcurrentIssuances);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// True when at least one gate (allow-list, ask URL, or host hook) is configured.
        /// </summary>
        internal bool HasGate => _Settings.OnDemand.AllowedNames.Count > 0 || _Settings.OnDemand.AskUrl != null || _Hook != null;

        /// <summary>
        /// True when the name is in the negative cache and its entry has not expired.
        /// </summary>
        /// <param name="name">Normalized name.</param>
        /// <returns>True when cached as refused or failed.</returns>
        internal bool IsNegativeCached(string name)
        {
            if (!_Negative.TryGetValue(name, out DateTime until)) return false;
            if (_Clock() < until) return true;
            _Negative.TryRemove(new KeyValuePair<string, DateTime>(name, until));
            return false;
        }

        /// <summary>
        /// Decide whether a name may be issued on demand. A refusal is remembered for
        /// <see cref="OnDemandTlsSettings.RefusedCacheSeconds"/>.
        /// </summary>
        /// <param name="name">Normalized name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Decision and, for a refusal, why.</returns>
        internal async Task<OnDemandGateDecision> CheckAsync(string name, CancellationToken token)
        {
            if (IsNegativeCached(name)) return new OnDemandGateDecision(OnDemandGateResultEnum.NegativeCached, "refused or failed recently");
            string? refusal = await RefusalAsync(name, token).ConfigureAwait(false);
            if (refusal == null) return new OnDemandGateDecision(OnDemandGateResultEnum.Allowed, null);
            Remember(name, _Settings.OnDemand.RefusedCacheSeconds);
            return new OnDemandGateDecision(OnDemandGateResultEnum.Refused, refusal);
        }

        /// <summary>
        /// Remember a failed issuance for <see cref="OnDemandTlsSettings.FailureCacheSeconds"/>.
        /// </summary>
        /// <param name="name">Normalized name.</param>
        internal void RememberFailure(string name)
        {
            Remember(name, _Settings.OnDemand.FailureCacheSeconds);
        }

        /// <summary>
        /// Forget a name (after it was issued, deleted, or renewed through the management API).
        /// </summary>
        /// <param name="name">Normalized name.</param>
        internal void Forget(string name)
        {
            _Negative.TryRemove(name, out _);
        }

        /// <summary>
        /// Take one issuance from this minute's allowance (<see cref="OnDemandTlsSettings.MaxIssuancesPerMinute"/>).
        /// </summary>
        /// <returns>False when this minute's allowance is used up.</returns>
        internal bool TryTakeRateSlot()
        {
            long window = _Clock().Ticks / TimeSpan.TicksPerMinute;
            lock (_RateLock)
            {
                if (window != _RateWindow)
                {
                    _RateWindow = window;
                    _RateCount = 0;
                }
                if (_RateCount >= _Settings.OnDemand.MaxIssuancesPerMinute) return false;
                _RateCount++;
                return true;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_OwnsHttp) _Http.Dispose();
            Concurrency.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<string?> RefusalAsync(string name, CancellationToken token)
        {
            OnDemandTlsSettings onDemand = _Settings.OnDemand;
            if (!HasGate)
            {
                CertificateIssuerRule? rule = CertificateNames.MatchingRule(name, _Settings);
                if (rule != null && rule.Issuer == CertificateIssuerEnum.Internal) return null;
                return "no on-demand gate is configured (AllowedNames, AskUrl, or the host hook) and no issuer rule sends the name to the internal CA";
            }

            if (onDemand.AllowedNames.Count > 0 && !CertificateNames.MatchesAny(name, onDemand.AllowedNames))
                return "not in OnDemand.AllowedNames";

            if (onDemand.AskUrl != null)
            {
                string? askRefusal = await AskAsync(onDemand, name, token).ConfigureAwait(false);
                if (askRefusal != null) return askRefusal;
            }

            if (_Hook != null)
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(onDemand.AskTimeoutMs);
                try
                {
                    bool allowed = await _Hook(name, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                    if (!allowed) return "refused by the host's OnDemandTlsAllowed hook";
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return "the host's OnDemandTlsAllowed hook did not answer within OnDemand.AskTimeoutMs";
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return "the host's OnDemandTlsAllowed hook failed (" + e.GetType().Name + ")";
                }
            }
            return null;
        }

        private async Task<string?> AskAsync(OnDemandTlsSettings onDemand, string name, CancellationToken token)
        {
            string url = onDemand.AskUrl!;
            url += (url.Contains('?') ? "&" : "?") + "domain=" + Uri.EscapeDataString(name);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(onDemand.AskTimeoutMs);
            try
            {
                using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
                using HttpResponseMessage response = await _Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.OK) return null;
                return "the ask URL answered " + (int)response.StatusCode;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return "the ask URL did not answer within OnDemand.AskTimeoutMs";
            }
            catch (Exception e) when (e is HttpRequestException || e is InvalidOperationException || e is UriFormatException || e is System.IO.IOException)
            {
                return "the ask URL could not be reached (" + e.GetType().Name + ")";
            }
        }

        private void Remember(string name, int seconds)
        {
            if (seconds <= 0) return;
            DateTime now = _Clock();
            if (_Negative.Count >= MaxNegativeEntries)
            {
                foreach (KeyValuePair<string, DateTime> entry in _Negative)
                {
                    if (entry.Value <= now) _Negative.TryRemove(entry);
                }
                if (_Negative.Count >= MaxNegativeEntries) _Negative.Clear();
            }
            _Negative[name] = now.AddSeconds(seconds);
        }

        #endregion
    }
}
