#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Diagnostics;

    /// <summary>
    /// Reads the TLS server name of one TCP connection from the bytes the client sends first, as the client-to-origin
    /// relay forwards them (<see cref="Settings.TcpListenerSettings.CaptureSni"/>). The relayed bytes are only copied,
    /// never changed or held back. Inspection stops at the first complete TLS record, after
    /// <see cref="MaxBytes"/> bytes, or when bytes first arrive later than <see cref="TimeoutMs"/> after accept.
    /// <see cref="Inspect(ReadOnlySpan{byte})"/> is called by one thread (the relay); <see cref="HostName"/> and <see cref="Done"/> may be read
    /// from any thread.
    /// </summary>
    public class TlsSniCapture
    {
        #region Public-Members

        /// <summary>
        /// Most bytes inspected: one TLS record (<see cref="TlsClientHelloParser.MaxRecordBytes"/>). Value is 16389.
        /// </summary>
        public const int MaxBytes = TlsClientHelloParser.MaxRecordBytes;

        /// <summary>
        /// Milliseconds after accept within which the first TLS record must arrive to be inspected. Value is 250.
        /// </summary>
        public const int TimeoutMs = 250;

        /// <summary>
        /// The server name read from the ClientHello (lower case), or null when none was read.
        /// </summary>
        public string? HostName => _HostName;

        /// <summary>
        /// True once inspection has finished (a result was reached or a limit hit); further calls to
        /// <see cref="Inspect(ReadOnlySpan{byte})"/> do nothing.
        /// </summary>
        public bool Done => _Done;

        /// <summary>
        /// The parse result once <see cref="Done"/>; <see cref="TlsClientHelloParseResultEnum.NeedMoreData"/> when a
        /// limit stopped inspection first.
        /// </summary>
        public TlsClientHelloParseResultEnum Result => _Result;

        #endregion

        #region Private-Members

        private readonly long _StartTimestamp;
        private byte[]? _Buffer;
        private int _Buffered;
        private volatile string? _HostName;
        private volatile bool _Done;
        private volatile TlsClientHelloParseResultEnum _Result = TlsClientHelloParseResultEnum.NeedMoreData;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start capturing for one connection.
        /// </summary>
        /// <param name="acceptTimestamp">When the connection was accepted, as a <see cref="Stopwatch.GetTimestamp"/>
        /// value.</param>
        public TlsSniCapture(long acceptTimestamp)
        {
            _StartTimestamp = acceptTimestamp;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Inspect the next bytes the client sent. The bytes are copied when a record spans reads; the caller's buffer
        /// is never changed.
        /// </summary>
        /// <param name="chunk">Bytes just read from the client, in order.</param>
        public void Inspect(ReadOnlySpan<byte> chunk)
        {
            Inspect(chunk, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// Inspect the next bytes the client sent, with the current time given (tests).
        /// </summary>
        /// <param name="chunk">Bytes just read from the client, in order.</param>
        /// <param name="nowTimestamp">Now, as a <see cref="Stopwatch.GetTimestamp"/> value.</param>
        public void Inspect(ReadOnlySpan<byte> chunk, long nowTimestamp)
        {
            if (_Done || chunk.Length == 0) return;
            if (Stopwatch.GetElapsedTime(_StartTimestamp, nowTimestamp).TotalMilliseconds > TimeoutMs)
            {
                Finish(TlsClientHelloParseResultEnum.NeedMoreData, null);
                return;
            }

            ReadOnlySpan<byte> data;
            if (_Buffered == 0 && _Buffer == null)
            {
                // Usual case: the whole record arrives in the first read; parse it in place.
                data = chunk.Length > MaxBytes ? chunk.Slice(0, MaxBytes) : chunk;
            }
            else
            {
                if (_Buffer == null) _Buffer = new byte[MaxBytes];
                int take = Math.Min(chunk.Length, MaxBytes - _Buffered);
                chunk.Slice(0, take).CopyTo(_Buffer.AsSpan(_Buffered));
                _Buffered += take;
                data = _Buffer.AsSpan(0, _Buffered);
            }

            TlsClientHelloParseResultEnum result = TlsClientHelloParser.TryReadServerName(data, out string? hostName);
            if (result != TlsClientHelloParseResultEnum.NeedMoreData)
            {
                Finish(result, hostName);
                return;
            }

            if (data.Length >= MaxBytes)
            {
                Finish(TlsClientHelloParseResultEnum.NeedMoreData, null);
                return;
            }

            if (_Buffer == null)
            {
                _Buffer = new byte[MaxBytes];
                data.CopyTo(_Buffer);
                _Buffered = data.Length;
            }
        }

        #endregion

        #region Private-Methods

        private void Finish(TlsClientHelloParseResultEnum result, string? hostName)
        {
            _HostName = hostName;
            _Result = result;
            _Done = true;
            _Buffer = null;
            _Buffered = 0;
        }

        #endregion
    }
}
