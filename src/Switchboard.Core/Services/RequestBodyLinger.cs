#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Buffers;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using WatsonWebserver.Core;

    /// <summary>
    /// Reads and discards what an HTTP/1.1 client still sends of a body that no longer goes to an origin (7.6.1), so the
    /// client reads its response instead of seeing the connection reset. Starts when constructed, once the origin's content
    /// stopped reading. While the response is being sent nothing limits it but the client (every byte is discarded);
    /// <see cref="FinishAsync"/> gives the client a bounded time and number of bytes more.
    /// </summary>
    internal sealed class RequestBodyLinger
    {
        #region Private-Members

        private readonly HttpContextBase _Context;
        private readonly ClientBodyContent _Body;
        private readonly CancellationTokenSource _Cts;
        private readonly int _LimitMs;
        private readonly long _LimitBytes;
        private readonly Task _Task;
        private long _Discarded = 0;
        private long _StopAt = Int64.MaxValue;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="body">The streamed body.</param>
        /// <param name="clientToken">Cancelled when the client goes away.</param>
        /// <param name="limitMs">Longest time to read after the response was sent, in milliseconds.</param>
        /// <param name="limitBytes">Most bytes to read after the response was sent.</param>
        internal RequestBodyLinger(HttpContextBase ctx, ClientBodyContent body, CancellationToken clientToken, int limitMs, long limitBytes)
        {
            _Context = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _Body = body ?? throw new ArgumentNullException(nameof(body));
            _Cts = CancellationTokenSource.CreateLinkedTokenSource(clientToken);
            _LimitMs = limitMs;
            _LimitBytes = limitBytes;
            _Task = RunAsync();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read what the client still sends until its body ends, it closes the connection, or a limit is reached. Nothing
        /// reads the client's body afterwards.
        /// </summary>
        /// <param name="open">False to stop at once (the client connection is closed already).</param>
        /// <returns>Task.</returns>
        internal async Task FinishAsync(bool open)
        {
            // Ends a send that still runs (an HTTP/2 origin takes the body while its response is relayed).
            _Body.Abandon();
            Interlocked.Exchange(ref _StopAt, Interlocked.Read(ref _Discarded) + _LimitBytes);
            if (open) _Cts.CancelAfter(_LimitMs);
            else _Cts.Cancel();
            await _Task.ConfigureAwait(false);
            _Body.CancelReads();
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task RunAsync()
        {
            byte[]? buffer = null;
            try
            {
                // One read of the client's body at a time.
                await _Body.Ended.WaitAsync(_Cts.Token).ConfigureAwait(false);
                if (_Body.Completed) return;
                if (_Body.PendingRead != null && (await _Body.PendingRead.WaitAsync(_Cts.Token).ConfigureAwait(false)).IsFinal) return;

                if (!_Context.Request.ChunkedTransfer) buffer = ArrayPool<byte>.Shared.Rent(65536);
                while (Interlocked.Read(ref _Discarded) < Interlocked.Read(ref _StopAt))
                {
                    if (buffer == null)
                    {
                        Chunk chunk = await _Context.Request.ReadChunk(_Cts.Token).ConfigureAwait(false);
                        if (chunk == null) return;
                        Interlocked.Add(ref _Discarded, chunk.Data?.Length ?? 0);
                        if (chunk.IsFinal) return;
                    }
                    else
                    {
                        int read = await _Context.Request.Data.ReadAsync(buffer.AsMemory(), _Cts.Token).ConfigureAwait(false);
                        if (read <= 0) return;
                        Interlocked.Add(ref _Discarded, read);
                    }
                }
            }
            catch (Exception)
            {
                // The client stopped, went away, or took too long: the connection closes.
            }
            finally
            {
                if (buffer != null) ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        #endregion
    }
}
