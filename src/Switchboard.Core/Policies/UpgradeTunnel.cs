#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Relays an HTTP/1.1 connection upgrade (WebSocket) between a client stream and an origin. The upgrade
    /// request head is forwarded, the origin's response head is relayed, and on <c>101 Switching Protocols</c>
    /// bytes are pumped in both directions until either side closes. Because frames are relayed opaquely,
    /// subprotocols, extensions (for example permessage-deflate), close codes, ping/pong, and binary frames
    /// all pass through unchanged. An intercepted connection (<see cref="TunnelOptions"/> with a message relay, since
    /// 7.1.0) is handed to that relay after the 101 instead. Stateless and thread-safe.
    /// </summary>
    public static class UpgradeTunnel
    {
        #region Public-Methods

        /// <summary>
        /// Determine whether a request is a WebSocket upgrade: GET with <c>Upgrade: websocket</c> and a
        /// <c>Connection</c> header containing the <c>upgrade</c> token.
        /// </summary>
        /// <param name="method">Request method.</param>
        /// <param name="headers">Request headers; may be null.</param>
        /// <returns>True for a WebSocket upgrade.</returns>
        public static bool IsWebSocketUpgrade(string? method, NameValueCollection? headers)
        {
            if (!String.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) || headers == null) return false;
            string? upgrade = headers.Get("upgrade");
            string? connection = headers.Get("connection");
            if (String.IsNullOrEmpty(upgrade) || String.IsNullOrEmpty(connection)) return false;
            bool ws = upgrade.Split(',').Any(t => t.Trim().Equals("websocket", StringComparison.OrdinalIgnoreCase));
            bool up = connection.Split(',').Any(t => t.Trim().Equals("upgrade", StringComparison.OrdinalIgnoreCase));
            return ws && up;
        }

        /// <summary>
        /// Build an HTTP/1.1 request head.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="pathAndQuery">Path and query.</param>
        /// <param name="headers">Headers, including Host, Upgrade, Connection, and Sec-WebSocket-*.</param>
        /// <returns>Request head ending with an empty line.</returns>
        /// <exception cref="ArgumentNullException">Thrown when headers is null.</exception>
        public static string BuildRequestHead(string method, string pathAndQuery, NameValueCollection headers)
        {
            ArgumentNullException.ThrowIfNull(headers);
            StringBuilder sb = new StringBuilder();
            sb.Append(String.IsNullOrEmpty(method) ? "GET" : method.ToUpperInvariant()).Append(' ');
            sb.Append(String.IsNullOrEmpty(pathAndQuery) ? "/" : pathAndQuery).Append(" HTTP/1.1\r\n");
            foreach (string? key in headers.AllKeys)
            {
                if (String.IsNullOrEmpty(key)) continue;
                string[]? values = headers.GetValues(key);
                if (values == null) continue;
                foreach (string value in values)
                    sb.Append(key).Append(": ").Append(Sanitize(value)).Append("\r\n");
            }
            sb.Append("\r\n");
            return sb.ToString();
        }

        /// <summary>
        /// Run the tunnel.
        /// </summary>
        /// <param name="client">Client connection stream (readable and writable).</param>
        /// <param name="options">Options.</param>
        /// <param name="token">Cancellation token; cancelling closes the tunnel.</param>
        /// <returns>Result; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when client or options is null.</exception>
        public static async Task<TunnelResult> RunAsync(Stream client, TunnelOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(options);

            TunnelResult result = new TunnelResult();
            TcpClient tcp = new TcpClient { NoDelay = true };
            Stream? originStream = null;

            try
            {
                // Connect.
                using (CancellationTokenSource connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (options.ConnectTimeoutMs > 0) connectCts.CancelAfter(options.ConnectTimeoutMs);
                    try
                    {
                        if (options.ConnectAddress != null) await tcp.ConnectAsync(options.ConnectAddress, options.Port, connectCts.Token).ConfigureAwait(false);
                        else await tcp.ConnectAsync(options.Hostname, options.Port, connectCts.Token).ConfigureAwait(false);
                        originStream = tcp.GetStream();
                        if (options.Ssl)
                        {
                            SslStream ssl = new SslStream(originStream, false);
                            SslClientAuthenticationOptions sslOptions = new SslClientAuthenticationOptions();
                            OriginTls.Apply(sslOptions, options.Tls, options.Hostname);
                            await ssl.AuthenticateAsClientAsync(sslOptions, connectCts.Token).ConfigureAwait(false);
                            originStream = ssl;
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        result.FailedPhase = "connect";
                        result.TimedOut = true;
                        result.Error = "Timed out connecting to origin.";
                        return result;
                    }
                    catch (Exception e) when (e is SocketException || e is IOException || e is System.Security.Authentication.AuthenticationException || e is OriginTlsException)
                    {
                        result.FailedPhase = "connect";
                        result.Error = e.Message;
                        return result;
                    }
                }

                // Handshake: send the request head and read the response head.
                byte[] head = Encoding.ASCII.GetBytes(options.RequestHead);
                byte[] buffer = new byte[16384];
                int headLength = -1;
                int filled = 0;
                MemoryStream headBuffer = new MemoryStream();

                using (CancellationTokenSource handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (options.HandshakeTimeoutMs > 0) handshakeCts.CancelAfter(options.HandshakeTimeoutMs);
                    try
                    {
                        await originStream.WriteAsync(head, 0, head.Length, handshakeCts.Token).ConfigureAwait(false);
                        await originStream.FlushAsync(handshakeCts.Token).ConfigureAwait(false);

                        while (headLength < 0)
                        {
                            int read = await originStream.ReadAsync(buffer, 0, buffer.Length, handshakeCts.Token).ConfigureAwait(false);
                            if (read <= 0) break;
                            headBuffer.Write(buffer, 0, read);
                            filled += read;
                            headLength = FindHeadEnd(headBuffer.GetBuffer(), (int)headBuffer.Length);
                            if (headLength < 0 && headBuffer.Length > options.MaxResponseHeadBytes) break;
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        result.FailedPhase = "handshake";
                        result.TimedOut = true;
                        result.Error = "Timed out waiting for the origin's upgrade response.";
                        return result;
                    }
                    catch (IOException e)
                    {
                        result.FailedPhase = "handshake";
                        result.Error = e.Message;
                        return result;
                    }
                }

                if (headLength < 0)
                {
                    result.FailedPhase = "handshake";
                    result.Error = "Origin closed the connection or sent an invalid response head.";
                    return result;
                }

                byte[] all = headBuffer.ToArray();
                string responseHead = Encoding.ASCII.GetString(all, 0, headLength);
                int status = ParseStatus(responseHead);
                if (status < 100)
                {
                    result.FailedPhase = "handshake";
                    result.Error = "Origin sent an invalid status line.";
                    return result;
                }

                result.StatusCode = status;
                byte[] relayedHead = Encoding.ASCII.GetBytes(AppendHeaders(responseHead, options.AdditionalResponseHeaders));
                byte[] leftover = all.Skip(headLength).ToArray();

                // An intercepted connection hands the bytes after the head to the message relay, which parses them as
                // the origin's first frames, instead of writing them to the client.
                Func<Stream, Stream, byte[], string, TunnelResult, CancellationToken, Task>? messageRelay = status == 101 ? options.MessageRelay : null;

                result.ResponseStarted = true;
                await client.WriteAsync(relayedHead, 0, relayedHead.Length, token).ConfigureAwait(false);
                if (leftover.Length > 0 && messageRelay == null) await client.WriteAsync(leftover, 0, leftover.Length, token).ConfigureAwait(false);
                await client.FlushAsync(token).ConfigureAwait(false);
                result.BytesFromOrigin = relayedHead.Length + (messageRelay == null ? leftover.Length : 0);
                Action<bool, long>? onBytes = options.OnBytesRelayed;
                onBytes?.Invoke(false, result.BytesFromOrigin);
                options.OnResponseStarted?.Invoke(status);

                if (status != 101)
                {
                    // Relay a non-upgrade response body, then end the exchange. The body is framed by
                    // Transfer-Encoding: chunked, Content-Length, or (neither) the origin closing the connection;
                    // 1xx, 204, and 304 responses have no body.
                    long body = await RelayBodyAsync(originStream, client, responseHead, status, leftover, buffer, options.HandshakeTimeoutMs, token).ConfigureAwait(false);
                    result.BytesFromOrigin += body;
                    if (body > 0) onBytes?.Invoke(false, body);
                    await client.FlushAsync(token).ConfigureAwait(false);
                    return result;
                }

                result.Upgraded = true;

                if (messageRelay != null)
                {
                    try
                    {
                        await messageRelay(client, originStream, leftover, responseHead, result, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { tcp.Client.Shutdown(SocketShutdown.Both); } catch (SocketException) { } catch (ObjectDisposedException) { }
                    }
                    return result;
                }

                // Pump both directions until either side closes, the idle timer fires, or the caller cancels.
                using (CancellationTokenSource pumpCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    long lastActivity = Environment.TickCount64;
                    long fromClient = 0;
                    long fromOrigin = 0;

                    // Byte counts are reported per relayed chunk (one callback per read, at most 16 KiB), so
                    // throughput is visible while a long-lived tunnel runs.
                    Task c2o = PumpAsync(client, originStream, pumpCts.Token, n => { Interlocked.Add(ref fromClient, n); Interlocked.Exchange(ref lastActivity, Environment.TickCount64); onBytes?.Invoke(true, n); });
                    Task o2c = PumpAsync(originStream, client, pumpCts.Token, n => { Interlocked.Add(ref fromOrigin, n); Interlocked.Exchange(ref lastActivity, Environment.TickCount64); onBytes?.Invoke(false, n); });
                    Task idle = options.IdleTimeoutMs > 0
                        ? IdleWatchAsync(() => Interlocked.Read(ref lastActivity), options.IdleTimeoutMs, pumpCts.Token)
                        : Task.Delay(Timeout.Infinite, pumpCts.Token);

                    Task first = await Task.WhenAny(c2o, o2c, idle).ConfigureAwait(false);
                    if (first == idle && !idle.IsCanceled) result.IdleClosed = true;

                    pumpCts.Cancel();
                    try { tcp.Client.Shutdown(SocketShutdown.Both); } catch (SocketException) { } catch (ObjectDisposedException) { }
                    originStream.Dispose();

                    try { await Task.WhenAll(c2o, o2c).ConfigureAwait(false); } catch (Exception) { }
                    try { await idle.ConfigureAwait(false); } catch (Exception) { }

                    result.BytesFromClient = Interlocked.Read(ref fromClient);
                    result.BytesFromOrigin += Interlocked.Read(ref fromOrigin);
                }

                return result;
            }
            catch (OperationCanceledException)
            {
                result.Error ??= "Tunnel cancelled.";
                return result;
            }
            catch (IOException e)
            {
                result.Error ??= e.Message;
                return result;
            }
            finally
            {
                originStream?.Dispose();
                tcp.Dispose();
            }
        }

        /// <summary>
        /// Parse the status code from a response head.
        /// </summary>
        /// <param name="head">Response head.</param>
        /// <returns>Status code, or zero when invalid.</returns>
        public static int ParseStatus(string? head)
        {
            if (String.IsNullOrEmpty(head)) return 0;
            int eol = head.IndexOf("\r\n", StringComparison.Ordinal);
            string line = eol >= 0 ? head.Substring(0, eol) : head;
            string[] parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.Ordinal)) return 0;
            return Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int code) ? code : 0;
        }

        #endregion

        #region Private-Methods

        private static string Sanitize(string? value)
        {
            return (value ?? "").Replace("\r", "").Replace("\n", "");
        }

        private static int FindHeadEnd(byte[] data, int length)
        {
            for (int i = 3; i < length; i++)
            {
                if (data[i - 3] == '\r' && data[i - 2] == '\n' && data[i - 1] == '\r' && data[i] == '\n') return i + 1;
            }
            return -1;
        }

        private static long ParseContentLength(string head)
        {
            string? value = GetHeader(head, "content-length");
            if (value != null && Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long len)) return len;
            return -1;
        }

        /// <summary>
        /// The value of the first header with this name in a head, or null.
        /// </summary>
        internal static string? GetHeader(string head, string name)
        {
            foreach (string line in head.Split("\r\n"))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                if (line.Substring(0, colon).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return line.Substring(colon + 1).Trim();
            }
            return null;
        }

        private static async Task<long> RelayBodyAsync(Stream origin, Stream client, string responseHead, int status, byte[] leftover, byte[] buffer, int readTimeoutMs, CancellationToken token)
        {
            if (status < 200 || status == 204 || status == 304) return 0;

            string? transferEncoding = GetHeader(responseHead, "transfer-encoding");
            bool chunked = transferEncoding != null
                && transferEncoding.Split(',').Any(t => t.Trim().Equals("chunked", StringComparison.OrdinalIgnoreCase));
            long contentLength = chunked ? -1 : ParseContentLength(responseHead);

            ChunkedScanner? scanner = null;
            long remaining = Int64.MaxValue;
            if (chunked)
            {
                scanner = new ChunkedScanner();
                scanner.Feed(leftover, 0, leftover.Length);
                if (scanner.Done) return 0;
            }
            else if (contentLength >= 0)
            {
                remaining = contentLength - leftover.Length;
                if (remaining <= 0) return 0;
            }

            long relayed = 0;
            while (true)
            {
                int max = remaining == Int64.MaxValue ? buffer.Length : (int)Math.Min(buffer.Length, remaining);
                int read;
                using (CancellationTokenSource readCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (readTimeoutMs > 0) readCts.CancelAfter(readTimeoutMs);
                    try
                    {
                        read = await origin.ReadAsync(buffer, 0, max, readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // The origin stalled mid-body; end the exchange with what was relayed.
                        return relayed;
                    }
                }

                if (read <= 0) return relayed;
                await client.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                relayed += read;

                if (scanner != null)
                {
                    scanner.Feed(buffer, 0, read);
                    if (scanner.Done) return relayed;
                }
                else if (remaining != Int64.MaxValue)
                {
                    remaining -= read;
                    if (remaining <= 0) return relayed;
                }
            }
        }

        private static string AppendHeaders(string head, NameValueCollection? extra)
        {
            if (extra == null || extra.Count == 0) return head;
            // head ends with "\r\n\r\n"; insert before the final empty line.
            StringBuilder sb = new StringBuilder(head.Substring(0, head.Length - 2));
            foreach (string? key in extra.AllKeys)
            {
                if (String.IsNullOrEmpty(key)) continue;
                string[]? values = extra.GetValues(key);
                if (values == null) continue;
                foreach (string value in values) sb.Append(key).Append(": ").Append(Sanitize(value)).Append("\r\n");
            }
            sb.Append("\r\n");
            return sb.ToString();
        }

        private static async Task PumpAsync(Stream source, Stream destination, CancellationToken token, Action<int> onBytes)
        {
            byte[] buffer = new byte[16384];
            while (!token.IsCancellationRequested)
            {
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is OperationCanceledException || e is SocketException)
                {
                    return;
                }
                if (read <= 0) return;
                try
                {
                    await destination.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                    await destination.FlushAsync(token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is OperationCanceledException || e is SocketException)
                {
                    return;
                }
                onBytes(read);
            }
        }

        private static async Task IdleWatchAsync(Func<long> lastActivity, int idleMs, CancellationToken token)
        {
            int interval = Math.Max(10, Math.Min(idleMs / 4, 1000));
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(interval, token).ConfigureAwait(false);
                if (Environment.TickCount64 - lastActivity() >= idleMs) return;
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Tracks HTTP/1.1 chunked framing over relayed bytes to find the end of the message.
        /// </summary>
        private sealed class ChunkedScanner
        {
            private int _State = 0; // 0 size line, 1 chunk data + CRLF, 2 trailers, 3 done
            private long _Remaining = 0;
            private readonly StringBuilder _Line = new StringBuilder();

            public bool Done
            {
                get { return _State == 3; }
            }

            public void Feed(byte[] data, int offset, int count)
            {
                int end = offset + count;
                int i = offset;
                while (i < end && _State != 3)
                {
                    if (_State == 1)
                    {
                        long take = Math.Min(_Remaining, end - i);
                        _Remaining -= take;
                        i += (int)take;
                        if (_Remaining == 0) _State = 0;
                        continue;
                    }

                    byte b = data[i++];
                    if (b != (byte)'\n')
                    {
                        if (_Line.Length < 4096) _Line.Append((char)b);
                        continue;
                    }

                    string line = _Line.ToString().Trim();
                    _Line.Clear();
                    if (_State == 2)
                    {
                        if (line.Length == 0) _State = 3;
                        continue;
                    }

                    int semi = line.IndexOf(';');
                    if (semi >= 0) line = line.Substring(0, semi).Trim();
                    if (line.Length == 0) continue;
                    if (!Int64.TryParse(line, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long size) || size < 0)
                    {
                        _State = 3; // malformed framing: stop relaying
                        continue;
                    }
                    if (size == 0) _State = 2;
                    else
                    {
                        _Remaining = size + 2;
                        _State = 1;
                    }
                }
            }
        }

        #endregion
    }
}
