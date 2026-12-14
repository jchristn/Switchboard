namespace Switchboard.Server
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core;

    /// <summary>
    /// Options of the <c>proxy</c> command (7.4.0): where to listen, which origins to forward to, and whether to run the
    /// management API. Not thread safe.
    /// </summary>
    public class QuickProxyOptions
    {
        #region Public-Members

        /// <summary>
        /// Default management API port when <c>--management</c> names none: 9000.
        /// </summary>
        public const int DefaultManagementPort = 9000;

        /// <summary>
        /// Address the gateway listener binds. <c>*</c> (every interface) when <c>--from</c> gives only a port. Never null.
        /// </summary>
        public string ListenHostname
        {
            get => _ListenHostname;
            set => _ListenHostname = String.IsNullOrWhiteSpace(value) ? "*" : value.Trim();
        }

        /// <summary>
        /// Port the gateway listener binds, 1 to 65535. Default is 8000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside 1 to 65535.</exception>
        public int ListenPort
        {
            get => _ListenPort;
            set
            {
                if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(ListenPort), "ListenPort must be 1 to 65535.");
                _ListenPort = value;
            }
        }

        /// <summary>
        /// Origin base URLs (<c>http</c> or <c>https</c>, host, optional port, no path), in the order given. Never null.
        /// </summary>
        public List<Uri> Origins
        {
            get => _Origins;
            set => _Origins = value ?? new List<Uri>();
        }

        /// <summary>
        /// True to run the management API (and so the dashboard backend) on <see cref="ManagementPort"/>. Default is false.
        /// </summary>
        public bool ManagementEnabled { get; set; } = false;

        /// <summary>
        /// Management API port, 1 to 65535. Default is <see cref="DefaultManagementPort"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside 1 to 65535.</exception>
        public int ManagementPort
        {
            get => _ManagementPort;
            set
            {
                if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(ManagementPort), "ManagementPort must be 1 to 65535.");
                _ManagementPort = value;
            }
        }

        /// <summary>
        /// Load balancing mode across the origins. Default is <see cref="LoadBalancingMode.RoundRobin"/>.
        /// </summary>
        public LoadBalancingMode LoadBalancing { get; set; } = LoadBalancingMode.RoundRobin;

        #endregion

        #region Private-Members

        private string _ListenHostname = "*";
        private int _ListenPort = 8000;
        private List<Uri> _Origins = new List<Uri>();
        private int _ManagementPort = DefaultManagementPort;

        #endregion
    }
}
