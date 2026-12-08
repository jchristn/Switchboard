namespace Test.Benchmark.Load
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// One HTTP/1.1 GET written and read by hand on a raw connection, so connection setup is measured without a client
    /// connection pool in the way. The response must be 200 from the expected group. Thread safe.
    /// </summary>
    public class HttpGetExchange : IConnectionExchange
    {
        #region Private-Members

        private readonly string _HostHeader;
        private readonly string _PathAndQuery;
        private readonly string _ExpectedGroup;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create the exchange.
        /// </summary>
        /// <param name="port">Port the connection goes to (for the Host header).</param>
        /// <param name="pathAndQuery">Request target.</param>
        /// <param name="expectedGroup">Group that must answer.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public HttpGetExchange(int port, string pathAndQuery, string expectedGroup)
        {
            _HostHeader = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            _PathAndQuery = pathAndQuery ?? throw new ArgumentNullException(nameof(pathAndQuery));
            _ExpectedGroup = expectedGroup ?? throw new ArgumentNullException(nameof(expectedGroup));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<string?> ExchangeAsync(Stream stream, bool keepOpen, CancellationToken token)
        {
            string request = "GET " + _PathAndQuery + " HTTP/1.1\r\nHost: " + _HostHeader + "\r\nConnection: " + (keepOpen ? "keep-alive" : "close") + "\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);

            byte[] buffer = new byte[8192];
            using MemoryStream received = new MemoryStream();
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0) return "closed-before-headers";
                received.Write(buffer, 0, read);
                headerEnd = IndexOf(received.GetBuffer(), (int)received.Length, "\r\n\r\n");
                if (received.Length > 65536) return "headers-too-large";
            }

            string head = Encoding.ASCII.GetString(received.GetBuffer(), 0, headerEnd);
            string[] lines = head.Split("\r\n");
            if (!lines[0].StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) return "status-" + (lines[0].Length >= 12 ? lines[0].Substring(9, 3) : "unknown");

            long contentLength = -1;
            bool chunked = false;
            string? group = null;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string name = lines[i].Substring(0, colon).Trim();
                string value = lines[i].Substring(colon + 1).Trim();
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && value.Contains("chunked", StringComparison.OrdinalIgnoreCase)) chunked = true;
                else if (name.Equals(StubProtocol.StubGroupHeader, StringComparison.OrdinalIgnoreCase)) group = value;
            }
            if (!String.Equals(group, _ExpectedGroup, StringComparison.Ordinal)) return "misroute";

            long bodyHave = received.Length - (headerEnd + 4);
            if (contentLength >= 0)
            {
                while (bodyHave < contentLength)
                {
                    int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read == 0) return "short-body";
                    bodyHave += read;
                }
                return null;
            }

            if (chunked)
            {
                // Read until the terminating zero-length chunk.
                while (IndexOf(received.GetBuffer(), (int)received.Length, "\r\n0\r\n\r\n") < 0 && IndexOf(received.GetBuffer(), (int)received.Length, "\r\n\r\n0\r\n\r\n") < 0)
                {
                    int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read == 0) return "short-body";
                    received.Write(buffer, 0, read);
                }
                return null;
            }

            if (keepOpen) return "no-length";
            while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) > 0)
            {
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static int IndexOf(byte[] data, int length, string marker)
        {
            for (int i = 0; i + marker.Length <= length; i++)
            {
                bool match = true;
                for (int j = 0; j < marker.Length; j++)
                {
                    if (data[i + j] != (byte)marker[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        #endregion
    }
}
