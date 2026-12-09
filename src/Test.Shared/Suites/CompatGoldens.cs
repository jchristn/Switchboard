namespace Test.Shared
{
    /// <summary>
    /// Goldens of the Compat suite (<see cref="CompatSuites"/>), recorded from Switchboard 7.0.1. A message head is the start
    /// line and one <c>Name: value</c> line per header in wire order, joined with <c>\n</c>; <c>{name}</c> placeholders are
    /// filled in from the run (ports, nonces, the selected origin) and <c>&lt;masked&gt;</c> marks a normalized value
    /// (<see cref="Harness.CompatWire"/>). A body golden is the exact body text. Change a golden only for a change of behavior
    /// approved for 7.0.1 configurations, and say why in the commit.
    /// <para>
    /// The <c>access-control-*</c> headers in <see cref="GrpcClient"/> are the gRPC origin's own (a Watson server with its
    /// stock default headers), relayed like any origin header because no CORS policy is enabled; the gateway adds none over
    /// HTTP/2 (<c>V71Int_Fixes</c>, <c>GrpcNoCorsFromGateway</c> and <c>GrpcOriginCorsRelayed</c>).
    /// </para>
    /// <para>
    /// Changed in 7.1.0: <see cref="HeadClient"/> (a proxied HEAD relays the origin's <c>Content-Length</c>).
    /// </para>
    /// </summary>
    public static class CompatGoldens
    {
        /// <summary>
        /// Golden: affinity pinned client.
        /// </summary>
        public const string AffinityPinnedClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 82\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: {origin}\n"
            + "x-sb-origin-id: {origin}\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: affinity pinned origin.
        /// </summary>
        public const string AffinityPinnedOrigin =
            "GET /c/affinity/again-3 HTTP/1.1\n"
            + "Host: 127.0.0.1:{originPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Cookie: {cookie}";

        /// <summary>
        /// Golden: plain get origin.
        /// </summary>
        public const string PlainGetOrigin =
            "GET /c/plain/get/42?b=2&a=1&a=3 HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Accept: application/json\n"
            + "User-Agent: compat-client/1.0\n"
            + "X-Custom: one,two\n"
            + "Cookie: session=abc; theme=dark\n"
            + "Upgrade-Insecure-Requests: 1";

        /// <summary>
        /// Golden: plain get client.
        /// </summary>
        public const string PlainGetClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 90\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: post content length origin.
        /// </summary>
        public const string PostContentLengthOrigin =
            "POST /c/plain/post-cl HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Content-Type: application/octet-stream\n"
            + "Content-Length: 512";

        /// <summary>
        /// Golden: post content length client.
        /// </summary>
        public const string PostContentLengthClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 82\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: post chunked origin.
        /// </summary>
        public const string PostChunkedOrigin =
            "POST /c/plain/post-chunked HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Transfer-Encoding: chunked\n"
            + "Content-Type: text/plain";

        /// <summary>
        /// Golden: post chunked client.
        /// </summary>
        public const string PostChunkedClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 86\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: put origin.
        /// </summary>
        public const string PutOrigin =
            "PUT /c/plain/methods/put HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 17";

        /// <summary>
        /// Golden: put client.
        /// </summary>
        public const string PutClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 84\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: patch origin.
        /// </summary>
        public const string PatchOrigin =
            "PATCH /c/plain/methods/patch HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Content-Type: application/merge-patch+json\n"
            + "Content-Length: 17";

        /// <summary>
        /// Golden: patch client.
        /// </summary>
        public const string PatchClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 88\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: delete origin.
        /// </summary>
        public const string DeleteOrigin =
            "DELETE /c/plain/methods/delete HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: delete client.
        /// </summary>
        public const string DeleteClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 89\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: head origin.
        /// </summary>
        public const string HeadOrigin =
            "HEAD /c/plain/head HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: head client. Changed in 7.1.0 (fix, <c>V71Int_Fixes</c>): 7.0.1 answered <c>Content-Length: 0</c>; the
        /// gateway now relays the origin's <c>Content-Length</c> on HEAD (RFC 9110 section 9.3.2), here the length of the
        /// origin's body for this request.
        /// </summary>
        public const string HeadClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 77\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: chunked origin.
        /// </summary>
        public const string ChunkedOrigin =
            "GET /c/plain/stream/chunked HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: chunked client.
        /// </summary>
        public const string ChunkedClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: text/plain\n"
            + "Transfer-Encoding: chunked\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: sse origin.
        /// </summary>
        public const string SseOrigin =
            "GET /c/plain/events/sse HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Accept: text/event-stream\n"
            + "Last-Event-ID: 7";

        /// <summary>
        /// Golden: sse client.
        /// </summary>
        public const string SseClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: text/event-stream\n"
            + "Transfer-Encoding: chunked\n"
            + "Date: <masked>\n"
            + "Cache-Control: no-cache\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: web socket origin.
        /// </summary>
        public const string WebSocketOrigin =
            "GET /c/plain/socket/ws?room=1 HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "Upgrade: websocket\n"
            + "Connection: Upgrade\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\n"
            + "Sec-WebSocket-Version: 13\n"
            + "Sec-WebSocket-Protocol: chat\n"
            + "Origin: https://app.example";

        /// <summary>
        /// Golden: web socket client.
        /// </summary>
        public const string WebSocketClient =
            "HTTP/1.1 101 Switching Protocols\n"
            + "Upgrade: websocket\n"
            + "Connection: Upgrade\n"
            + "Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: body too large client.
        /// </summary>
        public const string BodyTooLargeClient =
            "HTTP/1.1 413 Payload too Large\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 178\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: body too large body.
        /// </summary>
        public const string BodyTooLargeBody =
            "{\n"
            + "  \"Error\": \"TooLarge\",\n"
            + "  \"Message\": \"The size of your request exceeds the maximum allowed by this server.\",\n"
            + "  \"StatusCode\": 413,\n"
            + "  \"Description\": \"Your request was too large\"\n"
            + "}";

        /// <summary>
        /// Golden: no endpoint client.
        /// </summary>
        public const string NoEndpointClient =
            "HTTP/1.1 400 Bad Request\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 204\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: no endpoint body.
        /// </summary>
        public const string NoEndpointBody =
            "{\n"
            + "  \"Error\": \"BadRequest\",\n"
            + "  \"Message\": \"We were unable to discern your request.  Please check your URL, query, and request body.\",\n"
            + "  \"StatusCode\": 400,\n"
            + "  \"Description\": \"No matching API endpoint found\"\n"
            + "}";

        /// <summary>
        /// Golden: rewrite origin.
        /// </summary>
        public const string RewriteOrigin =
            "GET /internal/v2/users/7?expand=roles HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: rewrite client.
        /// </summary>
        public const string RewriteClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 96\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: hosts origin.
        /// </summary>
        public const string HostsOrigin =
            "GET /c/hosts/one HTTP/1.1\n"
            + "Host: 127.0.0.1:{originBPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: compat.example:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: hosts client.
        /// </summary>
        public const string HostsClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 75\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-b\n"
            + "x-sb-origin-id: compat-b\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: match blue origin.
        /// </summary>
        public const string MatchBlueOrigin =
            "GET /c/match/blue HTTP/1.1\n"
            + "Host: 127.0.0.1:{originBPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Tenant: blue";

        /// <summary>
        /// Golden: match blue client.
        /// </summary>
        public const string MatchBlueClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 76\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-b\n"
            + "x-sb-origin-id: compat-b\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: match default origin.
        /// </summary>
        public const string MatchDefaultOrigin =
            "GET /c/match/plain HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Tenant: red";

        /// <summary>
        /// Golden: match default client.
        /// </summary>
        public const string MatchDefaultClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 77\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: header rules origin.
        /// </summary>
        public const string HeaderRulesOrigin =
            "GET /c/headers/rules HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Multi: first,second\n"
            + "X-Added: listener=default endpoint=compat-headers";

        /// <summary>
        /// Golden: header rules client.
        /// </summary>
        public const string HeaderRulesClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 79\n"
            + "Date: <masked>\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Resp-Rule: origin=compat-a\n"
            + "Connection: close";

        /// <summary>
        /// Golden: rate limit origin.
        /// </summary>
        public const string RateLimitOrigin =
            "GET /c/ratelimit/{key}/1 HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Client-Key: {key}";

        /// <summary>
        /// Golden: rate limit first client.
        /// </summary>
        public const string RateLimitFirstClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 90\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "RateLimit-Limit: 2\n"
            + "RateLimit-Remaining: 1\n"
            + "RateLimit-Reset: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: rate limit second client.
        /// </summary>
        public const string RateLimitSecondClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 90\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "RateLimit-Limit: 2\n"
            + "RateLimit-Remaining: 0\n"
            + "RateLimit-Reset: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: rate limit rejected client.
        /// </summary>
        public const string RateLimitRejectedClient =
            "HTTP/1.1 429 Too Many Requests\n"
            + "Content-Type: application/json\n"
            + "Content-Length: <masked>\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Retry-After: <masked>\n"
            + "RateLimit-Limit: 2\n"
            + "RateLimit-Remaining: 0\n"
            + "RateLimit-Reset: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: rate limit rejected body.
        /// </summary>
        public const string RateLimitRejectedBody =
            "{\n"
            + "  \"Error\": \"SlowDown\",\n"
            + "  \"Message\": \"You have exceeded the allowed request rate. Please slow down and retry.\",\n"
            + "  \"StatusCode\": 429,\n"
            + "  \"Description\": \"Rate limit exceeded; retry after <masked> second(s)\"\n"
            + "}";

        /// <summary>
        /// Golden: cors preflight client.
        /// </summary>
        public const string CorsPreflightClient =
            "HTTP/1.1 204 No Content\n"
            + "Date: <masked>\n"
            + "Vary: Origin, Access-Control-Request-Method, Access-Control-Request-Headers\n"
            + "Access-Control-Allow-Origin: https://app.example\n"
            + "Access-Control-Allow-Methods: GET\n"
            + "Access-Control-Allow-Headers: X-Custom\n"
            + "Access-Control-Allow-Credentials: true\n"
            + "Access-Control-Max-Age: 600\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: cors origin.
        /// </summary>
        public const string CorsOrigin =
            "GET /c/cors/data HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Origin: https://app.example\n"
            + "X-Custom: yes";

        /// <summary>
        /// Golden: cors client.
        /// </summary>
        public const string CorsClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 75\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Vary: Origin\n"
            + "Access-Control-Allow-Origin: https://app.example\n"
            + "Access-Control-Allow-Credentials: true\n"
            + "Access-Control-Expose-Headers: X-Origin-Name\n"
            + "Connection: close";

        /// <summary>
        /// Golden: affinity first client.
        /// </summary>
        public const string AffinityFirstClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 80\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: {origin}\n"
            + "x-sb-origin-id: {origin}\n"
            + "x-sb-request-id: <masked>\n"
            + "Set-Cookie: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: api key origin.
        /// </summary>
        public const string ApiKeyOrigin =
            "GET /c/apikey/ok HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "x-sb-auth-context: eyJBdXRoZW50aWNhdGlvbiI6eyJSZXN1bHQiOiJTdWNjZXNzIn0sIkF1dGhvcml6YXRpb24iOnsiUmVzdWx0IjoiU3VjY2VzcyJ9LCJJZGVudGl0eSI6ImNvbXBhdCIsIk1ldGhvZCI6IkFwaUtleSJ9";

        /// <summary>
        /// Golden: api key client.
        /// </summary>
        public const string ApiKeyClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 75\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: api key denied client.
        /// </summary>
        public const string ApiKeyDeniedClient =
            "HTTP/1.1 401 Unauthorized\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 161\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: api key denied body.
        /// </summary>
        public const string ApiKeyDeniedBody =
            "{\n"
            + "  \"Error\": \"AuthenticationFailed\",\n"
            + "  \"Message\": \"Your authentication material was not accepted.\",\n"
            + "  \"StatusCode\": 401,\n"
            + "  \"Description\": \"API key is missing.\"\n"
            + "}";

        /// <summary>
        /// Golden: jwt origin.
        /// </summary>
        public const string JwtOrigin =
            "GET /c/jwt/ok HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "x-sb-auth-context: eyJBdXRoZW50aWNhdGlvbiI6eyJSZXN1bHQiOiJTdWNjZXNzIn0sIkF1dGhvcml6YXRpb24iOnsiUmVzdWx0IjoiU3VjY2VzcyJ9LCJJZGVudGl0eSI6ImFsaWNlIiwiTWV0aG9kIjoiSnd0IiwiQ2xhaW1zIjp7ImV4cCI6IjQwNzA5MDg4MDAiLCJzdWIiOiJhbGljZSJ9fQ==\n"
            + "Authorization: Bearer {jwt}\n"
            + "X-User: alice";

        /// <summary>
        /// Golden: jwt client.
        /// </summary>
        public const string JwtClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 72\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: jwt denied client.
        /// </summary>
        public const string JwtDeniedClient =
            "HTTP/1.1 401 Unauthorized\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 166\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "WWW-Authenticate: Bearer\n"
            + "Connection: close";

        /// <summary>
        /// Golden: jwt denied body.
        /// </summary>
        public const string JwtDeniedBody =
            "{\n"
            + "  \"Error\": \"AuthenticationFailed\",\n"
            + "  \"Message\": \"Your authentication material was not accepted.\",\n"
            + "  \"StatusCode\": 401,\n"
            + "  \"Description\": \"Bearer token is missing.\"\n"
            + "}";

        /// <summary>
        /// Golden: legacy origin.
        /// </summary>
        public const string LegacyOrigin =
            "GET /c/legacy/ok HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "x-sb-auth-context: eyJBdXRoZW50aWNhdGlvbiI6eyJSZXN1bHQiOiJTdWNjZXNzIiwiTWV0YWRhdGEiOnsiQXV0aGVudGljYXRlZCI6InRydWUifX0sIkF1dGhvcml6YXRpb24iOnsiUmVzdWx0IjoiU3VjY2VzcyIsIk1ldGFkYXRhIjp7IkF1dGhvcml6ZWQiOiJ0cnVlIn19LCJNZXRhZGF0YSI6eyJBbGxvdyI6InRydWUifX0=\n"
            + "Authorization: Basic Y29tcGF0OmNvbXBhdA==";

        /// <summary>
        /// Golden: legacy client.
        /// </summary>
        public const string LegacyClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 75\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: legacy denied client.
        /// </summary>
        public const string LegacyDeniedClient =
            "HTTP/1.1 401 Unauthorized\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 188\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: legacy denied body.
        /// </summary>
        public const string LegacyDeniedBody =
            "{\n"
            + "  \"Error\": \"AuthenticationFailed\",\n"
            + "  \"Message\": \"Your authentication material was not accepted.\",\n"
            + "  \"StatusCode\": 401,\n"
            + "  \"Description\": \"Supply an Authorization header in your request\"\n"
            + "}";

        /// <summary>
        /// Golden: ip filter client.
        /// </summary>
        public const string IpFilterClient =
            "HTTP/1.1 403 Forbidden\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 184\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: ip filter body.
        /// </summary>
        public const string IpFilterBody =
            "{\n"
            + "  \"Error\": \"Forbidden\",\n"
            + "  \"Message\": \"Your request was rejected by an access policy.\",\n"
            + "  \"StatusCode\": 403,\n"
            + "  \"Description\": \"Your address is not permitted to access this endpoint\"\n"
            + "}";

        /// <summary>
        /// Golden: maintenance client.
        /// </summary>
        public const string MaintenanceClient =
            "HTTP/1.1 503 Service Unavailable\n"
            + "Content-Type: text/plain\n"
            + "Content-Length: 20\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Retry-After: 120\n"
            + "Connection: close";

        /// <summary>
        /// Golden: retry origin.
        /// </summary>
        public const string RetryOrigin =
            "GET /c/retry/{nonce}/fail-once HTTP/1.1\n"
            + "Host: 127.0.0.1:{originPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Custom: retry";

        /// <summary>
        /// Golden: retry client.
        /// </summary>
        public const string RetryClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 94\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: {origin}\n"
            + "x-sb-origin-id: {origin}\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: timeouts origin.
        /// </summary>
        public const string TimeoutsOrigin =
            "GET /c/timeouts/slow HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: timeouts client.
        /// </summary>
        public const string TimeoutsClient =
            "HTTP/1.1 504 Gateway Timeout\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 163\n"
            + "Date: <masked>\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: timeouts body.
        /// </summary>
        public const string TimeoutsBody =
            "{\n"
            + "  \"Error\": \"GatewayTimeout\",\n"
            + "  \"Message\": \"The origin server did not respond in time.\",\n"
            + "  \"StatusCode\": 504,\n"
            + "  \"Description\": \"Origin response headers timeout\"\n"
            + "}";

        /// <summary>
        /// Golden: compression origin.
        /// </summary>
        public const string CompressionOrigin =
            "GET /c/compression/big HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Accept-Encoding: gzip";

        /// <summary>
        /// Golden: compression client.
        /// </summary>
        public const string CompressionClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: text/plain; charset=utf-8\n"
            + "Content-Length: <masked>\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Vary: Accept-Encoding\n"
            + "Content-Encoding: gzip\n"
            + "Connection: close";

        /// <summary>
        /// Golden: cache origin.
        /// </summary>
        public const string CacheOrigin =
            "GET /c/cache/{nonce}/cacheable HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: cache miss client.
        /// </summary>
        public const string CacheMissClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 94\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "Cache-Control: public, max-age=300\n"
            + "ETag: \"v1\"\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Cache: MISS\n"
            + "Connection: close";

        /// <summary>
        /// Golden: cache hit client.
        /// </summary>
        public const string CacheHitClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 94\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "Cache-Control: public, max-age=300\n"
            + "ETag: \"v1\"\n"
            + "Age: <masked>\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Cache: HIT\n"
            + "Connection: close";

        /// <summary>
        /// Golden: pinning client.
        /// </summary>
        public const string PinningClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 82\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-b\n"
            + "x-sb-origin-id: compat-b\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: pinning origin.
        /// </summary>
        public const string PinningOrigin =
            "GET /c/pinning/pinned-2 HTTP/1.1\n"
            + "Host: 127.0.0.1:{originBPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "X-Pin: b";

        /// <summary>
        /// Golden: history origin.
        /// </summary>
        public const string HistoryOrigin =
            "POST /c/history/capture HTTP/1.1\n"
            + "Host: 127.0.0.1:{originAPort}\n"
            + "x-forwarded-for: 127.0.0.1\n"
            + "x-forwarded-proto: http\n"
            + "x-forwarded-host: 127.0.0.1:{proxyPort}\n"
            + "x-forwarded-port: {proxyPort}\n"
            + "x-sb-request-id: <masked>\n"
            + "Content-Type: application/json\n"
            + "Content-Length: 16";

        /// <summary>
        /// Golden: history client.
        /// </summary>
        public const string HistoryClient =
            "HTTP/1.1 200 OK\n"
            + "Content-Type: application/json; charset=utf-8\n"
            + "Content-Length: 83\n"
            + "Date: <masked>\n"
            + "X-Origin-Name: compat-a\n"
            + "x-sb-origin-id: compat-a\n"
            + "x-sb-request-id: <masked>\n"
            + "Connection: close";

        /// <summary>
        /// Golden: grpc client. The <c>access-control-*</c> headers come from the gRPC origin, not the gateway (see the
        /// class remarks).
        /// </summary>
        public const string GrpcClient =
            "HTTP/2 200\n"
            + "access-control-allow-headers: *\n"
            + "access-control-allow-methods: OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH\n"
            + "access-control-allow-origin: *\n"
            + "access-control-expose-headers: \n"
            + "content-type: application/grpc\n"
            + "date: <masked>\n"
            + "x-sb-origin-id: compat-grpc\n"
            + "x-sb-request-id: <masked>";

        /// <summary>
        /// Golden: grpc trailers.
        /// </summary>
        public const string GrpcTrailers =
            "trailers\n"
            + "grpc-status: 0\n"
            + "x-echo-trailer: yes\n"
            + "x-saw-host: 127.0.0.1:{grpcPort}\n"
            + "x-saw-te: trailers";

        /// <summary>
        /// Golden: affinity cookie attributes.
        /// </summary>
        public const string AffinityCookieAttributes =
            "; Path=/; HttpOnly; SameSite=Lax";
    }
}
