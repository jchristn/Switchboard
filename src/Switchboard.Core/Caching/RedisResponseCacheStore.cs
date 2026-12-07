#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using StackExchange.Redis;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Stores cached responses as string keys on a Redis server, or on any server that speaks the Redis protocol
    /// (for example PepperX's RESP port), under <see cref="RedisCacheSettings.KeyPrefix"/>. Each value is written with
    /// its expiry (<c>SET ... PX</c>), so the server removes it on its own. The connection is opened on first use and
    /// reconnects in the background; while the server cannot be reached, reads are misses and writes are skipped.
    /// Failures are logged at most once a minute. Thread-safe.
    /// </summary>
    public sealed class RedisResponseCacheStore : IResponseCacheStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "redis";

        /// <summary>
        /// The server's key count covers the whole database, not only this store's keys, so the store does not report
        /// a count.
        /// </summary>
        public long? EntryCount => null;

        /// <inheritdoc />
        public long? ByteCount => null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[RedisResponseCacheStore] ";
        private readonly RedisCacheSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly ConfigurationOptions _Options;
        private readonly string _EndpointText;
        private readonly SemaphoreSlim _ConnectLock = new SemaphoreSlim(1, 1);
        private volatile ConnectionMultiplexer? _Multiplexer;
        private long _LastFailureLogTicks;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Does not connect; the first command does.
        /// </summary>
        /// <param name="settings">Server settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <see cref="RedisCacheSettings.Endpoint"/> cannot be parsed.</exception>
        public RedisResponseCacheStore(RedisCacheSettings settings, LoggingModule? logging = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;

            _Options = ConfigurationOptions.Parse(_Settings.Endpoint);
            _Options.AbortOnConnectFail = false;
            _Options.ConnectTimeout = _Settings.TimeoutMs;
            _Options.SyncTimeout = _Settings.TimeoutMs;
            _Options.AsyncTimeout = _Settings.TimeoutMs;
            _Options.DefaultDatabase = _Settings.Database;
            // A cache must not hold requests up: while disconnected, fail commands at once (a miss or a skipped write)
            // instead of queueing them until the timeout.
            _Options.BacklogPolicy = BacklogPolicy.FailFast;
            if (String.IsNullOrEmpty(_Options.ClientName)) _Options.ClientName = "switchboard";
            if (!String.IsNullOrEmpty(_Settings.Password)) _Options.Password = _Settings.Password;
            if (_Options.EndPoints.Count == 0) throw new ArgumentException("Redis endpoint '" + _Settings.Endpoint + "' names no server.", nameof(settings));

            // Name the servers only: the configuration string may carry credentials.
            _EndpointText = String.Join(",", _Options.EndPoints.Select(EndpointText));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            try
            {
                IDatabase db = await DatabaseAsync(token).ConfigureAwait(false);
                RedisValue value = await db.StringGetAsync(Key(key)).WaitAsync(token).ConfigureAwait(false);
                return value.IsNull ? null : (byte[]?)value;
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
                LogFailure("read failed: " + e.Message);
                return null;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetAsync(string key, byte[] value, TimeSpan timeToLive, CancellationToken token = default)
        {
            if (value == null || timeToLive <= TimeSpan.Zero) return false;
            try
            {
                IDatabase db = await DatabaseAsync(token).ConfigureAwait(false);
                TimeSpan ttl = timeToLive < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : timeToLive;
                bool written = await db.StringSetAsync(Key(key), value, ttl).WaitAsync(token).ConfigureAwait(false);
                if (!written) LogFailure("write was not applied");
                return written;
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
                LogFailure("write failed: " + e.Message);
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<int> DeleteByPrefixAsync(string prefix, CancellationToken token = default)
        {
            int deleted = 0;
            try
            {
                IDatabase db = await DatabaseAsync(token).ConfigureAwait(false);
                ConnectionMultiplexer multiplexer = _Multiplexer!;
                List<IServer> primaries = multiplexer.GetServers().Where(s => s.IsConnected && !s.IsReplica).ToList();
                if (primaries.Count == 0)
                    throw new ResponseCacheStoreException("Redis at " + _EndpointText + " has no connected primary", 0);

                // SCAN each primary (every shard of a cluster) for the prefix, and delete what it returns one key per
                // command, pipelined, so keys in different cluster slots never share a command.
                string pattern = GlobEscape(_Settings.KeyPrefix + (prefix ?? "")) + "*";
                foreach (IServer server in primaries)
                {
                    List<RedisKey> batch = new List<RedisKey>(500);
                    await foreach (RedisKey found in server.KeysAsync(_Settings.Database, pattern, 1000).WithCancellation(token).ConfigureAwait(false))
                    {
                        batch.Add(found);
                        if (batch.Count >= 500)
                        {
                            deleted += await DeleteBatchAsync(db, batch, token).ConfigureAwait(false);
                            batch.Clear();
                        }
                    }
                    if (batch.Count > 0) deleted += await DeleteBatchAsync(db, batch, token).ConfigureAwait(false);
                }

                return deleted;
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
                LogFailure("purge failed: " + e.Message);
                throw new ResponseCacheStoreException("Redis could not be reached: " + e.Message, deleted, e);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Multiplexer?.Dispose();
            _Multiplexer = null;
            _ConnectLock.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<IDatabase> DatabaseAsync(CancellationToken token)
        {
            ConnectionMultiplexer? multiplexer = _Multiplexer;
            if (multiplexer != null) return multiplexer.GetDatabase(_Settings.Database);

            await _ConnectLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Multiplexer == null)
                {
                    // AbortOnConnectFail is off: the multiplexer comes back even when the server is down, and keeps
                    // reconnecting; commands fail fast meanwhile.
                    _Multiplexer = await ConnectionMultiplexer.ConnectAsync(_Options).ConfigureAwait(false);
                    if (_Multiplexer.IsConnected) _Logging?.Info(_Header + "connected to " + _EndpointText);
                    else LogFailure("not connected yet; retrying in the background");
                }
                return _Multiplexer.GetDatabase(_Settings.Database);
            }
            finally
            {
                _ConnectLock.Release();
            }
        }

        private static async Task<int> DeleteBatchAsync(IDatabase db, List<RedisKey> keys, CancellationToken token)
        {
            Task<bool>[] deletes = keys.Select(k => db.KeyDeleteAsync(k)).ToArray();
            bool[] results = await Task.WhenAll(deletes).WaitAsync(token).ConfigureAwait(false);
            return results.Count(r => r);
        }

        private RedisKey Key(string key)
        {
            return _Settings.KeyPrefix + key;
        }

        private static bool IsStoreFailure(Exception e)
        {
            return e is RedisException || e is TimeoutException || e is OperationCanceledException || e is ObjectDisposedException;
        }

        /// <summary>
        /// Escape the characters the SCAN MATCH glob treats as special, so a prefix matches only itself.
        /// </summary>
        /// <param name="value">Literal text.</param>
        /// <returns>Glob that matches the text exactly.</returns>
        internal static string GlobEscape(string value)
        {
            StringBuilder sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                if (c == '*' || c == '?' || c == '[' || c == ']' || c == '\\') sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string EndpointText(EndPoint endpoint)
        {
            if (endpoint is DnsEndPoint dns) return dns.Host + ":" + dns.Port;
            return endpoint.ToString() ?? "";
        }

        private void LogFailure(string message)
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastFailureLogTicks);
            if (now - last < TimeSpan.TicksPerMinute) return;
            if (Interlocked.CompareExchange(ref _LastFailureLogTicks, now, last) != last) return;
            _Logging?.Warn(_Header + "Redis at " + _EndpointText + ": " + message + " (cache requests are served from the origin meanwhile)");
        }

        #endregion
    }
}
