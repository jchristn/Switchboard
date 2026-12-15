#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using StackExchange.Redis;
    using SyslogLogging;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Shared state on a Redis server, or on a PepperX node's RESP port, under
    /// <see cref="RedisSharedStateSettings.KeyPrefix"/>. Values are strings written with their expiry (<c>SET ... PX</c>),
    /// so the server removes them on its own. An increment is one <c>MULTI</c>/<c>EXEC</c> transaction of
    /// <c>SET key 0 NX PX ttl</c> and <c>INCRBY</c>, so a new counter always gets its expiry; no Lua scripts are used,
    /// because PepperX does not run them. The connection is opened by the first command and reconnects in the
    /// background (<see cref="RedisConnection"/>); while the server cannot be reached, every operation throws
    /// <see cref="SharedStateStoreException"/> at once. Failures are logged at most once a minute, without keys or
    /// values. Thread-safe.
    /// </summary>
    public sealed class RedisSharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public bool IsShared => true;

        /// <inheritdoc />
        public bool IsAvailable => _Connection.IsConnected;

        /// <summary>
        /// The servers, without options or credentials. Never null.
        /// </summary>
        public string EndpointText => _Connection.EndpointText;

        #endregion

        #region Private-Members

        private readonly RedisSharedStateSettings _Settings;
        private readonly RedisConnection _Connection;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Does not connect; the first operation (or <see cref="PingAsync(CancellationToken)"/>) does.
        /// </summary>
        /// <param name="name">Store name for telemetry and logs, for example <c>redis</c> or <c>pepperx</c>. Cannot be null or empty.</param>
        /// <param name="settings">Server settings. Cannot be null.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when name or settings is null.</exception>
        /// <exception cref="ArgumentException">Thrown when name is empty or <see cref="RedisSharedStateSettings.Endpoint"/> cannot be parsed.</exception>
        public RedisSharedStateStore(string name, RedisSharedStateSettings settings, LoggingModule? logging = null)
        {
            ArgumentNullException.ThrowIfNull(name);
            if (String.IsNullOrWhiteSpace(name)) throw new ArgumentException("The store name cannot be empty.", nameof(name));
            Name = name;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Connection = new RedisConnection(
                _Settings.Endpoint,
                _Settings.Password,
                _Settings.Database,
                _Settings.TimeoutMs,
                ServerName(name),
                "[RedisSharedStateStore] ",
                " (shared rate limits apply their OnStoreFailure setting and learned affinity is not used meanwhile)",
                logging);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                await db.PingAsync().WaitAsync(token).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                _Connection.LogFailure("ping failed: " + e.Message);
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                RedisValue value = await db.StringGetAsync(Key(key)).WaitAsync(token).ConfigureAwait(false);
                return value.IsNull ? null : value.ToString();
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                throw Failure("get", e);
            }
        }

        /// <inheritdoc />
        public async Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            TimeSpan ttl = CheckTimeToLive(timeToLive);
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                bool written = await db.StringSetAsync(Key(key), value, ttl).WaitAsync(token).ConfigureAwait(false);
                if (!written) throw new SharedStateStoreException(Name, "set", "The " + Name + " store did not apply the write.");
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                throw Failure("set", e);
            }
        }

        /// <inheritdoc />
        public async Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            TimeSpan ttl = CheckTimeToLive(timeToLive);
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                return await db.KeyExpireAsync(Key(key), ttl).WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                throw Failure("expire", e);
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            TimeSpan ttl = CheckTimeToLive(timeToLive);
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                return await db.StringSetAsync(Key(key), value, ttl, When.NotExists).WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                throw Failure("setnx", e);
            }
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            TimeSpan ttl = CheckTimeToLive(timeToLive);
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                RedisKey redisKey = Key(key);

                // One MULTI/EXEC: create the counter with its expiry when absent, then add. INCRBY keeps the expiry.
                ITransaction transaction = db.CreateTransaction();
                Task<bool> create = transaction.StringSetAsync(redisKey, 0, ttl, When.NotExists);
                Task<long> increment = transaction.StringIncrementAsync(redisKey, amount);
                bool committed = await transaction.ExecuteAsync().WaitAsync(token).ConfigureAwait(false);
                if (!committed) throw new SharedStateStoreException(Name, "incr", "The " + Name + " store did not commit the increment.");
                await create.WaitAsync(token).ConfigureAwait(false);
                return await increment.WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                throw Failure("incr", e);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            try
            {
                IDatabase db = await _Connection.DatabaseAsync(token).ConfigureAwait(false);
                return await db.KeyDeleteAsync(Key(key)).WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (RedisConnection.IsStoreFailure(e) && !token.IsCancellationRequested)
            {
                throw Failure("del", e);
            }
        }

        /// <summary>
        /// Close the connection. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Connection.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string ServerName(string name)
        {
            return String.Equals(name, "pepperx", StringComparison.OrdinalIgnoreCase) ? "PepperX" : "Redis";
        }

        private RedisKey Key(string key)
        {
            return _Settings.KeyPrefix + key;
        }

        private static TimeSpan CheckTimeToLive(TimeSpan timeToLive)
        {
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "The time-to-live must be positive.");
            return timeToLive < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : timeToLive;
        }

        private SharedStateStoreException Failure(string operation, Exception e)
        {
            if (e is SharedStateStoreException already) return already;
            // RedisServerException carries the server's reply (for example WRONGTYPE), which names no key or value.
            _Connection.LogFailure(operation + " failed: " + e.Message);
            return new SharedStateStoreException(Name, operation, "The " + Name + " store at " + _Connection.EndpointText + " failed (" + operation + "): " + e.Message, e);
        }

        #endregion
    }
}
