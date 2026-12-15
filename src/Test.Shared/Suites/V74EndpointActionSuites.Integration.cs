namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0 items 6 and 12, end to end: endpoints that answer by themselves, and response rules over real origins.
    /// </summary>
    public static partial class V74EndpointActionSuites
    {
        #region Private-Members

        private const string StaticIntSuiteId = "V74Int_StaticEndpoints";
        private const string RulesIntSuiteId = "V74Int_ResponseRules";

        private const string RobotsBody = "User-agent: *\nDisallow: /private/\n";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the endpoint action integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor StaticIntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                StaticCase("RespondAndDecorations", "A Respond endpoint answers without an origin, with its headers, x-sb-request-id, and CORS", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    {
                        List<string> seen = new List<string>();
                        using (MeterListener listener = Listen(seen, "switchboard_static_responses_total"))
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url("/robots.txt")))
                        {
                            req.Headers.TryAddWithoutValidation("Origin", "https://app.example");
                            using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                            {
                                Check.Equal(200, (int)resp.StatusCode, "status");
                                Check.Equal(RobotsBody, await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "body");
                                Check.Equal("text/plain; charset=utf-8", resp.Content.Headers.ContentType?.ToString(), "content type");
                                Check.Equal("max-age=3600", Header(resp, "Cache-Control"), "configured header");
                                Check.True(Header(resp, "x-sb-request-id") != null, "request id");
                                Check.Equal("https://app.example", Header(resp, "Access-Control-Allow-Origin"), "CORS applied");
                                Check.True(Header(resp, "x-sb-origin-id") == null, "no origin");
                            }
                            // The metric is recorded after the response is sent, so wait while the listener still listens.
                            Check.True(await WaitSeenAsync(seen, "robots|Respond|200", ct).ConfigureAwait(false), "telemetry: " + Joined(seen));
                        }
                        Check.Equal(0, h.Origins.Sum(o => o.RequestCount), "no origin request");
                    }
                }),

                StaticCase("Head", "HEAD gets the headers and Content-Length of the GET without a body", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Head, h.Url("/robots.txt")))
                    using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "status");
                        Check.Equal((long)Encoding.UTF8.GetByteCount(RobotsBody), resp.Content.Headers.ContentLength ?? -1, "length of the GET");
                        Check.Equal(0, (await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "no body");
                    }
                }),

                StaticCase("CatchAllTemplate", "A catch-all value lands in a JSON body escaped, with the configured status", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/v1/orders/42"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(410, (int)resp.StatusCode, "gone");
                        Check.Equal("{\"error\":\"gone\",\"path\":\"orders/42\",\"status\":410}", await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "templated");
                    }
                }),

                StaticCase("Compression", "A large static body is compressed by the endpoint's Compression policy", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url("/big")))
                    {
                        req.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
                        using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "status");
                            Check.True(resp.Content.Headers.ContentEncoding.Contains("gzip"), "gzip");
                            byte[] body = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                            Check.True(body.Length < 4000, "smaller: " + body.Length);
                        }
                    }
                }),

                StaticCase("Redirect", "A redirect builds its Location from the catch-all, keeps the query, and sends no body", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    {
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/docs/guide/intro?lang=en"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(301, (int)resp.StatusCode, "status");
                            Check.Equal("https://example.com/docs/guide/intro?lang=en", resp.Headers.Location?.OriginalString, "location");
                            Check.Equal(0, (await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "no body");
                        }
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/go//evil.example/x"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(302, (int)resp.StatusCode, "status");
                            string? location = resp.Headers.Location?.OriginalString;
                            Check.True(location != null && location.StartsWith("/", StringComparison.Ordinal) && !location.StartsWith("//", StringComparison.Ordinal), "never protocol-relative: " + location);
                        }
                    }
                }),

                StaticCase("AuthAndRateLimitFirst", "Authentication and the rate limit run before a static answer", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    {
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/secure-static"), ct).ConfigureAwait(false))
                            Check.Equal(401, (int)resp.StatusCode, "no key");
                        int ok = 0, limited = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url("/secure-static")))
                            {
                                req.Headers.TryAddWithoutValidation("x-api-key", "secret-key");
                                using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                                {
                                    if ((int)resp.StatusCode == 200) ok++;
                                    else if ((int)resp.StatusCode == 429) limited++;
                                }
                            }
                        }
                        Check.True(ok >= 1 && ok <= 2, "within the limit: " + ok);
                        Check.True(limited >= 2, "then limited: " + limited);
                    }
                }),

                StaticCase("Options", "OPTIONS on a static path (no OPTIONS route) gets 204 with Allow", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Options, h.Url("/robots.txt")))
                    using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)resp.StatusCode, "status");
                        Check.Contains(String.Join(",", resp.Content.Headers.Allow.Concat(resp.Headers.TryGetValues("Allow", out IEnumerable<string>? a) ? a : Array.Empty<string>())) + Header(resp, "Allow"), "GET", "Allow lists GET");
                    }
                }),

                StaticCase("ManagementApi", "The management API creates static endpoints, refuses origins for them, and checks forward origins", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                    using (h)
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        string body = "{\"Identifier\":\"sec-txt\",\"Action\":\"Respond\",\"Respond\":{\"ContentType\":\"text/plain\",\"Body\":\"Contact: mailto:security@example.com\\n\"}}";
                        JsonObject created = await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/endpoints"), body, 201, ct).ConfigureAwait(false);
                        string guid = created["GUID"]!.GetValue<string>();
                        Check.Equal("Respond", created["Action"]!.GetValue<string>(), "action stored");
                        await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/routes"), "{\"EndpointIdentifier\":\"sec-txt\",\"EndpointGUID\":\"" + guid + "\",\"HttpMethod\":\"GET\",\"UrlPattern\":\"/.well-known/security.txt\"}", 201, ct).ConfigureAwait(false);

                        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                        int status = 0;
                        while (DateTime.UtcNow < deadline)
                        {
                            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/.well-known/security.txt"), ct).ConfigureAwait(false))
                            {
                                status = (int)resp.StatusCode;
                                if (status == 200)
                                {
                                    Check.Equal("Contact: mailto:security@example.com\n", await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "body");
                                    break;
                                }
                            }
                            await Task.Delay(100, ct).ConfigureAwait(false);
                        }
                        Check.Equal(200, status, "served after the reload");

                        JsonObject origin = await Json(HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/origins/" + Uri.EscapeDataString("Server 1")), null, 200, ct).ConfigureAwait(false);
                        string originGuid = origin["GUID"]!.GetValue<string>();
                        string mapping = "{\"EndpointIdentifier\":\"sec-txt\",\"EndpointGUID\":\"" + guid + "\",\"OriginIdentifier\":\"Server 1\",\"OriginGUID\":\"" + originGuid + "\"}";
                        JsonObject refused = await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/mappings"), mapping, 400, ct).ConfigureAwait(false);
                        Check.Contains(refused.ToJsonString(), "InvalidEndpointAction", "mapping refused");

                        // A proxy endpoint with a mapping cannot become static until the mapping is gone.
                        JsonObject proxy = await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/endpoints"), "{\"Identifier\":\"was-proxy\"}", 201, ct).ConfigureAwait(false);
                        string proxyGuid = proxy["GUID"]!.GetValue<string>();
                        JsonObject map = await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/mappings"), "{\"EndpointIdentifier\":\"was-proxy\",\"EndpointGUID\":\"" + proxyGuid + "\",\"OriginIdentifier\":\"Server 1\",\"OriginGUID\":\"" + originGuid + "\"}", 201, ct).ConfigureAwait(false);
                        proxy["Action"] = "Redirect";
                        proxy["Redirect"] = new JsonObject { ["StatusCode"] = 308, ["Location"] = "https://example.com/" };
                        await Json(HttpMethod.Put, h.ManagementUrl("/_sb/v1.0/endpoints/" + proxyGuid), proxy.ToJsonString(), 400, ct).ConfigureAwait(false);
                        await Json(HttpMethod.Delete, h.ManagementUrl("/_sb/v1.0/mappings/" + map["Id"]!.GetValue<int>()), null, 204, ct).ConfigureAwait(false);
                        await Json(HttpMethod.Put, h.ManagementUrl("/_sb/v1.0/endpoints/" + proxyGuid), proxy.ToJsonString(), 200, ct).ConfigureAwait(false);

                        // Forward rules must name an existing HTTP origin.
                        JsonObject withRule = await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/endpoints"),
                            "{\"Identifier\":\"ruled\",\"ResponseRules\":[{\"Match\":{\"StatusCodes\":\"502\"},\"Action\":\"Forward\",\"Forward\":{\"Origin\":\"no-such-origin\"}}]}", 400, ct).ConfigureAwait(false);
                        Check.Contains(withRule.ToJsonString(), "ResponseRuleOriginNotFound", "unknown forward origin");
                        await Json(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/endpoints"),
                            "{\"Identifier\":\"ruled\",\"ResponseRules\":[{\"Match\":{\"StatusCodes\":\"502\"},\"Action\":\"Forward\",\"Forward\":{\"Origin\":\"Server 1\"}}]}", 201, ct).ConfigureAwait(false);
                    }
                }),

                StaticCase("ProxyEndpointsUnchanged", "Proxy endpoints in the same configuration still reach their origins", async ct =>
                {
                    using (ProxyHarness h = await StaticHarness(ct).ConfigureAwait(false))
                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/users"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "proxied");
                        Check.True(Header(resp, "x-sb-origin-id") != null, "from an origin");
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: StaticIntSuiteId, displayName: "v7.4 integration: static response and redirect endpoints", cases: cases);
        }

        /// <summary>
        /// Build the response rule integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RulesIntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                RulesCase("RespondReplaces404", "An origin 404 is replaced by the rule's page; the HTML value is escaped; telemetry names the rule", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct).ConfigureAwait(false))
                    {
                        List<string> seen = new List<string>();
                        using (MeterListener listener = Listen(seen, "switchboard_response_rules_total"))
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/missing?status=404"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)resp.StatusCode, "status");
                            Check.Equal("<h1>Not here: /compress/missing</h1>", await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "friendly page");
                            Check.Equal("text/html; charset=utf-8", resp.Content.Headers.ContentType?.ToString(), "content type");
                            Check.True(Header(resp, "x-sb-request-id") != null, "request id");
                            // The metric is recorded after the response is sent, so wait while the listener still listens.
                            Check.True(await WaitSeenAsync(seen, "rules|friendly-404|Respond|404", ct).ConfigureAwait(false), "telemetry: " + Joined(seen));
                        }
                    }
                }),

                RulesCase("HeadIntercepted", "HEAD of an intercepted response gets the replacement's headers only", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct).ConfigureAwait(false))
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Head, h.Url("/compress/missing?status=404")))
                    using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        Check.Equal(404, (int)resp.StatusCode, "status");
                        Check.Equal((long)"<h1>Not here: /compress/missing</h1>".Length, resp.Content.Headers.ContentLength ?? -1, "replacement length");
                        Check.Equal(0, (await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "no body");
                    }
                }),

                RulesCase("HeaderCondition", "A rule with a header condition applies only when the origin sends that header", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct).ConfigureAwait(false))
                    {
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=503"), ct).ConfigureAwait(false))
                            Check.Equal(503, (int)resp.StatusCode, "relayed without the header");
                        h.Origins[0].ExtraResponseHeaders["X-Mode"] = "maint";
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=503"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(302, (int)resp.StatusCode, "redirected");
                            Check.Equal("/maintenance", resp.Headers.Location?.OriginalString, "location");
                        }
                    }
                }),

                RulesCase("Template", "The Template action renders the standard error body with the origin's status", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct).ConfigureAwait(false))
                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=502&type=text/html"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(502, (int)resp.StatusCode, "status kept");
                        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Contains(body, "BadGateway", "standard error body: " + body);
                        Check.False(body.Contains("\"id\":0", StringComparison.Ordinal), "origin body not relayed");
                    }
                }),

                RulesCase("Forward", "Forward sends the request once to another origin; its response is relayed and not intercepted again", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct).ConfigureAwait(false))
                    {
                        int before = h.Origins[1].RequestCount;
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=418"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "fallback origin answered");
                            Check.Equal(OriginHost.CompressibleBody(100), await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "fallback body");
                            Check.Equal("Server 2", Header(resp, "x-sb-origin-id"), "from the forward origin");
                        }
                        Check.Equal(before + 1, h.Origins[1].RequestCount, "one forward");
                        Check.Contains(h.Origins[1].LastRequestUrl ?? "", "/compress/fallback?size=100", "forward path");

                        // The forward target answers 404: the 404 rule does not apply to a forwarded response (no loop).
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=451"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)resp.StatusCode, "forwarded 404 relayed");
                            Check.False((await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("Not here", StringComparison.Ordinal), "not intercepted again");
                        }
                    }
                }),

                RulesCase("ForwardUnavailable", "A forward to an unavailable origin answers 502", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct).ConfigureAwait(false))
                    {
                        h.Origins[1].HealthStatusCode = 500;
                        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                        while (h.Settings.Origins[1].Healthy)
                        {
                            if (DateTime.UtcNow > deadline) throw new TimeoutException("origin did not become unhealthy");
                            await Task.Delay(50, ct).ConfigureAwait(false);
                        }
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=418"), ct).ConfigureAwait(false))
                            Check.Equal(502, (int)resp.StatusCode, "forward failed");
                    }
                }),

                RulesCase("RetriesBeforeInterception", "Retries and failover run first; a rule sees only the final response", async ct =>
                {
                    using (ProxyHarness h = await RetryHarness(ct).ConfigureAwait(false))
                    {
                        h.Origins[0].ForcedStatusCode = 503;
                        for (int i = 0; i < 4; i++)
                        {
                            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/retry/x"), ct).ConfigureAwait(false))
                            {
                                Check.Equal(200, (int)resp.StatusCode, "retried onto the healthy origin");
                                Check.Contains(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "Server 2", "origin body");
                            }
                        }
                        h.Origins[1].ForcedStatusCode = 503;
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/retry/x"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "intercepted final 503");
                            Check.Equal("fallback 503", await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "rule body");
                        }
                    }
                }),

                RulesCase("CacheNotStored", "An intercepted response is never stored in the cache; other responses are cached as before", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct, s => { ApiEndpoint ep = s.Endpoints.First(e => e.Identifier == "rules"); ep.Cache.Enabled = true; ep.Cache.DefaultTtlSeconds = 60; }).ConfigureAwait(false))
                    {
                        int start = h.Origins[0].RequestCount;
                        for (int i = 0; i < 2; i++)
                        {
                            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/m?status=404"), ct).ConfigureAwait(false))
                                Check.Equal(404, (int)resp.StatusCode, "intercepted");
                        }
                        Check.Equal(start + 2, h.Origins[0].RequestCount, "both reached the origin");

                        int mid = h.Origins[0].RequestCount;
                        for (int i = 0; i < 2; i++)
                        {
                            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/ok?size=200"), ct).ConfigureAwait(false))
                                Check.Equal(200, (int)resp.StatusCode, "ok");
                        }
                        Check.Equal(mid + 1, h.Origins[0].RequestCount, "second from the cache");
                    }
                }),

                RulesCase("PassiveHealthCounts", "An intercepted 5xx still counts toward passive ejection", async ct =>
                {
                    using (ProxyHarness h = await RulesHarness(ct, s => s.Origins[0].MaxFailures = 2).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/compress/x?status=500"), ct).ConfigureAwait(false))
                                Check.Equal(500, (int)resp.StatusCode, "templated 500");
                        }
                        // The outcome is recorded after the response is sent; allow it a moment.
                        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                        while (h.Settings.Origins[0].EjectedUntilUtc == null && DateTime.UtcNow < deadline)
                            await Task.Delay(25, ct).ConfigureAwait(false);
                        Check.True(h.Settings.Origins[0].EjectedUntilUtc != null, "origin ejected");
                    }
                }),

                RulesCase("NeverMatchingIsIdentical", "A rule that never matches leaves responses byte for byte as without rules", async ct =>
                {
                    Tuple<string, byte[]> with;
                    Tuple<string, byte[]> without;
                    using (ProxyHarness h = await RulesHarness(ct, s => s.Endpoints.First(e => e.Identifier == "rules").ResponseRules = new List<ResponseRule> { new ResponseRule { Match = new ResponseRuleMatch { StatusCodes = "599" } } }).ConfigureAwait(false))
                        with = await Snapshot(h, "/compress/same?size=3000&etag=1", ct).ConfigureAwait(false);
                    using (ProxyHarness h = await RulesHarness(ct, s => s.Endpoints.First(e => e.Identifier == "rules").ResponseRules = new List<ResponseRule>()).ConfigureAwait(false))
                        without = await Snapshot(h, "/compress/same?size=3000&etag=1", ct).ConfigureAwait(false);
                    Check.Equal(without.Item1, with.Item1, "headers");
                    Check.True(with.Item2.SequenceEqual(without.Item2), "body bytes");
                })
            };
            return new TestSuiteDescriptor(suiteId: RulesIntSuiteId, displayName: "v7.4 integration: response rules", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor StaticCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: StaticIntSuiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        private static TestCaseDescriptor RulesCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: RulesIntSuiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        private static ApiEndpoint Endpoint(string id, Dictionary<string, List<string>> routes)
        {
            return new ApiEndpoint
            {
                Identifier = id,
                Name = id,
                Unauthenticated = new ApiEndpointGroup { ParameterizedUrls = routes },
                OriginServers = new List<string>()
            };
        }

        private static async Task<ProxyHarness> Start(ProxyHarness h, CancellationToken ct)
        {
            try
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                return h;
            }
            catch
            {
                h.Dispose();
                throw;
            }
        }

        private static Task<ProxyHarness> StaticHarness(CancellationToken ct)
        {
            ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: s =>
            {
                ApiEndpoint robots = Endpoint("robots", new Dictionary<string, List<string>> { { "GET", new List<string> { "/robots.txt" } }, { "HEAD", new List<string> { "/robots.txt" } } });
                robots.Action = EndpointActionEnum.Respond;
                robots.Respond = new StaticResponse { Body = RobotsBody };
                robots.Respond.Headers["Cache-Control"] = "max-age=3600";
                robots.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example" } };
                s.Endpoints.Insert(0, robots);

                ApiEndpoint gone = Endpoint("gone", new Dictionary<string, List<string>> { { "GET", new List<string> { "/v1/{*rest}" } } });
                gone.Action = EndpointActionEnum.Respond;
                gone.Respond = new StaticResponse { StatusCode = 410, ContentType = "application/json", Body = "{\"error\":\"gone\",\"path\":\"{rest}\",\"status\":{status}}" };
                s.Endpoints.Add(gone);

                ApiEndpoint big = Endpoint("big", new Dictionary<string, List<string>> { { "GET", new List<string> { "/big" } } });
                big.Action = EndpointActionEnum.Respond;
                big.Respond = new StaticResponse { ContentType = "application/json", Body = OriginHost.CompressibleBody(8000) };
                big.Compression.Enabled = true;
                s.Endpoints.Add(big);

                ApiEndpoint docs = Endpoint("docs", new Dictionary<string, List<string>> { { "GET", new List<string> { "/docs/{*rest}" } } });
                docs.Action = EndpointActionEnum.Redirect;
                docs.Redirect = new RedirectResponse { StatusCode = 301, Location = "https://example.com/docs/{rest}", PreserveQuery = true };
                s.Endpoints.Add(docs);

                ApiEndpoint go = Endpoint("go", new Dictionary<string, List<string>> { { "GET", new List<string> { "/go/{*rest}" } } });
                go.Action = EndpointActionEnum.Redirect;
                go.Redirect = new RedirectResponse { Location = "/{rest}" };
                s.Endpoints.Add(go);

                ApiEndpoint secure = new ApiEndpoint
                {
                    Identifier = "secure-static",
                    Name = "secure-static",
                    Authenticated = new ApiEndpointGroup { ParameterizedUrls = new Dictionary<string, List<string>> { { "GET", new List<string> { "/secure-static" } } } },
                    OriginServers = new List<string>(),
                    Action = EndpointActionEnum.Respond,
                    Respond = new StaticResponse { Body = "hello {identity}" }
                };
                secure.Authentication.ApiKey.Enabled = true;
                secure.Authentication.ApiKey.UseCredentialStore = false;
                secure.Authentication.ApiKey.HeaderName = "x-api-key";
                secure.Authentication.ApiKey.Keys = new List<StaticApiKey> { new StaticApiKey { Name = "k1", Key = "secret-key" } };
                secure.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 2, WindowSeconds = 60 };
                s.Endpoints.Add(secure);
            });
            return Start(h, ct);
        }

        private static Task<ProxyHarness> RulesHarness(CancellationToken ct, Action<SwitchboardSettings>? extra = null)
        {
            ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, configure: s =>
            {
                ApiEndpoint rules = Endpoint("rules", new Dictionary<string, List<string>>
                {
                    { "GET", new List<string> { "/compress/{*rest}" } },
                    { "HEAD", new List<string> { "/compress/{*rest}" } }
                });
                rules.OriginServers = new List<string> { "Server 1" };
                StaticResponse page = new StaticResponse { StatusCode = 404, ContentType = "text/html; charset=utf-8", Body = "<h1>Not here: {path}</h1>" };
                rules.ResponseRules = new List<ResponseRule>
                {
                    new ResponseRule { Name = "friendly-404", Match = new ResponseRuleMatch { StatusCodes = "404" }, Respond = page },
                    new ResponseRule { Name = "maint", Match = new ResponseRuleMatch { StatusCodes = "503", Header = "X-Mode", Operator = MatchConditionOperatorEnum.Equals, Value = "maint" }, Action = ResponseRuleActionEnum.Redirect, Redirect = new RedirectResponse { Location = "/maintenance" } },
                    new ResponseRule { Name = "errors", Match = new ResponseRuleMatch { StatusCodes = "500-502" }, Action = ResponseRuleActionEnum.Template },
                    new ResponseRule { Name = "teapot", Match = new ResponseRuleMatch { StatusCodes = "418" }, Action = ResponseRuleActionEnum.Forward, Forward = new ResponseRuleForward { Origin = "Server 2", Path = "/compress/fallback?size=100" } },
                    new ResponseRule { Name = "legal", Match = new ResponseRuleMatch { StatusCodes = "451" }, Action = ResponseRuleActionEnum.Forward, Forward = new ResponseRuleForward { Origin = "Server 2", Path = "/compress/fallback?status=404" } }
                };
                s.Endpoints.Add(rules);
                foreach (OriginServer o in s.Origins)
                {
                    o.HealthCheckIntervalMs = 250;
                    o.UnhealthyThreshold = 1;
                }
                extra?.Invoke(s);
            });
            return Start(h, ct);
        }

        private static Task<ProxyHarness> RetryHarness(CancellationToken ct)
        {
            ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, configure: s =>
            {
                ApiEndpoint ep = Endpoint("retry", new Dictionary<string, List<string>> { { "GET", new List<string> { "/retry/{*rest}" } } });
                ep.OriginServers = new List<string> { "Server 1", "Server 2" };
                ep.MaxRetries = 1;
                ep.RetryPolicy.RetryOnStatusCodes = new List<int> { 503 };
                ep.ResponseRules = new List<ResponseRule>
                {
                    new ResponseRule { Match = new ResponseRuleMatch { StatusCodes = "503" }, Respond = new StaticResponse { Body = "fallback {status}" } }
                };
                s.Endpoints.Add(ep);
                foreach (OriginServer o in s.Origins) o.MaxFailures = 0;
            });
            return Start(h, ct);
        }

        private static async Task<Tuple<string, byte[]>> Snapshot(ProxyHarness h, string path, CancellationToken ct)
        {
            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url(path), ct).ConfigureAwait(false))
            {
                List<string> lines = new List<string> { ((int)resp.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) };
                foreach (KeyValuePair<string, IEnumerable<string>> header in resp.Headers.Concat(resp.Content.Headers))
                {
                    if (header.Key.Equals("Date", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("x-sb-request-id", StringComparison.OrdinalIgnoreCase)) continue;
                    lines.Add(header.Key.ToLowerInvariant() + ": " + String.Join(",", header.Value));
                }
                lines.Sort(StringComparer.Ordinal);
                return Tuple.Create(String.Join("\n", lines), await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            }
        }

        private static async Task<JsonObject> Json(HttpMethod method, string url, string? body, int expectedStatus, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sbadmin");
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(expectedStatus, (int)resp.StatusCode, method + " " + url + ": " + text);
                    return String.IsNullOrWhiteSpace(text) ? new JsonObject() : (JsonNode.Parse(text) as JsonObject ?? new JsonObject());
                }
            }
        }

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        // The gateway records the metric after the response is sent, so the client can see the response first.
        private static async Task<bool> WaitSeenAsync(List<string> seen, string expected, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                lock (seen)
                {
                    if (seen.Contains(expected)) return true;
                }
                if (DateTime.UtcNow > deadline) return false;
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
        }

        private static string Joined(List<string> seen)
        {
            lock (seen) return String.Join(" ", seen);
        }

        private static MeterListener Listen(List<string> seen, string instrumentName)
        {
            MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == instrumentName) l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            {
                List<string> parts = new List<string>();
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (tag.Key == "endpoint" || tag.Key == "rule" || tag.Key == "action" || tag.Key == "status" || tag.Key == "origin_status")
                        parts.Add(tag.Key + "=" + tag.Value);
                }
                parts.Sort(StringComparer.Ordinal);
                lock (seen) seen.Add(Compose(parts));
            });
            listener.Start();
            return listener;
        }

        // endpoint|rule|action|status as "a|b|c|d" in the order endpoint, rule (when present), action, status or origin_status.
        private static string Compose(List<string> parts)
        {
            Func<string, string?> get = key => parts.FirstOrDefault(p => p.StartsWith(key + "=", StringComparison.Ordinal))?.Substring(key.Length + 1);
            List<string> values = new List<string>();
            foreach (string key in new[] { "endpoint", "rule", "action", "status", "origin_status" })
            {
                string? v = get(key);
                if (v != null) values.Add(v);
            }
            return String.Join("|", values);
        }

        #endregion
    }
}
