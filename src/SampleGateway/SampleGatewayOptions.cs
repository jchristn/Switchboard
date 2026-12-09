namespace SampleGateway
{
    using System;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// Ports and output for <see cref="SampleGatewayHost"/>. Not thread safe; set before starting.
    /// </summary>
    public sealed class SampleGatewayOptions
    {
        #region Public-Members

        /// <summary>
        /// Default first port: the gateway's HTTP listener. The other three follow it.
        /// </summary>
        public const int DefaultBasePort = 8100;

        /// <summary>
        /// Gateway HTTP listener port on 127.0.0.1. Default 8100. 1 to 65535.
        /// </summary>
        public int GatewayHttpPort
        {
            get => _GatewayHttpPort;
            set => _GatewayHttpPort = CheckPort(value);
        }

        /// <summary>
        /// Gateway TCP listener port on 127.0.0.1. Default 8101. 1 to 65535.
        /// </summary>
        public int GatewayTcpPort
        {
            get => _GatewayTcpPort;
            set => _GatewayTcpPort = CheckPort(value);
        }

        /// <summary>
        /// Port of the built-in HTTP origin (<see cref="DemoHttpOrigin"/>). Default 8102. 1 to 65535.
        /// </summary>
        public int OriginHttpPort
        {
            get => _OriginHttpPort;
            set => _OriginHttpPort = CheckPort(value);
        }

        /// <summary>
        /// Port of the built-in TCP echo origin (<see cref="DemoTcpEchoOrigin"/>). Default 8103. 1 to 65535.
        /// </summary>
        public int OriginTcpPort
        {
            get => _OriginTcpPort;
            set => _OriginTcpPort = CheckPort(value);
        }

        /// <summary>
        /// True to let Switchboard log warnings and errors to the console. Default true.
        /// </summary>
        public bool ConsoleLogging { get; set; } = true;

        /// <summary>
        /// Receives the host's own messages (configuration warnings); null writes nothing. Default null.
        /// </summary>
        public Action<string>? Output { get; set; } = null;

        /// <summary>
        /// A shared state store from the hosting application (7.2.0), for running the sample as several replicas that
        /// share learned affinity and shared rate limits (for example a <see cref="KeyValueSharedStateStore"/>). Null (the
        /// default) uses the store named by the settings (Memory). Never disposed by the sample.
        /// </summary>
        public ISharedStateStore? SharedStateStore { get; set; } = null;

        #endregion

        #region Private-Members

        private int _GatewayHttpPort = DefaultBasePort;
        private int _GatewayTcpPort = DefaultBasePort + 1;
        private int _OriginHttpPort = DefaultBasePort + 2;
        private int _OriginTcpPort = DefaultBasePort + 3;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the default ports.
        /// </summary>
        public SampleGatewayOptions()
        {
        }

        /// <summary>
        /// Four consecutive ports starting at <paramref name="basePort"/>: gateway HTTP, gateway TCP, origin HTTP, origin TCP.
        /// </summary>
        /// <param name="basePort">First port, 1 to 65532.</param>
        /// <returns>The options.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="basePort"/> is out of range.</exception>
        public static SampleGatewayOptions FromBasePort(int basePort)
        {
            if (basePort < 1 || basePort > 65532) throw new ArgumentOutOfRangeException(nameof(basePort), "The base port must be between 1 and 65532.");
            return new SampleGatewayOptions
            {
                GatewayHttpPort = basePort,
                GatewayTcpPort = basePort + 1,
                OriginHttpPort = basePort + 2,
                OriginTcpPort = basePort + 3
            };
        }

        #endregion

        #region Private-Methods

        private static int CheckPort(int value)
        {
            if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(value), "A port must be between 1 and 65535.");
            return value;
        }

        #endregion
    }
}
