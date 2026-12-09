namespace Switchboard.Core.Services
{
    using Switchboard.Core.Analytics;

    /// <summary>
    /// What the event transform relay (plan item E5) has done so far, kept outside the relay so the caller can read it when
    /// the relay ends with an exception. Not thread-safe; one per stream.
    /// </summary>
    internal sealed class EventRelayProgress
    {
        #region Internal-Members

        /// <summary>
        /// Bytes read from the origin.
        /// </summary>
        internal long BytesRead;

        /// <summary>
        /// Bytes sent to the client (events as forwarded or changed by the transform; dropped events are not counted).
        /// </summary>
        internal long BytesSent;

        /// <summary>
        /// Events counted on the bytes sent to the client.
        /// </summary>
        internal SseEventCounter Events;

        #endregion
    }
}
