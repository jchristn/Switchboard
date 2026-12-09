namespace Test.Benchmark.Load
{
    using System;

    /// <summary>
    /// One WebSocket target of <c>load --protocol websocket</c>: a <c>ws://</c> URL and the stub group that must answer
    /// the upgrade.
    /// </summary>
    public class WebSocketLoadTarget
    {
        /// <summary>
        /// The <c>ws://</c> URL. Never null.
        /// </summary>
        public Uri Url { get; set; } = new Uri("ws://127.0.0.1/");

        /// <summary>
        /// Stub group expected in the 101's <c>X-Stub-Group</c> header. Never null.
        /// </summary>
        public string ExpectedGroup { get; set; } = "";
    }
}
