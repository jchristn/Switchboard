namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// A captured HTTP response from the proxy: status, headers (response and content headers merged,
    /// case-insensitive, multiple values joined with ", "), and body text.
    /// </summary>
    public sealed class V6Response
    {
        /// <summary>
        /// HTTP status code.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// Response headers (response plus content headers).
        /// </summary>
        public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Response body.
        /// </summary>
        public string Body { get; set; } = "";

        /// <summary>
        /// Get a header value, or null when absent.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>Value or null.</returns>
        public string? Header(string name)
        {
            return Headers.TryGetValue(name, out string? value) ? value : null;
        }

        /// <summary>
        /// The origin identifier that served the request (x-sb-origin-id), or null.
        /// </summary>
        public string? OriginId
        {
            get { return Header("x-sb-origin-id"); }
        }

        /// <summary>
        /// Short description for failure messages.
        /// </summary>
        /// <returns>Description.</returns>
        public override string ToString()
        {
            return "status=" + Status + " origin=" + (OriginId ?? "(none)") + " body=" + (Body.Length > 300 ? Body.Substring(0, 300) : Body);
        }
    }

    /// <summary>
    /// Shared helpers for the v6 policy integration suites (prefix "V6Int_"). Each case boots its own
    /// <see cref="ProxyHarness"/> (origins named o1..oN, healthy after a single probe), drives real HTTP
    /// traffic with <see cref="HttpClient"/> (no redirects, no cookie container), and disposes it.
    /// </summary>
    public static class V6IntKit
    {
        /// <summary>
        /// Origin names o1..oN.
        /// </summary>
        /// <param name="count">Number of origins.</param>
        /// <returns>Names.</returns>
        public static List<string> Names(int count)
        {
            List<string> ret = new List<string>();
            for (int i = 1; i <= count; i++) ret.Add("o" + i);
            return ret;
        }

        /// <summary>
        /// Build an integration case that boots a dedicated harness.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="origins">Number of origins.</param>
        /// <param name="configure">Settings mutation before start; may be null.</param>
        /// <param name="body">Case body.</param>
        /// <param name="enableManagement">Enable the management API.</param>
        /// <returns>Case descriptor.</returns>
        public static TestCaseDescriptor Case(
            string suiteId,
            string caseId,
            string displayName,
            int origins,
            Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, Task> body,
            bool enableManagement = false)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = new ProxyHarness(Names(origins), enableManagement: enableManagement, configure: settings =>
                    {
                        foreach (OriginServer o in settings.Origins)
                        {
                            o.HealthyThreshold = 1;
                            o.MaxFailures = 0;
                        }
                        configure?.Invoke(settings);
                    });
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        /// <summary>
        /// Build an endpoint bound to one origin with the given unauthenticated GET routes.
        /// </summary>
        /// <param name="id">Endpoint identifier.</param>
        /// <param name="originId">Origin identifier.</param>
        /// <param name="getPaths">GET route patterns.</param>
        /// <returns>Endpoint.</returns>
        public static ApiEndpoint Endpoint(string id, string originId, params string[] getPaths)
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = id,
                Name = id,
                LoadBalancing = LoadBalancingMode.RoundRobin,
                TimeoutMs = 30000,
                MaxRetries = 0,
                OriginServers = new List<string> { originId },
                Unauthenticated = new ApiEndpointGroup
                {
                    ParameterizedUrls = new Dictionary<string, List<string>>
                    {
                        { "GET", new List<string>(getPaths) }
                    }
                },
                Authenticated = new ApiEndpointGroup()
            };
            return ep;
        }

        /// <summary>
        /// Add unauthenticated routes for a method to an endpoint.
        /// </summary>
        /// <param name="ep">Endpoint.</param>
        /// <param name="method">Method.</param>
        /// <param name="paths">Route patterns.</param>
        /// <returns>The endpoint.</returns>
        public static ApiEndpoint Routes(ApiEndpoint ep, string method, params string[] paths)
        {
            if (!ep.Unauthenticated.ParameterizedUrls.TryGetValue(method, out List<string>? list))
            {
                list = new List<string>();
                ep.Unauthenticated.ParameterizedUrls[method] = list;
            }
            list.AddRange(paths);
            return ep;
        }

        /// <summary>
        /// Replace all endpoints with a single endpoint "ep1" bound to o1 serving the common test routes, then mutate it.
        /// </summary>
        /// <param name="mutate">Mutation; may be null.</param>
        /// <returns>Configure callback.</returns>
        public static Action<SwitchboardSettings> Single(Action<ApiEndpoint>? mutate)
        {
            return settings =>
            {
                ApiEndpoint ep = Endpoint("ep1", "o1", "/api/users", "/api/headers-test", "/api/items/{id}", "/plain");
                Routes(ep, "POST", "/api/users");
                Authenticated(ep, "GET", "/api/secure");
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                mutate?.Invoke(ep);
            };
        }

        /// <summary>
        /// Add authenticated routes for a method to an endpoint.
        /// </summary>
        /// <param name="ep">Endpoint.</param>
        /// <param name="method">Method.</param>
        /// <param name="paths">Route patterns.</param>
        /// <returns>The endpoint.</returns>
        public static ApiEndpoint Authenticated(ApiEndpoint ep, string method, params string[] paths)
        {
            if (!ep.Authenticated.ParameterizedUrls.TryGetValue(method, out List<string>? list))
            {
                list = new List<string>();
                ep.Authenticated.ParameterizedUrls[method] = list;
            }
            list.AddRange(paths);
            return ep;
        }

        /// <summary>
        /// Send a GET through the proxy.
        /// </summary>
        /// <param name="h">Harness.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="headers">Alternating header name/value pairs.</param>
        /// <returns>Response.</returns>
        public static Task<V6Response> GetAsync(ProxyHarness h, string path, params string[] headers)
        {
            return SendAsync(h, HttpMethod.Get, path, null, null, headers);
        }

        /// <summary>
        /// Send a GET through the proxy with an explicit Host header.
        /// </summary>
        /// <param name="h">Harness.</param>
        /// <param name="host">Host header value.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="headers">Alternating header name/value pairs.</param>
        /// <returns>Response.</returns>
        public static Task<V6Response> GetHostAsync(ProxyHarness h, string host, string path, params string[] headers)
        {
            return SendAsync(h, HttpMethod.Get, path, host, null, headers);
        }

        /// <summary>
        /// Send a request through the proxy.
        /// </summary>
        /// <param name="h">Harness.</param>
        /// <param name="method">Method.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="host">Host header override; null for default.</param>
        /// <param name="body">Request body; null for none.</param>
        /// <param name="headers">Alternating header name/value pairs.</param>
        /// <returns>Response.</returns>
        public static Task<V6Response> SendAsync(ProxyHarness h, HttpMethod method, string path, string? host, string? body, params string[] headers)
        {
            return SendUrlAsync(h.Url(path), method, host, body, headers);
        }

        /// <summary>
        /// Send a request to an absolute URL.
        /// </summary>
        /// <param name="url">URL.</param>
        /// <param name="method">Method.</param>
        /// <param name="host">Host header override; null for default.</param>
        /// <param name="body">Request body; null for none.</param>
        /// <param name="headers">Alternating header name/value pairs.</param>
        /// <returns>Response.</returns>
        public static async Task<V6Response> SendUrlAsync(string url, HttpMethod method, string? host, string? body, params string[] headers)
        {
            using (HttpClientHandler handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            using (HttpClient client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) })
            using (HttpRequestMessage req = new HttpRequestMessage(method, url))
            {
                if (host != null) req.Headers.Host = host;
                for (int i = 0; i + 1 < headers.Length; i += 2)
                {
                    if (!req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]))
                        throw new InvalidOperationException("could not add request header " + headers[i]);
                }
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false))
                {
                    V6Response ret = new V6Response { Status = (int)resp.StatusCode };
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Content.Headers)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ret;
                }
            }
        }

        /// <summary>
        /// Assert the response status.
        /// </summary>
        /// <param name="expected">Expected status.</param>
        /// <param name="resp">Response.</param>
        /// <param name="label">Label.</param>
        public static void Status(int expected, V6Response resp, string label)
        {
            if (resp.Status != expected)
                throw new InvalidOperationException(label + ": expected status " + expected + " but got " + resp);
        }

        /// <summary>
        /// Assert which origin served the response.
        /// </summary>
        /// <param name="expected">Expected origin identifier.</param>
        /// <param name="resp">Response.</param>
        /// <param name="label">Label.</param>
        public static void ServedBy(string expected, V6Response resp, string label)
        {
            Status(200, resp, label);
            Check.Equal(expected, resp.OriginId, label + " (x-sb-origin-id)");
        }

        /// <summary>
        /// Assert a header is absent.
        /// </summary>
        /// <param name="resp">Response.</param>
        /// <param name="name">Header name.</param>
        /// <param name="label">Label.</param>
        public static void NoHeader(V6Response resp, string name, string label)
        {
            string? v = resp.Header(name);
            if (v != null) throw new InvalidOperationException(label + ": expected no " + name + " header but got [" + v + "]");
        }

        /// <summary>
        /// Assert no Access-Control-* response header is present.
        /// </summary>
        /// <param name="resp">Response.</param>
        /// <param name="label">Label.</param>
        public static void NoCors(V6Response resp, string label)
        {
            foreach (string key in resp.Headers.Keys)
            {
                if (key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(label + ": unexpected CORS header " + key + ": " + resp.Headers[key]);
            }
        }

        /// <summary>
        /// Parse a JSON body and return a top-level string property, or null.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <param name="name">Property name.</param>
        /// <returns>Value or null.</returns>
        public static string? JsonString(string body, string name)
        {
            using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(body))
            {
                if (!doc.RootElement.TryGetProperty(name, out System.Text.Json.JsonElement el)) return null;
                return el.ValueKind == System.Text.Json.JsonValueKind.String ? el.GetString() : el.ToString();
            }
        }

        /// <summary>
        /// Wait until a condition holds or a timeout elapses.
        /// </summary>
        /// <param name="condition">Condition.</param>
        /// <param name="timeoutMs">Timeout in milliseconds.</param>
        /// <returns>True if the condition held.</returns>
        public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return true;
                await Task.Delay(50).ConfigureAwait(false);
            }
            return condition();
        }
    }

    /// <summary>
    /// v6 integration suites for header rules, forwarded headers / trusted proxies, and CORS, driven
    /// through a real <see cref="SwitchboardDaemon"/>.
    /// </summary>
    public static class V6HeaderCorsIntegrationSuites
    {
        private const string HeadersSuite = "V6Int_HeaderRules";
        private const string ForwardingSuite = "V6Int_Forwarding";
        private const string CorsSuite = "V6Int_Cors";

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    HeaderRuleSuite(),
                    ForwardingSuiteDescriptor(),
                    CorsSuiteDescriptor()
                };
            }
        }

        #region Header-Rules

        private static HeaderRule Req(HeaderRuleActionEnum action, string name, string? value = null)
        {
            return new HeaderRule(HeaderRulePhaseEnum.Request, action, name, value);
        }

        private static HeaderRule Resp(HeaderRuleActionEnum action, string name, string? value = null)
        {
            return new HeaderRule(HeaderRulePhaseEnum.Response, action, name, value);
        }

        private static TestCaseDescriptor H(string caseId, string name, Action<ApiEndpoint> mutate, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(HeadersSuite, caseId, name, 1, V6IntKit.Single(mutate), body);
        }

        private static TestCaseDescriptor HopCase(string caseId, string name, string header, string value)
        {
            return V6IntKit.Case(HeadersSuite, caseId, name, 1, V6IntKit.Single(null), async h =>
            {
                h.Origins[0].ExtraResponseHeaders["X-Hop-Control"] = "present";
                h.Origins[0].ExtraResponseHeaders[header] = value;
                V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                V6IntKit.Status(200, r, "proxied");
                Check.Equal("present", r.Header("X-Hop-Control"), "end-to-end control header preserved");
                V6IntKit.NoHeader(r, header, "hop-by-hop " + header + " stripped");
            });
        }

        /// <summary>
        /// Header rule suite (request and response phases, templates, protected and blocked headers, hop-by-hop stripping).
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor HeaderRuleSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: HeadersSuite,
                displayName: "V6 Integration: Header Rules",
                cases: new List<TestCaseDescriptor>
                {
                    H("ReqSetStatic", "Request Set adds a static header seen by the origin",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Static", "hello")),
                        async h =>
                        {
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                            Check.Equal("hello", h.Origins[0].LastRequestHeader("X-Static"), "origin header");
                        }),

                    H("ReqSetReplacesClient", "Request Set replaces a client-supplied value",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Tenant", "forced")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Tenant", "client").ConfigureAwait(false);
                            Check.Equal("forced", h.Origins[0].LastRequestHeader("X-Tenant"), "origin header replaced");
                        }),

                    H("ReqAddAppends", "Request Add keeps the client value and appends another",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Add, "X-Tag", "added")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Tag", "client").ConfigureAwait(false);
                            string v = h.Origins[0].LastRequestHeader("X-Tag") ?? "";
                            Check.Contains(v, "client", "client value kept");
                            Check.Contains(v, "added", "added value present");
                        }),

                    H("ReqAddWhenAbsent", "Request Add creates the header when the client did not send it",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Add, "X-Tag", "only")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("only", h.Origins[0].LastRequestHeader("X-Tag"), "origin header");
                        }),

                    H("ReqRemove", "Request Remove strips a client header before forwarding",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Remove, "X-Debug")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Debug", "1", "X-Keep", "k").ConfigureAwait(false);
                            Check.Equal(null, h.Origins[0].LastRequestHeader("X-Debug"), "removed header");
                            Check.Equal("k", h.Origins[0].LastRequestHeader("X-Keep"), "other header untouched");
                        }),

                    H("ReqRemoveCaseInsensitive", "Request Remove matches header names case-insensitively",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Remove, "x-DEBUG")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Debug", "1").ConfigureAwait(false);
                            Check.Equal(null, h.Origins[0].LastRequestHeader("X-Debug"), "removed header");
                        }),

                    H("TplClientIp", "{client_ip} expands to the connecting client address",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Client", "{client_ip}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("127.0.0.1", h.Origins[0].LastRequestHeader("X-Client"), "client ip");
                        }),

                    H("TplRequestId", "{request_id} matches the x-sb-request-id seen by origin and client",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Rid", "{request_id}")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            string? rid = h.Origins[0].LastRequestHeader("X-Rid");
                            Check.True(Guid.TryParse(rid, out _), "request id is a GUID: " + rid);
                            Check.Equal(rid, h.Origins[0].LastRequestHeader("x-sb-request-id"), "origin x-sb-request-id");
                            Check.Equal(rid, r.Header("x-sb-request-id"), "client x-sb-request-id");
                        }),

                    H("TplHeader", "{header:X} copies a request header value",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Copied", "t={header:X-Tenant}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Tenant", "acme").ConfigureAwait(false);
                            Check.Equal("t=acme", h.Origins[0].LastRequestHeader("X-Copied"), "copied");
                        }),

                    H("TplHeaderMissingEmpty", "{header:X} for an absent header expands to empty",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Copied", "pre-{header:X-Missing}-post")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("pre--post", h.Origins[0].LastRequestHeader("X-Copied"), "empty expansion");
                        }),

                    H("TplQuery", "{query:x} copies a query parameter value",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-User", "{query:user}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users?user=bob&x=1").ConfigureAwait(false);
                            Check.Equal("bob", h.Origins[0].LastRequestHeader("X-User"), "query copied");
                        }),

                    H("TplRouteColon", "{route:id} copies a route parameter",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Item", "{route:id}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/items/42").ConfigureAwait(false);
                            Check.Equal("42", h.Origins[0].LastRequestHeader("X-Item"), "route param");
                        }),

                    H("TplRouteDot", "{route.id} is an alias for {route:id}",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Item", "item-{route.id}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/items/abc").ConfigureAwait(false);
                            Check.Equal("item-abc", h.Origins[0].LastRequestHeader("X-Item"), "route param");
                        }),

                    H("TplEndpointOrigin", "{endpoint} and {origin} expand to the matched endpoint and selected origin",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Route", "{endpoint}->{origin}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("ep1->o1", h.Origins[0].LastRequestHeader("X-Route"), "endpoint/origin");
                        }),

                    H("TplMethodPathScheme", "{method}, {path}, {scheme} and {host} expand from the request",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Req", "{method} {scheme}://{host}{path}")),
                        async h =>
                        {
                            await V6IntKit.GetHostAsync(h, "svc.example.com", "/api/users?q=1").ConfigureAwait(false);
                            Check.Equal("GET http://svc.example.com/api/users", h.Origins[0].LastRequestHeader("X-Req"), "request facts");
                        }),

                    H("TplCookie", "{cookie:name} copies a cookie value",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Session", "{cookie:sid}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "Cookie", "a=1; sid=s-123").ConfigureAwait(false);
                            Check.Equal("s-123", h.Origins[0].LastRequestHeader("X-Session"), "cookie copied");
                        }),

                    H("TplUnknownLiteral", "Unknown template tokens are left literally",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Lit", "{nope}-{client_ip}")),
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("{nope}-127.0.0.1", h.Origins[0].LastRequestHeader("X-Lit"), "literal kept");
                        }),

                    H("ReqRulesInOrderSetThenRemove", "Rules apply in order: Set then Remove leaves the header absent",
                        ep =>
                        {
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Order", "a"));
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Remove, "X-Order"));
                        },
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal(null, h.Origins[0].LastRequestHeader("X-Order"), "absent");
                        }),

                    H("ReqRulesInOrderRemoveThenAdd", "Rules apply in order: Remove then Add leaves only the added value",
                        ep =>
                        {
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Remove, "X-Order"));
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Add, "X-Order", "fresh"));
                        },
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Order", "client").ConfigureAwait(false);
                            Check.Equal("fresh", h.Origins[0].LastRequestHeader("X-Order"), "only fresh value");
                        }),

                    H("ReqProtectedUpgradeIgnored", "A request rule naming a protected header (Upgrade) is ignored",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "Upgrade", "websocket")),
                        async h =>
                        {
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                            Check.Equal(null, h.Origins[0].LastRequestHeader("Upgrade"), "no Upgrade at origin");
                        }),

                    H("ReqProtectedContentLengthIgnored", "A request rule naming Content-Length is ignored and the body arrives intact",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "Content-Length", "1")),
                        async h =>
                        {
                            string body = "{\"name\":\"alice\"}";
                            V6Response r = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, body).ConfigureAwait(false);
                            Check.True(r.Status >= 200 && r.Status < 300, "proxied: " + r);
                            Check.Equal(body, h.Origins[0].LastRequestBody, "body intact");
                        }),

                    H("ReqGloballyBlockedCannotBeSet", "A globally blocked header cannot be re-added by Set or Add",
                        ep =>
                        {
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Blocked-Secret", "from-set"));
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Add, "x-blocked-secret", "from-add"));
                        },
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Blocked-Secret", "client").ConfigureAwait(false);
                            Check.Equal(null, h.Origins[0].LastRequestHeader("X-Blocked-Secret"), "blocked header absent");
                        }),

                    H("ReqEndpointBlockedCannotBeSet", "An endpoint-blocked header cannot be re-added by rules",
                        ep =>
                        {
                            ep.BlockedHeaders = new List<string> { "x-internal" };
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Internal", "v"));
                        },
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users", "X-Internal", "client").ConfigureAwait(false);
                            Check.Equal(null, h.Origins[0].LastRequestHeader("X-Internal"), "blocked header absent");
                        }),

                    H("ReqGlobalBlockOptOut", "With UseGlobalBlockedHeaders=false a rule may set a globally blocked header",
                        ep =>
                        {
                            ep.UseGlobalBlockedHeaders = false;
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Blocked-Secret", "allowed-here"));
                        },
                        async h =>
                        {
                            await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("allowed-here", h.Origins[0].LastRequestHeader("X-Blocked-Secret"), "set");
                        }),

                    H("ReqHostRuleIgnored", "A request rule that sets Host overrides the origin Host header (v7)",
                        ep => ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "Host", "evil.example")),
                        async h =>
                        {
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxied");
                            string host = h.Origins[0].LastRequestHeader("Host") ?? "";
                            Check.Equal("evil.example", host, "origin Host set by the rule");
                        }),

                    H("ReqRuleNotInResponse", "Request-phase rules do not affect the response and vice versa",
                        ep =>
                        {
                            ep.HeaderRules.Add(Req(HeaderRuleActionEnum.Set, "X-Req-Only", "r"));
                            ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Set, "X-Resp-Only", "s"));
                        },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("r", h.Origins[0].LastRequestHeader("X-Req-Only"), "request rule at origin");
                            Check.Equal(null, h.Origins[0].LastRequestHeader("X-Resp-Only"), "response rule not at origin");
                            Check.Equal("s", r.Header("X-Resp-Only"), "response rule at client");
                            V6IntKit.NoHeader(r, "X-Req-Only", "request rule not at client");
                        }),

                    H("RespSetAdds", "Response Set adds a header seen by the client",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Set, "X-Powered", "switchboard")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("switchboard", r.Header("X-Powered"), "client header");
                        }),

                    H("RespSetReplacesUpstream", "Response Set replaces an origin header",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Set, "X-Upstream", "replaced")),
                        async h =>
                        {
                            h.Origins[0].ExtraResponseHeaders["X-Upstream"] = "original";
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("replaced", r.Header("X-Upstream"), "client header");
                        }),

                    H("RespAddAppends", "Response Add appends to an origin header",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Add, "X-Upstream", "extra")),
                        async h =>
                        {
                            h.Origins[0].ExtraResponseHeaders["X-Upstream"] = "original";
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            string v = r.Header("X-Upstream") ?? "";
                            Check.Contains(v, "original", "origin value kept");
                            Check.Contains(v, "extra", "added value present");
                        }),

                    H("RespRemoveUpstream", "Response Remove strips an origin header",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Remove, "X-Origin-Server")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(200, r, "proxied");
                            V6IntKit.NoHeader(r, "X-Origin-Server", "origin header removed");
                        }),

                    H("RespRemoveOriginId", "Response Remove can hide x-sb-origin-id",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Remove, "x-sb-origin-id")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(200, r, "proxied");
                            V6IntKit.NoHeader(r, "x-sb-origin-id", "x-sb-origin-id removed");
                            Check.True(r.Header("x-sb-request-id") != null, "request id still present");
                        }),

                    H("RespRemoveRequestId", "Response Remove can hide x-sb-request-id",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Remove, "X-SB-Request-Id")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.NoHeader(r, "x-sb-request-id", "x-sb-request-id removed");
                            Check.Equal("o1", r.OriginId, "origin id still present");
                        }),

                    H("RespTemplates", "Response templates expand {origin}, {endpoint} and {request_id}",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Set, "X-Served", "{endpoint}/{origin}/{request_id}")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("ep1/o1/" + r.Header("x-sb-request-id"), r.Header("X-Served"), "templated response header");
                        }),

                    H("RespProtectedIgnored", "A response rule naming a protected header (Keep-Alive) is ignored",
                        ep => ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Set, "Keep-Alive", "timeout=1234")),
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(200, r, "proxied");
                            Check.False((r.Header("Keep-Alive") ?? "").Contains("1234"), "protected header not set");
                        }),

                    H("RespRulesOnGatewayError", "Response rules also decorate gateway-generated errors (IP filter 403)",
                        ep =>
                        {
                            ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.1" } };
                            ep.HeaderRules.Add(Resp(HeaderRuleActionEnum.Set, "X-Policy", "{endpoint}"));
                        },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(403, r, "denied");
                            Check.Equal("ep1", r.Header("X-Policy"), "rule applied to error");
                        }),

                    V6IntKit.Case(HeadersSuite, "HopConnectionToken", "Headers listed in an origin Connection header are removed along with Connection", 1, V6IntKit.Single(null), async h =>
                    {
                        h.Origins[0].ExtraResponseHeaders["Connection"] = "X-Hop-Custom";
                        h.Origins[0].ExtraResponseHeaders["X-Hop-Custom"] = "secret";
                        h.Origins[0].ExtraResponseHeaders["X-End-To-End"] = "kept";
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(200, r, "proxied");
                        V6IntKit.NoHeader(r, "X-Hop-Custom", "Connection-listed header stripped");
                        Check.Equal("kept", r.Header("X-End-To-End"), "end-to-end header kept");
                    }),
                    HopCase("HopKeepAlive", "Keep-Alive from the origin is stripped", "Keep-Alive", "timeout=99, max=7"),
                    HopCase("HopUpgrade", "Upgrade from the origin is stripped", "Upgrade", "h2c"),
                    HopCase("HopProxyAuthenticate", "Proxy-Authenticate from the origin is stripped", "Proxy-Authenticate", "Basic realm=\"x\""),
                    HopCase("HopTrailer", "Trailer from the origin is stripped", "Trailer", "X-Checksum"),
                }
            );
        }

        #endregion

        #region Forwarding

        private static TestCaseDescriptor F(string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(ForwardingSuite, caseId, name, 1, settings =>
            {
                V6IntKit.Single(ep => ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Resolved-Client", "{client_ip}|{scheme}|{host}")))(settings);
                configure?.Invoke(settings);
            }, body);
        }

        private static Action<SwitchboardSettings> Trust(params string[] proxies)
        {
            return s => s.Forwarding.TrustedProxies = new List<string>(proxies);
        }

        private static string? At(ProxyHarness h, string name)
        {
            return h.Origins[0].LastRequestHeader(name);
        }

        /// <summary>
        /// Forwarded-header and trusted-proxy suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor ForwardingSuiteDescriptor()
        {
            return new TestSuiteDescriptor(
                suiteId: ForwardingSuite,
                displayName: "V6 Integration: Forwarded Headers and Trusted Proxies",
                cases: new List<TestCaseDescriptor>
                {
                    F("AuthContextSpoofStripped", "A client-supplied x-sb-auth-context is never forwarded to the origin", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "x-sb-auth-context", "eyJmb3JnZWQiOnRydWV9").ConfigureAwait(false);
                        Check.True(At(h, "x-sb-auth-context") == null, "spoofed auth context removed");
                    }),

                    F("AuthContextCustomNameSpoofStripped", "A custom AuthContextHeader name is honored and client copies of it are removed", s =>
                    {
                        foreach (ApiEndpoint ep in s.Endpoints) ep.AuthContextHeader = "X-Gw-Identity";
                    }, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Gw-Identity", "forged", "x-sb-auth-context", "other").ConfigureAwait(false);
                        Check.True(At(h, "X-Gw-Identity") == null, "spoofed custom-name auth context removed");
                        Check.Equal("other", At(h, "x-sb-auth-context"), "default name is an ordinary header when a custom name is configured");
                    }),

                    F("AuthContextDisabledPassesThrough", "With IncludeAuthContextHeader off, the header is an ordinary client header", s =>
                    {
                        foreach (ApiEndpoint ep in s.Endpoints) ep.IncludeAuthContextHeader = false;
                    }, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "x-sb-auth-context", "client-value").ConfigureAwait(false);
                        Check.Equal("client-value", At(h, "x-sb-auth-context"), "passed through unchanged");
                    }),

                    F("DefaultXff", "X-Forwarded-For is the peer address by default", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal("127.0.0.1", At(h, "X-Forwarded-For"), "xff");
                    }),

                    F("DefaultXfProto", "X-Forwarded-Proto is http for a plain listener", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal("http", At(h, "X-Forwarded-Proto"), "proto");
                    }),

                    F("DefaultXfHostPort", "X-Forwarded-Host and X-Forwarded-Port reflect the client-facing Host", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal("127.0.0.1:" + h.ProxyPort, At(h, "X-Forwarded-Host"), "host");
                        Check.Equal(h.ProxyPort.ToString(), At(h, "X-Forwarded-Port"), "port");
                    }),

                    F("CustomHostWithPort", "A Host header with an explicit port drives X-Forwarded-Host/Port", null, async h =>
                    {
                        await V6IntKit.GetHostAsync(h, "api.example.com:8443", "/api/users").ConfigureAwait(false);
                        Check.Equal("api.example.com:8443", At(h, "X-Forwarded-Host"), "host");
                        Check.Equal("8443", At(h, "X-Forwarded-Port"), "port");
                    }),

                    F("DefaultPortOmitted", "The default port for the scheme is omitted from X-Forwarded-Host", null, async h =>
                    {
                        await V6IntKit.GetHostAsync(h, "api.example.com:80", "/api/users").ConfigureAwait(false);
                        Check.Equal("api.example.com", At(h, "X-Forwarded-Host"), "host");
                        Check.Equal("80", At(h, "X-Forwarded-Port"), "port");
                    }),

                    F("UntrustedXffReplaced", "A client-supplied X-Forwarded-For is replaced when the peer is untrusted", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "6.6.6.6").ConfigureAwait(false);
                        Check.Equal("127.0.0.1", At(h, "X-Forwarded-For"), "xff");
                        Check.Equal("127.0.0.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "client ip not spoofed");
                    }),

                    F("UntrustedXfProtoHostPortReplaced", "Client-supplied X-Forwarded-Proto/Host/Port are replaced when the peer is untrusted", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-Proto", "https", "X-Forwarded-Host", "spoof.example", "X-Forwarded-Port", "1").ConfigureAwait(false);
                        Check.Equal("http", At(h, "X-Forwarded-Proto"), "proto");
                        Check.Equal("127.0.0.1:" + h.ProxyPort, At(h, "X-Forwarded-Host"), "host");
                        Check.Equal(h.ProxyPort.ToString(), At(h, "X-Forwarded-Port"), "port");
                    }),

                    F("UntrustedForwardedStripped", "The Forwarded header is stripped for an untrusted peer", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "Forwarded", "for=6.6.6.6;proto=https").ConfigureAwait(false);
                        Check.Equal(null, At(h, "Forwarded"), "forwarded stripped");
                        Check.Equal("127.0.0.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "not honored");
                    }),

                    F("OtherTrustedProxyNotPeer", "A trusted-proxy list that excludes the peer leaves forwarded headers untrusted", Trust("10.0.0.0/8"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9", "Forwarded", "for=203.0.113.9").ConfigureAwait(false);
                        Check.Equal("127.0.0.1", At(h, "X-Forwarded-For"), "xff replaced");
                        Check.Equal(null, At(h, "Forwarded"), "forwarded stripped");
                        Check.Equal("127.0.0.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "client ip");
                    }),

                    F("TrustedChainAppended", "A trusted peer's X-Forwarded-For chain is appended with the peer address", Trust("127.0.0.1"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false);
                        Check.Equal("203.0.113.9, 127.0.0.1", At(h, "X-Forwarded-For"), "xff chain");
                    }),

                    F("TrustedClientIpTemplate", "A trusted peer's X-Forwarded-For drives {client_ip}", Trust("127.0.0.1"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false);
                        Check.Equal("203.0.113.9|http|127.0.0.1", At(h, "X-Resolved-Client"), "resolved client");
                    }),

                    F("TrustedRightmostUntrusted", "The client is the rightmost untrusted hop of the chain", Trust("127.0.0.1"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "198.51.100.1, 203.0.113.9").ConfigureAwait(false);
                        Check.Equal("203.0.113.9|http|127.0.0.1", At(h, "X-Resolved-Client"), "resolved client");
                        Check.Equal("198.51.100.1, 203.0.113.9, 127.0.0.1", At(h, "X-Forwarded-For"), "chain");
                    }),

                    F("TrustedCidrSkipsHops", "Trusted CIDR hops are skipped when resolving the client", Trust("127.0.0.1", "203.0.113.0/24"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "198.51.100.1, 203.0.113.9").ConfigureAwait(false);
                        Check.Equal("198.51.100.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "resolved client");
                    }),

                    F("TrustedIpv6MappedEntry", "An IPv4-mapped IPv6 trusted-proxy entry trusts the IPv4 peer", Trust("::ffff:127.0.0.1"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "2001:db8::5").ConfigureAwait(false);
                        Check.Equal("2001:db8::5|http|127.0.0.1", At(h, "X-Resolved-Client"), "resolved IPv6 client");
                    }),

                    F("TrustedXfProtoHost", "A trusted peer's X-Forwarded-Proto/Host are honored and forwarded", Trust("127.0.0.1/32"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-Proto", "https", "X-Forwarded-Host", "public.example.com", "X-Forwarded-Port", "443").ConfigureAwait(false);
                        Check.Equal("https", At(h, "X-Forwarded-Proto"), "proto");
                        Check.Equal("public.example.com", At(h, "X-Forwarded-Host"), "host (default https port omitted)");
                        Check.Equal("443", At(h, "X-Forwarded-Port"), "port");
                        Check.Equal("127.0.0.1|https|public.example.com", At(h, "X-Resolved-Client"), "facts");
                    }),

                    F("TrustedForwardedPassed", "A trusted peer's Forwarded header is passed to the origin and honored", Trust("127.0.0.1"), async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "Forwarded", "for=203.0.113.50;proto=https;host=fw.example.com").ConfigureAwait(false);
                        Check.Equal("for=203.0.113.50;proto=https;host=fw.example.com", At(h, "Forwarded"), "forwarded passed");
                        Check.Equal("203.0.113.50|https|fw.example.com", At(h, "X-Resolved-Client"), "facts from Forwarded");
                        Check.Equal("https", At(h, "X-Forwarded-Proto"), "proto derived from Forwarded");
                    }),

                    F("TrustXForwardedHeadersOff", "TrustXForwardedHeaders=false ignores X-Forwarded-For even from a trusted peer", s =>
                    {
                        s.Forwarding.TrustedProxies = new List<string> { "127.0.0.1" };
                        s.Forwarding.TrustXForwardedHeaders = false;
                    }, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9", "X-Forwarded-Proto", "https").ConfigureAwait(false);
                        Check.Equal("127.0.0.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "not honored");
                        Check.Equal("127.0.0.1", At(h, "X-Forwarded-For"), "xff replaced, not appended");
                        Check.Equal("http", At(h, "X-Forwarded-Proto"), "proto");
                    }),

                    F("TrustForwardedHeaderOff", "TrustForwardedHeader=false ignores Forwarded for resolution but still passes it from a trusted peer", s =>
                    {
                        s.Forwarding.TrustedProxies = new List<string> { "127.0.0.1" };
                        s.Forwarding.TrustForwardedHeader = false;
                    }, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "Forwarded", "for=203.0.113.50").ConfigureAwait(false);
                        Check.Equal("127.0.0.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "not honored");
                        Check.Equal("for=203.0.113.50", At(h, "Forwarded"), "passed (peer trusted)");
                    }),

                    F("TrustedIpFilterUsesResolvedClient", "IP filters evaluate the resolved client behind a trusted proxy", s =>
                    {
                        s.Forwarding.TrustedProxies = new List<string> { "127.0.0.1" };
                        s.Endpoints[0].IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "203.0.113.0/24" } };
                    }, async h =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false), "allowed client");
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "198.51.100.1").ConfigureAwait(false), "other client");
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "proxy itself");
                    }),

                    F("UntrustedIpFilterIgnoresXff", "IP filters ignore a spoofed X-Forwarded-For from an untrusted peer", s =>
                    {
                        s.Endpoints[0].IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "203.0.113.0/24" } };
                    }, async h =>
                    {
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false), "spoof rejected");
                    }),

                    F("TrustedRateLimitKeyedByClient", "Rate-limit keys use the resolved client behind a trusted proxy", s =>
                    {
                        s.Forwarding.TrustedProxies = new List<string> { "127.0.0.1" };
                        s.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 3600 };
                    }, async h =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.1").ConfigureAwait(false), "client A first");
                        V6IntKit.Status(429, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.1").ConfigureAwait(false), "client A second");
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.2").ConfigureAwait(false), "client B has its own bucket");
                    }),

                    F("UntrustedRateLimitSharedBucket", "Without trust, spoofed X-Forwarded-For values share the peer's rate-limit bucket", s =>
                    {
                        s.Endpoints[0].RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 3600 };
                    }, async h =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.1").ConfigureAwait(false), "first");
                        V6IntKit.Status(429, await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.2").ConfigureAwait(false), "spoofed second still limited");
                    }),

                    F("SendXffOff", "SendXForwardedFor=false sends no X-Forwarded-For", s => s.Forwarding.SendXForwardedFor = false, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal(null, At(h, "X-Forwarded-For"), "xff absent");
                        Check.Equal("http", At(h, "X-Forwarded-Proto"), "proto still sent");
                    }),

                    F("SendXfProtoOff", "SendXForwardedProto=false sends no X-Forwarded-Proto", s => s.Forwarding.SendXForwardedProto = false, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal(null, At(h, "X-Forwarded-Proto"), "proto absent");
                        Check.Equal("127.0.0.1", At(h, "X-Forwarded-For"), "xff still sent");
                    }),

                    F("SendXfHostOff", "SendXForwardedHost=false sends no X-Forwarded-Host", s => s.Forwarding.SendXForwardedHost = false, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal(null, At(h, "X-Forwarded-Host"), "host absent");
                        Check.Equal(h.ProxyPort.ToString(), At(h, "X-Forwarded-Port"), "port still sent");
                    }),

                    F("SendXfPortOff", "SendXForwardedPort=false sends no X-Forwarded-Port", s => s.Forwarding.SendXForwardedPort = false, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        Check.Equal(null, At(h, "X-Forwarded-Port"), "port absent");
                        Check.Equal("127.0.0.1:" + h.ProxyPort, At(h, "X-Forwarded-Host"), "host still sent");
                    }),

                    F("LiveTrustToggle", "Trusted proxies changed at runtime take effect on the next request", null, async h =>
                    {
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false);
                        Check.Equal("127.0.0.1|http|127.0.0.1", At(h, "X-Resolved-Client"), "before trust");
                        h.Settings.Forwarding.TrustedProxies = new List<string> { "127.0.0.1" };
                        await V6IntKit.GetAsync(h, "/api/users", "X-Forwarded-For", "203.0.113.9").ConfigureAwait(false);
                        Check.Equal("203.0.113.9|http|127.0.0.1", At(h, "X-Resolved-Client"), "after trust");
                    }),
                }
            );
        }

        #endregion

        #region CORS

        private const string App = "https://app.example.com";

        private static CorsPolicy Policy(params string[] origins)
        {
            return new CorsPolicy { Enabled = true, AllowedOrigins = new List<string>(origins) };
        }

        private static Action<SwitchboardSettings> TwoEndpoints(Action<SwitchboardSettings, ApiEndpoint, ApiEndpoint>? mutate)
        {
            return settings =>
            {
                ApiEndpoint a = V6IntKit.Endpoint("ep-a", "o1", "/a", "/api/a");
                V6IntKit.Routes(a, "POST", "/api/a");
                ApiEndpoint b = V6IntKit.Endpoint("ep-b", "o2", "/b", "/api/b");
                V6IntKit.Routes(b, "OPTIONS", "/api/b");
                settings.Endpoints.Clear();
                settings.Endpoints.Add(a);
                settings.Endpoints.Add(b);
                mutate?.Invoke(settings, a, b);
            };
        }

        private static TestCaseDescriptor C(string caseId, string name, Action<SwitchboardSettings, ApiEndpoint, ApiEndpoint>? mutate, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(CorsSuite, caseId, name, 2, TwoEndpoints(mutate), body);
        }

        private static Task<V6Response> Preflight(ProxyHarness h, string path, string origin, string method, string? requestHeaders = null)
        {
            if (requestHeaders == null)
                return V6IntKit.SendAsync(h, HttpMethod.Options, path, null, null, "Origin", origin, "Access-Control-Request-Method", method);
            return V6IntKit.SendAsync(h, HttpMethod.Options, path, null, null, "Origin", origin, "Access-Control-Request-Method", method, "Access-Control-Request-Headers", requestHeaders);
        }

        // Management listener paths (management API, OpenAPI documents, Swagger UI) keep permissive CORS whatever the
        // gateway policy. In v7 they are served on the management listener only, so the management API is always on here.
        private static TestCaseDescriptor Infra(string caseId, string name, HttpMethod method, string path, bool management, bool gatewayOpenApi = true)
        {
            return V6IntKit.Case(CorsSuite, caseId, name, 1, s =>
            {
                s.Cors = Policy("https://only.example.com");
                if (!gatewayOpenApi) s.OpenApi.Enable = false;
            }, async h =>
            {
                string url = h.ManagementUrl(path);
                V6Response r = method == HttpMethod.Options
                    ? await V6IntKit.SendUrlAsync(url, HttpMethod.Options, null, null, "Origin", "https://dashboard.example.net", "Access-Control-Request-Method", "GET", "Access-Control-Request-Headers", "Authorization").ConfigureAwait(false)
                    : await V6IntKit.SendUrlAsync(url, method, null, null, "Origin", "https://dashboard.example.net").ConfigureAwait(false);
                Check.True(r.Status < 500, "infrastructure path answered: " + r);
                Check.Equal("*", r.Header("Access-Control-Allow-Origin"), "permissive ACAO on " + path);
            }, true);
        }

        // v7: the management and documentation paths are not reserved on gateway listeners. A preflight there follows the
        // gateway CORS policy like any other path.
        private static TestCaseDescriptor GatewayInfraPath(string caseId, string path)
        {
            return V6IntKit.Case(CorsSuite, caseId, "OPTIONS " + path + " on a gateway listener follows the gateway CORS policy, not the permissive management one", 1, s =>
            {
                s.Cors = Policy("https://only.example.com");
            }, async h =>
            {
                V6Response r = await Preflight(h, path, "https://dashboard.example.net", "GET", "Authorization").ConfigureAwait(false);
                Check.True(r.Header("Access-Control-Allow-Origin") != "*", "no permissive ACAO on the gateway for " + path);
            }, true);
        }

        private static TestCaseDescriptor Wild(string caseId, string origin, bool allowed)
        {
            return C(caseId, "Wildcard https://*.example.com " + (allowed ? "allows " : "rejects ") + origin,
                (s, a, b) => a.Cors = Policy("https://*.example.com"),
                async h =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", origin).ConfigureAwait(false);
                    V6IntKit.Status(200, r, "proxied");
                    if (allowed) Check.Equal(origin, r.Header("Access-Control-Allow-Origin"), "ACAO echoes origin");
                    else V6IntKit.NoHeader(r, "Access-Control-Allow-Origin", "no ACAO");
                });
        }

        /// <summary>
        /// CORS suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor CorsSuiteDescriptor()
        {
            return new TestSuiteDescriptor(
                suiteId: CorsSuite,
                displayName: "V6 Integration: CORS",
                cases: new List<TestCaseDescriptor>
                {
                    C("NoPolicyNoCors", "Without any policy a cross-origin GET receives no CORS headers (breaking default)", null, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        V6IntKit.ServedBy("o1", r, "proxied");
                        V6IntKit.NoCors(r, "no CORS headers");
                    }),

                    C("NoPolicyErrorNoCors", "Without any policy gateway errors carry no CORS headers", null, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/nowhere", "Origin", App).ConfigureAwait(false);
                        V6IntKit.Status(400, r, "no endpoint");
                        V6IntKit.NoCors(r, "no CORS headers");
                    }),

                    C("GlobalAppliesToAll", "Global Settings.Cors applies to every endpoint", (s, a, b) => s.Cors = Policy(App), async h =>
                    {
                        V6Response ra = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        V6Response rb = await V6IntKit.GetAsync(h, "/b", "Origin", App).ConfigureAwait(false);
                        Check.Equal(App, ra.Header("Access-Control-Allow-Origin"), "endpoint a");
                        Check.Equal(App, rb.Header("Access-Control-Allow-Origin"), "endpoint b");
                        Check.Contains(ra.Header("Vary") ?? "", "Origin", "Vary: Origin");
                    }),

                    C("GlobalDisallowedOrigin", "A disallowed origin gets no ACAO but Vary: Origin", (s, a, b) => s.Cors = Policy(App), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", "https://evil.example.org").ConfigureAwait(false);
                        V6IntKit.Status(200, r, "still proxied");
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Origin", "no ACAO");
                        Check.Contains(r.Header("Vary") ?? "", "Origin", "Vary: Origin");
                    }),

                    C("GlobalNoOriginHeader", "A same-origin request (no Origin header) gets no ACAO", (s, a, b) => s.Cors = Policy("*"), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a").ConfigureAwait(false);
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Origin", "no ACAO");
                    }),

                    C("GlobalAppliesToGatewayErrors", "The global policy decorates 400 no-endpoint errors", (s, a, b) => s.Cors = Policy(App), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/nowhere", "Origin", App).ConfigureAwait(false);
                        V6IntKit.Status(400, r, "no endpoint");
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "ACAO on error");
                    }),

                    C("EndpointOverridesGlobal", "A per-endpoint policy overrides the global policy", (s, a, b) =>
                    {
                        s.Cors = Policy(App);
                        a.Cors = Policy("https://other.example.org");
                    }, async h =>
                    {
                        V6Response aApp = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        V6Response aOther = await V6IntKit.GetAsync(h, "/a", "Origin", "https://other.example.org").ConfigureAwait(false);
                        V6Response bApp = await V6IntKit.GetAsync(h, "/b", "Origin", App).ConfigureAwait(false);
                        V6IntKit.NoHeader(aApp, "Access-Control-Allow-Origin", "global origin not allowed on overriding endpoint");
                        Check.Equal("https://other.example.org", aOther.Header("Access-Control-Allow-Origin"), "endpoint origin");
                        Check.Equal(App, bApp.Header("Access-Control-Allow-Origin"), "other endpoint inherits global");
                    }),

                    C("EndpointDisabledOptsOut", "Cors = {Enabled=false} opts an endpoint out of the global policy; null inherits it", (s, a, b) =>
                    {
                        s.Cors = Policy(App);
                        a.Cors = new CorsPolicy { Enabled = false, AllowedOrigins = new List<string> { App } };
                        b.Cors = null;
                    }, async h =>
                    {
                        V6Response ra = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        V6Response rb = await V6IntKit.GetAsync(h, "/b", "Origin", App).ConfigureAwait(false);
                        V6IntKit.NoCors(ra, "disabled endpoint policy: no CORS");
                        Check.Equal(App, rb.Header("Access-Control-Allow-Origin"), "null policy inherits global");
                    }),

                    C("EndpointDisabledPreflightNotAnswered", "A disabled endpoint policy does not answer preflights even when global is enabled", (s, a, b) =>
                    {
                        s.Cors = Policy(App);
                        a.Cors = new CorsPolicy { Enabled = false };
                    }, async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "plain OPTIONS answer");
                        V6IntKit.NoCors(r, "no CORS");
                        Check.Contains(r.Header("Allow") ?? "", "GET", "Allow header");
                    }),

                    C("EndpointOnlyNoGlobal", "An endpoint policy works with no global policy and does not leak to other endpoints", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        Check.Equal(App, (await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false)).Header("Access-Control-Allow-Origin"), "endpoint a");
                        V6IntKit.NoCors(await V6IntKit.GetAsync(h, "/b", "Origin", App).ConfigureAwait(false), "endpoint b");
                    }),

                    C("PreflightDefaults", "Preflight with defaults: 204, ACAO, all methods, requested headers echoed, max-age 600, Vary", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        int before = h.Origins[0].RequestCount;
                        V6Response r = await Preflight(h, "/api/a", App, "POST", "X-Custom, Content-Type").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "preflight");
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "ACAO");
                        Check.Equal("GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS", r.Header("Access-Control-Allow-Methods"), "methods");
                        Check.Equal("X-Custom, Content-Type", r.Header("Access-Control-Allow-Headers"), "headers echoed");
                        Check.Equal("600", r.Header("Access-Control-Max-Age"), "max age");
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Credentials", "no credentials by default");
                        string vary = r.Header("Vary") ?? "";
                        Check.Contains(vary, "Origin", "Vary origin");
                        Check.Contains(vary, "Access-Control-Request-Method", "Vary method");
                        Check.Contains(vary, "Access-Control-Request-Headers", "Vary headers");
                        Check.True(r.Header("x-sb-request-id") != null, "request id");
                        Check.Equal(before, h.Origins[0].RequestCount, "origin not contacted");
                    }),

                    C("PreflightExplicit", "Preflight with explicit methods/headers, credentials and max-age", (s, a, b) =>
                    {
                        a.Cors = new CorsPolicy
                        {
                            Enabled = true,
                            AllowedOrigins = new List<string> { App },
                            AllowedMethods = new List<string> { "get", "post" },
                            AllowedHeaders = new List<string> { "X-Api-Key", "Content-Type" },
                            AllowCredentials = true,
                            MaxAgeSeconds = 120
                        };
                    }, async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET", "X-Other").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "preflight");
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "ACAO echoes");
                        Check.Equal("GET, POST", r.Header("Access-Control-Allow-Methods"), "methods upper-cased");
                        Check.Equal("X-Api-Key, Content-Type", r.Header("Access-Control-Allow-Headers"), "configured headers");
                        Check.Equal("true", r.Header("Access-Control-Allow-Credentials"), "credentials");
                        Check.Equal("120", r.Header("Access-Control-Max-Age"), "max age");
                    }),

                    C("PreflightMaxAgeZero", "MaxAgeSeconds=0 omits Access-Control-Max-Age", (s, a, b) =>
                    {
                        a.Cors = Policy(App);
                        a.Cors.MaxAgeSeconds = 0;
                    }, async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "preflight");
                        V6IntKit.NoHeader(r, "Access-Control-Max-Age", "no max age");
                    }),

                    C("PreflightMaxAgeClamped", "MaxAgeSeconds above 86400 is clamped", (s, a, b) =>
                    {
                        a.Cors = Policy(App);
                        a.Cors.MaxAgeSeconds = 999999;
                    }, async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET").ConfigureAwait(false);
                        Check.Equal("86400", r.Header("Access-Control-Max-Age"), "clamped");
                    }),

                    C("PreflightWildcardMethods", "AllowedMethods [*] echoes the requested method", (s, a, b) =>
                    {
                        a.Cors = Policy(App);
                        a.Cors.AllowedMethods = new List<string> { "*" };
                    }, async h =>
                    {
                        V6Response r = await Preflight(h, "/api/a", App, "post").ConfigureAwait(false);
                        Check.Equal("POST", r.Header("Access-Control-Allow-Methods"), "echoed method");
                    }),

                    C("PreflightNoRequestedHeaders", "With AllowedHeaders [*] and no requested headers, no Allow-Headers is sent", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET").ConfigureAwait(false);
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Headers", "no allow headers");
                    }),

                    C("PreflightDisallowedOrigin", "A preflight from a disallowed origin gets 204 with no ACAO", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        V6Response r = await Preflight(h, "/a", "https://evil.example.org", "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "preflight");
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Origin", "no ACAO");
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Methods", "no methods");
                        Check.Contains(r.Header("Vary") ?? "", "Origin", "Vary");
                    }),

                    C("PreflightUsesRequestedMethodEndpoint", "Preflight resolves the endpoint by Access-Control-Request-Method", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        V6Response post = await Preflight(h, "/api/a", App, "POST").ConfigureAwait(false);
                        Check.Equal(App, post.Header("Access-Control-Allow-Origin"), "POST route found on ep-a");
                    }),

                    C("PreflightUnknownPathGlobal", "A preflight to an unrouted path is answered from the global policy", (s, a, b) => s.Cors = Policy(App), async h =>
                    {
                        V6Response r = await Preflight(h, "/unrouted", App, "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "preflight");
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "global ACAO");
                    }),

                    C("PreflightResponseRules", "Response-phase header rules decorate the preflight answer", (s, a, b) =>
                    {
                        a.Cors = Policy(App);
                        a.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Pre", "{endpoint}"));
                    }, async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET").ConfigureAwait(false);
                        Check.Equal("ep-a", r.Header("X-Pre"), "rule applied");
                    }),

                    C("OptionsNoRouteAllow", "A non-preflight OPTIONS with no OPTIONS route gets 204 with Allow listing matched methods", null, async h =>
                    {
                        int before = h.Origins[0].RequestCount;
                        V6Response r = await V6IntKit.SendAsync(h, HttpMethod.Options, "/api/a", null, null).ConfigureAwait(false);
                        V6IntKit.Status(204, r, "options");
                        Check.Equal("GET, POST, OPTIONS", r.Header("Allow"), "Allow");
                        V6IntKit.NoCors(r, "no CORS");
                        Check.Equal(before, h.Origins[0].RequestCount, "not proxied");
                    }),

                    C("OptionsUnknownPathAllow", "OPTIONS on an unrouted path gets 204 with Allow: OPTIONS", null, async h =>
                    {
                        V6Response r = await V6IntKit.SendAsync(h, HttpMethod.Options, "/unrouted", null, null).ConfigureAwait(false);
                        V6IntKit.Status(204, r, "options");
                        Check.Equal("OPTIONS", r.Header("Allow"), "Allow");
                    }),

                    C("PreflightNoPolicyNoRoute", "A preflight with no policy and no OPTIONS route gets 204 + Allow and no CORS", null, async h =>
                    {
                        V6Response r = await Preflight(h, "/a", App, "GET").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "options");
                        Check.Equal("GET, OPTIONS", r.Header("Allow"), "Allow");
                        V6IntKit.NoCors(r, "no CORS");
                    }),

                    C("PreflightProxiedWhenOptionsRoute", "A preflight for a path with an OPTIONS route and no policy is proxied to the origin", null, async h =>
                    {
                        int before = h.Origins[1].RequestCount;
                        V6Response r = await Preflight(h, "/api/b", App, "GET").ConfigureAwait(false);
                        Check.Equal("o2", r.OriginId, "proxied to o2: " + r);
                        Check.Equal(before + 1, h.Origins[1].RequestCount, "origin contacted");
                    }),

                    C("PreflightPolicyBeatsOptionsRoute", "With an enabled policy, a preflight is answered by the gateway even if an OPTIONS route exists", (s, a, b) => b.Cors = Policy(App), async h =>
                    {
                        int before = h.Origins[1].RequestCount;
                        V6Response r = await Preflight(h, "/api/b", App, "OPTIONS").ConfigureAwait(false);
                        V6IntKit.Status(204, r, "preflight");
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "ACAO");
                        Check.Equal(before, h.Origins[1].RequestCount, "origin not contacted");
                    }),

                    C("UpstreamAcaoReplaced", "An enabled policy replaces upstream CORS headers", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        h.Origins[0].ExtraResponseHeaders["Access-Control-Allow-Origin"] = "https://upstream.example";
                        h.Origins[0].ExtraResponseHeaders["Access-Control-Allow-Credentials"] = "true";
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "policy ACAO");
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Credentials", "upstream credentials removed");
                    }),

                    C("UpstreamAcaoRemovedForDisallowed", "An enabled policy removes upstream ACAO for a disallowed origin", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        h.Origins[0].ExtraResponseHeaders["Access-Control-Allow-Origin"] = "*";
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", "https://evil.example.org").ConfigureAwait(false);
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Origin", "upstream ACAO removed");
                    }),

                    C("UpstreamAcaoPreservedNoPolicy", "Without a policy, upstream CORS headers pass through", null, async h =>
                    {
                        h.Origins[0].ExtraResponseHeaders["Access-Control-Allow-Origin"] = "https://upstream.example";
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal("https://upstream.example", r.Header("Access-Control-Allow-Origin"), "upstream ACAO");
                    }),

                    C("UpstreamAcaoPreservedDisabled", "With a disabled endpoint policy, upstream CORS headers pass through", (s, a, b) =>
                    {
                        s.Cors = Policy(App);
                        a.Cors = new CorsPolicy { Enabled = false };
                    }, async h =>
                    {
                        h.Origins[0].ExtraResponseHeaders["Access-Control-Allow-Origin"] = "https://upstream.example";
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal("https://upstream.example", r.Header("Access-Control-Allow-Origin"), "upstream ACAO");
                    }),

                    Wild("WildcardSubdomain", "https://app.example.com", true),
                    Wild("WildcardDeepSubdomain", "https://a.b.example.com", true),
                    Wild("WildcardBareDomain", "https://example.com", false),
                    Wild("WildcardSchemeMismatch", "http://app.example.com", false),
                    Wild("WildcardLookalike", "https://app.evilexample.com", false),
                    Wild("WildcardWithPort", "https://app.example.com:8443", false),

                    C("OriginCaseInsensitive", "Origin matching is case-insensitive", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", "HTTPS://APP.EXAMPLE.COM").ConfigureAwait(false);
                        Check.Equal("HTTPS://APP.EXAMPLE.COM", r.Header("Access-Control-Allow-Origin"), "echoed as sent");
                    }),

                    C("StarWithoutCredentials", "AllowedOrigins [*] without credentials returns ACAO *", (s, a, b) => a.Cors = Policy("*"), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal("*", r.Header("Access-Control-Allow-Origin"), "star");
                        V6IntKit.NoHeader(r, "Access-Control-Allow-Credentials", "no credentials");
                    }),

                    C("CredentialsEchoOrigin", "AllowCredentials echoes the request origin and sends Allow-Credentials", (s, a, b) =>
                    {
                        a.Cors = Policy(App);
                        a.Cors.AllowCredentials = true;
                    }, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "echoed");
                        Check.Equal("true", r.Header("Access-Control-Allow-Credentials"), "credentials");
                    }),

                    C("CredentialsWithStarEchoes", "AllowCredentials with [*] never returns ACAO * (echoes the origin instead)", (s, a, b) =>
                    {
                        a.Cors = Policy("*");
                        a.Cors.AllowCredentials = true;
                    }, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal(App, r.Header("Access-Control-Allow-Origin"), "echoed, not *");
                    }),

                    C("ExposedHeaders", "ExposedHeaders are sent as Access-Control-Expose-Headers", (s, a, b) =>
                    {
                        a.Cors = Policy(App);
                        a.Cors.ExposedHeaders = new List<string> { "x-sb-request-id", " X-Total " };
                    }, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        Check.Equal("x-sb-request-id, X-Total", r.Header("Access-Control-Expose-Headers"), "expose");
                    }),

                    C("NoExposedHeadersByDefault", "No Expose-Headers is sent when ExposedHeaders is empty", (s, a, b) => a.Cors = Policy(App), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false);
                        V6IntKit.NoHeader(r, "Access-Control-Expose-Headers", "no expose");
                    }),

                    C("LiveGlobalToggle", "Enabling the global policy at runtime takes effect on the next request", null, async h =>
                    {
                        V6IntKit.NoCors(await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false), "before");
                        h.Settings.Cors = Policy(App);
                        Check.Equal(App, (await V6IntKit.GetAsync(h, "/a", "Origin", App).ConfigureAwait(false)).Header("Access-Control-Allow-Origin"), "after");
                    }),

                    Infra("InfraOpenApiGet", "GET /openapi.json keeps ACAO * regardless of gateway policy", HttpMethod.Get, "/openapi.json", false),
                    Infra("InfraOpenApiOptions", "OPTIONS /openapi.json keeps ACAO *", HttpMethod.Options, "/openapi.json", false),
                    Infra("InfraSwaggerGet", "GET /swagger keeps ACAO *", HttpMethod.Get, "/swagger", false),
                    Infra("InfraSwaggerOptions", "OPTIONS /swagger keeps ACAO *", HttpMethod.Options, "/swagger", false),
                    Infra("InfraManagementGet", "GET on the management API keeps ACAO * (even when unauthorized)", HttpMethod.Get, "/_sb/v1.0/endpoints", true),
                    Infra("InfraManagementOptions", "OPTIONS on the management API keeps ACAO *", HttpMethod.Options, "/_sb/v1.0/endpoints", true),
                    Infra("InfraMgmtOpenApiGatewayOff", "GET /openapi.json served by the management API keeps ACAO * when the gateway OpenAPI is disabled (dashboard API Explorer)", HttpMethod.Get, "/openapi.json", true, false),
                    Infra("InfraMgmtOpenApiGatewayOffOptions", "OPTIONS /openapi.json keeps ACAO * when the gateway OpenAPI is disabled", HttpMethod.Options, "/openapi.json", true, false),
                    Infra("InfraMgmtSwaggerGatewayOff", "GET /swagger served by the management API keeps ACAO * when the gateway OpenAPI is disabled", HttpMethod.Get, "/swagger", true, false),
                    GatewayInfraPath("GatewayManagementPathNotPermissive", "/_sb/v1.0/endpoints"),
                    GatewayInfraPath("GatewayOpenApiPathNotPermissive", "/openapi.json"),
                }
            );
        }

        #endregion
    }
}
