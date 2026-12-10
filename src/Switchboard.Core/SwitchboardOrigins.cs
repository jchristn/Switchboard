#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Client;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;

    /// <summary>
    /// In-process access to origin status and drain (7.1.0), for hosts that run without Switchboard's management API:
    /// <see cref="SwitchboardDaemon.Origins"/>. The management API's drain routes call these same methods, so both give
    /// the same results. An origin is addressed as the API addresses it: by GUID or by identifier, and an instance
    /// expanded from DNS by its instance identifier (<c>origin@address</c>). A drain of a stored origin is written to
    /// the database before it applies here, so every instance sharing the database applies it on its next reload; a
    /// DNS instance is never stored, so its drain applies to this instance only. Thread safe.
    /// </summary>
    public sealed class SwitchboardOrigins
    {
        #region Public-Members

        /// <summary>
        /// How often <see cref="WaitForIdleAsync"/> checks the origin, in milliseconds. Default 100, minimum 10, maximum
        /// 10000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside the range.</exception>
        public int IdlePollIntervalMs
        {
            get => _IdlePollIntervalMs;
            set
            {
                if (value < 10 || value > 10000) throw new ArgumentOutOfRangeException(nameof(IdlePollIntervalMs), "IdlePollIntervalMs must be from 10 to 10000.");
                _IdlePollIntervalMs = value;
            }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[SwitchboardOrigins] ";
        private readonly SwitchboardSettings? _Settings;
        private readonly SwitchboardClient _Client;
        private readonly Func<LoggingModule?> _Logging;
        private int _IdlePollIntervalMs = 100;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Built by the daemon; hosts use <see cref="SwitchboardDaemon.Origins"/>.
        /// </summary>
        /// <param name="settings">The live settings whose origins are running; null when only the stored configuration
        /// is known (a management service hosted without live settings).</param>
        /// <param name="client">Database client. Cannot be null.</param>
        /// <param name="logging">Returns the current logging module; may return null. Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="client"/> or <paramref name="logging"/> is null.</exception>
        internal SwitchboardOrigins(SwitchboardSettings? settings, SwitchboardClient client, Func<LoggingModule?> logging)
        {
            _Settings = settings;
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Every running origin, in configuration order, with its health and drain snapshots. Instances expanded from DNS
        /// appear inside their origin (<see cref="OriginServerHealthStatus.Instances"/> and
        /// <see cref="OriginDrainStatus.Instances"/>), so the list follows DNS changes. Reads memory only.
        /// </summary>
        /// <returns>Origins. Never null; empty when no origin is running.</returns>
        public List<OriginStatus> List()
        {
            List<OriginServer> origins = RunningOrigins();
            List<ApiEndpoint> endpoints = RunningEndpoints();
            DateTime now = DateTime.UtcNow;
            List<OriginStatus> result = new List<OriginStatus>(origins.Count);
            foreach (OriginServer origin in origins)
            {
                if (origin == null || String.IsNullOrEmpty(origin.Identifier)) continue;
                result.Add(new OriginStatus
                {
                    Identifier = origin.Identifier,
                    GUID = DeterministicGuid.FromString(origin.Identifier),
                    Health = OriginServerHealthStatus.FromOrigin(origin),
                    Drain = OriginDrainStatus.FromOrigin(origin, origins, endpoints, now)
                });
            }
            return result;
        }

        /// <summary>
        /// The drain state of one origin or DNS instance: the body of <c>GET /origins/{id}/drain</c>.
        /// </summary>
        /// <param name="id">GUID or identifier of an origin, or an instance identifier. Cannot be null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Drain status, or null when no such origin or instance exists.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null or blank.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<OriginDrainStatus?> GetDrainStatusAsync(string id, CancellationToken token = default)
        {
            RequireId(id);
            DrainTarget? target = await FindTargetAsync(id, token).ConfigureAwait(false);
            return target != null ? Describe(target) : null;
        }

        /// <summary>
        /// Drain an origin or DNS instance: it takes no new requests or connections (affinity pins aside, per the
        /// endpoint's <c>Affinity.DrainTimeoutMs</c>) while those in flight finish. Its <c>HealthFrom</c> followers drain
        /// with it. Draining an origin that is already draining changes nothing. The same as
        /// <c>POST /origins/{id}/drain</c> without a body, and as <see cref="DrainAsync(string, OriginDrainOptions, CancellationToken)"/>
        /// with <c>new OriginDrainOptions()</c>.
        /// </summary>
        /// <param name="id">GUID or identifier of an origin, or an instance identifier. Cannot be null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Drain status after the change. Never null.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null or blank.</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such origin or instance exists.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public Task<OriginDrainStatus> DrainAsync(string id, CancellationToken token = default)
        {
            return DrainAsync(id, new OriginDrainOptions(), token);
        }

        /// <summary>
        /// Drain an origin or DNS instance with one deadline for everything on it (7.2.0): requests pinned by learned or
        /// cookie affinity move, TCP sessions close, and (with <see cref="OriginDrainOptions.CloseWebSockets"/>) WebSockets
        /// close at <see cref="OriginDrainOptions.DeadlineMs"/> after the drain starts, whatever each endpoint's
        /// <c>Affinity.DrainTimeoutMs</c> and <c>TcpEndpoint.DrainTimeoutMs</c>. The deadline covers the origin, its
        /// instances expanded from DNS, and its <c>HealthFrom</c> followers. A stored origin's options are stored with the
        /// drain, so every instance sharing the database applies the same deadline on its next reload; a DNS instance's
        /// drain holds only on this instance. The options apply when the drain starts: draining an origin that is already
        /// draining changes nothing (undrain first to change them). An undrain before the deadline cancels the pending
        /// closes. Default options are the 7.1.0 drain. The same as <c>POST /origins/{id}/drain</c> with a body.
        /// </summary>
        /// <param name="id">GUID or identifier of an origin, or an instance identifier. Cannot be null or empty.</param>
        /// <param name="options">Drain options. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Drain status after the change. Never null.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null or blank.</exception>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="OriginDrainOptions.WebSocketCloseCode"/> is a
        /// code a close frame cannot carry (valid: 1000 to 1003, 1007 to 1011, 3000 to 4999).</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such origin or instance exists.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<OriginDrainStatus> DrainAsync(string id, OriginDrainOptions options, CancellationToken token = default)
        {
            RequireId(id);
            ArgumentNullException.ThrowIfNull(options);
            CheckOptions(options);
            DrainTarget target = await FindTargetAsync(id, token).ConfigureAwait(false) ?? throw NotFound(id);
            return await SetDrainAsync(target, true, "in process", token, options).ConfigureAwait(false);
        }

        /// <summary>
        /// End the drain of an origin or DNS instance, so it takes new requests again. Undraining an origin that is not
        /// draining changes nothing. The same as <c>POST /origins/{id}/undrain</c>.
        /// </summary>
        /// <param name="id">GUID or identifier of an origin, or an instance identifier. Cannot be null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Drain status after the change. Never null.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null or blank.</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such origin or instance exists.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public Task<OriginDrainStatus> UndrainAsync(string id, CancellationToken token = default)
        {
            return SetDrainAsync(id, false, "in process", token);
        }

        /// <summary>
        /// Wait until an origin or DNS instance is idle (<see cref="OriginDrainStatus.Idle"/>: no HTTP requests in flight,
        /// no open TCP connections, and no affinity pins left on a drain), checking every
        /// <see cref="IdlePollIntervalMs"/>. Returns at once when it is idle already. It does not drain the origin; call
        /// <see cref="DrainAsync(string, CancellationToken)"/> first, or new requests keep arriving. Open WebSockets count
        /// as requests in flight, so with a drain that closes them (<see cref="OriginDrainOptions.CloseWebSockets"/>) the
        /// wait returns once they are closed at the deadline. Counts are this Switchboard instance's own.
        /// </summary>
        /// <param name="id">GUID or identifier of an origin, or an instance identifier. Cannot be null or empty.</param>
        /// <param name="token">Cancellation token; bound the wait with a timeout through it.</param>
        /// <returns>The idle drain status. Never null.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null or blank.</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such origin or instance exists.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled before the origin
        /// is idle.</exception>
        public async Task<OriginDrainStatus> WaitForIdleAsync(string id, CancellationToken token = default)
        {
            RequireId(id);
            DrainTarget target = await FindTargetAsync(id, token).ConfigureAwait(false) ?? throw NotFound(id);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                OriginDrainStatus status = Describe(target);
                if (status.Idle) return status;
                await Task.Delay(_IdlePollIntervalMs, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Internal-Methods

        // Resolve an id as a GUID or an identifier: a stored origin first, then a running origin, then a live instance
        // expanded from DNS.
        internal async Task<DrainTarget?> FindTargetAsync(string value, CancellationToken token)
        {
            OriginServerConfig? config;
            Guid guid;
            bool isGuid = Guid.TryParse(value, out guid);
            if (isGuid) config = await _Client.OriginServers.GetByGuidAsync(guid, token).ConfigureAwait(false);
            else config = await _Client.OriginServers.GetByIdentifierAsync(value, token).ConfigureAwait(false);

            List<OriginServer> origins = RunningOrigins();
            OriginServer? runtime = null;
            foreach (OriginServer origin in origins)
            {
                if (origin == null) continue;
                if (Matches(origin, config, isGuid, guid, value)) { runtime = origin; break; }
            }

            if (config != null) return new DrainTarget { Identifier = config.Identifier, Config = config, Runtime = runtime };
            if (runtime != null) return new DrainTarget { Identifier = runtime.Identifier, Runtime = runtime };

            foreach (OriginServer origin in origins)
            {
                if (origin == null) continue;
                foreach (OriginServer instance in origin.Instances)
                {
                    if (Matches(instance, null, isGuid, guid, value))
                        return new DrainTarget { Identifier = instance.Identifier, Runtime = instance };
                }
            }

            return null;
        }

        // Persist first (stored origins only), so every instance sharing the database applies it on its next reload; then
        // apply it here. options (7.2.0) apply only when the drain starts; default or null options store nothing.
        internal async Task<OriginDrainStatus> SetDrainAsync(DrainTarget target, bool draining, string cause, CancellationToken token, OriginDrainOptions? options = null)
        {
            OriginDrainOptions? requested = draining && options != null && !options.IsDefault ? options.Clone() : null;
            DateTime? startedUtc = null;
            OriginDrainOptions? applied = null;
            if (target.Config != null)
            {
                OriginServerConfig config = target.Config;
                if (config.Draining != draining)
                {
                    config.Draining = draining;
                    config.DrainStartedUtc = draining ? DateTime.UtcNow : null;
                    config.DrainOptions = requested;
                    target.Config = await _Client.OriginServers.UpdateAsync(config, token).ConfigureAwait(false);
                }
                startedUtc = target.Config.DrainStartedUtc;
                applied = draining ? target.Config.DrainOptions : null;
            }
            else if (target.Runtime != null && draining)
            {
                // A DNS instance is never stored; a drain already in place keeps its options.
                applied = target.Runtime.Draining ? target.Runtime.DrainOptions : requested;
            }

            LoggingModule? logging = _Logging();
            if (target.Runtime != null && target.Runtime.ApplyDrain(draining, draining ? startedUtc : null, applied))
            {
                if (logging != null) ConfigurationReloadService.LogDrainChange(logging, _Header, target.Runtime, cause);
            }
            else if (target.Runtime == null)
            {
                logging?.Info(_Header + "origin " + target.Identifier + (draining ? " is draining" : " drain ended") + " (" + cause + "); applied on the next configuration reload");
            }

            return Describe(target);
        }

        internal OriginDrainStatus Describe(DrainTarget target)
        {
            if (target.Runtime != null)
                return OriginDrainStatus.FromOrigin(target.Runtime, RunningOrigins(), RunningEndpoints(), DateTime.UtcNow);

            // Stored but not running here (for example a management service hosted without live settings).
            OriginServerConfig config = target.Config!;
            return new OriginDrainStatus
            {
                Identifier = config.Identifier,
                GUID = DeterministicGuid.FromString(config.Identifier),
                Draining = config.Draining,
                DrainedDirectly = config.Draining,
                DrainStartedUtc = config.Draining ? config.DrainStartedUtc : null,
                DeadlineUtc = config.Draining && config.DrainStartedUtc.HasValue && config.DrainOptions?.DeadlineMs != null
                    ? config.DrainStartedUtc.Value.ToUniversalTime().AddMilliseconds(config.DrainOptions.DeadlineMs.Value)
                    : null
            };
        }

        // The checks DrainAsync applies to options; the drain route answers 400 for the same problems.
        internal static void CheckOptions(OriginDrainOptions options)
        {
            string? problem = OptionsProblem(options);
            if (problem != null) throw new ArgumentOutOfRangeException(nameof(options), problem);
        }

        internal static string? OptionsProblem(OriginDrainOptions options)
        {
            if (!WebSocketVerdict.IsValidCloseCode(options.WebSocketCloseCode))
                return "WebSocketCloseCode " + options.WebSocketCloseCode + " cannot be sent in a close frame; use 1000 to 1003, 1007 to 1011, or 3000 to 4999.";
            return null;
        }

        #endregion

        #region Private-Methods

        private async Task<OriginDrainStatus> SetDrainAsync(string id, bool draining, string cause, CancellationToken token)
        {
            RequireId(id);
            DrainTarget target = await FindTargetAsync(id, token).ConfigureAwait(false) ?? throw NotFound(id);
            return await SetDrainAsync(target, draining, cause, token).ConfigureAwait(false);
        }

        private List<OriginServer> RunningOrigins()
        {
            List<OriginServer>? origins = _Settings?.Origins;
            return origins != null ? origins.ToList() : new List<OriginServer>();
        }

        private List<ApiEndpoint> RunningEndpoints()
        {
            List<ApiEndpoint>? endpoints = _Settings?.Endpoints;
            return endpoints != null ? endpoints.ToList() : new List<ApiEndpoint>();
        }

        private static void RequireId(string id)
        {
            if (String.IsNullOrWhiteSpace(id)) throw new ArgumentException("An origin GUID or identifier is required.", nameof(id));
        }

        private static KeyNotFoundException NotFound(string id)
        {
            return new KeyNotFoundException("No origin or DNS instance '" + id + "' was found.");
        }

        private static bool Matches(OriginServer origin, OriginServerConfig? config, bool isGuid, Guid guid, string value)
        {
            if (String.IsNullOrEmpty(origin.Identifier)) return false;
            if (config != null) return String.Equals(origin.Identifier, config.Identifier, StringComparison.Ordinal);
            if (isGuid) return DeterministicGuid.FromString(origin.Identifier) == guid;
            return String.Equals(origin.Identifier, value, StringComparison.Ordinal);
        }

        #endregion
    }
}
