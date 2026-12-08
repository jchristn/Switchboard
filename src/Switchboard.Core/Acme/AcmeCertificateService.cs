#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// Keeps the TLS listener's certificate issued and current with ACME. At startup it serves the stored certificate,
    /// or a temporary self-signed one until the first is issued. A background loop renews it before it expires,
    /// reissues it when the host names change, and adopts a certificate another instance sharing the database renewed.
    /// A new certificate takes effect for new connections at once: the listener reads it for every TLS handshake.
    /// </summary>
    public sealed class AcmeCertificateService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The HTTP-01 challenge provider (shared with the challenge listener).
        /// </summary>
        public HttpChallengeProvider ChallengeProvider { get; }

        /// <summary>
        /// Analytics recorder for the named counters this service counts (ANALYTICS.md, Counters); null counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics { get; set; } = null;

        /// <summary>
        /// How often the loop wakes to look for changed host names. Default is 60 seconds; tests shorten it. Setting it
        /// wakes the loop.
        /// </summary>
        public TimeSpan WakeInterval
        {
            get => _WakeInterval;
            set
            {
                _WakeInterval = value < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : value;
                Wake();
            }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeCertificateService] ";
        private readonly AcmeSettings _Acme;
        private readonly SwitchboardSettings _Settings;
        private readonly List<SslSettings> _Targets;
        private readonly AcmeStore _Store;
        private readonly LoggingModule? _Logging;
        private readonly Func<AcmeClient> _ClientFactory;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly object _StateLock = new object();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly SemaphoreSlim _WakeSignal = new SemaphoreSlim(0, 1);
        private TimeSpan _WakeInterval = TimeSpan.FromSeconds(60);
        private Task? _Loop;
        private X509Certificate2? _Current;
        private X509Certificate2? _Previous;
        private X509Certificate2Collection? _CurrentChain;
        private X509Certificate2Collection? _PreviousChain;
        private bool _CurrentIsPlaceholder = true;
        private DateTime? _LastAttemptUtc;
        private DateTime? _LastSuccessUtc;
        private DateTime? _LastCheckUtc;
        private DateTime? _NextCheckUtc;
        private string? _LastError;
        private bool _Renewing;
        private long _Renewals;
        private long _Failures;
        private bool _Disposed;
        private string _ExcludedWarned = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, serving the certificate on the listeners chosen by <see cref="SelectTargets"/>.
        /// </summary>
        /// <param name="settings">Live settings (ACME, the listeners' TLS settings, and endpoints' host names).</param>
        /// <param name="store">Store for the account, certificate, and challenges.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="clientFactory">Creates the ACME client for each attempt; null uses <see cref="AcmeClient"/> with the settings.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> or <paramref name="store"/> is null.</exception>
        public AcmeCertificateService(SwitchboardSettings settings, AcmeStore store, LoggingModule? logging, Func<AcmeClient>? clientFactory = null)
            : this(settings, SelectTargets(settings ?? throw new ArgumentNullException(nameof(settings))), store, logging, clientFactory)
        {
        }

        /// <summary>
        /// Instantiate, serving the certificate on the given TLS settings.
        /// </summary>
        /// <param name="settings">Live settings (ACME and endpoints' host names).</param>
        /// <param name="targets">TLS settings of the listeners that serve the certificate; each gets TLS turned on and the
        /// certificate assigned whenever it changes. May be empty (the certificate is obtained but served nowhere).</param>
        /// <param name="store">Store for the account, certificate, and challenges.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="clientFactory">Creates the ACME client for each attempt; null uses <see cref="AcmeClient"/> with the settings.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/>, <paramref name="targets"/>, or <paramref name="store"/> is null.</exception>
        public AcmeCertificateService(SwitchboardSettings settings, IEnumerable<SslSettings> targets, AcmeStore store, LoggingModule? logging, Func<AcmeClient>? clientFactory = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            ArgumentNullException.ThrowIfNull(targets);
            _Acme = settings.Acme;
            _Targets = targets.Where(t => t != null).Distinct().ToList();
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Logging = logging;
            _ClientFactory = clientFactory ?? (() => new AcmeClient(_Acme, _Logging));
            ChallengeProvider = new HttpChallengeProvider(store);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The TLS settings that serve the ACME certificate: every HTTP listener with <c>Ssl.Enable</c> set and no
        /// <c>Ssl.PfxCertificateFile</c>, and the management listener (<c>Management.Ssl</c>) on the same terms when the
        /// management API is enabled. A listener with a certificate file of its own keeps it.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>The TLS settings objects (shared with the listeners, so a new certificate is used at the next
        /// handshake). Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public static List<SslSettings> SelectTargets(SwitchboardSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<SslSettings> targets = new List<SslSettings>();
            foreach (HttpListenerSettings listener in settings.Listeners.Http)
            {
                if (listener?.Ssl != null && listener.Ssl.Enable && String.IsNullOrEmpty(listener.Ssl.PfxCertificateFile))
                    targets.Add(listener.Ssl);
            }
            SslSettings management = settings.Management.Ssl;
            if (settings.Management.Enable && management != null && management.Enable && String.IsNullOrEmpty(management.PfxCertificateFile))
                targets.Add(management);
            return targets;
        }

        /// <summary>
        /// Number of TLS settings objects the certificate is served on.
        /// </summary>
        public int TargetCount
        {
            get => _Targets.Count;
        }

        /// <summary>
        /// The host names to certify: <see cref="AcmeSettings.HostNames"/>, plus the exact host names endpoints route on
        /// when <see cref="AcmeSettings.IncludeEndpointHosts"/> is set. Lowercased, without duplicates, sorted.
        /// Wildcards, IP addresses, and malformed names are left out (see <see cref="SkippedHostNames"/>). At most
        /// <see cref="AcmeSettings.MaxHostNames"/> (100) names, the most one order takes: <see cref="AcmeSettings.HostNames"/>
        /// first, then endpoint host names, each in name order; the rest are in <see cref="ExcludedHostNames"/>.
        /// </summary>
        /// <returns>Host names.</returns>
        public List<string> DesiredHostNames()
        {
            return CollectHostNames(out _, out _);
        }

        /// <summary>
        /// Configured names that cannot be certified with HTTP-01 (wildcards, IP addresses, malformed names).
        /// </summary>
        /// <returns>Names.</returns>
        public List<string> SkippedHostNames()
        {
            CollectHostNames(out List<string> skipped, out _);
            return skipped;
        }

        /// <summary>
        /// Certifiable names left out of the order because it already holds <see cref="AcmeSettings.MaxHostNames"/> (100)
        /// names. Sorted. A warning naming the count is logged once each time this set changes.
        /// </summary>
        /// <returns>Names; empty when every certifiable name fits.</returns>
        public List<string> ExcludedHostNames()
        {
            CollectHostNames(out _, out List<string> excluded);
            return excluded;
        }

        /// <summary>
        /// Serve the stored certificate when it is usable, or a temporary self-signed one. Call before the listener starts.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task InitializeAsync(CancellationToken token = default)
        {
            foreach (SslSettings target in _Targets) target.Enable = true;
            if (_Targets.Count == 0)
                _Logging?.Warn(_Header + "no listener serves the certificate: set Ssl.Enable on a Listeners.Http entry (without a PfxCertificateFile) to serve it");
            List<string> desired = DesiredHostNames();
            foreach (string skipped in SkippedHostNames())
                _Logging?.Warn(_Header + "cannot certify " + skipped + " with the HTTP-01 challenge (wildcards and IP addresses need other challenge types); leaving it out");
            if (desired.Count == 0)
                _Logging?.Warn(_Header + "no host names to certify: set Acme.HostNames, or give endpoints Hosts");

            AcmeStoredCertificate? stored = await ReadStoredAsync(token).ConfigureAwait(false);
            if (stored != null)
            {
                Apply(stored.Pfx, false);
                _Logging?.Info(_Header + "serving the stored certificate for " + String.Join(", ", stored.HostNames) + ", valid until " + _Current!.NotAfter.ToUniversalTime().ToString("u"));
                return;
            }

            Apply(AcmeCertificates.CreatePlaceholder(desired), true);
            _Logging?.Info(_Header + "no certificate yet; serving a temporary self-signed certificate until one is issued");
        }

        /// <summary>
        /// Start the background loop: the first check runs at once.
        /// </summary>
        public void Start()
        {
            if (_Loop != null) return;
            _Loop = Task.Run(() => LoopAsync(_Stop.Token));
        }

        /// <summary>
        /// Wake the background loop now, for example after host names changed, instead of at its next interval.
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
        /// Obtain a new certificate now, whether or not one is due, and serve it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status after the attempt (see <see cref="AcmeStatus.LastError"/>).</returns>
        public async Task<AcmeStatus> RenewNowAsync(CancellationToken token = default)
        {
            await CheckAsync(true, token).ConfigureAwait(false);
            return Status();
        }

        /// <summary>
        /// Check now: adopt a newer stored certificate, or obtain one when there is none, it is due for renewal, or it
        /// does not cover the host names.
        /// </summary>
        /// <param name="force">Obtain a new certificate even when the current one is fine.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the certificate served afterwards is a real (not placeholder) one.</returns>
        public async Task<bool> CheckAsync(bool force, CancellationToken token = default)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<string> desired = DesiredHostNames();
                lock (_StateLock) _LastCheckUtc = DateTime.UtcNow;

                if (!force)
                {
                    AcmeStoredCertificate? stored = await ReadStoredAsync(token).ConfigureAwait(false);
                    if (stored != null && Usable(stored, desired, out X509Certificate2? storedCert))
                    {
                        string thumbprint = storedCert!.Thumbprint;
                        storedCert.Dispose();
                        if (_CurrentIsPlaceholder || !String.Equals(_Current?.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
                        {
                            Apply(stored.Pfx, false);
                            _Logging?.Info(_Header + "now serving the certificate in the database (renewed by another instance, or at startup), valid until " + _Current!.NotAfter.ToUniversalTime().ToString("u"));
                        }
                        lock (_StateLock) _LastError = null;
                        return true;
                    }
                }

                if (desired.Count == 0)
                {
                    lock (_StateLock) _LastError = "No host names to certify: set Acme.HostNames, or give endpoints Hosts.";
                    return !_CurrentIsPlaceholder;
                }

                return await IssueAsync(desired, token).ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// The current state, for the management API and dashboard.
        /// </summary>
        /// <returns>Status.</returns>
        public AcmeStatus Status()
        {
            List<string> desired = CollectHostNames(out List<string> skipped, out List<string> excluded);
            AcmeStatus status = new AcmeStatus
            {
                Enabled = true,
                DirectoryUrl = _Acme.DirectoryUrl,
                HostNames = desired.Take(AcmeStatus.MaxListedNames).ToList(),
                HostNameCount = desired.Count,
                SkippedHostNames = skipped.Take(AcmeStatus.MaxListedNames).ToList(),
                SkippedHostNameCount = skipped.Count,
                ExcludedHostNames = excluded.Take(AcmeStatus.MaxListedNames).ToList(),
                ExcludedHostNameCount = excluded.Count,
                RenewBeforeDays = _Acme.RenewBeforeDays
            };
            lock (_StateLock)
            {
                status.LastAttemptUtc = _LastAttemptUtc;
                status.LastSuccessUtc = _LastSuccessUtc;
                status.LastCheckUtc = _LastCheckUtc;
                status.NextCheckUtc = _NextCheckUtc;
                status.LastError = _LastError;
                status.Renewing = _Renewing;
                status.Renewals = _Renewals;
                status.Failures = _Failures;
                X509Certificate2? cert = _Current;
                if (cert != null)
                {
                    List<string> dnsNames = AcmeCertificates.DnsNames(cert);
                    status.Certificate = new AcmeCertificateInfo
                    {
                        Subject = cert.Subject,
                        Issuer = cert.Issuer,
                        DnsNames = dnsNames.Take(AcmeStatus.MaxListedNames).ToList(),
                        DnsNameCount = dnsNames.Count,
                        NotBeforeUtc = cert.NotBefore.ToUniversalTime(),
                        NotAfterUtc = cert.NotAfter.ToUniversalTime(),
                        Thumbprint = cert.Thumbprint,
                        SerialNumber = cert.SerialNumber,
                        Placeholder = _CurrentIsPlaceholder
                    };
                    if (!_CurrentIsPlaceholder) status.RenewalDueUtc = RenewalDue(cert);
                }
            }
            return status;
        }

        /// <summary>
        /// When a certificate is due for renewal: <see cref="AcmeSettings.RenewBeforeDays"/> before it expires, or with
        /// a third of its lifetime left when that is sooner (for short-lived certificates).
        /// </summary>
        /// <param name="cert">Certificate.</param>
        /// <returns>Due time (UTC).</returns>
        public DateTime RenewalDue(X509Certificate2 cert)
        {
            ArgumentNullException.ThrowIfNull(cert);
            return RenewalDue(cert.NotBefore.ToUniversalTime(), cert.NotAfter.ToUniversalTime(), _Acme.RenewBeforeDays);
        }

        /// <summary>
        /// When a certificate valid from <paramref name="notBeforeUtc"/> to <paramref name="notAfterUtc"/> is due for renewal.
        /// </summary>
        /// <param name="notBeforeUtc">Start of validity (UTC).</param>
        /// <param name="notAfterUtc">End of validity (UTC).</param>
        /// <param name="renewBeforeDays">Days before expiry to renew.</param>
        /// <returns>Due time (UTC).</returns>
        public static DateTime RenewalDue(DateTime notBeforeUtc, DateTime notAfterUtc, int renewBeforeDays)
        {
            TimeSpan lifetime = notAfterUtc - notBeforeUtc;
            TimeSpan before = TimeSpan.FromDays(renewBeforeDays);
            TimeSpan third = TimeSpan.FromTicks(Math.Max(0, lifetime.Ticks / 3));
            return notAfterUtc - (before < third ? before : third);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Stop.Cancel();
            try
            {
                _Loop?.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
            SwitchboardTelemetry.SetAcmeCertificate(null);
            _Stop.Dispose();
            _Gate.Dispose();
            _WakeSignal.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task LoopAsync(CancellationToken token)
        {
            bool failed = false;
            DateTime nextFull = DateTime.MinValue;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool namesChanged = !_CurrentIsPlaceholder && _Current != null && !NamesMatch(_Current, DesiredHostNames());
                    if (DateTime.UtcNow >= nextFull || (namesChanged && !failed))
                    {
                        bool ok = await CheckAsync(false, token).ConfigureAwait(false);
                        string? error;
                        lock (_StateLock) error = _LastError;
                        failed = !ok || error != null;
                        nextFull = DateTime.UtcNow.AddSeconds(failed ? _Acme.RetryAfterFailureSeconds : _Acme.CheckIntervalSeconds);
                        lock (_StateLock) _NextCheckUtc = nextFull;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "certificate check failed: " + e.Message);
                    lock (_StateLock) _LastError = e.Message;
                    failed = true;
                    nextFull = DateTime.UtcNow.AddSeconds(_Acme.RetryAfterFailureSeconds);
                    lock (_StateLock) _NextCheckUtc = nextFull;
                }

                TimeSpan wait = nextFull - DateTime.UtcNow;
                if (wait > _WakeInterval) wait = _WakeInterval;
                if (wait < TimeSpan.FromMilliseconds(100)) wait = TimeSpan.FromMilliseconds(100);
                try
                {
                    await _WakeSignal.WaitAsync(wait, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task<bool> IssueAsync(List<string> hostNames, CancellationToken token)
        {
            lock (_StateLock)
            {
                _Renewing = true;
                _LastAttemptUtc = DateTime.UtcNow;
            }
            _Logging?.Info(_Header + "obtaining a certificate for " + String.Join(", ", hostNames) + " from " + _Acme.DirectoryUrl);
            try
            {
                using AcmeClient client = _ClientFactory();
                string chain;
                AcmeAccount account = await GetAccountAsync(client, token).ConfigureAwait(false);
                using AsymmetricAlgorithm key = AcmeCertificates.CreateKey(_Acme.KeyType);
                try
                {
                    try
                    {
                        chain = await client.OrderCertificateAsync(account, hostNames, key, ChallengeProvider, token).ConfigureAwait(false);
                    }
                    catch (AcmeException e) when (e.ProblemType == "urn:ietf:params:acme:error:accountDoesNotExist" || (e.ProblemType == "urn:ietf:params:acme:error:unauthorized" && e.StatusCode == 401))
                    {
                        // The service no longer knows the stored account (deactivated, or its database was reset): make a new one.
                        _Logging?.Warn(_Header + "the ACME service rejected the stored account (" + e.Message + "); creating a new account");
                        account.Dispose();
                        account = await client.CreateAccountAsync(token).ConfigureAwait(false);
                        await _Store.WriteAccountAsync(client.DirectoryUrl, account, token).ConfigureAwait(false);
                        chain = await client.OrderCertificateAsync(account, hostNames, key, ChallengeProvider, token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    account.Dispose();
                }

                byte[] pfx = AcmeCertificates.Assemble(chain, key);
                await _Store.WriteCertificateAsync(new AcmeStoredCertificate(_Acme.DirectoryUrl, hostNames, pfx, DateTime.UtcNow), token).ConfigureAwait(false);
                Apply(pfx, false);

                lock (_StateLock)
                {
                    _LastSuccessUtc = DateTime.UtcNow;
                    _LastError = null;
                    _Renewals++;
                }
                SwitchboardTelemetry.RecordAcmeRenewal(TelemetryLabels.AcmeResult.Success);
                Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.AcmeRenewals, null, null, null, null));
                _Logging?.Info(_Header + "now serving a certificate for " + String.Join(", ", hostNames) + ", valid until " + _Current!.NotAfter.ToUniversalTime().ToString("u"));
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e) when (e is AcmeException || e is CryptographicException || e is System.Text.Json.JsonException || e is InvalidOperationException || e is FormatException)
            {
                lock (_StateLock)
                {
                    _LastError = e.Message;
                    _Failures++;
                }
                SwitchboardTelemetry.RecordAcmeRenewal(TelemetryLabels.AcmeResult.Failure);
                Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.AcmeRenewals, null, null, null, null));
                Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.AcmeRenewalFailures, null, null, null, null));
                string expiry = _CurrentIsPlaceholder || _Current == null
                    ? "still serving the temporary self-signed certificate"
                    : "the current certificate expires " + _Current.NotAfter.ToUniversalTime().ToString("u");
                _Logging?.Warn(_Header + "could not obtain a certificate (" + expiry + "): " + e.Message);
                return !_CurrentIsPlaceholder;
            }
            finally
            {
                lock (_StateLock) _Renewing = false;
            }
        }

        private async Task<AcmeAccount> GetAccountAsync(AcmeClient client, CancellationToken token)
        {
            AcmeAccount? account = null;
            try
            {
                account = await _Store.ReadAccountAsync(client.DirectoryUrl, token).ConfigureAwait(false);
            }
            catch (CryptographicException e)
            {
                _Logging?.Warn(_Header + "the stored ACME account key cannot be decrypted (was Management.SecretEncryptionKey changed?); creating a new account: " + e.Message);
            }
            if (account != null) return account;

            account = await client.CreateAccountAsync(token).ConfigureAwait(false);
            await _Store.WriteAccountAsync(client.DirectoryUrl, account, token).ConfigureAwait(false);
            return account;
        }

        private async Task<AcmeStoredCertificate?> ReadStoredAsync(CancellationToken token)
        {
            try
            {
                AcmeStoredCertificate? stored = await _Store.ReadCertificateAsync(token).ConfigureAwait(false);
                if (stored == null) return null;
                if (!Usable(stored, DesiredHostNames(), out X509Certificate2? cert)) return null;
                cert!.Dispose();
                return stored;
            }
            catch (Exception e) when (e is CryptographicException || e is AcmeException || e is System.Text.Json.JsonException || e is FormatException)
            {
                _Logging?.Warn(_Header + "the stored certificate cannot be read (was Management.SecretEncryptionKey changed?); a new one will be obtained: " + e.Message);
                return null;
            }
        }

        private bool Usable(AcmeStoredCertificate stored, List<string> desired, out X509Certificate2? cert)
        {
            cert = null;
            X509Certificate2 loaded;
            try
            {
                loaded = AcmeCertificates.Load(stored.Pfx);
            }
            catch (CryptographicException)
            {
                return false;
            }

            bool usable = String.Equals(stored.DirectoryUrl, _Acme.DirectoryUrl, StringComparison.Ordinal)
                && loaded.HasPrivateKey
                && DateTime.UtcNow < RenewalDue(loaded)
                && NamesMatch(loaded, desired);
            if (!usable)
            {
                loaded.Dispose();
                return false;
            }
            cert = loaded;
            return true;
        }

        private static bool NamesMatch(X509Certificate2 cert, List<string> desired)
        {
            if (desired.Count == 0) return true;
            HashSet<string> names = new HashSet<string>(AcmeCertificates.DnsNames(cert), StringComparer.OrdinalIgnoreCase);
            return names.SetEquals(desired);
        }

        private void Apply(byte[] pfx, bool placeholder)
        {
            X509Certificate2 cert = AcmeCertificates.Load(pfx);
            // The intermediates from the ACME service's chain, sent after the leaf in every handshake (Watson skips a
            // leaf or self-signed root in the collection). A new collection each time; the placeholder has none.
            X509Certificate2Collection? chain = null;
            if (!placeholder)
            {
                List<X509Certificate2> intermediates = AcmeCertificates.Intermediates(pfx);
                if (intermediates.Count > 0) chain = new X509Certificate2Collection(intermediates.ToArray());
            }

            X509Certificate2? retired;
            X509Certificate2Collection? retiredChain;
            lock (_StateLock)
            {
                // Keep the one being replaced alive a little longer for handshakes already under way; dispose the one before.
                retired = _Previous;
                retiredChain = _PreviousChain;
                _Previous = _Current;
                _PreviousChain = _CurrentChain;
                _Current = cert;
                _CurrentChain = chain;
                _CurrentIsPlaceholder = placeholder;
            }
            foreach (SslSettings target in _Targets)
            {
                target.SslCertificate = cert;
                target.SslCertificateChain = chain;
            }
            retired?.Dispose();
            if (retiredChain != null)
            {
                foreach (X509Certificate2 c in retiredChain) c.Dispose();
            }
            SwitchboardTelemetry.SetAcmeCertificate(placeholder ? null : cert.NotAfter.ToUniversalTime());
        }

        // Acme.HostNames first, then endpoint host names, each group in name order; one order takes at most
        // AcmeSettings.MaxHostNames names, and the rest are excluded (warned about once per change).
        private List<string> CollectHostNames(out List<string> skipped, out List<string> excluded)
        {
            SortedSet<string> configured = new SortedSet<string>(StringComparer.Ordinal);
            SortedSet<string> endpointHosts = new SortedSet<string>(StringComparer.Ordinal);
            SortedSet<string> rejected = new SortedSet<string>(StringComparer.Ordinal);
            void Consider(string? raw, SortedSet<string> into)
            {
                if (String.IsNullOrWhiteSpace(raw)) return;
                string name = raw.Trim().TrimEnd('.').ToLowerInvariant();
                if (IsCertifiable(name)) into.Add(name);
                else rejected.Add(name);
            }

            foreach (string h in _Acme.HostNames.ToList()) Consider(h, configured);
            if (_Acme.IncludeEndpointHosts)
            {
                foreach (ApiEndpoint e in _Settings.Endpoints.ToList())
                {
                    if (e?.Hosts == null) continue;
                    foreach (string h in e.Hosts) Consider(h, endpointHosts);
                }
            }
            endpointHosts.ExceptWith(configured);

            List<string> ordered = configured.Concat(endpointHosts).ToList();
            SortedSet<string> names = new SortedSet<string>(ordered.Take(AcmeSettings.MaxHostNames), StringComparer.Ordinal);
            SortedSet<string> left = new SortedSet<string>(ordered.Skip(AcmeSettings.MaxHostNames), StringComparer.Ordinal);
            skipped = rejected.ToList();
            excluded = left.ToList();
            WarnExcluded(excluded);
            return names.ToList();
        }

        private void WarnExcluded(List<string> excluded)
        {
            string key = String.Join(",", excluded);
            lock (_StateLock)
            {
                if (String.Equals(key, _ExcludedWarned, StringComparison.Ordinal)) return;
                _ExcludedWarned = key;
            }
            if (excluded.Count > 0)
                _Logging?.Warn(_Header + "leaving " + excluded.Count + " host name(s) out of the certificate: one order takes at most " + AcmeSettings.MaxHostNames + " names (Acme.HostNames first, then endpoint host names); GET /acme lists them in ExcludedHostNames");
        }

        // True for a syntactically valid DNS name with at least two labels. Wildcards and IP addresses need other
        // challenge types, and no ACME service issues for a single label (localhost, intranet): one such name among
        // endpoint hosts would fail the whole order. Whether the service will issue for the rest (public suffix,
        // policy) is left to it.
        private static bool IsCertifiable(string name)
        {
            if (name.Length == 0 || name.Length > 253) return false;
            if (!name.Contains('.')) return false;
            if (name.Contains('*')) return false;
            if (IPAddress.TryParse(name, out _)) return false;
            foreach (string label in name.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63) return false;
                if (label.StartsWith('-') || label.EndsWith('-')) return false;
                foreach (char c in label)
                {
                    if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-') return false;
                }
            }
            return true;
        }

        #endregion
    }
}
