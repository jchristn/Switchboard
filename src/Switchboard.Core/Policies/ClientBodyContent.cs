#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Request content that streams a client's upload to an origin as it arrives, without buffering it.
    /// With no known length (a chunked upload, a gRPC stream, or a body decoded as it is forwarded), HTTP/1.1 sends it
    /// chunked and HTTP/2 and HTTP/3 send it as DATA frames. With a known length (a large body that declared its
    /// Content-Length), the origin receives the same Content-Length, and the transport fails the request if the
    /// client sends fewer bytes.
    /// <see cref="Started"/> tells whether any of the client's body was read, which decides whether a failed
    /// attempt can be retried on another origin. With a size limit, the upload stops with a
    /// <see cref="RequestBodyTooLargeException"/> as soon as the bytes read pass it, so a streamed body (which has no
    /// declared length to check up front) is held to the endpoint's limit too.
    /// </summary>
    public sealed class ClientBodyContent : HttpContent
    {
        #region Public-Members

        /// <summary>
        /// True once the content began reading the client's body. After that the body cannot be sent again.
        /// </summary>
        public bool Started => Volatile.Read(ref _Started) != 0;

        /// <summary>
        /// True once the client's body passed the size limit and the upload was stopped.
        /// </summary>
        public bool LimitExceeded => Volatile.Read(ref _LimitExceeded) != 0;

        /// <summary>
        /// Bytes of the client's body read so far.
        /// </summary>
        public long BytesRead => Interlocked.Read(ref _BytesRead);

        /// <summary>
        /// True when the body could not be decoded (see <see cref="RequestDecompressor.Streamed"/>); nothing after
        /// the bad data reached the origin.
        /// </summary>
        public bool Malformed => Volatile.Read(ref _Malformed) != 0;

        /// <summary>
        /// True once the client's whole body was written to the origin.
        /// </summary>
        public bool Completed => Volatile.Read(ref _Completed) != 0;

        /// <summary>
        /// Invoked once, when the first read of the client's body begins. The gateway uses it to stop the response
        /// headers timer while the upload is in progress, so a large upload is limited by the idle timeout only.
        /// </summary>
        public Action? OnStarted { get; set; } = null;

        /// <summary>
        /// Invoked once, after the client's whole body was written to the origin. The gateway uses it to start the
        /// response headers timer.
        /// </summary>
        public Action? OnCompleted { get; set; } = null;

        /// <summary>
        /// The request body filter run the body passes through on its way to the origin (plan item SB-12), or null for
        /// none. Set before the content is sent.
        /// </summary>
        internal RequestBodyFilterRun? Filter { get; set; } = null;

        /// <summary>
        /// The body's state on the origin connection (7.6.1), or null when an early response is not watched for. When the
        /// origin answers before the whole body was sent, no more of the client's body is read. Set before the content is sent.
        /// </summary>
        internal OriginUpload? Upload { get; set; } = null;

        /// <summary>
        /// A read of the client's body that was under way when the body stopped (7.6.1); null when there is none. It must
        /// end (see <see cref="CancelReads"/>) before anything else reads the client's body.
        /// </summary>
        internal Task<(byte[]? Data, bool IsFinal)>? PendingRead => Volatile.Read(ref _PendingRead);

        /// <summary>
        /// Completes when the content reads no more of the client's body, apart from <see cref="PendingRead"/>.
        /// </summary>
        internal Task Ended => _Ended.Task;

        #endregion

        #region Private-Members

        private readonly Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> _ReadChunk;
        private readonly long _MaxBytes;
        private int _Started = 0;
        private int _LimitExceeded = 0;
        private int _Malformed = 0;
        private long _BytesRead = 0;
        private int _Completed = 0;
        private readonly long _KnownLength;
        private static readonly byte[] _Filler = new byte[1048576];
        private readonly CancellationTokenSource _ReadCts = new CancellationTokenSource();
        private readonly CancellationTokenSource _WriteCts = new CancellationTokenSource();
        private readonly TaskCompletionSource _Abandoned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _Ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task<(byte[]? Data, bool IsFinal)>? _PendingRead = null;
        private long _BytesWritten = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a chunk reader.
        /// </summary>
        /// <param name="readChunk">Returns the client's next chunk and whether it is the last one.</param>
        /// <param name="maxBytes">Most bytes the body may have; 0 or less is no limit.</param>
        /// <param name="knownLength">The body's length when the client declared it, sent to the origin as
        /// Content-Length; -1 when unknown.</param>
        /// <exception cref="ArgumentNullException">Thrown when readChunk is null.</exception>
        public ClientBodyContent(Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> readChunk, long maxBytes = 0, long knownLength = -1)
        {
            _ReadChunk = readChunk ?? throw new ArgumentNullException(nameof(readChunk));
            _MaxBytes = maxBytes;
            _KnownLength = knownLength < 0 ? -1 : knownLength;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Stop reading the client's body and writing to the origin: the rest is not wanted. The send ends as a failed one,
        /// also when a write waits for an HTTP/2 origin that takes nothing more. Idempotent.
        /// </summary>
        internal void Abandon()
        {
            _Abandoned.TrySetResult();
            _WriteCts.Cancel();
        }

        /// <summary>
        /// Cancel a read of the client's body that is still under way. Idempotent.
        /// </summary>
        internal void CancelReads()
        {
            _ReadCts.Cancel();
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            return SerializeToStreamAsync(stream, context, CancellationToken.None);
        }

        /// <inheritdoc />
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _Started, 1) != 0)
                throw new InvalidOperationException("The client's request body was already sent and cannot be sent again.");
            OnStarted?.Invoke();

            // Reads have a token of their own, so one still under way when the send ends is not cancelled with it: the rest
            // of the client's body may have to be read from where it stands.
            using CancellationTokenRegistration reads = cancellationToken.UnsafeRegister(state => ((CancellationTokenSource)state!).Cancel(), _ReadCts);
            using CancellationTokenRegistration writes = cancellationToken.UnsafeRegister(state => ((CancellationTokenSource)state!).Cancel(), _WriteCts);
            try
            {
                if (Filter != null) await SerializeFilteredAsync(stream, Filter, cancellationToken).ConfigureAwait(false);
                else await SerializeDirectAsync(stream).ConfigureAwait(false);
            }
            catch (RequestBodyStoppedException) when (Upload != null && Upload.Stopped)
            {
                await FinishStoppedAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _Ended.TrySetResult();
            }
        }

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = _KnownLength;
            return _KnownLength >= 0;
        }

        #endregion

        #region Private-Methods

        private async Task SerializeDirectAsync(Stream stream)
        {
            while (true)
            {
                (byte[]? data, bool isFinal) = await ReadClientAsync().ConfigureAwait(false);
                if (data != null && data.Length > 0)
                {
                    long total = Interlocked.Add(ref _BytesRead, data.Length);
                    if (_MaxBytes > 0 && total > _MaxBytes)
                    {
                        // Nothing past the limit reaches the origin.
                        Volatile.Write(ref _LimitExceeded, 1);
                        throw new RequestBodyTooLargeException(_MaxBytes, total);
                    }

                    await WriteOriginAsync(stream, data).ConfigureAwait(false);
                }
                if (isFinal || data == null) break;
            }

            Complete();
        }

        private void Complete()
        {
            Volatile.Write(ref _Completed, 1);
            Upload?.MarkHandedOver();
            OnCompleted?.Invoke();
        }

        // The client's next chunk. Stops waiting for it, leaving the read under way, when the rest of the body is not wanted.
        private async Task<(byte[]? Data, bool IsFinal)> ReadClientAsync()
        {
            Task<(byte[]? Data, bool IsFinal)> read = _ReadChunk(_ReadCts.Token);
            if (!read.IsCompleted)
            {
                if (Upload != null) await Task.WhenAny(read, _Abandoned.Task, Upload.StoppedTask).ConfigureAwait(false);
                else await Task.WhenAny(read, _Abandoned.Task).ConfigureAwait(false);

                if (!read.IsCompleted)
                {
                    Volatile.Write(ref _PendingRead, read);
                    // Whoever waits for the read sees how it ended; nobody has to.
                    _ = read.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    throw new RequestBodyStoppedException();
                }
            }

            try
            {
                return await read.ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                Volatile.Write(ref _Malformed, 1);
                throw;
            }
        }

        private async Task WriteOriginAsync(Stream stream, ReadOnlyMemory<byte> data)
        {
            try
            {
                await stream.WriteAsync(data, _WriteCts.Token).ConfigureAwait(false);
                await stream.FlushAsync(_WriteCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_Abandoned.Task.IsCompleted)
            {
                throw new RequestBodyStoppedException();
            }
            Interlocked.Add(ref _BytesWritten, data.Length);
            if (_Abandoned.Task.IsCompleted) throw new RequestBodyStoppedException();
            // The last byte of a body may have been written when the origin's answer came: such a body is complete.
            if (Upload != null && Upload.Stopped && (_KnownLength < 0 || Interlocked.Read(ref _BytesWritten) < _KnownLength)) throw new RequestBodyStoppedException();
        }

        // 7.6.1: the origin answered before the whole body was sent, and the connection discards what is still written. The
        // transport reads the response only after a body of the declared length, so the missing bytes are made up; none of
        // them leaves this process.
        private async Task FinishStoppedAsync(Stream stream, CancellationToken cancellationToken)
        {
            if (_KnownLength >= 0)
            {
                long missing = _KnownLength - Interlocked.Read(ref _BytesWritten);
                while (missing > 0)
                {
                    int count = (int)Math.Min(missing, _Filler.Length);
                    await stream.WriteAsync(_Filler.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    missing -= count;
                }
            }
            OnCompleted?.Invoke();
        }

        // SB-12: the client's body (counted against the limit, as without a filter) goes through the filter, and the
        // filter's output to the origin. A failure of either stops the send, so the origin never gets the end of the body.
        private async Task SerializeFilteredAsync(Stream stream, RequestBodyFilterRun filter, CancellationToken cancellationToken)
        {
            RequestBodyFilterInput input = new RequestBodyFilterInput(async token =>
            {
                (byte[]? data, bool isFinal) = await ReadClientAsync().ConfigureAwait(false);
                if (data != null && data.Length > 0)
                {
                    long total = Interlocked.Add(ref _BytesRead, data.Length);
                    if (_MaxBytes > 0 && total > _MaxBytes)
                    {
                        Volatile.Write(ref _LimitExceeded, 1);
                        throw new RequestBodyTooLargeException(_MaxBytes, total);
                    }
                }
                return (data, isFinal);
            });

            try
            {
                await filter.RunAsync(input, async (data, token) => await WriteOriginAsync(stream, data).ConfigureAwait(false), false, cancellationToken).ConfigureAwait(false);
            }
            catch (RequestBodyTooLargeException)
            {
                // The client's bytes or (Transform) the filter's output passed the limit.
                Volatile.Write(ref _LimitExceeded, 1);
                throw;
            }

            Complete();
        }

        #endregion
    }
}
