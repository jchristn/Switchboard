#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A small authoritative DNS server on 127.0.0.1 (UDP and TCP) for the DNS-01 tests: answers TXT, CNAME, and SOA
    /// queries for one zone from memory, and applies RFC 2136 updates, verifying and producing TSIG (HMAC-SHA256 or
    /// HMAC-SHA512) with its own code, independent of Switchboard's. Records every update it accepted or refused.
    /// </summary>
    public sealed class FakeDnsServer : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// The zone served.
        /// </summary>
        public string Zone { get; }

        /// <summary>
        /// Answer UDP queries with the TC bit and no records, so the client must retry over TCP.
        /// </summary>
        public bool TruncateUdp { get; set; }

        /// <summary>
        /// Updates applied, as <c>add name value</c> or <c>delete name value</c>.
        /// </summary>
        public ConcurrentQueue<string> Updates { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Updates refused, with the reason.
        /// </summary>
        public ConcurrentQueue<string> Refused { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Queries received over TCP.
        /// </summary>
        public int TcpQueries => _TcpQueries;

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, List<string>> _Txt = new ConcurrentDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _Cnames = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly string? _KeyName;
        private readonly byte[]? _Secret;
        private readonly string _Algorithm;
        private readonly UdpClient _Udp;
        private readonly TcpListener _Tcp;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private int _TcpQueries;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start serving.
        /// </summary>
        /// <param name="zone">Zone (for example <c>sbtest.example</c>).</param>
        /// <param name="keyName">TSIG key name updates must be signed with; null accepts unsigned updates.</param>
        /// <param name="secret">TSIG key.</param>
        /// <param name="algorithm">TSIG algorithm.</param>
        public FakeDnsServer(string zone, string? keyName = null, byte[]? secret = null, string algorithm = "hmac-sha256")
        {
            Zone = zone.TrimEnd('.');
            _KeyName = keyName;
            _Secret = secret;
            _Algorithm = algorithm;
            Port = TestPorts.Next();
            _Udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, Port));
            _Tcp = new TcpListener(IPAddress.Loopback, Port);
            _Tcp.Start();
            _ = Task.Run(UdpLoopAsync);
            _ = Task.Run(TcpLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a TXT value.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        public void AddTxt(string name, string value)
        {
            List<string> list = _Txt.GetOrAdd(name.TrimEnd('.'), _ => new List<string>());
            lock (list)
            {
                if (!list.Contains(value)) list.Add(value);
            }
        }

        /// <summary>
        /// The TXT values at a name.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Values.</returns>
        public List<string> Txt(string name)
        {
            if (!_Txt.TryGetValue(name.TrimEnd('.'), out List<string>? list)) return new List<string>();
            lock (list) return list.ToList();
        }

        /// <summary>
        /// Make a name a CNAME for another.
        /// </summary>
        /// <param name="name">Alias.</param>
        /// <param name="target">Target.</param>
        public void SetCname(string name, string target)
        {
            _Cnames[name.TrimEnd('.')] = target.TrimEnd('.');
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Stop.Cancel();
            _Udp.Dispose();
            _Tcp.Stop();
            _Stop.Dispose();
        }

        /// <summary>
        /// The TSIG MAC over the given parts, with the server's algorithm.
        /// </summary>
        /// <param name="secret">Key.</param>
        /// <param name="algorithm">Algorithm.</param>
        /// <param name="data">Data.</param>
        /// <returns>MAC.</returns>
        public static byte[] Hmac(byte[] secret, string algorithm, byte[] data)
        {
            return algorithm.StartsWith("hmac-sha512", StringComparison.Ordinal) ? HMACSHA512.HashData(secret, data) : HMACSHA256.HashData(secret, data);
        }

        /// <summary>
        /// An uncompressed, lowercase wire name.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Bytes.</returns>
        public static byte[] WireName(string name)
        {
            List<byte> b = new List<byte>();
            foreach (string label in name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                byte[] l = Encoding.ASCII.GetBytes(label.ToLowerInvariant());
                b.Add((byte)l.Length);
                b.AddRange(l);
            }
            b.Add(0);
            return b.ToArray();
        }

        #endregion

        #region Private-Methods

        private async Task UdpLoopAsync()
        {
            while (!_Stop.IsCancellationRequested)
            {
                try
                {
                    UdpReceiveResult r = await _Udp.ReceiveAsync(_Stop.Token).ConfigureAwait(false);
                    byte[]? answer = Handle(r.Buffer, true);
                    if (answer != null) await _Udp.SendAsync(answer, r.RemoteEndPoint, _Stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                }
            }
        }

        private async Task TcpLoopAsync()
        {
            while (!_Stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _Tcp.AcceptTcpClientAsync(_Stop.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            NetworkStream stream = client.GetStream();
                            byte[] len = new byte[2];
                            await stream.ReadExactlyAsync(len, _Stop.Token).ConfigureAwait(false);
                            byte[] msg = new byte[(len[0] << 8) | len[1]];
                            await stream.ReadExactlyAsync(msg, _Stop.Token).ConfigureAwait(false);
                            Interlocked.Increment(ref _TcpQueries);
                            byte[]? answer = Handle(msg, false);
                            if (answer == null) return;
                            await stream.WriteAsync(new byte[] { (byte)(answer.Length >> 8), (byte)answer.Length }, _Stop.Token).ConfigureAwait(false);
                            await stream.WriteAsync(answer, _Stop.Token).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                        }
                    }
                });
            }
        }

        private byte[]? Handle(byte[] msg, bool udp)
        {
            if (msg.Length < 12) return null;
            int opcode = (msg[2] >> 3) & 0xF;
            int offset = 12;
            string qname = ReadName(msg, ref offset);
            ushort qtype = (ushort)((msg[offset] << 8) | msg[offset + 1]);
            offset += 4;
            ushort id = (ushort)((msg[0] << 8) | msg[1]);
            if (opcode == 5) return HandleUpdate(msg, id, qname, offset);

            List<byte[]> answers = new List<byte[]>();
            List<byte[]> authority = new List<byte[]>();
            bool truncated = udp && TruncateUdp;
            if (!truncated)
            {
                string name = qname;
                if (_Cnames.TryGetValue(name, out string? target))
                {
                    answers.Add(Record(name, 5, 1, 60, WireName(target)));
                    if (qtype != 5) name = target;
                }
                if (qtype == 16)
                {
                    foreach (string v in Txt(name)) answers.Add(Record(name, 16, 1, 60, TxtData(v)));
                }
                if (qtype == 6 || answers.Count == 0)
                {
                    byte[] soa = SoaData();
                    if (qtype == 6 && String.Equals(qname, Zone, StringComparison.OrdinalIgnoreCase)) answers.Add(Record(Zone, 6, 1, 60, soa));
                    else authority.Add(Record(Zone, 6, 1, 60, soa));
                }
            }
            bool inZone = String.Equals(qname, Zone, StringComparison.OrdinalIgnoreCase) || qname.EndsWith("." + Zone, StringComparison.OrdinalIgnoreCase);
            int rcode = inZone ? 0 : 5;
            ushort flags = (ushort)(0x8000 | 0x0400 | (truncated ? 0x0200 : 0) | (msg[2] & 0x01) << 8 | rcode);
            return Message(id, flags, qname, qtype, answers, authority, new List<byte[]>());
        }

        private byte[] HandleUpdate(byte[] msg, ushort id, string zone, int offset)
        {
            int up = (msg[8] << 8) | msg[9];
            int ar = (msg[10] << 8) | msg[11];
            List<string> changes = new List<string>();
            for (int i = 0; i < up; i++)
            {
                string name = ReadName(msg, ref offset);
                ushort type = (ushort)((msg[offset] << 8) | msg[offset + 1]);
                ushort cls = (ushort)((msg[offset + 2] << 8) | msg[offset + 3]);
                int rdLen = (msg[offset + 8] << 8) | msg[offset + 9];
                offset += 10;
                string value = type == 16 && rdLen > 0 ? Encoding.UTF8.GetString(msg, offset + 1, msg[offset]) : "";
                offset += rdLen;
                changes.Add((cls == 254 ? "delete " : "add ") + name + " " + value);
            }

            byte[]? requestMac = null;
            if (_KeyName != null)
            {
                if (ar < 1)
                {
                    Refused.Enqueue("unsigned");
                    return Message(id, (ushort)(0x8000 | (5 << 11) | 9), zone, 6, new List<byte[]>(), new List<byte[]>(), new List<byte[]>());
                }
                int tsigStart = offset;
                string keyName = ReadName(msg, ref offset);
                offset += 10;
                string alg = ReadName(msg, ref offset);
                byte[] time = msg.AsSpan(offset, 6).ToArray();
                byte[] fudge = msg.AsSpan(offset + 6, 2).ToArray();
                int macSize = (msg[offset + 8] << 8) | msg[offset + 9];
                byte[] mac = msg.AsSpan(offset + 10, macSize).ToArray();
                byte[] body = msg.AsSpan(0, tsigStart).ToArray();
                body[11] = (byte)(body[11] - 1);
                MemoryStream signed = new MemoryStream();
                signed.Write(body);
                signed.Write(WireName(keyName));
                signed.Write(new byte[] { 0, 255, 0, 0, 0, 0 });
                signed.Write(WireName(alg));
                signed.Write(time);
                signed.Write(fudge);
                signed.Write(new byte[] { 0, 0, 0, 0 });
                bool ok = String.Equals(keyName, _KeyName, StringComparison.OrdinalIgnoreCase)
                    && String.Equals(alg.TrimEnd('.'), _Algorithm, StringComparison.OrdinalIgnoreCase)
                    && CryptographicOperations.FixedTimeEquals(Hmac(_Secret!, _Algorithm, signed.ToArray()), mac);
                if (!ok)
                {
                    Refused.Enqueue("bad signature from key " + keyName);
                    // NOTAUTH with an unsigned TSIG carrying BADSIG (RFC 8945 section 5.2.2).
                    byte[] tsig = TsigRecord(keyName, alg, time, fudge, Array.Empty<byte>(), id, 16);
                    return Message(id, (ushort)(0x8000 | (5 << 11) | 9), zone, 6, new List<byte[]>(), new List<byte[]>(), new List<byte[]> { tsig });
                }
                requestMac = mac;
            }

            foreach (string change in changes)
            {
                string[] parts = change.Split(' ');
                if (parts[0] == "add")
                {
                    AddTxt(parts[1], parts[2]);
                }
                else if (_Txt.TryGetValue(parts[1], out List<string>? list))
                {
                    lock (list) list.Remove(parts[2]);
                }
                Updates.Enqueue(change);
            }

            ushort flags = (ushort)(0x8000 | (5 << 11));
            if (requestMac == null) return Message(id, flags, zone, 6, new List<byte[]>(), new List<byte[]>(), new List<byte[]>());

            // Sign the answer: request MAC (length-prefixed), the answer, and the TSIG variables.
            byte[] unsigned = Message(id, flags, zone, 6, new List<byte[]>(), new List<byte[]>(), new List<byte[]>());
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            byte[] timeBytes = new byte[] { (byte)(now >> 40), (byte)(now >> 32), (byte)(now >> 24), (byte)(now >> 16), (byte)(now >> 8), (byte)now };
            byte[] fudgeBytes = new byte[] { 1, 44 };
            MemoryStream digest = new MemoryStream();
            digest.Write(new byte[] { (byte)(requestMac.Length >> 8), (byte)requestMac.Length });
            digest.Write(requestMac);
            digest.Write(unsigned);
            digest.Write(WireName(_KeyName!));
            digest.Write(new byte[] { 0, 255, 0, 0, 0, 0 });
            digest.Write(WireName(_Algorithm));
            digest.Write(timeBytes);
            digest.Write(fudgeBytes);
            digest.Write(new byte[] { 0, 0, 0, 0 });
            byte[] responseMac = Hmac(_Secret!, _Algorithm, digest.ToArray());
            return Message(id, flags, zone, 6, new List<byte[]>(), new List<byte[]>(), new List<byte[]> { TsigRecord(_KeyName!, _Algorithm, timeBytes, fudgeBytes, responseMac, id, 0) });
        }

        private static byte[] TsigRecord(string keyName, string alg, byte[] time, byte[] fudge, byte[] mac, ushort originalId, ushort error)
        {
            MemoryStream rd = new MemoryStream();
            rd.Write(WireName(alg));
            rd.Write(time);
            rd.Write(fudge);
            rd.Write(new byte[] { (byte)(mac.Length >> 8), (byte)mac.Length });
            rd.Write(mac);
            rd.Write(new byte[] { (byte)(originalId >> 8), (byte)originalId, (byte)(error >> 8), (byte)error, 0, 0 });
            return Record(keyName, 250, 255, 0, rd.ToArray());
        }

        private byte[] SoaData()
        {
            MemoryStream m = new MemoryStream();
            m.Write(WireName("ns1." + Zone));
            m.Write(WireName("hostmaster." + Zone));
            m.Write(new byte[] { 0, 0, 0, 1, 0, 0, 14, 16, 0, 0, 3, 132, 0, 9, 58, 128, 0, 0, 0, 60 });
            return m.ToArray();
        }

        private static byte[] TxtData(string value)
        {
            byte[] v = Encoding.UTF8.GetBytes(value);
            byte[] d = new byte[v.Length + 1];
            d[0] = (byte)v.Length;
            v.CopyTo(d, 1);
            return d;
        }

        private static byte[] Record(string name, ushort type, ushort cls, uint ttl, byte[] data)
        {
            MemoryStream m = new MemoryStream();
            m.Write(WireName(name));
            m.Write(new byte[] { (byte)(type >> 8), (byte)type, (byte)(cls >> 8), (byte)cls, (byte)(ttl >> 24), (byte)(ttl >> 16), (byte)(ttl >> 8), (byte)ttl, (byte)(data.Length >> 8), (byte)data.Length });
            m.Write(data);
            return m.ToArray();
        }

        private static byte[] Message(ushort id, ushort flags, string qname, ushort qtype, List<byte[]> answers, List<byte[]> authority, List<byte[]> additional)
        {
            MemoryStream m = new MemoryStream();
            m.Write(new byte[]
            {
                (byte)(id >> 8), (byte)id, (byte)(flags >> 8), (byte)flags, 0, 1,
                (byte)(answers.Count >> 8), (byte)answers.Count, (byte)(authority.Count >> 8), (byte)authority.Count,
                (byte)(additional.Count >> 8), (byte)additional.Count
            });
            m.Write(WireName(qname));
            m.Write(new byte[] { (byte)(qtype >> 8), (byte)qtype, 0, 1 });
            foreach (byte[] r in answers.Concat(authority).Concat(additional)) m.Write(r);
            return m.ToArray();
        }

        private static string ReadName(byte[] msg, ref int offset)
        {
            StringBuilder sb = new StringBuilder();
            while (msg[offset] != 0)
            {
                int len = msg[offset];
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.ASCII.GetString(msg, offset + 1, len));
                offset += 1 + len;
            }
            offset++;
            return sb.ToString();
        }

        #endregion
    }
}
