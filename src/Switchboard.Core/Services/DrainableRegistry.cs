#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The things the daemon drains at shutdown besides its own HTTP listeners (<see cref="IDrainable"/>), for example
    /// TCP listener hosts (<see cref="IListenerHost"/>, which the listener API also reads). Exposed as
    /// <c>SwitchboardDaemon.Drainables</c>. Registering the same object twice has no effect.
    /// </summary>
    /// <remarks>Thread safe.</remarks>
    public sealed class DrainableRegistry
    {
        #region Public-Members

        /// <summary>
        /// A snapshot of the registered drainables, in registration order. Never null.
        /// </summary>
        public IReadOnlyList<IDrainable> All
        {
            get
            {
                lock (_Lock) return _Items.ToList();
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly List<IDrainable> _Items = new List<IDrainable>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty registry.
        /// </summary>
        public DrainableRegistry()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register a drainable.
        /// </summary>
        /// <param name="drainable">Drainable. Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="drainable"/> is null.</exception>
        public void Register(IDrainable drainable)
        {
            ArgumentNullException.ThrowIfNull(drainable);
            lock (_Lock)
            {
                if (!_Items.Contains(drainable)) _Items.Add(drainable);
            }
        }

        /// <summary>
        /// Remove a drainable, for example when its host is disposed before shutdown.
        /// </summary>
        /// <param name="drainable">Drainable; null is ignored.</param>
        /// <returns>True when it was registered.</returns>
        public bool Unregister(IDrainable? drainable)
        {
            if (drainable == null) return false;
            lock (_Lock) return _Items.Remove(drainable);
        }

        /// <summary>
        /// The registered listener host for a listener identifier.
        /// </summary>
        /// <param name="listenerId">Listener identifier; null returns null.</param>
        /// <returns>The first registered <see cref="IListenerHost"/> with that identifier (case-insensitive), or null.</returns>
        public IListenerHost? FindListenerHost(string? listenerId)
        {
            if (String.IsNullOrEmpty(listenerId)) return null;
            lock (_Lock)
            {
                return _Items.OfType<IListenerHost>()
                    .FirstOrDefault(h => String.Equals(h.ListenerId, listenerId, StringComparison.OrdinalIgnoreCase));
            }
        }

        #endregion
    }
}
