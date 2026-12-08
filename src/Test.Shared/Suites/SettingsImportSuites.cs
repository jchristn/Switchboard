namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver.Core;

    /// <summary>
    /// Exercises <see cref="SettingsImportService"/> against fresh temporary databases on the selected provider.
    /// Each case is fully self-contained (its own database) so it can run in any order or runner.
    /// </summary>
    public static class SettingsImportSuites
    {
        private static readonly LoggingModule _Logging = CreateQuietLogging();

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static LoggingModule CaptureWarnings(List<string> lines)
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Warn;
            logging.MessageLogged += entry =>
            {
                if (entry?.Message == null) return;
                lock (lines) lines.Add(entry.Message);
            };
            return logging;
        }

        /// <summary>
        /// The settings-import suite.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { Suite() }; }
        }

        /// <summary>
        /// Build the settings-import suite descriptor.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Suite()
        {
            return new TestSuiteDescriptor(
                suiteId: "SettingsImport",
                displayName: "Settings Import Service",
                cases: new List<TestCaseDescriptor>
                {
                    Case("ImportOrigins", "Initial import of origins to empty database", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer
                        {
                            Identifier = "origin1",
                            Name = "Origin Server 1",
                            Hostname = "localhost",
                            Port = 8001,
                            Ssl = false,
                            HealthCheckIntervalMs = 5000,
                            HealthCheckMethod = HttpMethod.GET,
                            HealthCheckUrl = "/health",
                            UnhealthyThreshold = 3,
                            HealthyThreshold = 2,
                            MaxParallelRequests = 10,
                            RateLimitRequestsThreshold = 100
                        });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "origin2", Name = "Origin Server 2", Hostname = "localhost", Port = 8002, Ssl = true });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        Check.True(await svc.HasItemsToImportAsync(), "HasItemsToImportAsync true");
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(2, result.OriginsImported, "OriginsImported");
                        Check.Equal(0, result.OriginsSkipped, "OriginsSkipped");

                        List<OriginServerConfig> origins = await ctx.Client.OriginServers.AllAsync();
                        Check.Equal(2, origins.Count, "db origin count");
                        OriginServerConfig? o1 = await ctx.Client.OriginServers.GetByIdentifierAsync("origin1");
                        Check.True(o1 != null, "origin1 present");
                        Check.Equal(8001, o1!.Port, "origin1 port");
                        Check.Equal("/health", o1.HealthCheckUrl, "origin1 health url");
                    }),

                    Case("ImportEndpoints", "Initial import of endpoints to empty database", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "backend", Hostname = "localhost", Port = 9000 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "api-v1",
                            Name = "API v1",
                            TimeoutMs = 30000,
                            LoadBalancing = LoadBalancingMode.RoundRobin,
                            BlockHttp10 = true,
                            MaxRequestBodySize = 1048576,
                            IncludeAuthContextHeader = true,
                            AuthContextHeader = "x-auth-context",
                            UseGlobalBlockedHeaders = true,
                            OriginServers = new List<string> { "backend" }
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.EndpointsImported, "EndpointsImported");
                        Check.Equal(1, result.OriginsImported, "OriginsImported");

                        ApiEndpointConfig? cfg = await ctx.Client.ApiEndpoints.GetByIdentifierAsync("api-v1");
                        Check.True(cfg != null, "endpoint present");
                        Check.Equal(30000, cfg!.TimeoutMs, "endpoint timeout");
                        Check.Equal("RoundRobin", cfg.LoadBalancingMode, "endpoint lb mode");
                        Check.True(cfg.BlockHttp10, "endpoint block http10");
                        Check.Equal(1048576, cfg.MaxRequestBodySize, "endpoint max body");
                    }),

                    Case("RefreshExistingOrigins", "A stored origin the settings file defines is updated from the file", async ctx =>
                    {
                        await ctx.Client.OriginServers.CreateAsync(new OriginServerConfig { Identifier = "existing-origin", Name = "Existing Origin (DB)", Hostname = "db-host", Port = 1234 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "existing-origin", Name = "Settings Origin", Hostname = "settings-host", Port = 9999 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "new-origin", Hostname = "localhost", Port = 8080 });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.OriginsImported, "OriginsImported");
                        Check.Equal(1, result.OriginsUpdated, "OriginsUpdated");
                        Check.Equal(0, result.OriginsSkipped, "OriginsSkipped");

                        OriginServerConfig? existing = await ctx.Client.OriginServers.GetByIdentifierAsync("existing-origin");
                        Check.Equal("Settings Origin", existing!.Name, "name from the file");
                        Check.Equal("settings-host", existing.Hostname, "host from the file");
                        Check.Equal(9999, existing.Port, "port from the file");
                        Check.True(await ctx.Client.OriginServers.GetByIdentifierAsync("new-origin") != null, "new origin present");
                    }),

                    Case("RefreshExistingEndpoints", "A stored endpoint the settings file defines is updated from the file", async ctx =>
                    {
                        await ctx.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig { Identifier = "existing-endpoint", TimeoutMs = 1000 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "existing-endpoint", TimeoutMs = 9999 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "new-endpoint" });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.EndpointsImported, "EndpointsImported");
                        Check.Equal(1, result.EndpointsUpdated, "EndpointsUpdated");

                        ApiEndpointConfig? existing = await ctx.Client.ApiEndpoints.GetByIdentifierAsync("existing-endpoint");
                        Check.Equal(9999, existing!.TimeoutMs, "timeout from the file");
                    }),

                    Case("CatchAllRoutesImported", "Catch-all routes and rewrites import unchanged", async ctx =>
                    {
                        ApiEndpoint ep = new ApiEndpoint { Identifier = "catchall-api" };
                        ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/api/{*rest}", "/{*path}" };
                        ep.Authenticated.ParameterizedUrls["POST"] = new List<string> { "/secure/{*rest}" };
                        ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/legacy/{*rest}", "/v2/{rest}" } };
                        ctx.Settings.Endpoints.Add(ep);

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(3, result.RoutesImported, "RoutesImported");
                        Check.Equal(1, result.RewritesImported, "RewritesImported");
                        Check.Equal(0, result.InvalidPatternsSkipped, "InvalidPatternsSkipped");

                        List<EndpointRoute> routes = (await ctx.Client.EndpointRoutes.AllAsync()).Where(r => r.EndpointIdentifier == "catchall-api").ToList();
                        Check.True(routes.Any(r => r.UrlPattern == "/api/{*rest}" && !r.RequiresAuthentication), "unauthenticated catch-all stored");
                        Check.True(routes.Any(r => r.UrlPattern == "/secure/{*rest}" && r.RequiresAuthentication), "authenticated catch-all stored");
                        List<UrlRewrite> rewrites = (await ctx.Client.UrlRewrites.AllAsync()).Where(r => r.EndpointIdentifier == "catchall-api").ToList();
                        Check.True(rewrites.Any(r => r.SourcePattern == "/legacy/{*rest}" && r.TargetPattern == "/v2/{rest}"), "catch-all rewrite stored");
                    }),

                    Case("InvalidPatternsSkippedOnImport", "Routes and rewrites with invalid patterns are skipped and counted; valid ones import", async ctx =>
                    {
                        ApiEndpoint ep = new ApiEndpoint { Identifier = "mixed-api" };
                        ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/ok/{id}", "/{*rest}/edit", "/{*a}/{*b}" };
                        ep.Authenticated.ParameterizedUrls["PUT"] = new List<string> { "/files/v{*rest}", "/files/{*rest}" };
                        ep.RewriteUrls[""] = new Dictionary<string, string>
                        {
                            { "/legacy/{*rest}/x", "/v2/{rest}" },
                            { "/legacy/{*rest}", "/v2/{rest}" }
                        };
                        ctx.Settings.Endpoints.Add(ep);

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.EndpointsImported, "endpoint still imported");
                        Check.Equal(2, result.RoutesImported, "valid routes imported");
                        Check.Equal(1, result.RewritesImported, "valid rewrite imported");
                        Check.Equal(4, result.InvalidPatternsSkipped, "invalid patterns skipped");

                        List<EndpointRoute> routes = (await ctx.Client.EndpointRoutes.AllAsync()).Where(r => r.EndpointIdentifier == "mixed-api").ToList();
                        Check.Equal(2, routes.Count, "db route count");
                        Check.False(routes.Any(r => r.UrlPattern.Contains("/edit") || r.UrlPattern.Contains("{*b}") || r.UrlPattern.Contains("v{*")), "no invalid route stored");
                    }),

                    Case("UnauthenticatedRoutes", "Unauthenticated routes import with auth flag false", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "public-api",
                            Unauthenticated = new ApiEndpointGroup
                            {
                                ParameterizedUrls = new Dictionary<string, List<string>>
                                {
                                    { "GET", new List<string> { "/health", "/status", "/api/users/{id}" } },
                                    { "POST", new List<string> { "/api/signup" } }
                                }
                            }
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(4, result.RoutesImported, "RoutesImported");

                        List<EndpointRoute> routes = (await ctx.Client.EndpointRoutes.AllAsync()).Where(r => r.EndpointIdentifier == "public-api").ToList();
                        Check.Equal(4, routes.Count, "db route count");
                        foreach (EndpointRoute r in routes)
                            Check.False(r.RequiresAuthentication, "route " + r.HttpMethod + " " + r.UrlPattern + " unauthenticated");
                        Check.True(routes.Any(r => r.HttpMethod == "GET" && r.UrlPattern == "/health"), "GET /health present");
                        Check.True(routes.Any(r => r.HttpMethod == "POST" && r.UrlPattern == "/api/signup"), "POST /api/signup present");
                    }),

                    Case("AuthenticatedRoutes", "Authenticated routes import with auth flag true", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "secure-api",
                            Authenticated = new ApiEndpointGroup
                            {
                                ParameterizedUrls = new Dictionary<string, List<string>>
                                {
                                    { "GET", new List<string> { "/api/profile", "/api/settings" } },
                                    { "PUT", new List<string> { "/api/profile" } },
                                    { "DELETE", new List<string> { "/api/account" } }
                                }
                            }
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(4, result.RoutesImported, "RoutesImported");

                        List<EndpointRoute> routes = (await ctx.Client.EndpointRoutes.AllAsync()).Where(r => r.EndpointIdentifier == "secure-api").ToList();
                        Check.Equal(4, routes.Count, "db route count");
                        foreach (EndpointRoute r in routes)
                            Check.True(r.RequiresAuthentication, "route authenticated");
                    }),

                    Case("MixedRoutes", "Mixed authenticated and unauthenticated routes", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "mixed-api",
                            Unauthenticated = new ApiEndpointGroup { ParameterizedUrls = new Dictionary<string, List<string>> { { "GET", new List<string> { "/public" } } } },
                            Authenticated = new ApiEndpointGroup { ParameterizedUrls = new Dictionary<string, List<string>> { { "GET", new List<string> { "/private" } } } }
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        await svc.ImportAsync();

                        List<EndpointRoute> routes = (await ctx.Client.EndpointRoutes.AllAsync()).Where(r => r.EndpointIdentifier == "mixed-api").ToList();
                        EndpointRoute? pub = routes.Find(r => r.UrlPattern == "/public");
                        EndpointRoute? priv = routes.Find(r => r.UrlPattern == "/private");
                        Check.True(pub != null, "public route present");
                        Check.True(priv != null, "private route present");
                        Check.False(pub!.RequiresAuthentication, "public unauthenticated");
                        Check.True(priv!.RequiresAuthentication, "private authenticated");
                    }),

                    Case("OriginMappings", "Endpoint maps to multiple origins in order", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "origin-a", Hostname = "localhost", Port = 8001 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "origin-b", Hostname = "localhost", Port = 8002 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "origin-c", Hostname = "localhost", Port = 8003 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "lb-endpoint", OriginServers = new List<string> { "origin-a", "origin-b", "origin-c" } });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(3, result.MappingsImported, "MappingsImported");

                        List<EndpointOriginMapping> mappings = (await ctx.Client.EndpointOriginMappings.AllAsync()).Where(m => m.EndpointIdentifier == "lb-endpoint").ToList();
                        Check.Equal(3, mappings.Count, "mapping count");
                    }),

                    Case("MissingOriginReference", "Missing origin reference is skipped in mappings", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "exists", Hostname = "localhost", Port = 8001 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "endpoint-x", OriginServers = new List<string> { "exists", "does-not-exist" } });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.EndpointsImported, "EndpointsImported");
                        Check.Equal(1, result.MappingsImported, "MappingsImported");
                    }),

                    Case("UrlRewrites", "URL rewrite rules import", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "rewrite-endpoint",
                            RewriteUrls = new Dictionary<string, Dictionary<string, string>>
                            {
                                { "GET", new Dictionary<string, string> { { "/api/v1/users/{id}", "/users/{id}" }, { "/api/v1/products/{id}", "/products/{id}" } } },
                                { "POST", new Dictionary<string, string> { { "/api/v1/users", "/users" } } }
                            }
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(3, result.RewritesImported, "RewritesImported");

                        List<UrlRewrite> rewrites = (await ctx.Client.UrlRewrites.AllAsync()).Where(r => r.EndpointIdentifier == "rewrite-endpoint").ToList();
                        Check.Equal(3, rewrites.Count, "rewrite count");
                        UrlRewrite? users = rewrites.Find(r => r.HttpMethod == "GET" && r.SourcePattern == "/api/v1/users/{id}");
                        Check.True(users != null, "users rewrite present");
                        Check.Equal("/users/{id}", users!.TargetPattern, "rewrite target");
                    }),

                    Case("BlockedHeaders", "Global blocked headers import", async ctx =>
                    {
                        ctx.Settings.BlockedHeaders = new List<string> { "x-custom-header", "x-internal-token", "x-debug-info" };

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(3, result.BlockedHeadersImported, "BlockedHeadersImported");
                        Check.True(await ctx.Client.BlockedHeaders.IsBlockedAsync("x-custom-header"), "header blocked");
                    }),

                    Case("BlockedHeadersSkip", "Existing blocked headers are skipped", async ctx =>
                    {
                        await ctx.Client.BlockedHeaders.CreateAsync(new BlockedHeader("existing-header"));
                        ctx.Settings.BlockedHeaders = new List<string> { "existing-header", "new-header" };

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.BlockedHeadersImported, "BlockedHeadersImported");
                        List<BlockedHeader> all = await ctx.Client.BlockedHeaders.AllAsync();
                        Check.Equal(2, all.Count, "total blocked headers");
                    }),

                    Case("NullOriginIdentifier", "Origin with null identifier is skipped", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = null, Hostname = "localhost", Port = 8001 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "valid-origin", Hostname = "localhost", Port = 8002 });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.OriginsImported, "OriginsImported");
                        List<OriginServerConfig> origins = await ctx.Client.OriginServers.AllAsync();
                        Check.Equal(1, origins.Count, "db origin count");
                    }),

                    Case("NullEndpointIdentifier", "Endpoint with null identifier is skipped", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = null });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "valid-endpoint" });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.EndpointsImported, "EndpointsImported");
                        List<ApiEndpointConfig> endpoints = await ctx.Client.ApiEndpoints.AllAsync();
                        Check.Equal(1, endpoints.Count, "db endpoint count");
                    }),

                    Case("HasItemsEmpty", "HasItemsToImportAsync false for empty settings", async ctx =>
                    {
                        ctx.Settings.BlockedHeaders = new List<string>();
                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        Check.False(await svc.HasItemsToImportAsync(), "empty returns false");
                    }),

                    Case("HasItemsBlockedHeadersOnly", "HasItemsToImportAsync true when the file lists only blocked headers", async ctx =>
                    {
                        ctx.Settings.BlockedHeaders = new List<string> { "x-internal-auth" };
                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        Check.True(await svc.HasItemsToImportAsync(), "blocked headers alone return true");
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.BlockedHeadersImported, "header imported");
                    }),

                    Case("HasItemsEndpoints", "HasItemsToImportAsync true with an endpoint", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "test" });
                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        Check.True(await svc.HasItemsToImportAsync(), "endpoint returns true");
                    }),

                    Case("HasItemsOrigins", "HasItemsToImportAsync true with an origin", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "test", Hostname = "localhost", Port = 8000 });
                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        Check.True(await svc.HasItemsToImportAsync(), "origin returns true");
                    }),

                    Case("EmptyRoutes", "Endpoint with no routes imports without error", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "empty-routes", Unauthenticated = new ApiEndpointGroup() });
                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult result = await svc.ImportAsync();
                        Check.Equal(1, result.EndpointsImported, "EndpointsImported");
                        Check.Equal(0, result.RoutesImported, "RoutesImported");
                    }),

                    Case("AllOriginProperties", "All origin properties round-trip through import", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer
                        {
                            Identifier = "full-origin",
                            Name = "Full Origin",
                            Hostname = "example.com",
                            Port = 443,
                            Ssl = true,
                            HealthCheckIntervalMs = 10000,
                            HealthCheckMethod = HttpMethod.HEAD,
                            HealthCheckUrl = "/healthz",
                            UnhealthyThreshold = 5,
                            HealthyThreshold = 3,
                            MaxParallelRequests = 50,
                            RateLimitRequestsThreshold = 200,
                            LogRequestBody = true,
                            LogResponseBody = true,
                            CaptureRequestBody = true,
                            CaptureResponseBody = true,
                            CaptureRequestHeaders = false,
                            CaptureResponseHeaders = false,
                            MaxCaptureRequestBodySize = 1024,
                            MaxCaptureResponseBodySize = 2048
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        await svc.ImportAsync();

                        OriginServerConfig? cfg = await ctx.Client.OriginServers.GetByIdentifierAsync("full-origin");
                        Check.True(cfg != null, "origin present");
                        Check.Equal("example.com", cfg!.Hostname, "hostname");
                        Check.Equal(443, cfg.Port, "port");
                        Check.True(cfg.Ssl, "ssl");
                        Check.Equal(10000, cfg.HealthCheckIntervalMs, "interval");
                        Check.Equal("HEAD", cfg.HealthCheckMethod, "health method string");
                        Check.Equal("/healthz", cfg.HealthCheckUrl, "health url");
                        Check.Equal(5, cfg.UnhealthyThreshold, "unhealthy threshold");
                        Check.Equal(50, cfg.MaxParallelRequests, "max parallel");
                        Check.Equal(200, cfg.RateLimitRequestsThreshold, "rate limit");
                    }),

                    Case("AllEndpointProperties", "All endpoint properties round-trip through import", async ctx =>
                    {
                        ctx.Settings.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "full-endpoint",
                            TimeoutMs = 45000,
                            LoadBalancing = LoadBalancingMode.Random,
                            BlockHttp10 = true,
                            MaxRequestBodySize = 10485760,
                            LogRequestFull = true,
                            LogRequestBody = true,
                            LogResponseBody = true,
                            IncludeAuthContextHeader = false,
                            AuthContextHeader = "x-custom-auth",
                            UseGlobalBlockedHeaders = false,
                            CaptureRequestBody = true,
                            CaptureResponseBody = true,
                            CaptureRequestHeaders = false,
                            CaptureResponseHeaders = false,
                            MaxCaptureRequestBodySize = 4096,
                            MaxCaptureResponseBodySize = 8192
                        });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        await svc.ImportAsync();

                        ApiEndpointConfig? cfg = await ctx.Client.ApiEndpoints.GetByIdentifierAsync("full-endpoint");
                        Check.True(cfg != null, "endpoint present");
                        Check.Equal(45000, cfg!.TimeoutMs, "timeout");
                        Check.Equal("Random", cfg.LoadBalancingMode, "lb mode string");
                        Check.True(cfg.BlockHttp10, "block http10");
                        Check.Equal(10485760, cfg.MaxRequestBodySize, "max body");
                        Check.Equal("x-custom-auth", cfg.AuthContextHeader, "auth header");
                        Check.False(cfg.IncludeAuthContextHeader, "include auth header");
                        Check.False(cfg.UseGlobalBlockedHeaders, "use global blocked headers");
                    }),

                    Case("Idempotency", "Second import skips all previously imported items", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "origin", Hostname = "localhost", Port = 8001 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "endpoint" });

                        SettingsImportService svc = new SettingsImportService(ctx.Settings, ctx.Client, _Logging);
                        ImportResult first = await svc.ImportAsync();
                        Check.Equal(1, first.OriginsImported, "first origins");
                        Check.Equal(1, first.EndpointsImported, "first endpoints");

                        ImportResult second = await svc.ImportAsync();
                        Check.Equal(0, second.OriginsImported, "second origins imported");
                        Check.Equal(0, second.EndpointsImported, "second endpoints imported");
                        Check.Equal(1, second.OriginsSkipped, "second origins skipped");
                        Check.Equal(1, second.EndpointsSkipped, "second endpoints skipped");
                    }),

                    new TestCaseDescriptor("SettingsImport", "MigrationAddsSettingsFileColumns", "Tables without the settings_file column gain it once; existing rows are unmarked until the next import", async ct =>
                    {
                        string[] tables = new string[] { "origin_servers", "api_endpoints", "tcp_endpoints", "blocked_headers" };
                        TestDatabaseLease lease = await TestDatabaseLease.CreateAsync(null, ct).ConfigureAwait(false);
                        try
                        {
                            IDatabaseDriver first = lease.CreateDriver();
                            await first.OpenAsync(ct).ConfigureAwait(false);
                            await first.InitializeSchemaAsync(ct).ConfigureAwait(false);
                            SwitchboardSettings settings = new SwitchboardSettings();
                            settings.Endpoints.Add(new ApiEndpoint { Identifier = "old" });
                            await new SettingsImportService(settings, new SwitchboardClient(first), _Logging).ImportAsync(ct).ConfigureAwait(false);
                            foreach (string table in tables)
                                await lease.ExecuteRawAsync("ALTER TABLE " + table + " DROP COLUMN settings_file", ct).ConfigureAwait(false);
                            first.Dispose();
                            TestDatabaseLease.ClearPools();
                            foreach (string table in tables)
                                Check.Equal(0L, await lease.CountColumnsAsync(table, "settings_file").ConfigureAwait(false), table + " column removed");

                            IDatabaseDriver second = lease.CreateDriver();
                            await second.OpenAsync(ct).ConfigureAwait(false);
                            await second.InitializeSchemaAsync(ct).ConfigureAwait(false);
                            await second.InitializeSchemaAsync(ct).ConfigureAwait(false);
                            SwitchboardClient client = new SwitchboardClient(second);
                            Check.Equal(0, (await client.ApiEndpoints.MarkSettingsFileAsync(new List<string>(), ct).ConfigureAwait(false)).Count, "migrated rows are unmarked");
                            Check.Equal(0, (await client.ApiEndpoints.MarkSettingsFileAsync(new List<string> { "old" }, ct).ConfigureAwait(false)).Count, "marked");
                            Check.Equal("old", String.Join(",", await client.ApiEndpoints.MarkSettingsFileAsync(new List<string>(), ct).ConfigureAwait(false)), "released");
                            second.Dispose();
                            foreach (string table in tables)
                                Check.Equal(1L, await lease.CountColumnsAsync(table, "settings_file").ConfigureAwait(false), table + " column added once");
                        }
                        finally
                        {
                            TestDatabaseLease.ClearPools();
                            lease.Dispose();
                        }
                    }),

                    Case("RefreshEndpointAndChildren", "A changed settings-file endpoint updates its stored copy: fields, routes, rewrites, and mappings, keeping its GUID and created time", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 8001 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "o2", Hostname = "localhost", Port = 8002 });
                        ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", MaxRetries = 0 };
                        ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/a" };
                        ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/a", "/x" } };
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ctx.Settings.Endpoints.Add(ep);
                        await new SettingsImportService(ctx.Settings, ctx.Client, _Logging).ImportAsync();
                        ApiEndpointConfig before = (await ctx.Client.ApiEndpoints.GetByIdentifierAsync("ep"))!;

                        SwitchboardSettings changed = new SwitchboardSettings();
                        changed.Origins.AddRange(ctx.Settings.Origins);
                        ApiEndpoint ep2 = new ApiEndpoint { Identifier = "ep", MaxRetries = 1 };
                        ep2.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/a", "/b" };
                        ep2.RewriteUrls["GET"] = new Dictionary<string, string> { { "/a", "/y" } };
                        ep2.OriginServerEntries = new List<OriginBinding> { new OriginBinding("o2") { Weight = 7 } };
                        changed.Endpoints.Add(ep2);
                        ImportResult result = await new SettingsImportService(changed, ctx.Client, _Logging).ImportAsync();
                        Check.Equal(1, result.EndpointsUpdated, "EndpointsUpdated");
                        Check.Equal(0, result.EndpointsImported, "EndpointsImported");

                        ApiEndpointConfig after = (await ctx.Client.ApiEndpoints.GetByIdentifierAsync("ep"))!;
                        Check.Equal(1, after.MaxRetries, "MaxRetries from the file");
                        Check.Equal(before.GUID, after.GUID, "same GUID");
                        Check.Equal(before.CreatedUtc, after.CreatedUtc, "created time kept");

                        List<EndpointRoute> routes = (await ctx.Client.EndpointRoutes.EnumerateAsync(new RouteEnumerationQuery { EndpointIdentifier = "ep" })).Objects;
                        Check.Equal("/a,/b", String.Join(",", routes.Select(r => r.UrlPattern).OrderBy(u => u, StringComparer.Ordinal)), "routes replaced");
                        List<UrlRewrite> rewrites = (await ctx.Client.UrlRewrites.EnumerateAsync(new RewriteEnumerationQuery { EndpointIdentifier = "ep" })).Objects;
                        Check.Equal(1, rewrites.Count, "one rewrite");
                        Check.Equal("/y", rewrites[0].TargetPattern, "rewrite target from the file");
                        List<EndpointOriginMapping> mappings = (await ctx.Client.EndpointOriginMappings.EnumerateAsync(new MappingEnumerationQuery { EndpointIdentifier = "ep" })).Objects;
                        Check.Equal(1, mappings.Count, "one mapping");
                        Check.Equal("o2", mappings[0].OriginIdentifier, "mapping origin");
                        Check.Equal(7, mappings[0].Weight, "mapping weight");

                        ImportResult again = await new SettingsImportService(changed, ctx.Client, _Logging).ImportAsync();
                        Check.Equal(1, again.EndpointsSkipped, "unchanged on the next start");
                        Check.Equal(0, again.RoutesImported + again.RewritesImported + again.MappingsImported, "no child rows rewritten");
                    }),

                    Case("UnchangedResourcesNotRewritten", "Resources with policies, labels, mappings, and lists are recognized as unchanged on the next start", async ctx =>
                    {
                        OriginServer origin = new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 8001 };
                        origin.Labels["zone"] = "b";
                        origin.Labels["az"] = "a";
                        origin.HealthCheckRules.TimeoutMs = 750;
                        OriginServer tcpOrigin = new OriginServer { Identifier = "t1", Hostname = "localhost", Port = 6379, Type = OriginTypeEnum.Tcp };
                        ctx.Settings.Origins.Add(origin);
                        ctx.Settings.Origins.Add(tcpOrigin);

                        ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", MaxRetries = 2, Listeners = new List<string> { "default" } };
                        ep.Hosts.Add("api.example.com");
                        ep.RateLimit.Enabled = true;
                        ep.RateLimit.PermitLimit = 5;
                        ep.IpFilter.Enabled = true;
                        ep.IpFilter.Cidrs.Add("10.0.0.0/8");
                        ep.Authentication.Jwt.Enabled = true;
                        ep.Authentication.Jwt.SigningKey = "secret-signing-key-0123456789abcdef";
                        ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/a", "/{*rest}" };
                        ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/a", "/x" }, { "/b", "/y" } };
                        ep.OriginServerEntries = new List<OriginBinding> { new OriginBinding("o1") { Weight = 3, Priority = 1, CanaryHeader = "x-canary", CanaryValue = "1" } };
                        ctx.Settings.Endpoints.Add(ep);

                        TcpEndpoint tcp = new TcpEndpoint { Identifier = "tcp", Listener = "resp", OriginServers = new List<string> { "t1" }, ProxyProtocol = TcpProxyProtocolEnum.V2 };
                        tcp.IpFilter.Cidrs.Add("127.0.0.1");
                        ctx.Settings.TcpEndpoints.Add(tcp);
                        ctx.Settings.BlockedHeaders.Add("x-secret");

                        ImportResult first = await new SettingsImportService(ctx.Settings, ctx.Client, _Logging).ImportAsync();
                        Check.Equal(2, first.OriginsImported, "origins imported");
                        Check.Equal(1, first.EndpointsImported, "endpoint imported");
                        Check.Equal(1, first.TcpEndpointsImported, "TCP endpoint imported");

                        ImportResult second = await new SettingsImportService(ctx.Settings, ctx.Client, _Logging).ImportAsync();
                        Check.Equal(2, second.OriginsSkipped, "origins unchanged");
                        Check.Equal(1, second.EndpointsSkipped, "endpoint unchanged");
                        Check.Equal(1, second.TcpEndpointsSkipped, "TCP endpoint unchanged");
                        Check.Equal(0, second.OriginsUpdated + second.EndpointsUpdated + second.TcpEndpointsUpdated, "nothing updated");
                        Check.Equal(0, second.NoLongerInSettingsFile.Count, "nothing released");
                    }),

                    Case("DrainStateKept", "Refreshing a settings-file origin keeps its stored drain state", async ctx =>
                    {
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 8001, HealthCheckUrl = "/" });
                        await new SettingsImportService(ctx.Settings, ctx.Client, _Logging).ImportAsync();
                        OriginServerConfig stored = (await ctx.Client.OriginServers.GetByIdentifierAsync("o1"))!;
                        stored.Draining = true;
                        stored.DrainStartedUtc = DateTime.UtcNow.AddMinutes(-3);
                        await ctx.Client.OriginServers.UpdateAsync(stored);
                        OriginServerConfig drained = (await ctx.Client.OriginServers.GetByIdentifierAsync("o1"))!;

                        SwitchboardSettings changed = new SwitchboardSettings();
                        changed.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 8001, HealthCheckUrl = "/healthz" });
                        ImportResult result = await new SettingsImportService(changed, ctx.Client, _Logging).ImportAsync();
                        Check.Equal(1, result.OriginsUpdated, "OriginsUpdated");

                        OriginServerConfig after = (await ctx.Client.OriginServers.GetByIdentifierAsync("o1"))!;
                        Check.Equal("/healthz", after.HealthCheckUrl, "health check URL from the file");
                        Check.True(after.Draining, "still draining");
                        Check.Equal(drained.DrainStartedUtc, after.DrainStartedUtc, "drain start kept");
                        Check.Equal(drained.CreatedUtc, after.CreatedUtc, "created time kept");
                    }),

                    Case("RefreshTcpEndpoint", "A changed settings-file TCP endpoint updates its stored copy, lists included", async ctx =>
                    {
                        TcpEndpoint tcp = new TcpEndpoint { Identifier = "tcp", Listener = "resp", OriginServers = new List<string> { "t1" }, ConnectTimeoutMs = 5000 };
                        ctx.Settings.TcpEndpoints.Add(tcp);
                        await new SettingsImportService(ctx.Settings, ctx.Client, _Logging).ImportAsync();

                        SwitchboardSettings changed = new SwitchboardSettings();
                        TcpEndpoint tcp2 = new TcpEndpoint { Identifier = "tcp", Listener = "resp", OriginServers = new List<string> { "t2", "t1" }, ConnectTimeoutMs = 1500 };
                        tcp2.IpFilter.Cidrs.Add("10.0.0.0/8");
                        changed.TcpEndpoints.Add(tcp2);
                        ImportResult result = await new SettingsImportService(changed, ctx.Client, _Logging).ImportAsync();
                        Check.Equal(1, result.TcpEndpointsUpdated, "TcpEndpointsUpdated");

                        TcpEndpointConfig stored = (await ctx.Client.TcpEndpoints.GetByIdentifierAsync("tcp"))!;
                        Check.Equal(tcp2.Signature(), stored.Signature(), "stored as the file defines it");
                        Check.Equal(1500, stored.ConnectTimeoutMs, "connect timeout");
                    }),

                    Case("RemovedResourcesReleased", "Resources no longer in the settings file are kept, released once with a warning, and marked again when they return", async ctx =>
                    {
                        List<string> warnings = new List<string>();
                        LoggingModule logging = CaptureWarnings(warnings);
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 8001 });
                        ctx.Settings.Origins.Add(new OriginServer { Identifier = "o2", Hostname = "localhost", Port = 8002 });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "e1" });
                        ctx.Settings.Endpoints.Add(new ApiEndpoint { Identifier = "e2" });
                        ctx.Settings.TcpEndpoints.Add(new TcpEndpoint { Identifier = "t1", Listener = "resp" });
                        ctx.Settings.BlockedHeaders.Add("x-a");
                        ctx.Settings.BlockedHeaders.Add("x-b");
                        ImportResult first = await new SettingsImportService(ctx.Settings, ctx.Client, logging).ImportAsync();
                        Check.Equal(0, first.NoLongerInSettingsFile.Count, "nothing released on the first import");

                        SwitchboardSettings smaller = new SwitchboardSettings();
                        smaller.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 8001 });
                        smaller.Endpoints.Add(new ApiEndpoint { Identifier = "e1" });
                        smaller.BlockedHeaders.Add("X-A");
                        ImportResult second = await new SettingsImportService(smaller, ctx.Client, logging).ImportAsync();
                        Check.Equal("TCP endpoint 't1',blocked header 'x-b',endpoint 'e2',origin 'o2'",
                            String.Join(",", second.NoLongerInSettingsFile.OrderBy(x => x, StringComparer.Ordinal)), "released");
                        Check.True(warnings.Any(w => w.Contains("endpoint 'e2' is no longer in this instance's settings file")), "warning names the endpoint: " + String.Join(" | ", warnings));
                        Check.True(await ctx.Client.ApiEndpoints.GetByIdentifierAsync("e2") != null, "e2 kept");
                        Check.True(await ctx.Client.OriginServers.GetByIdentifierAsync("o2") != null, "o2 kept");
                        Check.True(await ctx.Client.TcpEndpoints.GetByIdentifierAsync("t1") != null, "t1 kept");
                        Check.True(await ctx.Client.BlockedHeaders.IsBlockedAsync("x-b"), "x-b kept");

                        ImportResult third = await new SettingsImportService(smaller, ctx.Client, logging).ImportAsync();
                        Check.Equal(0, third.NoLongerInSettingsFile.Count, "released only once");

                        smaller.Endpoints.Add(new ApiEndpoint { Identifier = "e2" });
                        await new SettingsImportService(smaller, ctx.Client, logging).ImportAsync();
                        smaller.Endpoints.RemoveAt(1);
                        ImportResult fifth = await new SettingsImportService(smaller, ctx.Client, logging).ImportAsync();
                        Check.Equal("endpoint 'e2'", String.Join(",", fifth.NoLongerInSettingsFile), "marked again when it returned");
                    }),

                    Case("DivergenceWarnsWithFieldNames", "Two settings files on one database: the last import sets the stored copy and warns with field names, never values", async ctx =>
                    {
                        ApiEndpoint a = new ApiEndpoint { Identifier = "ep", MaxRetries = 0 };
                        a.Authentication.Jwt.SigningKey = "first-signing-key-0123456789abcdef";
                        ctx.Settings.Endpoints.Add(a);
                        await new SettingsImportService(ctx.Settings, ctx.Client, _Logging).ImportAsync();

                        List<string> warnings = new List<string>();
                        SwitchboardSettings other = new SwitchboardSettings();
                        ApiEndpoint b = new ApiEndpoint { Identifier = "ep", MaxRetries = 2 };
                        b.Authentication.Jwt.SigningKey = "second-signing-key-0123456789abcdef";
                        other.Endpoints.Add(b);
                        ImportResult result = await new SettingsImportService(other, ctx.Client, CaptureWarnings(warnings)).ImportAsync();
                        Check.Equal(1, result.EndpointsUpdated, "updated");
                        Check.Equal(2, (await ctx.Client.ApiEndpoints.GetByIdentifierAsync("ep"))!.MaxRetries, "last import wins");

                        string? line = warnings.FirstOrDefault(w => w.Contains("endpoint 'ep' differed"));
                        Check.True(line != null, "divergence warning: " + String.Join(" | ", warnings));
                        Check.Contains(line!, "Authentication", "names the policy");
                        Check.Contains(line!, "MaxRetries", "names the field");
                        Check.False(line!.Contains("signing-key"), "no secret values");
                    })
                });
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<ImportContext, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: "SettingsImport",
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ImportContext ctx = await ImportContext.CreateAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await body(ctx).ConfigureAwait(false);
                    }
                    finally
                    {
                        await ctx.DisposeAsync().ConfigureAwait(false);
                    }
                });
        }

        private sealed class ImportContext
        {
            public TestDatabaseLease Lease { get; private set; } = null!;
            public IDatabaseDriver Driver { get; private set; } = null!;
            public SwitchboardClient Client { get; private set; } = null!;
            public SwitchboardSettings Settings { get; private set; } = null!;

            public static async Task<ImportContext> CreateAsync(CancellationToken token)
            {
                TestDatabaseLease lease = await TestDatabaseLease.CreateAsync(null, token).ConfigureAwait(false);
                IDatabaseDriver driver = lease.CreateDriver();
                await driver.OpenAsync(token).ConfigureAwait(false);
                await driver.InitializeSchemaAsync(token).ConfigureAwait(false);

                return new ImportContext
                {
                    Lease = lease,
                    Driver = driver,
                    Client = new SwitchboardClient(driver),
                    Settings = new SwitchboardSettings()
                };
            }

            public async Task DisposeAsync()
            {
                try
                {
                    Client?.Dispose();
                }
                catch (Exception)
                {
                    // ignore
                }

                try
                {
                    if (Driver != null) await Driver.CloseAsync().ConfigureAwait(false);
                    Driver?.Dispose();
                }
                catch (Exception)
                {
                    // ignore
                }

                Lease?.Dispose();
            }
        }
    }
}
