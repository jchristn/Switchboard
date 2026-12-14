namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Dns;

    /// <summary>
    /// A tiny in-process DNS server for tests (7.4.0 SRV discovery): answers SRV, A, and AAAA questions from records the
    /// test sets, over UDP and TCP on one loopback port. It can leave the additional section out (so the client asks for
    /// the targets' addresses), truncate UDP answers (so the client asks again over TCP), answer with a server failure,
    /// or stay silent. Unknown names get NXDOMAIN. Thread-safe.
    /// </summary>
    public sealed class TestDnsServer : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The loopback endpoint the server answers on (UDP and TCP).
        /// </summary>
        public IPEndPoint EndPoint { get; }

        /// <summary>
        /// The endpoint as a resolver entry for <c>Connection.Srv.Resolvers</c> (<c>127.0.0.1:port</c>).
        /// </summary>
        public string ResolverEntry => EndPoint.Address + ":" + EndPoint.Port;

        /// <summary>
        /// Time to live given to every record, in seconds. Default is 30.
        /// </summary>
        public uint Ttl { get; set; } = 30;

        /// <summary>
        /// True (the default) to put the targets' A and AAAA records in the additional section of SRV answers.
        /// </summary>
        public bool IncludeAdditional { get; set; } = true;

        /// <summary>
        /// True to answer every UDP question with an empty, truncated (TC) response, so the client must use TCP.
        /// </summary>
        public bool TruncateUdp { get; set; } = false;

        /// <summary>
        /// True to answer with response code 2 (server failure).
        /// </summary>
        public bool ServerFailure { get; set; } = false;

        /// <summary>
        /// True to read questions and not answer them.
        /// </summary>
        public bool Silent { get; set; } = false;

        /// <summary>
        /// Questions answered over UDP.
        /// </summary>
        public int UdpQueries => Volatile.Read(ref _UdpQueries);

        /// <summary>
        /// Questions answered over TCP.
        /// </summary>
        public int TcpQueries => Volatile.Read(ref _TcpQueries);

        #endregion

        #region Private-Members

        private readonly Socket _Udp;
        private readonly TcpListener _Tcp;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, List<DnsResourceRecord>> _Srv = new ConcurrentDictionary<string, List<DnsResourceRecord>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, List<IPAddress>> _Addresses = new ConcurrentDictionary<string, List<IPAddress>>(StringComparer.OrdinalIgnoreCase);
        private int _UdpQueries;
        private int _TcpQueries;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start a server on 127.0.0.1 on a port from <see cref="TestPorts.Next"/> (UDP and TCP).
        /// </summary>
        public TestDnsServer()
        {
            SocketException? last = null;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                int port = TestPorts.Next();
                Socket udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                TcpListener tcp = new TcpListener(IPAddress.Loopback, port);
                try
                {
                    udp.Bind(new IPEndPoint(IPAddress.Loopback, port));
                    tcp.Start();
                    _Udp = udp;
                    _Tcp = tcp;
                    EndPoint = new IPEndPoint(IPAddress.Loopback, port);
                    _ = Task.Run(UdpLoopAsync);
                    _ = Task.Run(TcpLoopAsync);
                    return;
                }
                catch (SocketException e)
                {
                    last = e;
                    udp.Dispose();
                    try { tcp.Stop(); } catch (SocketException) { }
                }
            }
            throw new InvalidOperationException("Could not bind a UDP and TCP port for the test DNS server.", last);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set the SRV records of a name (replacing any earlier ones), each in zone file order: <c>"priority weight port
        /// target"</c>, for example <c>"10 60 8080 a.example.test"</c>. No records makes the name answer with no data.
        /// </summary>
        /// <param name="name">Owner name.</param>
        /// <param name="records">Records.</param>
        public void SetSrv(string name, params string[] records)
        {
            _Srv[name.TrimEnd('.')] = records.Select(r =>
            {
                string[] parts = r.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return new DnsResourceRecord
                {
                    Name = name.TrimEnd('.'),
                    Type = (ushort)DnsRecordTypeEnum.SRV,
                    Priority = UInt16.Parse(parts[0]),
                    Weight = UInt16.Parse(parts[1]),
                    Port = UInt16.Parse(parts[2]),
                    Target = parts[3].TrimEnd('.')
                };
            }).ToList();
        }

        /// <summary>
        /// Set the A and AAAA addresses of a name (replacing any earlier ones).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="addresses">Addresses.</param>
        public void SetAddresses(string name, params string[] addresses)
        {
            _Addresses[name.TrimEnd('.')] = addresses.Select(IPAddress.Parse).ToList();
        }

        /// <summary>
        /// Stop the server.
        /// </summary>
        public void Dispose()
        {
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            _Udp.Dispose();
            try { _Tcp.Stop(); } catch (SocketException) { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task UdpLoopAsync()
        {
            byte[] buffer = new byte[2048];
            while (!_Cts.IsCancellationRequested)
            {
                SocketReceiveFromResult received;
                try
                {
                    received = await _Udp.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _Cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    if (_Cts.IsCancellationRequested) return;
                    continue;
                }

                byte[]? answer = Answer(buffer, received.ReceivedBytes, true);
                if (answer == null) continue;
                Interlocked.Increment(ref _UdpQueries);
                try { await _Udp.SendToAsync(answer, SocketFlags.None, received.RemoteEndPoint).ConfigureAwait(false); }
                catch (Exception) { }
            }
        }

        private async Task TcpLoopAsync()
        {
            while (!_Cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _Tcp.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false); }
                catch (Exception) { return; }
                _ = Task.Run(() => HandleTcpAsync(client));
            }
        }

        private async Task HandleTcpAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    byte[] lengthBytes = new byte[2];
                    await stream.ReadExactlyAsync(lengthBytes, 0, 2).ConfigureAwait(false);
                    int length = (lengthBytes[0] << 8) | lengthBytes[1];
                    byte[] query = new byte[length];
                    await stream.ReadExactlyAsync(query, 0, length).ConfigureAwait(false);
                    byte[]? answer = Answer(query, length, false);
                    if (answer == null) return;
                    Interlocked.Increment(ref _TcpQueries);
                    byte[] framed = new byte[answer.Length + 2];
                    framed[0] = (byte)(answer.Length >> 8);
                    framed[1] = (byte)(answer.Length & 0xFF);
                    Buffer.BlockCopy(answer, 0, framed, 2, answer.Length);
                    await stream.WriteAsync(framed, 0, framed.Length).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }

        private byte[]? Answer(byte[] buffer, int length, bool udp)
        {
            if (Silent) return null;
            DnsResponse query;
            try { query = DnsMessageCodec.Parse(buffer, length); }
            catch (DnsFormatException) { return null; }
            if (query.QuestionName == null) return null;

            DnsResponse response = new DnsResponse
            {
                Id = query.Id,
                IsResponse = true,
                QuestionName = query.QuestionName,
                QuestionType = query.QuestionType
            };

            if (ServerFailure)
            {
                response.ResponseCode = 2;
                return DnsMessageCodec.EncodeResponse(response, true);
            }

            if (udp && TruncateUdp)
            {
                response.Truncated = true;
                return DnsMessageCodec.EncodeResponse(response, true);
            }

            string name = query.QuestionName;
            bool known = _Srv.ContainsKey(name) || _Addresses.ContainsKey(name);
            if (!known)
            {
                response.ResponseCode = 3;
                return DnsMessageCodec.EncodeResponse(response, true);
            }

            if (query.QuestionType == (ushort)DnsRecordTypeEnum.SRV && _Srv.TryGetValue(name, out List<DnsResourceRecord>? srv))
            {
                foreach (DnsResourceRecord record in srv)
                {
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = record.Name, Type = record.Type, Ttl = Ttl,
                        Priority = record.Priority, Weight = record.Weight, Port = record.Port, Target = record.Target
                    });
                    if (IncludeAdditional && record.Target != null && _Addresses.TryGetValue(record.Target, out List<IPAddress>? extra))
                    {
                        foreach (IPAddress address in extra) response.Additionals.Add(AddressRecord(record.Target, address));
                    }
                }
            }
            else if ((query.QuestionType == (ushort)DnsRecordTypeEnum.A || query.QuestionType == (ushort)DnsRecordTypeEnum.AAAA)
                && _Addresses.TryGetValue(name, out List<IPAddress>? addresses))
            {
                AddressFamily family = query.QuestionType == (ushort)DnsRecordTypeEnum.A ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
                foreach (IPAddress address in addresses.Where(a => a.AddressFamily == family)) response.Answers.Add(AddressRecord(name, address));
            }

            return DnsMessageCodec.EncodeResponse(response, true);
        }

        private DnsResourceRecord AddressRecord(string name, IPAddress address)
        {
            return new DnsResourceRecord
            {
                Name = name,
                Type = (ushort)(address.AddressFamily == AddressFamily.InterNetwork ? DnsRecordTypeEnum.A : DnsRecordTypeEnum.AAAA),
                Ttl = Ttl,
                Address = address
            };
        }

        #endregion
    }
}
