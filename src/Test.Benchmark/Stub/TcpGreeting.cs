namespace Test.Benchmark.Stub
{
    using System;

    /// <summary>
    /// The line a TCP stub sends first on every connection: <c>SBTCP {origin} {group} {proxy}</c>. It tells the harness
    /// which origin a relayed connection reached, and what PROXY protocol header the origin received.
    /// </summary>
    public class TcpGreeting
    {
        #region Public-Members

        /// <summary>
        /// Origin identifier. Never null.
        /// </summary>
        public string OriginId { get; set; } = "";

        /// <summary>
        /// Group identifier. Never null.
        /// </summary>
        public string GroupId { get; set; } = "";

        /// <summary>
        /// The PROXY protocol header the stub received (<see cref="TcpStubProtocol.DescribeProxyV2"/>), or
        /// <see cref="TcpStubProtocol.NoProxyHeader"/> for a stub that expects none. Never null.
        /// </summary>
        public string Proxy { get; set; } = TcpStubProtocol.NoProxyHeader;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Format the greeting line, newline included.
        /// </summary>
        /// <returns>Line. Never null.</returns>
        public string ToLine()
        {
            return TcpStubProtocol.GreetingTag + " " + OriginId + " " + GroupId + " " + Proxy + "\n";
        }

        /// <summary>
        /// Parse a greeting line (without its newline).
        /// </summary>
        /// <param name="line">Line. Null returns null.</param>
        /// <returns>The greeting, or null when the line is not a greeting.</returns>
        public static TcpGreeting? Parse(string? line)
        {
            if (line == null) return null;
            string[] parts = line.Split(' ');
            if (parts.Length != 4 || !String.Equals(parts[0], TcpStubProtocol.GreetingTag, StringComparison.Ordinal)) return null;
            return new TcpGreeting { OriginId = parts[1], GroupId = parts[2], Proxy = parts[3] };
        }

        #endregion
    }
}
