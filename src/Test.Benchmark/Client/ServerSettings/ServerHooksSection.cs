namespace Test.Benchmark.Client.ServerSettings
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// An endpoint's <c>Hooks</c> policy in <c>sb.json</c>, as far as the hook arms need it. Fields left null are left
    /// out of the file, so Switchboard's defaults apply.
    /// </summary>
    public class ServerHooksSection
    {
        /// <summary>
        /// Decision handler key. Null for none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DecisionHandler { get; set; } = null;

        /// <summary>
        /// Largest request body buffered for the decision hook. Null keeps the default (0, never buffered).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? DecisionBodyLimitBytes { get; set; } = null;

        /// <summary>
        /// Whether a decision may ask for a request body filter (7.3.0). Null keeps the default (false).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? RequestBodyFilter { get; set; } = null;

        /// <summary>
        /// WebSocket interceptor key. Null for none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? WebSocketInterceptor { get; set; } = null;
    }
}
