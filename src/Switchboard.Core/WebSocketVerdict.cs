#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Net.WebSockets;
    using System.Text;

    /// <summary>
    /// What an <see cref="IWebSocketInterceptor"/> does with one message: forward it unchanged
    /// (<see cref="Forward()"/>), forward a replacement (<see cref="Forward(byte[], WebSocketMessageType)"/>), drop it
    /// (<see cref="Drop"/>), answer the side it came from instead (<see cref="Reply(byte[], WebSocketMessageType)"/>), or
    /// close the connection (<see cref="Close"/>). Factories check their arguments, so every verdict they return is valid.
    /// Immutable and thread-safe; <see cref="Forward()"/> and <see cref="Drop"/> return shared instances.
    /// </summary>
    public sealed class WebSocketVerdict
    {
        #region Public-Members

        /// <summary>
        /// Longest close reason, in UTF-8 bytes (a close frame's payload is at most 125 bytes, two of them the code).
        /// </summary>
        public const int MaxCloseReasonBytes = 123;

        /// <summary>
        /// What to do.
        /// </summary>
        public WebSocketVerdictKindEnum Kind
        {
            get => _Kind;
        }

        /// <summary>
        /// The payload to send, for <see cref="WebSocketVerdictKindEnum.Replace"/> and
        /// <see cref="WebSocketVerdictKindEnum.Reply"/>. Null otherwise.
        /// </summary>
        public byte[]? Payload
        {
            get => _Payload;
        }

        /// <summary>
        /// Type of <see cref="Payload"/>: Text or Binary. Text for verdicts without a payload.
        /// </summary>
        public WebSocketMessageType MessageType
        {
            get => _MessageType;
        }

        /// <summary>
        /// Close code, for <see cref="WebSocketVerdictKindEnum.Close"/>. Zero otherwise.
        /// </summary>
        public int CloseCode
        {
            get => _CloseCode;
        }

        /// <summary>
        /// Close reason, for <see cref="WebSocketVerdictKindEnum.Close"/>. May be null.
        /// </summary>
        public string? CloseReason
        {
            get => _CloseReason;
        }

        #endregion

        #region Private-Members

        private static readonly WebSocketVerdict _Forward = new WebSocketVerdict(WebSocketVerdictKindEnum.Forward, null, WebSocketMessageType.Text, 0, null);
        private static readonly WebSocketVerdict _Drop = new WebSocketVerdict(WebSocketVerdictKindEnum.Drop, null, WebSocketMessageType.Text, 0, null);
        private static readonly UTF8Encoding _StrictUtf8 = new UTF8Encoding(false, true);

        private readonly WebSocketVerdictKindEnum _Kind;
        private readonly byte[]? _Payload;
        private readonly WebSocketMessageType _MessageType;
        private readonly int _CloseCode;
        private readonly string? _CloseReason;

        #endregion

        #region Constructors-and-Factories

        private WebSocketVerdict(WebSocketVerdictKindEnum kind, byte[]? payload, WebSocketMessageType messageType, int closeCode, string? closeReason)
        {
            _Kind = kind;
            _Payload = payload;
            _MessageType = messageType;
            _CloseCode = closeCode;
            _CloseReason = closeReason;
        }

        /// <summary>
        /// Send the message on unchanged.
        /// </summary>
        /// <returns>Verdict.</returns>
        public static WebSocketVerdict Forward()
        {
            return _Forward;
        }

        /// <summary>
        /// Send this payload on in place of the message.
        /// </summary>
        /// <param name="payload">Payload; may be empty. Kept by reference, so do not change it afterwards.</param>
        /// <param name="messageType">Text or Binary.</param>
        /// <returns>Verdict.</returns>
        /// <exception cref="ArgumentNullException">Thrown when payload is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the type is not Text or Binary.</exception>
        /// <exception cref="ArgumentException">Thrown when a Text payload is not valid UTF-8.</exception>
        public static WebSocketVerdict Forward(byte[] payload, WebSocketMessageType messageType)
        {
            CheckPayload(payload, messageType);
            return new WebSocketVerdict(WebSocketVerdictKindEnum.Replace, payload, messageType, 0, null);
        }

        /// <summary>
        /// Send this text on in place of the message, as a Text message.
        /// </summary>
        /// <param name="text">Text; may be empty.</param>
        /// <returns>Verdict.</returns>
        /// <exception cref="ArgumentNullException">Thrown when text is null.</exception>
        public static WebSocketVerdict Forward(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return new WebSocketVerdict(WebSocketVerdictKindEnum.Replace, Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, 0, null);
        }

        /// <summary>
        /// Discard the message.
        /// </summary>
        /// <returns>Verdict.</returns>
        public static WebSocketVerdict Drop()
        {
            return _Drop;
        }

        /// <summary>
        /// Discard the message and send this payload back to the side it came from: to the client for a client message,
        /// to the origin for an origin message.
        /// </summary>
        /// <param name="payload">Payload; may be empty. Kept by reference, so do not change it afterwards.</param>
        /// <param name="messageType">Text or Binary.</param>
        /// <returns>Verdict.</returns>
        /// <exception cref="ArgumentNullException">Thrown when payload is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the type is not Text or Binary.</exception>
        /// <exception cref="ArgumentException">Thrown when a Text payload is not valid UTF-8.</exception>
        public static WebSocketVerdict Reply(byte[] payload, WebSocketMessageType messageType)
        {
            CheckPayload(payload, messageType);
            return new WebSocketVerdict(WebSocketVerdictKindEnum.Reply, payload, messageType, 0, null);
        }

        /// <summary>
        /// Discard the message and send this text back to the side it came from, as a Text message.
        /// </summary>
        /// <param name="text">Text; may be empty.</param>
        /// <returns>Verdict.</returns>
        /// <exception cref="ArgumentNullException">Thrown when text is null.</exception>
        public static WebSocketVerdict Reply(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return new WebSocketVerdict(WebSocketVerdictKindEnum.Reply, Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, 0, null);
        }

        /// <summary>
        /// Close the connection: the client and the origin are both sent a close frame with this code and reason, and the
        /// message is discarded.
        /// </summary>
        /// <param name="code">Close code: 1000 to 1003, 1007 to 1011, or 3000 to 4999 (see <see cref="IsValidCloseCode"/>).</param>
        /// <param name="reason">Reason, at most <see cref="MaxCloseReasonBytes"/> UTF-8 bytes. Null sends none.</param>
        /// <returns>Verdict.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the code or the reason is not valid.</exception>
        public static WebSocketVerdict Close(int code, string? reason)
        {
            CheckClose(code, reason);
            return new WebSocketVerdict(WebSocketVerdictKindEnum.Close, null, WebSocketMessageType.Text, code, reason);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True for a close code an endpoint may send: 1000 to 1003, 1007 to 1011, or 3000 to 4999. 1004 to 1006 and 1015
        /// are reserved and never sent, 1012 to 1014 are not accepted by every client, and 1016 to 2999 are unassigned.
        /// </summary>
        /// <param name="code">Code.</param>
        /// <returns>True when the code may be sent.</returns>
        public static bool IsValidCloseCode(int code)
        {
            return (code >= 1000 && code <= 1003) || (code >= 1007 && code <= 1011) || (code >= 3000 && code <= 4999);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Check a close code and reason.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when either is not valid.</exception>
        internal static void CheckClose(int code, string? reason)
        {
            if (!IsValidCloseCode(code))
                throw new ArgumentOutOfRangeException(nameof(code), "Close code must be 1000 to 1003, 1007 to 1011, or 3000 to 4999.");
            if (reason != null && Encoding.UTF8.GetByteCount(reason) > MaxCloseReasonBytes)
                throw new ArgumentOutOfRangeException(nameof(reason), "Close reason must be at most " + MaxCloseReasonBytes + " UTF-8 bytes.");
        }

        #endregion

        #region Private-Methods

        private static void CheckPayload(byte[] payload, WebSocketMessageType messageType)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (messageType != WebSocketMessageType.Text && messageType != WebSocketMessageType.Binary)
                throw new ArgumentOutOfRangeException(nameof(messageType), "A message is Text or Binary.");
            if (messageType == WebSocketMessageType.Text)
            {
                try
                {
                    _StrictUtf8.GetCharCount(payload);
                }
                catch (DecoderFallbackException)
                {
                    throw new ArgumentException("A Text payload must be valid UTF-8.", nameof(payload));
                }
            }
        }

        #endregion
    }
}
