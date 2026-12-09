namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The outcome group of a TCP connection (v7, F11.2): five groups over <see cref="TcpCloseReasonEnum"/>, used by TCP
    /// session history, its time series, and the dashboard charts.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TcpOutcomeEnum
    {
        /// <summary>
        /// Both sides ended their streams normally (<see cref="TcpCloseReasonEnum.ClientFin"/>,
        /// <see cref="TcpCloseReasonEnum.OriginFin"/>).
        /// </summary>
        [EnumMember(Value = "Clean")]
        Clean,
        /// <summary>
        /// No origin could be reached (<see cref="TcpCloseReasonEnum.ConnectRefused"/>,
        /// <see cref="TcpCloseReasonEnum.ConnectTimeout"/>, <see cref="TcpCloseReasonEnum.DnsError"/>,
        /// <see cref="TcpCloseReasonEnum.NoHealthyOrigin"/>).
        /// </summary>
        [EnumMember(Value = "DialFailure")]
        DialFailure,
        /// <summary>
        /// A relayed connection ended by a reset or a limit (<see cref="TcpCloseReasonEnum.ClientRst"/>,
        /// <see cref="TcpCloseReasonEnum.OriginRst"/>, <see cref="TcpCloseReasonEnum.IdleTimeout"/>,
        /// <see cref="TcpCloseReasonEnum.LifetimeExceeded"/>).
        /// </summary>
        [EnumMember(Value = "ResetOrTimeout")]
        ResetOrTimeout,
        /// <summary>
        /// Refused before an origin was chosen (<see cref="TcpCloseReasonEnum.RejectedLimit"/>,
        /// <see cref="TcpCloseReasonEnum.RejectedFilter"/>, <see cref="TcpCloseReasonEnum.NoEndpoint"/>,
        /// <see cref="TcpCloseReasonEnum.ProxyProtocolRejected"/>).
        /// </summary>
        [EnumMember(Value = "Rejected")]
        Rejected,
        /// <summary>
        /// Closed by a drain or a shutdown (<see cref="TcpCloseReasonEnum.Drained"/>,
        /// <see cref="TcpCloseReasonEnum.ShutDown"/>).
        /// </summary>
        [EnumMember(Value = "Drained")]
        Drained
    }
}
