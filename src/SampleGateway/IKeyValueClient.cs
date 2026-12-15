namespace SampleGateway
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    // guide:begin host-store-client
    /// <summary>
    /// Stands for the key-value client a host application already runs (a cache cluster, a database, a cloud key-value
    /// service). <see cref="KeyValueSharedStateStore"/> maps Switchboard's shared state operations onto it.
    /// </summary>
    public interface IKeyValueClient
    {
        /// <summary>Read a value; null when absent or expired.</summary>
        Task<string?> GetAsync(string key, CancellationToken token);

        /// <summary>Write a value with a time-to-live, replacing any value and expiry.</summary>
        Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken token);

        /// <summary>Write a value with a time-to-live only when the key is absent; true when written.</summary>
        Task<bool> SetIfNotExistsAsync(string key, string value, TimeSpan ttl, CancellationToken token);

        /// <summary>Add to an integer value, creating it at 0 when absent; returns the new value.</summary>
        Task<long> IncrementAsync(string key, long amount, CancellationToken token);

        /// <summary>Set an expiry on a key that has none; true when set.</summary>
        Task<bool> ExpireIfNoExpiryAsync(string key, TimeSpan ttl, CancellationToken token);

        /// <summary>Set the expiry of a key that exists, replacing the one it has; true when set.</summary>
        Task<bool> ExpireAsync(string key, TimeSpan ttl, CancellationToken token);

        /// <summary>Delete a value; true when one was deleted.</summary>
        Task<bool> DeleteAsync(string key, CancellationToken token);

        /// <summary>Check the server answers; throws when it does not.</summary>
        Task PingAsync(CancellationToken token);

        /// <summary>True while the client holds a working connection.</summary>
        bool IsConnected { get; }
    }
    // guide:end host-store-client
}
