namespace SampleGateway
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.SharedState;

    // guide:begin host-store
    /// <summary>
    /// Switchboard's shared state (shared rate limits, learned affinity) kept in the host's own key-value store. Pass it
    /// as <c>SwitchboardHostOptions.SharedStateStore</c>: every replica that uses the same store routes a learned
    /// session to the origin that holds it.
    /// </summary>
    public sealed class KeyValueSharedStateStore : ISharedStateStore
    {
        private const string Prefix = "gateway-prod:";   // the daemon adds no prefix to a host store
        private readonly IKeyValueClient _Client;

        /// <summary>Instantiate over the host's client.</summary>
        public KeyValueSharedStateStore(IKeyValueClient client) => _Client = client ?? throw new ArgumentNullException(nameof(client));

        /// <inheritdoc />
        public string Name => "kv";

        /// <inheritdoc />
        public bool IsShared => true;

        /// <inheritdoc />
        public bool IsAvailable => _Client.IsConnected;

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            try { await _Client.PingAsync(token).ConfigureAwait(false); return true; }
            catch (Exception) when (!token.IsCancellationRequested) { return false; }
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken token = default)
            => _Client.GetAsync(Prefix + key, token);

        /// <inheritdoc />
        public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
            => _Client.SetAsync(Prefix + key, value, timeToLive, token);

        /// <inheritdoc />
        public Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
            => _Client.ExpireAsync(Prefix + key, timeToLive, token);

        /// <inheritdoc />
        public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
            => _Client.SetIfNotExistsAsync(Prefix + key, value, timeToLive, token);

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            long value = await _Client.IncrementAsync(Prefix + key, amount, token).ConfigureAwait(false);
            // The expiry is set once, when the counter is created, and never extended. If the client offers an atomic
            // increment with expiry (a script or a transaction), use that instead of two calls.
            await _Client.ExpireIfNoExpiryAsync(Prefix + key, timeToLive, token).ConfigureAwait(false);
            return value;
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string key, CancellationToken token = default)
            => _Client.DeleteAsync(Prefix + key, token);

        /// <summary>Never called by the daemon; the host disposes its client when it shuts down.</summary>
        public void Dispose()
        {
        }
    }
    // guide:end host-store
}
