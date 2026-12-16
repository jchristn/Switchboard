#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Buffers;
    using System.IO;
    using System.Runtime.ExceptionServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The stream of one HTTP/1.1 origin connection, between the transport and the socket (or the TLS stream). The
    /// transport writes a request's whole body before it reads any of the response, so the answer of an origin that refuses a
    /// body without reading it (<c>401</c>, <c>404</c>, <c>413</c>) would be lost: the write fails when the origin closes the
    /// connection, or never ends when it does not. While a request body is written (<see cref="OriginUpload.Current"/>),
    /// this stream also reads, and when a final response arrives first:
    /// <list type="bullet">
    /// <item>status 400 or higher: the rest of the body is not sent (RFC 9112, section 9.5);</item>
    /// <item>any other status: the body goes on, since such an origin may still be reading it, until a write fails or makes no
    /// progress for <see cref="StallTimeoutMs"/>.</item>
    /// </list>
    /// Writes after that are accepted and discarded, so the transport goes on to read the response. An early response is
    /// given to the transport with <c>Connection: close</c> added, so a connection whose request may be unfinished is never
    /// pooled. A write that fails with no response to show for it fails as it would have. Interim (1xx) responses are passed
    /// on and stop nothing. Without a request body, everything is handed straight to the inner stream.
    /// At most <see cref="ReadSize"/> bytes are read ahead at a time. Reads and writes may run concurrently, one of each.
    /// </summary>
    internal sealed class EarlyResponseStream : Stream
    {
        #region Internal-Members

        /// <summary>
        /// Size of a read made while the body is written, and of the pieces a large write is split into.
        /// </summary>
        internal const int ReadSize = 16384;

        /// <summary>
        /// After a write failed, how long to wait for a response that is still on its way.
        /// </summary>
        internal const int ResponseWaitMs = 2000;

        /// <summary>
        /// Once the origin answered with a status below 400, how long one write may make no progress.
        /// </summary>
        internal const int StallTimeoutMs = 10000;

        #endregion

        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => _Inner.CanRead;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => _Inner.CanWrite;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        #endregion

        #region Private-Members

        private enum ParseState
        {
            StatusLine,
            InterimHeaders,
            Final,
            Opaque
        }

        private const int WriteSize = 65536;
        private const int MaxLineLength = 16384;
        private static readonly byte[] _ConnectionClose = Encoding.ASCII.GetBytes("Connection: close\r\n");

        private readonly Stream _Inner;
        private readonly object _Lock = new object();

        // Everything below is guarded by _Lock.
        private OriginUpload? _Upload = null;
        private ParseState _State = ParseState.Opaque;
        private bool _FirstWrite = false;
        private bool _Writing = false;
        private CancellationTokenSource? _WriteCts = null;
        private bool _Finished = false;
        private bool _InnerReadBusy = false;
        private bool _ReadEnded = false;
        private ExceptionDispatchInfo? _ReadError = null;
        private TaskCompletionSource? _Changed = null;
        private readonly ArrayBufferWriter<byte> _Held = new ArrayBufferWriter<byte>(256);
        private byte[]? _Ready = null;
        private int _ReadyOffset = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The connection's stream; disposed with this one.</param>
        internal EarlyResponseStream(Stream inner)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            OriginUpload? upload = OriginUpload.Current.Value;
            lock (_Lock)
            {
                if (_Finished && (upload == null || !ReferenceEquals(upload, _Upload)))
                    throw new IOException("The origin connection ended with an unfinished request.");
                if (upload == null) _Upload = null;
            }
            return upload == null ? _Inner.WriteAsync(buffer, cancellationToken) : WriteBodyAsync(upload, buffer, cancellationToken);
        }

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                Task? changed = null;
                lock (_Lock)
                {
                    if (_Ready != null)
                    {
                        if (buffer.Length == 0) return 0;
                        int count = Math.Min(buffer.Length, _Ready.Length - _ReadyOffset);
                        _Ready.AsMemory(_ReadyOffset, count).CopyTo(buffer);
                        _ReadyOffset += count;
                        if (_ReadyOffset >= _Ready.Length) _Ready = null;
                        return count;
                    }
                    if (_InnerReadBusy)
                    {
                        // A read is already under way for the body being written (the transport never has two of its own).
                        _Changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        changed = _Changed.Task;
                    }
                    else
                    {
                        _ReadError?.Throw();
                        if (_ReadEnded) return 0;
                        _InnerReadBusy = true;
                    }
                }

                if (changed != null)
                {
                    await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                int read;
                try
                {
                    read = await _Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    EndRead(e, cancellationToken.IsCancellationRequested);
                    throw;
                }

                // A read the transport left pending on an idle connection can finish while the next request's body is
                // written; what it got is then examined like what this stream reads itself.
                if (buffer.Length == 0)
                {
                    ResumeRead();
                    return 0;
                }
                if (read > 0 && TryFinishPlainRead()) return read;
                CompleteRead(buffer.Span.Slice(0, read));
            }
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public override void Flush()
        {
            _Inner.Flush();
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return _Inner.FlushAsync(cancellationToken);
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override ValueTask DisposeAsync()
        {
            return _Inner.DisposeAsync();
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Inner.Dispose();
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        // Write part of a request with a body (its head included), watching for the response.
        private async ValueTask WriteBodyAsync(OriginUpload upload, ReadOnlyMemory<byte> buffer, CancellationToken token)
        {
            while (buffer.Length > 0)
            {
                ReadOnlyMemory<byte> piece = buffer.Slice(0, Math.Min(buffer.Length, WriteSize));
                buffer = buffer.Slice(piece.Length);

                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                bool watch;
                lock (_Lock)
                {
                    if (!ReferenceEquals(_Upload, upload))
                    {
                        _Upload = upload;
                        _State = ParseState.StatusLine;
                        _FirstWrite = true;
                    }
                    if (_Finished) return;
                    _Writing = true;
                    _WriteCts = cts;
                    // A body that fits in one write needs no watching: the transport reads right after it.
                    watch = upload.Streamed || !_FirstWrite;
                    _FirstWrite = false;
                    if (_State == ParseState.Final) cts.CancelAfter(StallTimeoutMs);
                }
                if (watch) StartRead();

                try
                {
                    ValueTask write = _Inner.WriteAsync(piece, cts.Token);
                    if (!watch && !write.IsCompleted) StartRead();
                    await write.ConfigureAwait(false);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // The origin closed the connection, or the write was cancelled because a response arrived. A response
                    // sent before the origin closed is usually still readable, reset or not.
                    if (!await ResponseArrivedAsync(token).ConfigureAwait(false))
                    {
                        lock (_Lock) _Finished = true;
                        throw;
                    }
                    lock (_Lock) _Finished = true;
                    upload.Stop();
                    return;
                }
                finally
                {
                    lock (_Lock)
                    {
                        _Writing = false;
                        _WriteCts = null;
                    }
                }
            }
        }

        // After a failed write: whether a final response was or is about to be read.
        private async Task<bool> ResponseArrivedAsync(CancellationToken token)
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(ResponseWaitMs);
            while (true)
            {
                StartRead();
                Task changed;
                lock (_Lock)
                {
                    if (_State == ParseState.Final) return true;
                    if (_State == ParseState.Opaque || _ReadEnded || _ReadError != null) return false;
                    _Changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    changed = _Changed.Task;
                }
                try
                {
                    await changed.WaitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }

        // Read ahead for the body being written, unless a read is under way or nothing more needs to be known.
        private void StartRead()
        {
            lock (_Lock)
            {
                if (_InnerReadBusy || _ReadEnded || _ReadError != null || _State == ParseState.Final || _State == ParseState.Opaque) return;
                _InnerReadBusy = true;
            }
            _ = ReadAheadAsync();
        }

        private async Task ReadAheadAsync()
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadSize);
            try
            {
                int read = await _Inner.ReadAsync(buffer.AsMemory(0, ReadSize)).ConfigureAwait(false);
                CompleteRead(buffer.AsSpan(0, read));
            }
            catch (Exception e)
            {
                EndRead(e, false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        // True when a read by the transport is not the start of the response to a request with a body, so its bytes are
        // handed on as they are.
        private bool TryFinishPlainRead()
        {
            lock (_Lock)
            {
                bool plain = _Held.WrittenCount == 0 && _Ready == null && (_Upload == null || _State == ParseState.Final || _State == ParseState.Opaque);
                if (!plain) return false;
                _InnerReadBusy = false;
                SignalLocked();
                return true;
            }
        }

        // Whether part of the request is still to be written.
        private bool IsUnfinished()
        {
            return _Upload != null && (!_Upload.HandedOver || _Writing);
        }

        private void ResumeRead()
        {
            bool resume;
            lock (_Lock)
            {
                _InnerReadBusy = false;
                resume = IsUnfinished();
                SignalLocked();
            }
            if (resume) StartRead();
        }

        private void EndRead(Exception error, bool cancelled)
        {
            lock (_Lock)
            {
                _InnerReadBusy = false;
                if (!cancelled)
                {
                    ReleaseHeldLocked();
                    _ReadError = ExceptionDispatchInfo.Capture(error);
                }
                SignalLocked();
            }
        }

        // Take what a read got while a body is written: look for a final response, and make the bytes readable.
        private void CompleteRead(ReadOnlySpan<byte> data)
        {
            OriginUpload? stop = null;
            CancellationTokenSource? cancel = null;
            bool more;
            lock (_Lock)
            {
                _InnerReadBusy = false;
                if (data.Length == 0)
                {
                    ReleaseHeldLocked();
                    _ReadEnded = true;
                }
                else
                {
                    _Held.Write(data);
                    ParseLocked(ref stop);
                    if (stop != null) cancel = _WriteCts;
                }
                more = IsUnfinished() && !_ReadEnded && _State != ParseState.Final && _State != ParseState.Opaque;
                SignalLocked();
            }

            if (stop != null)
            {
                stop.Stop();
                TryCancel(cancel);
            }
            else if (more)
            {
                StartRead();
            }
        }

        private void ParseLocked(ref OriginUpload? stop)
        {
            while (_Held.WrittenCount > 0)
            {
                ReadOnlySpan<byte> held = _Held.WrittenSpan;
                if (_State == ParseState.Final || _State == ParseState.Opaque)
                {
                    ReleaseHeldLocked();
                    return;
                }

                int end = held.IndexOf((byte)'\n');
                if (end < 0)
                {
                    if (held.Length <= MaxLineLength) return;
                    _State = ParseState.Opaque;
                    continue;
                }

                ReadOnlySpan<byte> line = held.Slice(0, end + 1);
                bool close = false;
                if (_State == ParseState.InterimHeaders)
                {
                    if (line.Length <= 2 && line.TrimEnd("\r\n"u8).Length == 0) _State = ParseState.StatusLine;
                }
                else
                {
                    int status = StatusOf(line);
                    if (status >= 100 && status < 200 && status != 101)
                    {
                        _State = ParseState.InterimHeaders;
                    }
                    else if (status < 200)
                    {
                        _State = ParseState.Opaque;
                        continue;
                    }
                    else
                    {
                        _State = ParseState.Final;
                        if (IsUnfinished())
                        {
                            close = true;
                            if (status >= 400)
                            {
                                _Finished = true;
                                stop = _Upload;
                            }
                            else if (_WriteCts != null)
                            {
                                _WriteCts.CancelAfter(StallTimeoutMs);
                            }
                        }
                    }
                }

                MakeReadyLocked(line, close ? _ConnectionClose : default);
                DropHeldLocked(end + 1);
            }
        }

        // The status code of an HTTP/1.x status line, or 0.
        private static int StatusOf(ReadOnlySpan<byte> line)
        {
            if (line.Length < 12 || !line.StartsWith("HTTP/1."u8) || line[8] != (byte)' ') return 0;
            int status = 0;
            for (int i = 9; i < 12; i++)
            {
                if (line[i] < (byte)'0' || line[i] > (byte)'9') return 0;
                status = status * 10 + (line[i] - '0');
            }
            return status;
        }

        private void ReleaseHeldLocked()
        {
            if (_Held.WrittenCount == 0) return;
            MakeReadyLocked(_Held.WrittenSpan, default);
            _Held.ResetWrittenCount();
        }

        private void DropHeldLocked(int count)
        {
            byte[] rest = _Held.WrittenSpan.Slice(count).ToArray();
            _Held.ResetWrittenCount();
            _Held.Write(rest);
        }

        private void MakeReadyLocked(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
        {
            ReadOnlySpan<byte> old = _Ready == null ? default : _Ready.AsSpan(_ReadyOffset);
            byte[] ready = new byte[old.Length + first.Length + second.Length];
            old.CopyTo(ready);
            first.CopyTo(ready.AsSpan(old.Length));
            second.CopyTo(ready.AsSpan(old.Length + first.Length));
            _Ready = ready;
            _ReadyOffset = 0;
        }

        private void SignalLocked()
        {
            _Changed?.TrySetResult();
            _Changed = null;
        }

        private static void TryCancel(CancellationTokenSource? cts)
        {
            try
            {
                cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The write had already ended.
            }
        }

        #endregion
    }
}
