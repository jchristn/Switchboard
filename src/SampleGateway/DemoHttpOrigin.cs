namespace SampleGateway
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.WebSockets;

    /// <summary>
    /// The sample's built-in HTTP origin: a stand-in for an internal service that only knows internal project names.
    /// It answers <c>GET /health</c>, <c>GET /projects/{id}</c> (JSON), <c>GET /projects/{id}/events</c> (server-sent
    /// events, with <c>ping</c> events between updates), <c>POST /search</c> (JSON), and a WebSocket at
    /// <c>/socket?project={id}</c> that greets the client and echoes every JSON message back. Every request it receives
    /// is recorded (and written to <see cref="Output"/>), so the rewrites Switchboard made are visible. Thread safe.
    /// </summary>
    public sealed class DemoHttpOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Receives one line per request or WebSocket message the origin sees; null writes nothing.
        /// </summary>
        public Action<string>? Output { get; set; } = null;

        /// <summary>
        /// Every line the origin recorded, oldest first. A copy.
        /// </summary>
        public IReadOnlyList<string> Received => _Received.ToArray();

        #endregion

        #region Private-Members

        private readonly Webserver _Server;
        private readonly ConcurrentQueue<string> _Received = new ConcurrentQueue<string>();
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate (not started).
        /// </summary>
        /// <param name="port">Port to bind on 127.0.0.1, 1 to 65535.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="port"/> is out of range.</exception>
        public DemoHttpOrigin(int port)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            Port = port;

            WebserverSettings settings = new WebserverSettings();
            settings.Hostname = "127.0.0.1";
            settings.Port = port;
            settings.WebSockets.Enable = true;
            Switchboard.Core.SwitchboardDaemon.RemoveDefaultCorsHeaders(settings);   // no stock CORS headers on the origin's answers

            _Server = new Webserver(settings, DefaultRouteAsync);
            _Server.WebSocket("/socket", SocketAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start listening.
        /// </summary>
        public void Start()
        {
            _Server.Start();
        }

        /// <summary>
        /// Stop listening and release the web server.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;

            try
            {
                _Server.Stop();
            }
            catch (Exception)
            {
                // Stopping races with requests in flight; nothing to do.
            }

            _Server.Dispose();
        }

        #endregion

        #region Private-Methods

        private void Record(string line)
        {
            _Received.Enqueue(line);
            Output?.Invoke("  [origin] " + line);
        }

        // Watson's route signature has no CancellationToken.
        private async Task DefaultRouteAsync(HttpContextBase ctx)
        {
            string path = ctx.Request.Url.RawWithoutQuery;
            string method = ctx.Request.Method.ToString();
            ctx.Response.ContentType = "application/json";

            if (method == "GET" && path == "/health")
            {
                ctx.Response.ContentType = "text/plain";
                await ctx.Response.Send("ok").ConfigureAwait(false);
                return;
            }

            string tenant = ctx.Request.Headers.Get("X-Tenant-Id") ?? "(none)";
            string[] parts = path.Trim('/').Split('/');

            if (method == "POST" && path == "/search")
            {
                string body = ctx.Request.DataAsString ?? "";
                Record("POST /search for " + tenant + ", body " + body);

                JsonObject? search = JsonNames.TryParse(body) as JsonObject;
                JsonObject answer = new JsonObject
                {
                    ["project"] = search?["project"]?.DeepClone(),
                    ["query"] = search?["query"]?.DeepClone(),
                    ["results"] = new JsonArray("cat.png", "cat-2.png")
                };
                await ctx.Response.Send(answer.ToJsonString()).ConfigureAwait(false);
                return;
            }

            if (method == "GET" && parts.Length == 2 && parts[0] == "projects")
            {
                Record("GET " + path + " for " + tenant);
                JsonObject answer = new JsonObject
                {
                    ["project"] = parts[1],
                    ["items"] = new JsonArray(
                        new JsonObject { ["name"] = "cat.png", ["project"] = parts[1] },
                        new JsonObject { ["name"] = "dog.png", ["project"] = parts[1] })
                };
                await ctx.Response.Send(answer.ToJsonString()).ConfigureAwait(false);
                return;
            }

            if (method == "GET" && parts.Length == 3 && parts[0] == "projects" && parts[2] == "events")
            {
                Record("GET " + path + " for " + tenant + " (event stream)");
                ctx.Response.ContentType = "text/event-stream";
                ctx.Response.Headers.Add("Cache-Control", "no-cache");
                ctx.Response.ServerSentEvents = true;

                for (int i = 1; i <= 3; i++)
                {
                    await ctx.Response.SendEvent(new ServerSentEvent { Event = "update", Id = i.ToString(), Data = "{\"project\":\"" + parts[1] + "\",\"seq\":" + i + "}" }, false).ConfigureAwait(false);
                    await ctx.Response.SendEvent(new ServerSentEvent { Event = "ping", Data = "keep-alive" }, false).ConfigureAwait(false);
                    await Task.Delay(200).ConfigureAwait(false);
                }

                await ctx.Response.SendEvent(new ServerSentEvent { Event = "done", Data = "{\"project\":\"" + parts[1] + "\"}" }, true).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 404;
            await ctx.Response.Send("{\"error\":\"the origin has no such route\"}").ConfigureAwait(false);
        }

        private async Task SocketAsync(HttpContextBase ctx, WebSocketSession session)
        {
            string project = ctx.Request.Query.Elements.Get("project") ?? "";
            Record("WebSocket /socket?project=" + project + " opened");

            await session.SendTextAsync("{\"event\":\"welcome\",\"projectId\":\"" + project + "\"}", CancellationToken.None).ConfigureAwait(false);

            await foreach (WebSocketMessage message in session.ReadMessagesAsync(CancellationToken.None).ConfigureAwait(false))
            {
                string text = message.Text ?? "";
                Record("WebSocket message " + text);

                JsonObject reply = JsonNames.TryParse(text) as JsonObject ?? new JsonObject { ["raw"] = text };
                reply["echoedBy"] = "origin";
                await session.SendTextAsync(reply.ToJsonString(), CancellationToken.None).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
