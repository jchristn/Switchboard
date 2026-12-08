#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Linq;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using StackExchange.Redis;
    using SyslogLogging;

    /// <summary>
    /// A lazily opened connection to a Redis server, or to any server that speaks the Redis protocol (for example
    /// PepperX's RESP port). Shared by <see cref="RedisResponseCacheStore"/> and the shared state store. The connection
    /// is opened by the first command and reconnects in the background; while the server cannot be reached, commands
    /// fail at once (<see cref="BacklogPolicy.FailFast"/>) instead of queueing. Failures are logged at most once a
    /// minute, and the log names the servers only, never the password. Thread-safe.
    /// </summary>
    public sealed class RedisConnection : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The servers, as <c>host:port</c> separated by commas, without options or credentials. Never null.
        /// </summary>
        public string EndpointText
        {
            get => _EndpointText;
        }

        /// <summary>
        /// Database number commands run against.
        /// </summary>
        public int Database
        {
            get => _Database;
        }

        /// <summary>
        /// True when the connection is open and at least one server is connected. False before the first command,
        /// while reconnecting, and after disposal.
        /// </summary>
        public bool IsConnected
        {
            get
            {
                ConnectionMultiplexer? multiplexer = _Multiplexer;
                return multiplexer != null && multiplexer.IsConnected;
            }
        }

        /// <summary>
        /// The open multiplexer, or null before the first command and after disposal.
        /// </summary>
        public ConnectionMultiplexer? Multiplexer
        {
            get => _Multiplexer;
        }

        #endregion

        #region Private-Members

        private readonly string _ServerName;
        private readonly string _Header;
        private readonly string _FailureSuffix;
        private readonly LoggingModule? _Logging;
        private readonly ConfigurationOptions _Options;
        private readonly string _EndpointText;
        private readonly int _Database;
        private readonly SemaphoreSlim _ConnectLock = new SemaphoreSlim(1, 1);
        private volatile ConnectionMultiplexer? _Multiplexer;
        private long _LastFailureLogTicks;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a connection to a Redis server. Does not connect; the first call to
        /// <see cref="DatabaseAsync(CancellationToken)"/> does.
        /// </summary>
        /// <param name="endpoint">Server address as <c>host:port</c>, optionally followed by StackExchange.Redis options separated by commas. Cannot be null or empty.</param>
        /// <param name="password">Password (<c>AUTH</c>); null or empty for none.</param>
        /// <param name="database">Database number, 0 or more.</param>
        /// <param name="timeoutMs">Timeout, in milliseconds, for connecting and for each command; at least 1.</param>
        /// <param name="logHeader">Prefix for log lines, for example <c>[RedisResponseCacheStore] </c>. Null for none.</param>
        /// <param name="failureSuffix">Text appended to each failure log line, saying what happens meanwhile. Null for none.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when endpoint is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the endpoint cannot be parsed or names no server.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when database is negative or timeoutMs is less than 1.</exception>
        public RedisConnection(string endpoint, string? password, int database, int timeoutMs, string? logHeader, string? failureSuffix, LoggingModule? logging)
            : this(endpoint, password, database, timeoutMs, "Redis", logHeader, failureSuffix, logging)
        {
        }

        /// <summary>
        /// Instantiate. Does not connect; the first call to <see cref="DatabaseAsync(CancellationToken)"/> does.
        /// </summary>
        /// <param name="endpoint">Server address as <c>host:port</c>, optionally followed by StackExchange.Redis options separated by commas. Cannot be null or empty.</param>
        /// <param name="password">Password (<c>AUTH</c>); null or empty for none.</param>
        /// <param name="database">Database number, 0 or more.</param>
        /// <param name="timeoutMs">Timeout, in milliseconds, for connecting and for each command; at least 1.</param>
        /// <param name="serverName">What the server is, for log lines, for example <c>Redis</c> or <c>PepperX</c>. Null or empty means <c>Redis</c>.</param>
        /// <param name="logHeader">Prefix for log lines, for example <c>[RedisResponseCacheStore] </c>. Null for none.</param>
        /// <param name="failureSuffix">Text appended to each failure log line, saying what happens meanwhile. Null for none.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when endpoint is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the endpoint cannot be parsed or names no server.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when database is negative or timeoutMs is less than 1.</exception>
        public RedisConnection(string endpoint, string? password, int database, int timeoutMs, string? serverName, string? logHeader, string? failureSuffix, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            if (database < 0) throw new ArgumentOutOfRangeException(nameof(database));
            if (timeoutMs < 1) throw new ArgumentOutOfRangeException(nameof(timeoutMs));

            _ServerName = String.IsNullOrEmpty(serverName) ? "Redis" : serverName;
            _Header = logHeader ?? "";
            _FailureSuffix = failureSuffix ?? "";
            _Logging = logging;
            _Database = database;

            _Options = ConfigurationOptions.Parse(endpoint);
            _Options.AbortOnConnectFail = false;
            _Options.ConnectTimeout = timeoutMs;
            _Options.SyncTimeout = timeoutMs;
            _Options.AsyncTimeout = timeoutMs;
            _Options.DefaultDatabase = database;
            // A caller on the request path must not be held up: while disconnected, fail commands at once instead of
            // queueing them until the timeout.
            _Options.BacklogPolicy = BacklogPolicy.FailFast;
            // Exception messages are logged; keep key names (which can carry session or client identifiers) out of them.
            _Options.IncludeDetailInExceptions = false;
            if (String.IsNullOrEmpty(_Options.ClientName)) _Options.ClientName = "switchboard";
            if (!String.IsNullOrEmpty(password)) _Options.Password = password;
            if (_Options.EndPoints.Count == 0) throw new ArgumentException("Redis endpoint '" + endpoint + "' names no server.", nameof(endpoint));

            // Name the servers only: the configuration string may carry credentials.
            _EndpointText = String.Join(",", _Options.EndPoints.Select(EndpointToText));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The database to run commands against, connecting first when no connection is open. A server that is down
        /// does not make this throw: the connection keeps retrying in the background and commands fail meanwhile.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The database; never null.</returns>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled while waiting for another connect.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        /// <exception cref="RedisException">Thrown when the connection cannot be created.</exception>
        public async Task<IDatabase> DatabaseAsync(CancellationToken token)
        {
            ConnectionMultiplexer? multiplexer = _Multiplexer;
            if (multiplexer != null) return multiplexer.GetDatabase(_Database);
            if (Volatile.Read(ref _Disposed) != 0) throw new ObjectDisposedException(nameof(RedisConnection));

            await _ConnectLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Multiplexer == null)
                {
                    // AbortOnConnectFail is off: the multiplexer comes back even when the server is down, and keeps
                    // reconnecting; commands fail fast meanwhile.
                    _Multiplexer = await ConnectionMultiplexer.ConnectAsync(_Options).ConfigureAwait(false);
                    if (_Multiplexer.IsConnected) _Logging?.Info(_Header + "connected to " + _ServerName + " at " + _EndpointText);
                    else LogFailure("not connected yet; retrying in the background");
                }
                return _Multiplexer.GetDatabase(_Database);
            }
            finally
            {
                _ConnectLock.Release();
            }
        }

        /// <summary>
        /// Log a failure as a warning, at most once a minute. The message must not contain keys or values.
        /// </summary>
        /// <param name="message">What failed. Null is treated as empty.</param>
        public void LogFailure(string? message)
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastFailureLogTicks);
            if (now - last < TimeSpan.TicksPerMinute) return;
            if (Interlocked.CompareExchange(ref _LastFailureLogTicks, now, last) != last) return;
            _Logging?.Warn(_Header + _ServerName + " at " + _EndpointText + ": " + (message ?? "") + _FailureSuffix);
        }

        /// <summary>
        /// Whether an exception means the server could not complete a command (connection, timeout, cancellation,
        /// or disposal), as opposed to a programming error.
        /// </summary>
        /// <param name="e">Exception. Null returns false.</param>
        /// <returns>True for a store failure.</returns>
        public static bool IsStoreFailure(Exception? e)
        {
            return e is RedisException || e is TimeoutException || e is OperationCanceledException || e is ObjectDisposedException;
        }

        /// <summary>
        /// Close the connection. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Multiplexer?.Dispose();
            _Multiplexer = null;
            _ConnectLock.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string EndpointToText(EndPoint endpoint)
        {
            if (endpoint is DnsEndPoint dns) return dns.Host + ":" + dns.Port;
            return endpoint.ToString() ?? "";
        }

        #endregion
    }
}
