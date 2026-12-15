#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Wraps a shared state store supplied by the host (<see cref="SwitchboardHostOptions.SharedStateStore"/> and
    /// <see cref="SwitchboardHostOptions.LearnedAffinityStore"/>, 7.2.0). Every operation gets a token linked to the
    /// caller's and cancelled after the timeout, and is awaited with that timeout, so a store that ignores its token is
    /// still bounded. Any exception other than the caller's cancellation becomes a <see cref="SharedStateStoreException"/>
    /// whose message names the store and the operation only, never the key or value. <see cref="Name"/> is sanitized for
    /// use as a telemetry label. <see cref="Dispose"/> does nothing: the host owns the store. Holds no per-daemon state,
    /// so two daemons may wrap one host store. Thread-safe when the host store is.
    /// </summary>
    internal sealed class HostSharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <summary>
        /// Default operation timeout in milliseconds.
        /// </summary>
        public const int DefaultTimeoutMs = 500;

        /// <summary>
        /// Minimum operation timeout in milliseconds.
        /// </summary>
        public const int MinimumTimeoutMs = 50;

        /// <summary>
        /// Maximum operation timeout in milliseconds.
        /// </summary>
        public const int MaximumTimeoutMs = 60000;

        /// <summary>
        /// Name used when the host store's name is empty or not a valid label.
        /// </summary>
        public const string FallbackName = "host";

        /// <summary>
        /// Longest sanitized name.
        /// </summary>
        public const int MaxNameLength = 32;

        /// <inheritdoc />
        public string Name => _Name;

        /// <inheritdoc />
        public bool IsShared
        {
            get
            {
                try { return _Inner.IsShared; }
                catch (Exception) { return false; }
            }
        }

        /// <inheritdoc />
        public bool IsAvailable
        {
            get
            {
                try { return _Inner.IsAvailable; }
                catch (Exception) { return false; }
            }
        }

        /// <summary>
        /// The host store. Never null.
        /// </summary>
        public ISharedStateStore Inner => _Inner;

        /// <summary>
        /// Operation timeout in milliseconds, clamped to <see cref="MinimumTimeoutMs"/> through <see cref="MaximumTimeoutMs"/>.
        /// </summary>
        public int TimeoutMs => _TimeoutMs;

        #endregion

        #region Private-Members

        private readonly ISharedStateStore _Inner;
        private readonly string _Name;
        private readonly int _TimeoutMs;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The host store. Cannot be null. Never disposed by this instance.</param>
        /// <param name="timeoutMs">Operation timeout in milliseconds. Values are clamped to 50 through 60000.</param>
        /// <exception cref="ArgumentNullException">Thrown when inner is null.</exception>
        public HostSharedStateStore(ISharedStateStore inner, int timeoutMs)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _TimeoutMs = Math.Clamp(timeoutMs, MinimumTimeoutMs, MaximumTimeoutMs);
            string? name;
            try { name = inner.Name; }
            catch (Exception) { name = null; }
            _Name = SanitizeName(name);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Sanitize a host store name for use as a telemetry label: lower case, at most <see cref="MaxNameLength"/>
        /// characters (longer names are cut), and only <c>a-z</c>, <c>0-9</c>, <c>_</c>, and <c>-</c>. A name that is
        /// empty or contains any other character becomes <see cref="FallbackName"/>.
        /// </summary>
        /// <param name="name">Name; null is treated as empty.</param>
        /// <returns>The sanitized name. Never null or empty.</returns>
        public static string SanitizeName(string? name)
        {
            if (String.IsNullOrWhiteSpace(name)) return FallbackName;
            string lower = name.Trim().ToLowerInvariant();
            if (lower.Length > MaxNameLength) lower = lower.Substring(0, MaxNameLength);
            foreach (char c in lower)
            {
                bool valid = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
                if (!valid) return FallbackName;
            }
            return lower;
        }

        /// <summary>
        /// The name the management API reports for a host store: <c>host:</c> followed by the sanitized name.
        /// </summary>
        /// <param name="store">Host store; null returns null.</param>
        /// <returns>The display name, or null.</returns>
        public static string? DisplayName(ISharedStateStore? store)
        {
            if (store == null) return null;
            string? name;
            try { name = store.Name; }
            catch (Exception) { name = null; }
            return "host:" + SanitizeName(name);
        }

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            try
            {
                return await RunAsync("ping", t => _Inner.PingAsync(t), token).ConfigureAwait(false);
            }
            catch (SharedStateStoreException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            return RunAsync("get", t => _Inner.GetAsync(key, t), token);
        }

        /// <inheritdoc />
        public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "Time-to-live must be positive.");
            return RunAsync("set", async t =>
            {
                await _Inner.SetAsync(key, value, timeToLive, t).ConfigureAwait(false);
                return true;
            }, token);
        }

        /// <inheritdoc />
        public Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "Time-to-live must be positive.");
            return RunAsync("expire", t => _Inner.RefreshAsync(key, timeToLive, t), token);
        }

        /// <inheritdoc />
        public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "Time-to-live must be positive.");
            return RunAsync("setnx", t => _Inner.SetIfAbsentAsync(key, value, timeToLive, t), token);
        }

        /// <inheritdoc />
        public Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "Time-to-live must be positive.");
            return RunAsync("incr", t => _Inner.IncrementAsync(key, amount, timeToLive, t), token);
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            return RunAsync("del", t => _Inner.DeleteAsync(key, t), token);
        }

        /// <summary>
        /// Does nothing: the host owns the store and its lifetime.
        /// </summary>
        public void Dispose()
        {
        }

        #endregion

        #region Private-Methods

        private async Task<T> RunAsync<T>(string operation, Func<CancellationToken, Task<T>> call, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(_TimeoutMs);
                Task<T>? task = null;
                try
                {
                    task = call(timeout.Token) ?? throw new InvalidOperationException("the store returned no task");
                    return await task.WaitAsync(TimeSpan.FromMilliseconds(_TimeoutMs), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    Observe(task);
                    throw;
                }
                catch (TimeoutException)
                {
                    Observe(task);
                    throw Failure(operation, "timed out after " + _TimeoutMs + " ms");
                }
                catch (OperationCanceledException)
                {
                    // The linked token fired: the store honored the timeout itself.
                    throw Failure(operation, "timed out after " + _TimeoutMs + " ms");
                }
                catch (Exception e)
                {
                    // The host's message may contain the key or value, so only the exception type is kept.
                    throw Failure(operation, "failed (" + e.GetType().Name + ")");
                }
            }
        }

        private SharedStateStoreException Failure(string operation, string what)
        {
            return new SharedStateStoreException(_Name, operation, "Host shared state store '" + _Name + "': " + operation + " " + what + ".");
        }

        // A task abandoned on timeout or cancellation may still fail later; observe it so the failure is not reported as
        // an unobserved task exception.
        private static void Observe(Task? task)
        {
            if (task == null || task.IsCompleted) return;
            _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        #endregion
    }
}
