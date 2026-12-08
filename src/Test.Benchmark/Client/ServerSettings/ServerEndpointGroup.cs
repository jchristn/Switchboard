namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;

    /// <summary>
    /// <c>Unauthenticated</c> or <c>Authenticated</c> on an endpoint: route patterns per HTTP method.
    /// </summary>
    public class ServerEndpointGroup
    {
        /// <summary>
        /// Route patterns keyed by method, for example <c>GET: [ "/api/{*path}" ]</c>. Never null.
        /// </summary>
        public Dictionary<string, List<string>> ParameterizedUrls { get; set; } = new Dictionary<string, List<string>>();
    }
}
