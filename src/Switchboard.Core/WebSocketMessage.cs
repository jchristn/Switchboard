#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Net.WebSockets;
    using System.Text;

    /// <summary>
    /// One complete WebSocket message handed to an <see cref="IWebSocketInterceptor"/>: a text or binary message,
    /// reassembled from its fragments. The payload lives in a pooled buffer that Switchboard reuses once the
    /// interceptor's verdict is in, so copy it (<see cref="ReadOnlyMemory{T}.ToArray"/>) to keep it. Not thread-safe.
    /// </summary>
    public sealed class WebSocketMessage
    {
        #region Public-Members

        /// <summary>
        /// Which way the message travels.
        /// </summary>
        public WebSocketMessageDirectionEnum Direction
        {
            get => _Direction;
        }

        /// <summary>
        /// <see cref="WebSocketMessageType.Text"/> or <see cref="WebSocketMessageType.Binary"/>.
        /// </summary>
        public WebSocketMessageType MessageType
        {
            get => _MessageType;
        }

        /// <summary>
        /// The payload. Valid only until the interceptor's task completes. May be empty.
        /// </summary>
        public ReadOnlyMemory<byte> Payload
        {
            get => _Payload;
        }

        /// <summary>
        /// Payload length in bytes.
        /// </summary>
        public int Length
        {
            get => _Payload.Length;
        }

        #endregion

        #region Private-Members

        private readonly WebSocketMessageDirectionEnum _Direction;
        private readonly WebSocketMessageType _MessageType;
        private readonly ReadOnlyMemory<byte> _Payload;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="direction">Direction.</param>
        /// <param name="messageType">Text or Binary.</param>
        /// <param name="payload">Payload.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the message type is not Text or Binary.</exception>
        public WebSocketMessage(WebSocketMessageDirectionEnum direction, WebSocketMessageType messageType, ReadOnlyMemory<byte> payload)
        {
            if (messageType != WebSocketMessageType.Text && messageType != WebSocketMessageType.Binary)
                throw new ArgumentOutOfRangeException(nameof(messageType), "A message is Text or Binary.");
            _Direction = direction;
            _MessageType = messageType;
            _Payload = payload;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The payload decoded as UTF-8. Text messages are valid UTF-8 (the WebSocket protocol requires it); a binary
        /// payload that is not valid UTF-8 decodes with replacement characters.
        /// </summary>
        /// <returns>Text. Never null.</returns>
        public string GetText()
        {
            return Encoding.UTF8.GetString(_Payload.Span);
        }

        #endregion
    }
}
