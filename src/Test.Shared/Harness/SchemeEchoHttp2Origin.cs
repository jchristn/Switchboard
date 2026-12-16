#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A minimal HTTP/2 origin over TLS (ALPN <c>h2</c> only) that answers every request with 200 and the body
    /// <c>scheme=VALUE</c>, where VALUE is the request's <c>:scheme</c> pseudo-header (<c>missing</c> when absent,
    /// <c>huffman</c> when sent Huffman-coded). It answers the moment a request's headers arrive and ignores request
    /// bodies. Binds 127.0.0.1. Thread-safe.
    /// </summary>
    public sealed class SchemeEchoHttp2Origin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// The <c>:scheme</c> values seen, in arrival order, health checks included.
        /// </summary>
        public IReadOnlyList<string> Schemes
        {
            get
            {
                lock (_Lock) return new List<string>(_Schemes);
            }
        }

        /// <summary>
        /// The <c>:path</c> values seen, in arrival order, health checks included (<c>huffman</c> when sent
        /// Huffman-coded, <c>missing</c> when absent). 7.2.0, for <c>V72Int_DotSegments</c>.
        /// </summary>
        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (_Lock) return new List<string>(_Paths);
            }
        }

        #endregion

        #region Private-Members

        private const byte FrameData = 0x0;
        private const byte FrameHeaders = 0x1;
        private const byte FrameSettings = 0x4;
        private const byte FramePing = 0x6;
        private const byte FrameGoAway = 0x7;
        private const byte FrameWindowUpdate = 0x8;
        private const byte FrameContinuation = 0x9;
        private const byte FlagEndStream = 0x1;
        private const byte FlagAck = 0x1;
        private const byte FlagEndHeaders = 0x4;
        private const byte FlagPadded = 0x8;
        private const byte FlagPriority = 0x20;

        private readonly TcpListener _Listener;
        private readonly X509Certificate2 _Certificate;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly object _Lock = new object();
        private readonly List<string> _Schemes = new List<string>();
        private readonly List<string> _Paths = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free test port.
        /// </summary>
        /// <param name="certificate">Server certificate, with its private key.</param>
        public SchemeEchoHttp2Origin(X509Certificate2 certificate)
        {
            _Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
            Port = TestPorts.Next();
            _Listener = new TcpListener(IPAddress.Loopback, Port);
            _Listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Dispose()
        {
            _Cts.Cancel();
            try { _Listener.Stop(); } catch (Exception) { }
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync()
        {
            while (!_Cts.IsCancellationRequested)
            {
                TcpClient tcp;
                try
                {
                    tcp = await _Listener.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                _ = Task.Run(() => ServeAsync(tcp));
            }
        }

        private async Task ServeAsync(TcpClient tcp)
        {
            using (tcp)
            using (SslStream ssl = new SslStream(tcp.GetStream(), false))
            {
                try
                {
                    CancellationToken token = _Cts.Token;
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _Certificate,
                        ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2 }
                    }, token).ConfigureAwait(false);

                    byte[] preface = new byte[24];
                    await ssl.ReadExactlyAsync(preface, token).ConfigureAwait(false);
                    await WriteFrameAsync(ssl, FrameSettings, 0, 0, Array.Empty<byte>(), token).ConfigureAwait(false);

                    MemoryStream? headerBlock = null;
                    int headerStream = 0;
                    byte[] frameHeader = new byte[9];
                    while (!token.IsCancellationRequested)
                    {
                        await ssl.ReadExactlyAsync(frameHeader, token).ConfigureAwait(false);
                        int length = (frameHeader[0] << 16) | (frameHeader[1] << 8) | frameHeader[2];
                        byte type = frameHeader[3];
                        byte flags = frameHeader[4];
                        int streamId = ((frameHeader[5] & 0x7F) << 24) | (frameHeader[6] << 16) | (frameHeader[7] << 8) | frameHeader[8];
                        byte[] payload = new byte[length];
                        if (length > 0) await ssl.ReadExactlyAsync(payload, token).ConfigureAwait(false);

                        if (type == FrameSettings && (flags & FlagAck) == 0)
                        {
                            await WriteFrameAsync(ssl, FrameSettings, FlagAck, 0, Array.Empty<byte>(), token).ConfigureAwait(false);
                        }
                        else if (type == FramePing && (flags & FlagAck) == 0)
                        {
                            await WriteFrameAsync(ssl, FramePing, FlagAck, 0, payload, token).ConfigureAwait(false);
                        }
                        else if (type == FrameData && length > 0)
                        {
                            // Ignored, but given back to the connection's window, which other requests share.
                            await WriteFrameAsync(ssl, FrameWindowUpdate, 0, 0, new byte[] { (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length }, token).ConfigureAwait(false);
                        }
                        else if (type == FrameGoAway)
                        {
                            return;
                        }
                        else if (type == FrameHeaders)
                        {
                            int offset = 0;
                            int padding = 0;
                            if ((flags & FlagPadded) != 0)
                            {
                                padding = payload[0];
                                offset = 1;
                            }
                            if ((flags & FlagPriority) != 0) offset += 5;
                            headerBlock = new MemoryStream();
                            headerBlock.Write(payload, offset, payload.Length - offset - padding);
                            headerStream = streamId;
                            if ((flags & FlagEndHeaders) != 0)
                            {
                                await AnswerAsync(ssl, headerStream, headerBlock.ToArray(), token).ConfigureAwait(false);
                                headerBlock = null;
                            }
                        }
                        else if (type == FrameContinuation && headerBlock != null)
                        {
                            headerBlock.Write(payload, 0, payload.Length);
                            if ((flags & FlagEndHeaders) != 0)
                            {
                                await AnswerAsync(ssl, headerStream, headerBlock.ToArray(), token).ConfigureAwait(false);
                                headerBlock = null;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // The client went away or the handshake failed.
                }
            }
        }

        private async Task AnswerAsync(SslStream ssl, int streamId, byte[] block, CancellationToken token)
        {
            string scheme = FindScheme(block);
            string path = FindPath(block);
            lock (_Lock)
            {
                _Schemes.Add(scheme);
                _Paths.Add(path);
            }

            // :status 200 is entry 8 of the static table.
            await WriteFrameAsync(ssl, FrameHeaders, FlagEndHeaders, streamId, new byte[] { 0x88 }, token).ConfigureAwait(false);
            await WriteFrameAsync(ssl, FrameData, FlagEndStream, streamId, Encoding.ASCII.GetBytes("scheme=" + scheme), token).ConfigureAwait(false);
        }

        private static async Task WriteFrameAsync(SslStream ssl, byte type, byte flags, int streamId, byte[] payload, CancellationToken token)
        {
            byte[] frame = new byte[9 + payload.Length];
            frame[0] = (byte)(payload.Length >> 16);
            frame[1] = (byte)(payload.Length >> 8);
            frame[2] = (byte)payload.Length;
            frame[3] = type;
            frame[4] = flags;
            frame[5] = (byte)((streamId >> 24) & 0x7F);
            frame[6] = (byte)(streamId >> 16);
            frame[7] = (byte)(streamId >> 8);
            frame[8] = (byte)streamId;
            Buffer.BlockCopy(payload, 0, frame, 9, payload.Length);
            await ssl.WriteAsync(frame, token).ConfigureAwait(false);
            await ssl.FlushAsync(token).ConfigureAwait(false);
        }

        private static string FindScheme(byte[] block)
        {
            // Walk the HPACK representations (RFC 7541 section 6). :scheme is static entry 6 (http) or 7 (https),
            // either indexed whole or as a literal whose name is entry 6 or 7.
            int pos = 0;
            while (pos < block.Length)
            {
                byte b = block[pos];
                if ((b & 0x80) != 0)
                {
                    int index = ReadInteger(block, ref pos, 7);
                    if (index == 6) return "http";
                    if (index == 7) return "https";
                }
                else if ((b & 0xE0) == 0x20)
                {
                    ReadInteger(block, ref pos, 5);
                }
                else
                {
                    int prefix = (b & 0xC0) == 0x40 ? 6 : 4;
                    int nameIndex = ReadInteger(block, ref pos, prefix);
                    if (nameIndex == 0) ReadString(block, ref pos);
                    string value = ReadString(block, ref pos);
                    if (nameIndex == 6 || nameIndex == 7) return value;
                }
            }
            return "missing";
        }

        private static string FindPath(byte[] block)
        {
            // :path is static entry 4 (/) or 5 (/index.html), indexed whole or as a literal whose name is entry 4 or 5.
            int pos = 0;
            while (pos < block.Length)
            {
                byte b = block[pos];
                if ((b & 0x80) != 0)
                {
                    int index = ReadInteger(block, ref pos, 7);
                    if (index == 4) return "/";
                    if (index == 5) return "/index.html";
                }
                else if ((b & 0xE0) == 0x20)
                {
                    ReadInteger(block, ref pos, 5);
                }
                else
                {
                    int prefix = (b & 0xC0) == 0x40 ? 6 : 4;
                    int nameIndex = ReadInteger(block, ref pos, prefix);
                    if (nameIndex == 0) ReadString(block, ref pos);
                    string value = ReadString(block, ref pos);
                    if (nameIndex == 4 || nameIndex == 5) return value;
                }
            }
            return "missing";
        }

        private static int ReadInteger(byte[] block, ref int pos, int prefixBits)
        {
            int mask = (1 << prefixBits) - 1;
            int value = block[pos] & mask;
            pos++;
            if (value < mask) return value;
            int shift = 0;
            while (pos < block.Length)
            {
                byte b = block[pos++];
                value += (b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) == 0) break;
            }
            return value;
        }

        private static string ReadString(byte[] block, ref int pos)
        {
            bool huffman = (block[pos] & 0x80) != 0;
            int length = ReadInteger(block, ref pos, 7);
            string value = huffman ? "huffman" : Encoding.ASCII.GetString(block, pos, length);
            pos += length;
            return value;
        }

        #endregion
    }
}
