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
    /// One request body on its way to an HTTP/1.1 origin, shared between the request's content and the origin connection
    /// (<see cref="EarlyResponseStream"/>): the content says when the whole body was handed over, and the connection says when
    /// the origin answered early and no more of the body is wanted. Thread-safe.
    /// </summary>
    internal sealed class OriginUpload
    {
        #region Internal-Members

        /// <summary>
        /// The body being sent on this execution flow; null outside a request with a body. The transport writes an HTTP/1.1
        /// request on the flow that sent it, which is how a pooled connection finds the body it is carrying.
        /// </summary>
        internal static readonly AsyncLocal<OriginUpload?> Current = new AsyncLocal<OriginUpload?>();

        /// <summary>
        /// True when the body comes from the client as it is sent, so writes may be far apart.
        /// </summary>
        internal bool Streamed { get; }

        /// <summary>
        /// True once the whole body was handed to the transport.
        /// </summary>
        internal bool HandedOver => Volatile.Read(ref _HandedOver) != 0;

        /// <summary>
        /// True once the origin answered and the rest of the body is not wanted. What is still written goes nowhere.
        /// </summary>
        internal bool Stopped => _Stopped.Task.IsCompleted;

        /// <summary>
        /// Completes when <see cref="Stopped"/> becomes true.
        /// </summary>
        internal Task StoppedTask => _Stopped.Task;

        #endregion

        #region Private-Members

        private readonly TaskCompletionSource _Stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _HandedOver = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="streamed">True when the body comes from the client as it is sent.</param>
        internal OriginUpload(bool streamed)
        {
            Streamed = streamed;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Note that the whole body was handed to the transport.
        /// </summary>
        internal void MarkHandedOver()
        {
            Volatile.Write(ref _HandedOver, 1);
        }

        /// <summary>
        /// Stop the body: the origin answered without wanting the rest. Idempotent.
        /// </summary>
        internal void Stop()
        {
            _Stopped.TrySetResult();
        }

        #endregion
    }

    /// <summary>
    /// Thrown inside a request body when the rest of it is not wanted, to stop reading the client. Internal to the gateway.
    /// </summary>
    internal sealed class RequestBodyStoppedException : Exception
    {
        internal RequestBodyStoppedException()
            : base("The origin answered before the request body ended.")
        {
        }
    }

    /// <summary>
    /// A request body in memory that tells its <see cref="OriginUpload"/> when it was handed to the transport.
    /// </summary>
    internal sealed class BufferedBodyContent : ByteArrayContent
    {
        #region Internal-Members

        /// <summary>
        /// The body's state on the origin connection, or null. Set before the content is sent.
        /// </summary>
        internal OriginUpload? Upload { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly ReadOnlyMemory<byte> _Body;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="body">The body.</param>
        internal BufferedBodyContent(byte[] body)
            : base(body)
        {
            _Body = body;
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
            await stream.WriteAsync(_Body, cancellationToken).ConfigureAwait(false);
            Upload?.MarkHandedOver();
        }

        #endregion
    }
}
