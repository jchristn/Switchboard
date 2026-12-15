#nullable enable

namespace Switchboard.Core.Certificates
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Security;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Acme;
    using Switchboard.Core.Client.Implementations;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// Per-name certificates (7.4.0, <c>Certificates</c>): keeps the certificates stored in <c>tls_certificates</c> in
    /// memory, chooses one per TLS handshake by the server name the client sent (exact name, then wildcard, then on-demand
    /// issuance, then the listener's own certificate), issues configured names, renews everything on its own schedule,
    /// and runs the internal CA. Every instance sharing the database serves the same certificates.
    /// Thread safety: selection runs concurrently from many handshakes and is lock-free on a hit; issuance, renewal, and
    /// the management operations are serialized per name and by one check at a time.
    /// </summary>
    public sealed class CertificateManager : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the internal CA's root in <c>acme_records</c>.
        /// </summary>
        public const string RootRecordId = "internal-ca:root";

        /// <summary>
        /// Identifier of the internal CA's current intermediate in <c>acme_records</c>.
        /// </summary>
        public const string IntermediateRecordId = "internal-ca:intermediate";

        /// <summary>
        /// The TLS settings this manager chooses certificates for (each has its <c>CertificateSelector</c> set).
        /// </summary>
        public IReadOnlyList<SslSettings> Targets
        {
            get
            {
                lock (_StateLock) return _Defaults.Select(d => d.Ssl).ToList();
            }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[CertificateManager] ";
        private static readonly TimeSpan _LastUsedResolution = TimeSpan.FromHours(1);

        private readonly SwitchboardSettings _Settings;
        private readonly CertificatesSettings _Certificates;
        private readonly ITlsCertificateMethods _Records;
        private readonly IAcmeRecordMethods _AcmeRecords;
        private readonly TokenCipher? _Cipher;
        private readonly AcmeCertificateService? _Acme;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private readonly OnDemandTlsGate _Gate;
        private readonly SemaphoreSlim _CheckGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _WakeSignal = new SemaphoreSlim(0, 1);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly object _StateLock = new object();
        private readonly object _IndexLock = new object();
        private readonly ConcurrentDictionary<string, Entry> _ByRecord = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Entry> _ByName = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Lazy<Task<Entry?>>> _InFlight = new ConcurrentDictionary<string, Lazy<Task<Entry?>>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _NameLocks = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);
        private readonly List<DefaultTarget> _Defaults = new List<DefaultTarget>();
        private readonly ConcurrentDictionary<string, HashSet<string>> _ListenerNames = new ConcurrentDictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext?>> _Selector;
        private readonly Dictionary<string, string> _PendingErrors = new Dictionary<string, string>(StringComparer.Ordinal);

        private X509Certificate2? _Root;
        private X509Certificate2? _Intermediate;
        private Task? _Loop;
        private DateTime? _LastCheckUtc;
        private string? _LastError;
        private bool _Disposed;

        private long _Exact;
        private long _Wildcard;
        private long _OnDemandSelections;
        private long _Default;
        private long _Issued;
        private long _Refused;
        private long _NegativeHits;
        private long _RateLimited;
        private long _Failed;
        private long _TimedOut;
        private long _LimitReached;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing is loaded or served until <see cref="InitializeAsync"/>.
        /// </summary>
        /// <param name="settings">Settings (read at startup; <c>Certificates</c> is restart-required).</param>
        /// <param name="records">Per-name certificate storage.</param>
        /// <param name="acmeRecords">ACME record storage (holds the internal CA).</param>
        /// <param name="cipher">Cipher for keys at rest; null makes every issuance fail with a message naming
        /// <c>Management.SecretEncryptionKey</c>.</param>
        /// <param name="acme">The ACME service, used for names issued by ACME; null when <c>Acme.Enable</c> is off.</param>
        /// <param name="onDemandAllowed">The host's on-demand gate (<c>SwitchboardHostOptions.OnDemandTlsAllowed</c>); may be null.</param>
        /// <param name="logging">Logging; may be null.</param>
        /// <param name="clock">Clock (UTC); null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/>, <paramref name="records"/>, or
        /// <paramref name="acmeRecords"/> is null.</exception>
        public CertificateManager(
            SwitchboardSettings settings,
            ITlsCertificateMethods records,
            IAcmeRecordMethods acmeRecords,
            TokenCipher? cipher,
            AcmeCertificateService? acme,
            Func<string, CancellationToken, Task<bool>>? onDemandAllowed,
            LoggingModule? logging,
            Func<DateTime>? clock = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Certificates = settings.Certificates;
            _Records = records ?? throw new ArgumentNullException(nameof(records));
            _AcmeRecords = acmeRecords ?? throw new ArgumentNullException(nameof(acmeRecords));
            _Cipher = cipher;
            _Acme = acme;
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
            _Gate = new OnDemandTlsGate(_Certificates, onDemandAllowed, _Clock);
            _Selector = SelectAsync;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The TLS settings per-name certificates apply to: every HTTP listener with <c>Ssl.Enable</c> (with or without a
        /// certificate file), and <c>Management.Ssl</c> when the management API is on and uses TLS.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>TLS settings with the host name each listener binds. Never null.</returns>
        public static List<KeyValuePair<SslSettings, string>> SelectTargets(SwitchboardSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<KeyValuePair<SslSettings, string>> targets = new List<KeyValuePair<SslSettings, string>>();
            foreach (HttpListenerSettings listener in settings.Listeners.Http)
            {
                if (listener?.Ssl != null && listener.Ssl.Enable) targets.Add(new KeyValuePair<SslSettings, string>(listener.Ssl, listener.Hostname ?? ""));
            }
            if (settings.Management.Enable && settings.Management.Ssl != null && settings.Management.Ssl.Enable)
                targets.Add(new KeyValuePair<SslSettings, string>(settings.Management.Ssl, settings.Management.Hostname ?? ""));
            return targets;
        }

        /// <summary>
        /// Load the internal CA (creating it on first use), load the stored certificates, issue configured names the
        /// internal CA covers, give every TLS listener without a certificate of its own a default certificate, and install
        /// the selector. Call after the ACME service is initialized and before the listeners start.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task InitializeAsync(CancellationToken token = default)
        {
            if (_Certificates.InternalCa.Enable)
            {
                try
                {
                    await EnsureCaAsync(token).ConfigureAwait(false);
                }
                catch (Exception e) when (IsIssuanceFailure(e))
                {
                    SetError("the internal CA could not be loaded or created: " + e.Message);
                    _Logging?.Warn(_Header + "the internal CA could not be loaded or created: " + e.Message);
                }
            }

            await RefreshIndexAsync(token).ConfigureAwait(false);

            if (_Certificates.InternalCa.Enable && _Intermediate != null)
            {
                foreach (string name in ConfiguredNames())
                {
                    if (CertificateNames.IssuerFor(name, _Certificates) != CertificateIssuerEnum.Internal) continue;
                    if (_ByRecord.TryGetValue(name, out Entry? existing) && existing.IsUsable(_Clock())) continue;
                    await IssueAndStoreAsync(name, CertificateSourceEnum.Configured, null, token).ConfigureAwait(false);
                }
            }

            HashSet<SslSettings> acmeTargets = _Acme != null
                ? new HashSet<SslSettings>(AcmeCertificateService.SelectTargets(_Settings))
                : new HashSet<SslSettings>();
            foreach (KeyValuePair<SslSettings, string> target in SelectTargets(_Settings))
            {
                DefaultTarget d = new DefaultTarget(target.Key, DefaultNames(target.Value));
                bool ownFile = !String.IsNullOrEmpty(target.Key.PfxCertificateFile);
                if (!ownFile && !acmeTargets.Contains(target.Key))
                {
                    if (_Certificates.InternalCa.Enable && _Intermediate != null)
                    {
                        d.Internal = true;
                        ApplyDefault(d);
                    }
                    else if (target.Key.SslCertificate == null)
                    {
                        byte[] placeholder = AcmeCertificates.CreatePlaceholder(d.Names.Where(n => !CertificateNames.IsIpAddress(n)).ToList());
                        target.Key.SslCertificate = AcmeCertificates.Load(placeholder);
                        _Logging?.Warn(_Header + "a TLS listener has no certificate of its own (no PfxCertificateFile, no ACME, no internal CA); clients that send no known name get a temporary self-signed certificate");
                    }
                }
                target.Key.CertificateSelector = _Selector;
                lock (_StateLock) _Defaults.Add(d);
            }
            _Logging?.Info(_Header + "choosing certificates per name on " + _Defaults.Count + " TLS listener(s); " + _ByRecord.Count + " stored certificate(s)"
                + (_Certificates.OnDemand.Enable ? "; on-demand TLS on" + (_Gate.HasGate ? "" : " (internal names only: no gate configured)") : "")
                + (_Certificates.InternalCa.Enable ? "; internal CA on" : ""));
        }

        /// <summary>
        /// Start the background loop (configured names, renewals, reloading certificates other instances stored, the
        /// intermediate's rotation, last-used times, and the certificate limit). The first check runs at once.
        /// </summary>
        public void Start()
        {
            if (_Loop != null) return;
            _Loop = Task.Run(() => LoopAsync(_Stop.Token));
        }

        /// <summary>
        /// Wake the background loop now instead of at its next interval.
        /// </summary>
        public void Wake()
        {
            try
            {
                if (_WakeSignal.CurrentCount == 0) _WakeSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// The selector installed on each TLS listener (Watson's <c>SslSettings.CertificateSelector</c>).
        /// </summary>
        /// <param name="context">Handshake context.</param>
        /// <param name="token">Cancellation token (canceled when the server stops or Watson's selector timeout passes).</param>
        /// <returns>The certificate to serve, or null for the listener's own certificate.</returns>
        public ValueTask<SslStreamCertificateContext?> SelectAsync(SslCertificateSelectionContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            return SelectAsync(context.ServerName, context.LocalEndPoint?.Address, token);
        }

        /// <summary>
        /// Choose a certificate for a server name: the stored certificate for the exact name, then a stored wildcard, then
        /// (with on-demand TLS) one obtained now within <c>OnDemand.HandshakeTimeoutMs</c>; null for the listener's own
        /// certificate. Without a server name, the local IP address is the name.
        /// </summary>
        /// <param name="serverName">Server name from SNI; may be null or empty.</param>
        /// <param name="localAddress">Local address of the connection; may be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate context, or null.</returns>
        public async ValueTask<SslStreamCertificateContext?> SelectAsync(string? serverName, IPAddress? localAddress, CancellationToken token)
        {
            string name = CertificateNames.Normalize(serverName);
            if (name.Length == 0 && localAddress != null) name = CertificateNames.Normalize(localAddress.ToString());
            Entry? entry = Lookup(name, out bool wildcard);
            if (entry != null)
            {
                Interlocked.Increment(ref wildcard ? ref _Wildcard : ref _Exact);
                SwitchboardTelemetry.RecordTlsSelection(wildcard ? TelemetryLabels.TlsSelection.Wildcard : TelemetryLabels.TlsSelection.Exact);
                entry.Touch(_Clock());
                return entry.Context;
            }

            if (_Certificates.OnDemand.Enable && CertificateNames.IsValidCertificateName(name) && !CertificateNames.IsWildcard(name) && !_Disposed
                && !CoveredByListenerCertificate(name))
            {
                Entry? issued = await OnDemandAsync(name, token).ConfigureAwait(false);
                if (issued != null)
                {
                    Interlocked.Increment(ref _OnDemandSelections);
                    SwitchboardTelemetry.RecordTlsSelection(TelemetryLabels.TlsSelection.OnDemand);
                    issued.Touch(_Clock());
                    return issued.Context;
                }
            }

            Interlocked.Increment(ref _Default);
            SwitchboardTelemetry.RecordTlsSelection(TelemetryLabels.TlsSelection.Default);
            return null;
        }

        /// <summary>
        /// Run one check now (what the background loop does every <c>CheckIntervalSeconds</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the check finished without errors.</returns>
        public async Task<bool> CheckAsync(CancellationToken token = default)
        {
            await _CheckGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await CheckCoreAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _CheckGate.Release();
            }
        }

        /// <summary>
        /// Obtain a new certificate for a stored name now, from the issuer its rules give it, and serve it.
        /// </summary>
        /// <param name="name">Stored name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new record, or null when no certificate is stored under the name.</returns>
        /// <exception cref="CertificateIssuanceException">Thrown when issuance fails; the previous certificate stays.</exception>
        public async Task<TlsCertificateRecord?> RenewAsync(string name, CancellationToken token = default)
        {
            string normalized = CertificateNames.Normalize(name);
            TlsCertificateRecord? stored = await _Records.GetAsync(normalized, token).ConfigureAwait(false);
            if (stored == null) return null;
            Entry? entry = await IssueAndStoreAsync(normalized, stored.Source, stored, token).ConfigureAwait(false);
            if (entry == null) throw new CertificateIssuanceException(normalized, LastErrorFor(normalized) ?? "issuance failed");
            _Gate.Forget(normalized);
            return entry.Record;
        }

        /// <summary>
        /// Delete a stored certificate and stop serving it on this instance (other instances stop at their next check).
        /// A name in <c>Certificates.HostNames</c> is issued again at the next check; an on-demand name is issued again at
        /// its next handshake when the gates allow it.
        /// </summary>
        /// <param name="name">Stored name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a certificate was deleted.</returns>
        public async Task<bool> DeleteAsync(string name, CancellationToken token = default)
        {
            string normalized = CertificateNames.Normalize(name);
            bool deleted = await _Records.DeleteAsync(normalized, token).ConfigureAwait(false);
            RemoveFromIndex(normalized);
            _Gate.Forget(normalized);
            if (deleted) _Logging?.Info(_Header + "deleted the stored certificate for " + normalized);
            return deleted;
        }

        /// <summary>
        /// The internal CA's root certificate as PEM, for clients to trust. Never includes a key.
        /// </summary>
        /// <returns>PEM text, or null when the internal CA is off or not loaded.</returns>
        public string? RootCertificatePem()
        {
            X509Certificate2? root;
            lock (_StateLock) root = _Root;
            return root == null ? null : InternalCertificateAuthority.ToPem(root);
        }

        /// <summary>
        /// Status of per-name certificates on this instance.
        /// </summary>
        /// <returns>Status. Never null.</returns>
        public TlsStatus Status()
        {
            TlsStatus status = new TlsStatus
            {
                Active = true,
                Certificates = _ByRecord.Count,
                ConfiguredHostNames = ConfiguredNames().Count,
                ExactSelections = Interlocked.Read(ref _Exact),
                WildcardSelections = Interlocked.Read(ref _Wildcard),
                OnDemandSelections = Interlocked.Read(ref _OnDemandSelections),
                DefaultSelections = Interlocked.Read(ref _Default)
            };
            DateTime now = _Clock();
            foreach (string name in ConfiguredNames())
            {
                if (!_ByRecord.TryGetValue(name, out Entry? e) || !e.IsUsable(now)) status.PendingHostNames.Add(name);
            }
            status.OnDemand = new TlsOnDemandStatus
            {
                Enabled = _Certificates.OnDemand.Enable,
                HasGate = _Gate.HasGate,
                Issued = Interlocked.Read(ref _Issued),
                Refused = Interlocked.Read(ref _Refused),
                NegativeCacheHits = Interlocked.Read(ref _NegativeHits),
                RateLimited = Interlocked.Read(ref _RateLimited),
                Failed = Interlocked.Read(ref _Failed),
                TimedOut = Interlocked.Read(ref _TimedOut),
                LimitReached = Interlocked.Read(ref _LimitReached),
                NegativeCacheEntries = _Gate.NegativeCount,
                InFlight = _InFlight.Count
            };
            lock (_StateLock)
            {
                status.Listeners = _Defaults.Count;
                status.LastCheckUtc = _LastCheckUtc;
                status.LastError = _LastError;
                status.InternalCa.Enabled = _Certificates.InternalCa.Enable;
                if (_Root != null)
                {
                    status.InternalCa.RootSubject = _Root.Subject;
                    status.InternalCa.RootSha256 = Convert.ToHexString(SHA256.HashData(_Root.RawData));
                    status.InternalCa.RootNotAfterUtc = _Root.NotAfter.ToUniversalTime();
                }
                if (_Intermediate != null)
                {
                    status.InternalCa.IntermediateSubject = _Intermediate.Subject;
                    status.InternalCa.IntermediateNotBeforeUtc = _Intermediate.NotBefore.ToUniversalTime();
                    status.InternalCa.IntermediateNotAfterUtc = _Intermediate.NotAfter.ToUniversalTime();
                    status.InternalCa.PermittedNames = PermittedNamesOf(_Intermediate);
                }
            }
            return status;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try
            {
                _Stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            lock (_StateLock)
            {
                foreach (DefaultTarget d in _Defaults)
                {
                    if (ReferenceEquals(d.Ssl.CertificateSelector, _Selector)) d.Ssl.CertificateSelector = null;
                }
            }
            try
            {
                _Loop?.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
            _Gate.Dispose();
            _Stop.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The current intermediate (tests).
        /// </summary>
        internal X509Certificate2? Intermediate
        {
            get
            {
                lock (_StateLock) return _Intermediate;
            }
        }

        /// <summary>
        /// The root (tests).
        /// </summary>
        internal X509Certificate2? Root
        {
            get
            {
                lock (_StateLock) return _Root;
            }
        }

        #endregion

        #region Private-Methods

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await CheckAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    SetError(e.Message);
                    _Logging?.Warn(_Header + "certificate check failed: " + e.GetType().Name + ": " + e.Message);
                }
                try
                {
                    await _WakeSignal.WaitAsync(TimeSpan.FromSeconds(_Certificates.CheckIntervalSeconds), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task<bool> CheckCoreAsync(CancellationToken token)
        {
            bool clean = true;
            DateTime now = _Clock();

            if (_Certificates.InternalCa.Enable)
            {
                try
                {
                    await EnsureCaAsync(token).ConfigureAwait(false);
                }
                catch (Exception e) when (IsIssuanceFailure(e))
                {
                    clean = false;
                    SetError("the internal CA could not be loaded or rotated: " + e.Message);
                    _Logging?.Warn(_Header + "the internal CA could not be loaded or rotated: " + e.Message);
                }
            }

            await RefreshIndexAsync(token).ConfigureAwait(false);

            // Configured names without a usable certificate, or whose issuer changed.
            foreach (string name in ConfiguredNames())
            {
                token.ThrowIfCancellationRequested();
                _ByRecord.TryGetValue(name, out Entry? existing);
                CertificateIssuerEnum issuer = CertificateNames.IssuerFor(name, _Certificates);
                bool missing = existing == null || !existing.IsUsable(now);
                bool issuerChanged = existing != null && existing.Record.Issuer != issuer;
                if (!missing && !issuerChanged) continue;
                if (existing != null && InBackoff(existing.Record, now)) continue;
                if (await IssueAndStoreAsync(name, CertificateSourceEnum.Configured, existing?.Record, token).ConfigureAwait(false) == null) clean = false;
            }

            // Renewals, ARI first where it applies.
            foreach (Entry entry in _ByRecord.Values.ToList())
            {
                token.ThrowIfCancellationRequested();
                TlsCertificateRecord record = entry.Record;
                if (record.Issuer == CertificateIssuerEnum.Acme && _Acme != null && _Settings.Acme.UseRenewalInfo
                    && (record.RenewalInfoCheckUtc == null || now >= record.RenewalInfoCheckUtc.Value))
                {
                    await RefreshRenewalInfoAsync(entry, token).ConfigureAwait(false);
                    record = entry.Record;
                }
                if (now < RenewalDue(record) || InBackoff(record, now)) continue;

                // Another instance may have renewed it already.
                TlsCertificateRecord? latest = await _Records.GetAsync(record.Name, token).ConfigureAwait(false);
                if (latest == null)
                {
                    RemoveFromIndex(record.Name);
                    continue;
                }
                if (!String.Equals(latest.Thumbprint, record.Thumbprint, StringComparison.Ordinal))
                {
                    TryIndex(latest);
                    if (now < RenewalDue(latest)) continue;
                }
                if (await IssueAndStoreAsync(latest.Name, latest.Source, latest, token).ConfigureAwait(false) == null) clean = false;
            }

            await FlushLastUsedAsync(token).ConfigureAwait(false);
            RenewDefaults(now);
            await EnforceLimitAsync(0, token).ConfigureAwait(false);

            lock (_StateLock)
            {
                _LastCheckUtc = _Clock();
                if (clean) _LastError = null;
            }
            return clean;
        }

        private async Task<Entry?> OnDemandAsync(string name, CancellationToken handshakeToken)
        {
            Lazy<Task<Entry?>> lazy = _InFlight.GetOrAdd(name, n => new Lazy<Task<Entry?>>(() => Task.Run(() => OnDemandCoreAsync(n, _Stop.Token))));
            Task<Entry?> task = lazy.Value;
            _ = task.ContinueWith(
                _ => _InFlight.TryRemove(new KeyValuePair<string, Lazy<Task<Entry?>>>(name, lazy)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            try
            {
                return await task.WaitAsync(TimeSpan.FromMilliseconds(_Certificates.OnDemand.HandshakeTimeoutMs), handshakeToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Interlocked.Increment(ref _TimedOut);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.Timeout);
                _Logging?.Debug(_Header + "on-demand certificate for " + name + " not ready within OnDemand.HandshakeTimeoutMs; serving the default certificate");
                return null;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        private async Task<Entry?> OnDemandCoreAsync(string name, CancellationToken token)
        {
            if (_Gate.IsNegativeCached(name))
            {
                Interlocked.Increment(ref _NegativeHits);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.NegativeCache);
                return null;
            }

            // Another instance may have stored it since this one last reloaded.
            TlsCertificateRecord? stored = await _Records.GetAsync(name, token).ConfigureAwait(false);
            if (stored != null)
            {
                Entry? adopted = TryIndex(stored);
                if (adopted != null && adopted.IsUsable(_Clock())) return adopted;
            }

            OnDemandGateDecision decision = await _Gate.CheckAsync(name, token).ConfigureAwait(false);
            if (decision.Result == OnDemandGateResultEnum.NegativeCached)
            {
                Interlocked.Increment(ref _NegativeHits);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.NegativeCache);
                return null;
            }
            if (decision.Result == OnDemandGateResultEnum.Refused)
            {
                Interlocked.Increment(ref _Refused);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.Refused);
                _Logging?.Debug(_Header + "on-demand certificate refused for " + name + ": " + decision.Reason);
                return null;
            }

            if (!_Gate.TryTakeRateSlot())
            {
                Interlocked.Increment(ref _RateLimited);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.RateLimited);
                _Logging?.Debug(_Header + "on-demand certificate for " + name + " deferred: OnDemand.MaxIssuancesPerMinute reached");
                return null;
            }

            if (!await EnforceLimitAsync(1, token).ConfigureAwait(false))
            {
                Interlocked.Increment(ref _LimitReached);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.LimitReached);
                _Logging?.Warn(_Header + "on-demand certificate refused for " + name + ": Certificates.MaxCertificates is reached and only configured names are stored");
                return null;
            }

            await _Gate.Concurrency.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Entry? entry = await IssueAndStoreAsync(name, CertificateSourceEnum.OnDemand, stored, token).ConfigureAwait(false);
                if (entry == null)
                {
                    _Gate.RememberFailure(name);
                    Interlocked.Increment(ref _Failed);
                    SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.Failed);
                    return null;
                }
                Interlocked.Increment(ref _Issued);
                SwitchboardTelemetry.RecordTlsOnDemand(TelemetryLabels.TlsOnDemand.Issued);
                return entry;
            }
            finally
            {
                _Gate.Concurrency.Release();
            }
        }

        // Issue for one name and store it. Returns null on failure (logged, kept as the record's LastError when one exists).
        private async Task<Entry?> IssueAndStoreAsync(string name, CertificateSourceEnum source, TlsCertificateRecord? previous, CancellationToken token)
        {
            SemaphoreSlim nameLock = _NameLocks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
            await nameLock.WaitAsync(token).ConfigureAwait(false);
            CertificateIssuerEnum issuer = CertificateNames.IssuerFor(name, _Certificates);
            try
            {
                List<string> names = new List<string> { name };
                byte[] pfx = issuer == CertificateIssuerEnum.Internal
                    ? IssueInternal(names)
                    : await IssueAcmeAsync(names, previous, token).ConfigureAwait(false);

                TlsCertificateRecord record = BuildRecord(name, names, issuer, source, pfx, previous);
                if (previous == null)
                {
                    if (!await _Records.TryInsertAsync(record, token).ConfigureAwait(false))
                    {
                        // Another instance stored the name first: serve its certificate.
                        TlsCertificateRecord? winner = await _Records.GetAsync(name, token).ConfigureAwait(false);
                        if (winner != null) return TryIndex(winner);
                        await _Records.WriteAsync(record, token).ConfigureAwait(false);
                    }
                }
                else
                {
                    await _Records.WriteAsync(record, token).ConfigureAwait(false);
                }
                SwitchboardTelemetry.RecordTlsIssuance(issuer == CertificateIssuerEnum.Internal ? "internal" : "acme", TelemetryLabels.AcmeResult.Success);
                _Logging?.Info(_Header + (previous == null ? "obtained" : "renewed") + " a certificate for " + name + " from " + (issuer == CertificateIssuerEnum.Internal ? "the internal CA" : "ACME")
                    + ", valid until " + record.NotAfterUtc.ToString("u"));
                return TryIndex(record);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e) when (IsIssuanceFailure(e))
            {
                SwitchboardTelemetry.RecordTlsIssuance(issuer == CertificateIssuerEnum.Internal ? "internal" : "acme", TelemetryLabels.AcmeResult.Failure);
                string message = "could not obtain a certificate for " + name + ": " + e.Message;
                SetError(message);
                _Logging?.Warn(_Header + message);
                if (previous != null)
                {
                    try
                    {
                        previous.LastAttemptUtc = _Clock();
                        previous.LastError = e.Message;
                        await _Records.WriteAsync(previous, token).ConfigureAwait(false);
                        TryIndex(previous);
                    }
                    catch (Exception inner) when (inner is System.Data.Common.DbException || inner is InvalidOperationException)
                    {
                        _Logging?.Debug(_Header + "could not record the failure for " + name + ": " + inner.Message);
                    }
                }
                else
                {
                    lock (_StateLock) _PendingErrors[name] = e.Message;
                }
                return null;
            }
            finally
            {
                nameLock.Release();
            }
        }

        private string? LastErrorFor(string name)
        {
            lock (_StateLock)
            {
                if (_PendingErrors.TryGetValue(name, out string? pending)) return pending;
            }
            return _ByRecord.TryGetValue(name, out Entry? e) ? e.Record.LastError : null;
        }

        private byte[] IssueInternal(List<string> names)
        {
            if (!_Certificates.InternalCa.Enable) throw new InvalidOperationException("the name's issuer is Internal, but Certificates.InternalCa.Enable is false");
            X509Certificate2? intermediate;
            lock (_StateLock) intermediate = _Intermediate;
            if (intermediate == null) throw new InvalidOperationException("the internal CA is not loaded");
            if (!InternalCertificateAuthority.Permits(names, PermittedNamesOf(intermediate), out string? refused))
                throw new InvalidOperationException("'" + refused + "' is outside the internal CA's PermittedNames");
            return InternalCertificateAuthority.IssueServerCertificate(intermediate, names, _Certificates.InternalCa.LeafValidityDays, _Clock());
        }

        private async Task<byte[]> IssueAcmeAsync(List<string> names, TlsCertificateRecord? previous, CancellationToken token)
        {
            if (_Acme == null) throw new InvalidOperationException("the name's issuer is Acme, but Acme.Enable is false");
            foreach (string n in names)
            {
                bool wildcard = CertificateNames.IsWildcard(n);
                if (CertificateNames.IsIpAddress(n) || (!wildcard && !n.Contains('.')))
                    throw new InvalidOperationException("ACME services do not issue for '" + n + "' (IP addresses and single labels need the internal CA: add an issuer rule)");
                if (wildcard && _Settings.Acme.ChallengeType != AcmeChallengeTypeEnum.Dns01)
                    throw new InvalidOperationException("the wildcard '" + n + "' needs Acme.ChallengeType Dns01");
            }
            string? replaces = null;
            if (previous != null && previous.Issuer == CertificateIssuerEnum.Acme)
            {
                try
                {
                    using X509Certificate2 old = AcmeCertificates.Load(DecryptPfx(previous));
                    replaces = AcmeRenewalInfo.CertificateIdentifier(old);
                }
                catch (Exception e) when (e is CryptographicException || e is ArgumentException || e is FormatException || e is InvalidOperationException)
                {
                    replaces = null;
                }
            }
            return await _Acme.OrderPfxAsync(names, replaces, token).ConfigureAwait(false);
        }

        private async Task RefreshRenewalInfoAsync(Entry entry, CancellationToken token)
        {
            TlsCertificateRecord record = entry.Record;
            DateTime now = _Clock();
            try
            {
                AcmeRenewalInfo? info = await _Acme!.GetRenewalInfoAsync(entry.Leaf, token).ConfigureAwait(false);
                if (info == null)
                {
                    record.RenewAtUtc = null;
                    record.RenewalInfoCheckUtc = now.AddSeconds(_Settings.Acme.CheckIntervalSeconds);
                }
                else
                {
                    DateTime renewAt = record.RenewAtUtc.HasValue && record.RenewAtUtc.Value >= info.WindowStartUtc && record.RenewAtUtc.Value < info.WindowEndUtc
                        ? record.RenewAtUtc.Value
                        : info.SelectRenewalTime(now);
                    TimeSpan retry = info.RetryAfter ?? TimeSpan.FromHours(6);
                    if (retry < TimeSpan.FromMinutes(1)) retry = TimeSpan.FromMinutes(1);
                    if (retry > TimeSpan.FromDays(1)) retry = TimeSpan.FromDays(1);
                    record.RenewAtUtc = info.WindowEndUtc <= now ? now : renewAt;
                    record.RenewalInfoCheckUtc = now + retry;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e) when (e is AcmeException || e is JsonException || e is InvalidOperationException || e is FormatException || e is ArgumentException || e is System.Net.Http.HttpRequestException)
            {
                record.RenewalInfoCheckUtc = now.AddSeconds(_Settings.Acme.RetryAfterFailureSeconds);
                _Logging?.Debug(_Header + "could not fetch renewal information for " + record.Name + ": " + e.Message);
            }
            try
            {
                await _Records.WriteAsync(record, token).ConfigureAwait(false);
            }
            catch (System.Data.Common.DbException e)
            {
                _Logging?.Debug(_Header + "could not store renewal information for " + record.Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// When this instance will renew a stored certificate (UTC), by the same rule as the renewal loop.
        /// </summary>
        /// <param name="record">Stored record.</param>
        /// <returns>Renewal time (UTC).</returns>
        /// <exception cref="ArgumentNullException">The record is null.</exception>
        public DateTime RenewalDueFor(TlsCertificateRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            return RenewalDue(record);
        }

        private DateTime RenewalDue(TlsCertificateRecord record)
        {
            if (record.Issuer == CertificateIssuerEnum.Internal)
                return InternalCertificateAuthority.RenewalDue(record.NotBeforeUtc, record.NotAfterUtc);
            if (_Settings.Acme.UseRenewalInfo && record.RenewAtUtc.HasValue && record.RenewAtUtc.Value < record.NotAfterUtc)
                return record.RenewAtUtc.Value;
            return AcmeCertificateService.RenewalDue(record.NotBeforeUtc, record.NotAfterUtc, _Settings.Acme.RenewBeforeDays);
        }

        private bool InBackoff(TlsCertificateRecord record, DateTime now)
        {
            if (record.LastError == null || !record.LastAttemptUtc.HasValue) return false;
            int seconds = Math.Max(60, _Settings.Acme.RetryAfterFailureSeconds);
            return now < record.LastAttemptUtc.Value.AddSeconds(seconds);
        }

        private TlsCertificateRecord BuildRecord(string name, List<string> names, CertificateIssuerEnum issuer, CertificateSourceEnum source, byte[] pfx, TlsCertificateRecord? previous)
        {
            using X509Certificate2 leaf = AcmeCertificates.Load(pfx);
            DateTime now = _Clock();
            return new TlsCertificateRecord
            {
                Name = name,
                HostNames = names,
                Issuer = issuer,
                Source = source,
                Thumbprint = leaf.Thumbprint,
                SerialNumber = leaf.SerialNumber,
                NotBeforeUtc = leaf.NotBefore.ToUniversalTime(),
                NotAfterUtc = leaf.NotAfter.ToUniversalTime(),
                CreatedUtc = previous?.CreatedUtc ?? now,
                UpdatedUtc = now,
                LastUsedUtc = previous?.LastUsedUtc,
                RenewAtUtc = null,
                RenewalInfoCheckUtc = null,
                LastAttemptUtc = now,
                LastError = null,
                EncryptedPfx = Encrypt(Convert.ToBase64String(pfx), "tls:" + name)
            };
        }

        private async Task RefreshIndexAsync(CancellationToken token)
        {
            List<TlsCertificateRecord> all = await _Records.ReadAllAsync(token).ConfigureAwait(false);
            HashSet<string> present = new HashSet<string>(StringComparer.Ordinal);
            foreach (TlsCertificateRecord record in all)
            {
                present.Add(record.Name);
                if (_ByRecord.TryGetValue(record.Name, out Entry? existing)
                    && String.Equals(existing.Record.Thumbprint, record.Thumbprint, StringComparison.Ordinal))
                {
                    // Same certificate: keep the context, take the stored metadata (renewal information, errors, last use).
                    existing.Record = record;
                    continue;
                }
                TryIndex(record);
            }
            foreach (string name in _ByRecord.Keys.ToList())
            {
                if (!present.Contains(name)) RemoveFromIndex(name);
            }
        }

        // Build the context for a record and put it in the index, replacing the previous certificate for its names
        // (connections already open keep theirs). Null when the record cannot be decrypted or loaded.
        private Entry? TryIndex(TlsCertificateRecord record)
        {
            Entry entry;
            try
            {
                byte[] pfx = DecryptPfx(record);
                X509Certificate2 leaf = AcmeCertificates.Load(pfx);
                List<X509Certificate2> intermediates = AcmeCertificates.Intermediates(pfx);
                SslStreamCertificateContext context = SslStreamCertificateContext.Create(leaf, new X509Certificate2Collection(intermediates.ToArray()), offline: true);
                entry = new Entry(record, leaf, context);
            }
            catch (Exception e) when (e is CryptographicException || e is FormatException || e is ArgumentException || e is InvalidOperationException)
            {
                _Logging?.Warn(_Header + "the stored certificate for " + record.Name + " cannot be loaded (was Management.SecretEncryptionKey changed?): " + e.Message);
                return null;
            }

            lock (_IndexLock)
            {
                if (_ByRecord.TryGetValue(record.Name, out Entry? old))
                {
                    foreach (KeyValuePair<string, Entry> pair in _ByName.ToList())
                    {
                        if (ReferenceEquals(pair.Value, old)) _ByName.TryRemove(pair);
                    }
                    entry.LastUsedTicks = Math.Max(entry.LastUsedTicks, old.LastUsedTicks);
                }
                _ByRecord[record.Name] = entry;
                _ByName[record.Name] = entry;
                foreach (string host in record.HostNames)
                {
                    string n = CertificateNames.Normalize(host);
                    if (n.Length > 0 && !_ByRecord.ContainsKey(n)) _ByName[n] = entry;
                    else if (n == record.Name) _ByName[n] = entry;
                }
            }
            lock (_StateLock) _PendingErrors.Remove(record.Name);
            return entry;
        }

        private void RemoveFromIndex(string name)
        {
            lock (_IndexLock)
            {
                if (!_ByRecord.TryRemove(name, out Entry? old)) return;
                foreach (KeyValuePair<string, Entry> pair in _ByName.ToList())
                {
                    if (ReferenceEquals(pair.Value, old)) _ByName.TryRemove(pair);
                }
            }
        }

        private Entry? Lookup(string name, out bool wildcard)
        {
            wildcard = false;
            if (name.Length == 0) return null;
            DateTime now = _Clock();
            if (_ByName.TryGetValue(name, out Entry? exact) && exact.IsUsable(now)) return exact;
            string? wild = CertificateNames.WildcardFor(name);
            if (wild != null && _ByName.TryGetValue(wild, out Entry? w) && w.IsUsable(now))
            {
                wildcard = true;
                return w;
            }
            return null;
        }

        private async Task FlushLastUsedAsync(CancellationToken token)
        {
            foreach (Entry entry in _ByRecord.Values.ToList())
            {
                long ticks = Interlocked.Read(ref entry.LastUsedTicks);
                if (ticks == 0) continue;
                DateTime used = new DateTime(ticks, DateTimeKind.Utc);
                DateTime? stored = entry.Record.LastUsedUtc;
                if (stored.HasValue && used - stored.Value < _LastUsedResolution) continue;
                try
                {
                    TlsCertificateRecord? latest = await _Records.GetAsync(entry.Record.Name, token).ConfigureAwait(false);
                    if (latest == null) continue;
                    if (latest.LastUsedUtc.HasValue && used - latest.LastUsedUtc.Value < _LastUsedResolution)
                    {
                        entry.Record.LastUsedUtc = latest.LastUsedUtc;
                        continue;
                    }
                    latest.LastUsedUtc = used;
                    await _Records.WriteAsync(latest, token).ConfigureAwait(false);
                    entry.Record.LastUsedUtc = used;
                }
                catch (System.Data.Common.DbException e)
                {
                    _Logging?.Debug(_Header + "could not store the last use of " + entry.Record.Name + ": " + e.Message);
                }
            }
        }

        // With Certificates.MaxCertificates, make room for `adding` more certificates by deleting the on-demand ones
        // used least recently. False when there is not enough room (only configured names are left).
        private async Task<bool> EnforceLimitAsync(int adding, CancellationToken token)
        {
            int max = _Certificates.MaxCertificates;
            if (max <= 0) return true;
            long count = await _Records.CountAsync(token).ConfigureAwait(false);
            if (count + adding <= max) return true;
            HashSet<string> configured = new HashSet<string>(ConfiguredNames(), StringComparer.Ordinal);
            List<TlsCertificateRecord> candidates = (await _Records.ReadAllAsync(token).ConfigureAwait(false))
                .Where(r => r.Source == CertificateSourceEnum.OnDemand && !configured.Contains(r.Name))
                .OrderBy(r => LastUsedOf(r))
                .ThenBy(r => r.CreatedUtc)
                .ToList();
            foreach (TlsCertificateRecord victim in candidates)
            {
                if (count + adding <= max) break;
                if (await _Records.DeleteAsync(victim.Name, token).ConfigureAwait(false))
                {
                    RemoveFromIndex(victim.Name);
                    count--;
                    _Logging?.Info(_Header + "deleted the on-demand certificate for " + victim.Name + " (used least recently) to stay within Certificates.MaxCertificates");
                }
            }
            return count + adding <= max;
        }

        private DateTime LastUsedOf(TlsCertificateRecord record)
        {
            DateTime stored = record.LastUsedUtc ?? record.CreatedUtc;
            if (_ByRecord.TryGetValue(record.Name, out Entry? e))
            {
                long ticks = Interlocked.Read(ref e.LastUsedTicks);
                if (ticks > stored.Ticks) return new DateTime(ticks, DateTimeKind.Utc);
            }
            return stored;
        }

        private async Task EnsureCaAsync(CancellationToken token)
        {
            InternalCaSettings ca = _Certificates.InternalCa;
            DateTime now = _Clock();

            X509Certificate2? root = await ReadCaAsync(RootRecordId, token).ConfigureAwait(false);
            if (root == null || now >= root.NotAfter.ToUniversalTime())
            {
                using X509Certificate2 created = InternalCertificateAuthority.CreateRoot(ca.Name, ca.RootValidityDays, now);
                bool inserted;
                if (root == null && _AcmeRecords is AcmeRecordMethods methods)
                    inserted = await methods.TryInsertAsync(CaRecord(RootRecordId, created), token).ConfigureAwait(false);
                else
                {
                    await _AcmeRecords.WriteAsync(CaRecord(RootRecordId, created), token).ConfigureAwait(false);
                    inserted = true;
                }
                root?.Dispose();
                // Read back, so instances racing on an empty database converge on the root that was stored.
                root = await ReadCaAsync(RootRecordId, token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("the internal CA root could not be stored");
                if (inserted) _Logging?.Info(_Header + "created the internal CA root " + root.Subject + ", valid until " + root.NotAfter.ToUniversalTime().ToString("u") + "; download it from GET /tls/root-ca to trust it");
            }

            X509Certificate2? intermediate = await ReadCaAsync(IntermediateRecordId, token).ConfigureAwait(false);
            bool replace = intermediate == null
                || !IssuedBy(intermediate, root)
                || now >= InternalCertificateAuthority.RenewalDue(intermediate.NotBefore.ToUniversalTime(), intermediate.NotAfter.ToUniversalTime());
            if (replace)
            {
                using X509Certificate2 created = InternalCertificateAuthority.CreateIntermediate(
                    root,
                    IntermediateName(ca.Name, now),
                    ca.IntermediateValidityDays,
                    ca.PermittedNames,
                    now);
                await _AcmeRecords.WriteAsync(CaRecord(IntermediateRecordId, created), token).ConfigureAwait(false);
                intermediate?.Dispose();
                intermediate = await ReadCaAsync(IntermediateRecordId, token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("the internal CA intermediate could not be stored");
                _Logging?.Info(_Header + "created the internal CA intermediate " + intermediate.Subject + ", valid until " + intermediate.NotAfter.ToUniversalTime().ToString("u"));
            }

            X509Certificate2? oldRoot;
            X509Certificate2? oldIntermediate;
            lock (_StateLock)
            {
                oldRoot = _Root;
                oldIntermediate = _Intermediate;
                _Root = root;
                _Intermediate = intermediate;
            }
            // Not disposed: handshakes may still be using contexts built on them, and they are small.
            _ = oldRoot;
            _ = oldIntermediate;
        }

        private static bool IssuedBy(X509Certificate2 certificate, X509Certificate2 issuer)
        {
            if (!certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData)) return false;
            X509SubjectKeyIdentifierExtension? ski = issuer.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault();
            X509AuthorityKeyIdentifierExtension? aki = certificate.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().FirstOrDefault();
            if (ski == null || aki == null || !aki.KeyIdentifier.HasValue) return false;
            return aki.KeyIdentifier.Value.Span.SequenceEqual(Convert.FromHexString(ski.SubjectKeyIdentifier ?? ""));
        }

        private static string IntermediateName(string rootName, DateTime now)
        {
            string suffix = " Intermediate " + now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            string baseName = rootName.Length + suffix.Length > 64 ? rootName.Substring(0, 64 - suffix.Length) : rootName;
            return baseName + suffix;
        }

        private async Task<X509Certificate2?> ReadCaAsync(string id, CancellationToken token)
        {
            AcmeRecord? record = await _AcmeRecords.GetAsync(id, token).ConfigureAwait(false);
            if (record == null) return null;
            CaJson? json = JsonSerializer.Deserialize<CaJson>(record.Value);
            if (json?.Pfx == null) return null;
            byte[] pfx = Convert.FromBase64String(Decrypt(json.Pfx, id));
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
        }

        private AcmeRecord CaRecord(string id, X509Certificate2 certificate)
        {
            byte[] pfx = certificate.Export(X509ContentType.Pkcs12)!;
            CaJson json = new CaJson
            {
                Subject = certificate.Subject,
                Thumbprint = certificate.Thumbprint,
                NotAfterUtc = certificate.NotAfter.ToUniversalTime(),
                Pfx = Encrypt(Convert.ToBase64String(pfx), id)
            };
            return new AcmeRecord { Id = id, Value = JsonSerializer.Serialize(json), UpdatedUtc = _Clock() };
        }

        private void ApplyDefault(DefaultTarget d)
        {
            X509Certificate2? intermediate;
            lock (_StateLock) intermediate = _Intermediate;
            if (intermediate == null) return;
            List<string> names = d.Names;
            if (!InternalCertificateAuthority.Permits(names, PermittedNamesOf(intermediate), out _))
                names = names.Where(n => InternalCertificateAuthority.Permits(new[] { n }, PermittedNamesOf(intermediate), out _)).ToList();
            if (names.Count == 0) names = new List<string> { "localhost" };
            byte[] pfx = InternalCertificateAuthority.IssueServerCertificate(intermediate, names, _Certificates.InternalCa.LeafValidityDays, _Clock());
            X509Certificate2 leaf = AcmeCertificates.Load(pfx);
            X509Certificate2Collection chain = new X509Certificate2Collection(AcmeCertificates.Intermediates(pfx).ToArray());
            d.Ssl.SslCertificate = leaf;
            d.Ssl.SslCertificateChain = chain;
            d.Current = leaf;
        }

        private void RenewDefaults(DateTime now)
        {
            List<DefaultTarget> defaults;
            lock (_StateLock) defaults = _Defaults.Where(d => d.Internal).ToList();
            X509Certificate2? intermediate;
            lock (_StateLock) intermediate = _Intermediate;
            foreach (DefaultTarget d in defaults)
            {
                X509Certificate2? current = d.Current;
                bool due = current == null
                    || now >= InternalCertificateAuthority.RenewalDue(current.NotBefore.ToUniversalTime(), current.NotAfter.ToUniversalTime())
                    || (intermediate != null && !String.Equals(current.Issuer, intermediate.Subject, StringComparison.Ordinal) && now >= current.NotAfter.ToUniversalTime().AddDays(-1));
                if (!due) continue;
                try
                {
                    ApplyDefault(d);
                }
                catch (Exception e) when (IsIssuanceFailure(e))
                {
                    _Logging?.Warn(_Header + "could not renew a listener's default certificate: " + e.Message);
                }
            }
        }

        private List<string> DefaultNames(string hostname)
        {
            List<string> names = new List<string> { "localhost", "127.0.0.1", "::1" };
            string h = CertificateNames.Normalize(hostname);
            if (h.Length > 0 && h != "*" && h != "+" && h != "0.0.0.0" && h != "::" && CertificateNames.IsValidCertificateName(h) && !names.Contains(h)) names.Add(h);
            return names;
        }

        private List<string> ConfiguredNames()
        {
            List<string> names = new List<string>();
            foreach (string raw in _Certificates.HostNames.ToList())
            {
                string n = CertificateNames.Normalize(raw);
                if (CertificateNames.IsValidCertificateName(n) && !names.Contains(n)) names.Add(n);
            }
            return names;
        }

        private static List<string> PermittedNamesOf(X509Certificate2 intermediate)
        {
            List<string> names = new List<string>();
            X509Extension? ext = intermediate.Extensions[InternalCertificateAuthority.NameConstraintsOid];
            if (ext == null) return names;
            try
            {
                System.Formats.Asn1.AsnReader reader = new System.Formats.Asn1.AsnReader(ext.RawData, System.Formats.Asn1.AsnEncodingRules.DER);
                System.Formats.Asn1.AsnReader sequence = reader.ReadSequence();
                System.Formats.Asn1.Asn1Tag permittedTag = new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 0, true);
                if (!sequence.HasData || !sequence.PeekTag().HasSameClassAndValue(permittedTag)) return names;
                System.Formats.Asn1.AsnReader permitted = sequence.ReadSequence(permittedTag);
                while (permitted.HasData)
                {
                    System.Formats.Asn1.AsnReader subtree = permitted.ReadSequence();
                    System.Formats.Asn1.Asn1Tag tag = subtree.PeekTag();
                    if (tag.TagClass == System.Formats.Asn1.TagClass.ContextSpecific && tag.TagValue == 2)
                    {
                        names.Add(subtree.ReadCharacterString(System.Formats.Asn1.UniversalTagNumber.IA5String, new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 2)));
                    }
                    else if (tag.TagClass == System.Formats.Asn1.TagClass.ContextSpecific && tag.TagValue == 7)
                    {
                        byte[] value = subtree.ReadOctetString(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 7));
                        int half = value.Length / 2;
                        IPAddress address = new IPAddress(value.AsSpan(0, half));
                        int prefix = 0;
                        for (int i = half; i < value.Length; i++) prefix += System.Numerics.BitOperations.PopCount(value[i]);
                        names.Add(address + "/" + prefix);
                    }
                }
            }
            catch (System.Formats.Asn1.AsnContentException)
            {
            }
            return names;
        }

        private byte[] DecryptPfx(TlsCertificateRecord record)
        {
            return Convert.FromBase64String(Decrypt(record.EncryptedPfx, "tls:" + record.Name));
        }

        private string Encrypt(string plaintext, string id)
        {
            if (_Cipher == null) throw new InvalidOperationException("no valid Management.SecretEncryptionKey is configured, so certificate keys cannot be stored");
            return _Cipher.Encrypt(plaintext, DeterministicGuid.FromString(id));
        }

        private string Decrypt(string encoded, string id)
        {
            if (_Cipher == null) throw new InvalidOperationException("no valid Management.SecretEncryptionKey is configured, so stored certificate keys cannot be read");
            return _Cipher.Decrypt(encoded, DeterministicGuid.FromString(id));
        }

        private void SetError(string message)
        {
            lock (_StateLock) _LastError = message;
        }

        private static bool IsIssuanceFailure(Exception e)
        {
            return e is AcmeException
                || e is DnsProviderException
                || e is CryptographicException
                || e is JsonException
                || e is InvalidOperationException
                || e is FormatException
                || e is ArgumentException
                || e is System.Net.Http.HttpRequestException
                || e is System.Data.Common.DbException
                || e is TimeoutException;
        }

        #endregion

        #region Private-Classes

        private sealed class Entry
        {
            internal TlsCertificateRecord Record;
            internal readonly X509Certificate2 Leaf;
            internal readonly SslStreamCertificateContext Context;
            internal long LastUsedTicks;
            private readonly DateTime _NotBefore;
            private readonly DateTime _NotAfter;

            internal Entry(TlsCertificateRecord record, X509Certificate2 leaf, SslStreamCertificateContext context)
            {
                Record = record;
                Leaf = leaf;
                Context = context;
                _NotBefore = leaf.NotBefore.ToUniversalTime();
                _NotAfter = leaf.NotAfter.ToUniversalTime();
            }

            internal bool IsUsable(DateTime now)
            {
                return now >= _NotBefore.AddMinutes(-10) && now < _NotAfter;
            }

            internal void Touch(DateTime now)
            {
                Interlocked.Exchange(ref LastUsedTicks, now.Ticks);
            }
        }

        // True when a TLS listener's own certificate (its PfxCertificateFile, the Acme certificate or its placeholder,
        // or the internal default) already names the server name, so on-demand TLS does not issue a second one for it.
        private bool CoveredByListenerCertificate(string name)
        {
            List<X509Certificate2> own = new List<X509Certificate2>();
            lock (_StateLock)
            {
                foreach (DefaultTarget d in _Defaults)
                {
                    X509Certificate2? c = d.Ssl.SslCertificate;
                    if (c != null) own.Add(c);
                }
            }

            string? wildcard = CertificateNames.WildcardFor(name);
            foreach (X509Certificate2 c in own)
            {
                HashSet<string> names;
                try
                {
                    names = _ListenerNames.GetOrAdd(c.Thumbprint, _ => NamesOf(c));
                }
                catch (CryptographicException)
                {
                    continue;
                }
                if (names.Contains(name) || (wildcard != null && names.Contains(wildcard))) return true;
            }
            if (_ListenerNames.Count > 64) _ListenerNames.Clear();
            return false;
        }

        private static HashSet<string> NamesOf(X509Certificate2 certificate)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            X509SubjectAlternativeNameExtension? san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
            if (san == null) return names;
            foreach (string dns in san.EnumerateDnsNames()) names.Add(CertificateNames.Normalize(dns));
            foreach (IPAddress ip in san.EnumerateIPAddresses()) names.Add(CertificateNames.Normalize(ip.ToString()));
            return names;
        }

        private sealed class DefaultTarget
        {
            internal readonly SslSettings Ssl;
            internal readonly List<string> Names;
            internal bool Internal;
            internal X509Certificate2? Current;

            internal DefaultTarget(SslSettings ssl, List<string> names)
            {
                Ssl = ssl;
                Names = names;
            }
        }

        private sealed class CaJson
        {
            public string? Subject { get; set; }
            public string? Thumbprint { get; set; }
            public DateTime NotAfterUtc { get; set; }
            public string? Pfx { get; set; }
        }

        #endregion
    }
}
