#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// A listener's bind address and port, used by <see cref="ListenerValidator"/> to find conflicts.
    /// </summary>
    /// <remarks>Immutable; thread safe.</remarks>
    internal sealed class ListenerBinding
    {
        /// <summary>
        /// Listener identifier, or its settings path when it has none.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Settings path, for example <c>Listeners.Http[0]</c>.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Bind address as configured.
        /// </summary>
        public string Address { get; }

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="path">Settings path.</param>
        /// <param name="address">Bind address; null is treated as a wildcard.</param>
        /// <param name="port">Port.</param>
        public ListenerBinding(string id, string path, string? address, int port)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Path = path ?? throw new ArgumentNullException(nameof(path));
            Address = String.IsNullOrWhiteSpace(address) ? "*" : address;
            Port = port;
        }
    }
}
