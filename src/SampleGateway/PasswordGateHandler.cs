namespace SampleGateway
{
    using System;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// A TCP session handler that requires a password line before it relays: the client sends
    /// <c>AUTH &lt;tenant token&gt;</c>, gets <c>+OK</c>, and from then on talks to the origin through
    /// <see cref="TcpRelay.PumpAsync"/>. A wrong or suspended token gets <c>-ERR</c> and the connection ends without
    /// an origin ever being dialed. One instance per connection.
    /// </summary>
    public sealed class PasswordGateHandler : ITcpSessionHandler
    {
        #region Public-Members

        /// <summary>
        /// Longest password line accepted, in bytes, including the line ending. Longer lines are refused.
        /// </summary>
        public const int MaxLineBytes = 256;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the session: read the password line, then relay.
        /// </summary>
        /// <param name="ctx">The session.</param>
        /// <param name="token">Cancelled when the proxy closes the connection (idle, lifetime, drain deadline, shutdown).</param>
        /// <returns>A task that completes when the session is over.</returns>
        // guide:begin tcp-handler
        public async Task RunAsync(TcpSessionContext ctx, CancellationToken token)
        {
            await WriteAsync(ctx.ClientStream, "AUTH required\r\n", token).ConfigureAwait(false);

            string? line = await ReadLineAsync(ctx.ClientStream, token).ConfigureAwait(false);
            Tenant? tenant = line != null && line.StartsWith("AUTH ", StringComparison.Ordinal)
                ? TenantDirectory.FindByToken(line.Substring(5).Trim())
                : null;

            if (tenant == null || tenant.Suspended)
            {
                await WriteAsync(ctx.ClientStream, "-ERR invalid token\r\n", token).ConfigureAwait(false);
                return;   // close reason HandlerClosed; no origin was dialed
            }

            ctx.State = tenant;   // reaches Callbacks.TcpSessionCompleted with the session summary
            await WriteAsync(ctx.ClientStream, "+OK\r\n", token).ConfigureAwait(false);

            await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token).ConfigureAwait(false))
            {
                await TcpRelay.PumpAsync(ctx.ClientStream, origin.Stream, token).ConfigureAwait(false);
            }
        }
        // guide:end tcp-handler

        #endregion

        #region Private-Methods

        private static async Task WriteAsync(Stream stream, string text, CancellationToken token)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text), token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        // Reads one byte at a time so nothing after the line is consumed: those bytes belong to the relay.
        private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken token)
        {
            byte[] one = new byte[1];
            StringBuilder line = new StringBuilder();

            while (line.Length < MaxLineBytes)
            {
                int read = await stream.ReadAsync(one, 0, 1, token).ConfigureAwait(false);
                if (read == 0) return null;
                if (one[0] == (byte)'\n') return line.ToString().TrimEnd('\r');
                line.Append((char)one[0]);
            }

            return null;
        }

        #endregion
    }
}
