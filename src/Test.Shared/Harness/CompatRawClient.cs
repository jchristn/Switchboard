namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP/1.1 client on raw sockets for the Compat suite: it writes exactly the bytes a case gives it and parses the
    /// response exactly as received. Thread safe (stateless).
    /// </summary>
    public static class CompatRawClient
    {
        #region Public-Methods

        /// <summary>
        /// Build request bytes from a method, a target, header lines, and an optional body. The host header comes first,
        /// then the given lines in order, then <c>Connection: close</c> so the response ends with the connection.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="target">Path and query.</param>
        /// <param name="host">Value of the <c>Host</c> header.</param>
        /// <param name="headerLines">Header lines (<c>Name: value</c>), in order; may be empty.</param>
        /// <param name="body">Body bytes; null for none. A <c>Content-Length</c> line is not added: give one when it is wanted.</param>
        /// <returns>The request bytes.</returns>
        public static byte[] Build(string method, string target, string host, IEnumerable<string> headerLines, byte[]? body)
        {
            ArgumentNullException.ThrowIfNull(headerLines);
            StringBuilder sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(host).Append("\r\n");
            foreach (string line in headerLines) sb.Append(line).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            if (body == null || body.Length == 0) return head;
            byte[] all = new byte[head.Length + body.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(body, 0, all, head.Length, body.Length);
            return all;
        }

        /// <summary>
        /// Send request bytes to 127.0.0.1 and read one response.
        /// </summary>
        /// <param name="port">Port.</param>
        /// <param name="method">Method of the request (decides whether the response has a body).</param>
        /// <param name="request">Request bytes.</param>
        /// <param name="timeoutMs">Longest time for the whole exchange. Default 30000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response.</returns>
        public static async Task<CompatHttpMessage> SendAsync(int port, string method, byte[] request, int timeoutMs, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeoutMs);
            using TcpClient client = new TcpClient();
            client.NoDelay = true;
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(request, 0, request.Length, cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(cts.Token).ConfigureAwait(false);
            CompatByteReader reader = new CompatByteReader(stream);
            return await CompatWire.ReadResponseAsync(reader, method, cts.Token).ConfigureAwait(false);
        }

        #endregion
    }
}
