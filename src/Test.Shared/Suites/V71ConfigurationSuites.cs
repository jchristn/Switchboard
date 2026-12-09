#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Database.Sqlite;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.1.0 E2: configuration without a database server. SQLite in memory (<c>Database.Filename</c> <c>:memory:</c>),
    /// <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/> with <see cref="SwitchboardConfiguration"/> and
    /// <see cref="SwitchboardConfigurationException"/>, and no history or analytics rows or loops when all of them are off.
    /// </summary>
    public static class V71ConfigurationSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (network-free).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitId = "V71Unit_Configuration";
        private const string IntId = "V71Int_Configuration";
        private const string Base = "/_sb/v1.0";
        private const string AdminToken = "sbadmin";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.1 configuration in code and in-memory storage (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitId, "InMemoryDetection", "DatabaseSettings.IsInMemory recognizes :memory: as a filename or a Data Source, and only for SQLite", () =>
                {
                    DatabaseSettings db = new DatabaseSettings();
                    Check.False(db.IsInMemory(), "the default file is not in memory");
                    db.Filename = DatabaseSettings.InMemoryFilename;
                    Check.True(db.IsInMemory(), "Filename :memory:");
                    db.Type = DatabaseTypeEnum.Postgres;
                    Check.False(db.IsInMemory(), "never for PostgreSQL");
                    DatabaseSettings cs = new DatabaseSettings { ConnectionString = "Data Source=:memory:" };
                    Check.True(cs.IsInMemory(), "connection string Data Source :memory:");
                }),

                PolicyTestKit.Case(UnitId, "InMemoryDriverNamesAreUnique", "Each in-memory SQLite driver gets its own private database name", () =>
                {
                    using (SqliteDatabaseDriver a = new SqliteDatabaseDriver(DatabaseSettings.InMemoryFilename))
                    using (SqliteDatabaseDriver b = new SqliteDatabaseDriver(DatabaseSettings.InMemoryFilename))
                    using (SqliteDatabaseDriver file = new SqliteDatabaseDriver(Path.Combine(Path.GetTempPath(), "never-opened.db")))
                    {
                        Check.True(a.IsInMemory && b.IsInMemory, "both in memory");
                        Check.False(file.IsInMemory, "a file path is not");
                        Check.False(String.Equals(MemoryName(a), MemoryName(b), StringComparison.Ordinal), "distinct names");
                        Check.True(MemoryName(a)!.StartsWith("sb-", StringComparison.Ordinal), "named sb-<guid>");
                        Check.True(MemoryName(file) == null, "no name for a file database");
                    }
                }),

                PolicyTestKit.Case(UnitId, "ConfigurationListsNeverNull", "SwitchboardConfiguration stores null lists as empty and FromSettings copies the lists", () =>
                {
                    SwitchboardConfiguration c = new SwitchboardConfiguration { Origins = null!, Endpoints = null!, TcpEndpoints = null!, BlockedHeaders = null! };
                    Check.True(c.Origins.Count == 0 && c.Endpoints.Count == 0 && c.TcpEndpoints.Count == 0 && c.BlockedHeaders.Count == 0, "empty");
                    SwitchboardSettings s = new SwitchboardSettings();
                    s.Origins.Add(Origin("a", 1));
                    SwitchboardConfiguration from = SwitchboardConfiguration.FromSettings(s);
                    Check.Equal(1, from.Origins.Count, "origin copied");
                    Check.False(ReferenceEquals(s.Origins, from.Origins), "list copied, not shared");
                    Check.Throws<ArgumentNullException>(() => SwitchboardConfiguration.FromSettings(null!), "null settings");
                }),

                PolicyTestKit.Case(UnitId, "ExceptionCarriesIssues", "SwitchboardConfigurationException lists every issue, names the errors, and is an InvalidOperationException", () =>
                {
                    List<ConfigurationIssue> issues = new List<ConfigurationIssue>
                    {
                        new ConfigurationIssue("NoRoutes", "Endpoint 'e' has no routes defined.", false, "e"),
                        new ConfigurationIssue("DuplicateOriginAddress", "shared", true)
                    };
                    SwitchboardConfigurationException e = new SwitchboardConfigurationException(issues);
                    Check.True(e is InvalidOperationException, "InvalidOperationException");
                    Check.Equal(2, e.Issues.Count, "issues");
                    Check.Equal(1, e.Errors.Count, "errors");
                    Check.Contains(e.Message, "NoRoutes", "message names the error");
                    Check.False(e.Message.Contains("DuplicateOriginAddress"), "message leaves out warnings");
                    Check.Throws<ArgumentNullException>(() => new SwitchboardConfigurationException(null!), "null issues");
                }),

                PolicyTestKit.Case(UnitId, "IdentifierChecks", "Missing and repeated identifiers and invalid rewrite patterns are errors", () =>
                {
                    ApiEndpoint ep = V6IntKit.Endpoint("ep", "a", "/x");
                    ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/{**rest}/x", "/y" } };
                    SwitchboardConfiguration c = new SwitchboardConfiguration
                    {
                        Origins = new List<OriginServer> { Origin("a", 1), Origin("a", 2), new OriginServer { Identifier = "" } },
                        Endpoints = new List<ApiEndpoint> { ep }
                    };
                    List<ConfigurationIssue> issues = ConfigurationProjection.CheckIdentifiers(c);
                    Check.True(issues.Any(i => i.Code == "DuplicateIdentifier" && i.Origin == "a"), "duplicate origin");
                    Check.True(issues.Any(i => i.Code == "IdentifierRequired"), "identifier required");
                    Check.True(issues.Any(i => i.Code == "InvalidRewritePattern" && i.Endpoint == "ep"), "invalid rewrite");
                    Check.True(issues.All(i => !i.IsWarning), "all errors");
                }),

                PolicyTestKit.Case(UnitId, "ValidatorUsesConfigValidateCodes", "Applied configuration is checked with the /config/validate codes", () =>
                {
                    ApiEndpoint noRoutes = new ApiEndpoint { Identifier = "bare", OriginServers = new List<string> { "a" } };
                    SwitchboardConfiguration c = new SwitchboardConfiguration
                    {
                        Origins = new List<OriginServer> { Origin("a", 1), Origin("b", 1) },
                        Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("ep", "ghost", "/x"), noRoutes }
                    };
                    ConfigurationReplacement rows = ConfigurationProjection.ToRows(c, DateTime.UtcNow);
                    Check.Equal(1, rows.Mappings.Count(m => m.OriginIdentifier == "ghost"), "a mapping to an unknown origin is kept so validation sees it");
                    List<ConfigurationIssue> issues = ConfigurationValidator.Validate(rows.Endpoints, rows.Origins, rows.Routes, rows.Mappings, rows.TcpEndpoints, null, null);
                    Check.True(issues.Any(i => i.Code == "OriginNotFound" && !i.IsWarning && i.Origin == "ghost"), "OriginNotFound");
                    Check.True(issues.Any(i => i.Code == "NoRoutes" && i.Endpoint == "bare"), "NoRoutes");
                    Check.True(issues.Any(i => i.Code == "DuplicateOriginAddress" && i.IsWarning), "DuplicateOriginAddress warning");
                }),

                PolicyTestKit.Case(UnitId, "ProjectionMatchesImport", "Rows projected from code keep order, weights, rewrites, and drop blank and repeated blocked headers", () =>
                {
                    ApiEndpoint ep = V6IntKit.Endpoint("ep", "a", "/x", "/y");
                    ep.OriginServerEntries = new List<OriginBinding> { new OriginBinding { Identifier = "a", Weight = 3 }, new OriginBinding { Identifier = "b", Weight = 1 } };
                    ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/x", "/x2" }, { "/y", "/y2" } };
                    SwitchboardConfiguration c = new SwitchboardConfiguration
                    {
                        Origins = new List<OriginServer> { Origin("a", 1), null!, Origin("b", 2) },
                        Endpoints = new List<ApiEndpoint> { ep },
                        BlockedHeaders = new List<string> { "X-One", "", "x-one", "x-two" }
                    };
                    ConfigurationReplacement rows = ConfigurationProjection.ToRows(c, DateTime.UtcNow);
                    Check.Equal(2, rows.Origins.Count, "null entries skipped");
                    Check.Equal("a:3:0,b:1:1", String.Join(",", rows.Mappings.Select(m => m.OriginIdentifier + ":" + m.Weight + ":" + m.SortOrder)), "mappings");
                    Check.Equal("/x2:0,/y2:1", String.Join(",", rows.Rewrites.Select(r => r.TargetPattern + ":" + r.SortOrder)), "rewrites");
                    Check.Equal(2, rows.Routes.Count, "routes");
                    Check.Equal("X-One,x-two", String.Join(",", rows.BlockedHeaders), "headers");
                })
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string? sqliteOnly = TestDatabaseProvider.IsPostgres ? "runs on SQLite only: the in-memory store is a SQLite feature" : null;
            return new TestSuiteDescriptor(IntId, "7.1 configuration in code and in-memory storage (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "InMemoryRoundTrip",
                    "An in-memory daemon imports its settings, applies a configuration before start, serves it, and reads it back",
                    skipReason: sqliteOnly, executeAsync: InMemoryRoundTripAsync),
                new TestCaseDescriptor(IntId, "TwoInMemoryDaemons",
                    "Two in-memory daemons in one process keep separate stores",
                    skipReason: sqliteOnly, executeAsync: TwoInMemoryDaemonsAsync),
                new TestCaseDescriptor(IntId, "NothingWrittenToDisk",
                    "An in-memory daemon with no settings file, no log file, and history and analytics off writes nothing to the working directory or the temp directory",
                    skipReason: sqliteOnly, executeAsync: NothingWrittenToDiskAsync),
                new TestCaseDescriptor(IntId, "ApplySwapsEndpointUnderLoad",
                    "An apply moves an endpoint to another origin under load with no failed request",
                    executeAsync: ApplySwapsEndpointUnderLoadAsync),
                new TestCaseDescriptor(IntId, "HealthAndDrainSurviveApply",
                    "An origin kept by an apply keeps its runtime object, its health, and its drain",
                    executeAsync: HealthAndDrainSurviveApplyAsync),
                new TestCaseDescriptor(IntId, "RemovedStaysRemoved",
                    "Resources an apply removes are gone from the database and the running configuration and no reload brings them back; applied resources are reported as the host's own",
                    executeAsync: RemovedStaysRemovedAsync),
                new TestCaseDescriptor(IntId, "FailedValidationChangesNothing",
                    "An apply with an error throws SwitchboardConfigurationException and changes neither the database nor the running configuration",
                    executeAsync: FailedValidationChangesNothingAsync),
                new TestCaseDescriptor(IntId, "NoRowsNoLoopsWhenOff",
                    "With request, TCP session, and management history and analytics off, no history or analytics row is written and none of their loops runs",
                    executeAsync: NoRowsNoLoopsWhenOffAsync)
            });
        }

        private static async Task InMemoryRoundTripAsync(CancellationToken ct)
        {
            bool applied = false;
            ProxyHarness? harness = null;
            harness = new ProxyHarness(
                V6IntKit.Names(2),
                configure: InMemory,
                hostOptions: new SwitchboardHostOptions { AutoStart = false, SettingsFilePath = null },
                beforeStart: async d =>
                {
                    Check.True(d.Client.Database is SqliteDatabaseDriver sqlite && sqlite.IsInMemory, "in-memory driver");
                    Check.Equal(2, await d.Client.OriginServers.CountAsync(ct).ConfigureAwait(false), "settings origins imported into memory");

                    SwitchboardConfiguration c = new SwitchboardConfiguration
                    {
                        Origins = harness!.Settings.Origins.Select(o => Origin(o.Identifier, o.Port)).ToList(),
                        Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("data", "o2", "/api/data") },
                        BlockedHeaders = new List<string> { "x-applied" }
                    };
                    await d.ApplyConfigurationAsync(c, ct).ConfigureAwait(false);
                    applied = true;
                });
            using (ProxyHarness h = harness)
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                Check.True(applied, "applied before start");
                SwitchboardDaemon d = h.Daemon!;

                V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/data").ConfigureAwait(false), "applied endpoint served");
                V6Response unmatchedh = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                Check.True(unmatchedh.Status >= 400 && unmatchedh.OriginId == null, "the settings endpoint is gone (status " + unmatchedh.Status + ")");

                Check.Equal(1, await d.Client.ApiEndpoints.CountAsync(ct).ConfigureAwait(false), "one endpoint stored");
                Check.Equal("o2", (await d.Client.EndpointOriginMappings.AllAsync().ConfigureAwait(false)).Single().OriginIdentifier, "mapping stored");
                Check.Equal("/api/data", (await d.Client.EndpointRoutes.AllAsync().ConfigureAwait(false)).Single().UrlPattern, "route stored");
                Check.Equal("x-applied", (await d.Client.BlockedHeaders.AllAsync().ConfigureAwait(false)).Single().HeaderName, "blocked header stored");
                Check.False(await d.ReloadConfigurationAsync(ct).ConfigureAwait(false), "a reload finds nothing new");
            }
        }

        private static async Task TwoInMemoryDaemonsAsync(CancellationToken ct)
        {
            using (ProxyHarness a = new ProxyHarness(V6IntKit.Names(2), configure: InMemory, hostOptions: new SwitchboardHostOptions { SettingsFilePath = null }))
            using (ProxyHarness b = new ProxyHarness(V6IntKit.Names(2), configure: InMemory, hostOptions: new SwitchboardHostOptions { SettingsFilePath = null }))
            {
                await a.StartAsync(ct).ConfigureAwait(false);
                await b.StartAsync(ct).ConfigureAwait(false);
                SqliteDatabaseDriver da = (SqliteDatabaseDriver)a.Daemon!.Client.Database;
                SqliteDatabaseDriver db = (SqliteDatabaseDriver)b.Daemon!.Client.Database;
                Check.True(da.IsInMemory && db.IsInMemory, "both in memory");
                Check.False(String.Equals(MemoryName(da), MemoryName(db), StringComparison.Ordinal), "distinct in-memory databases");

                SwitchboardConfiguration c = new SwitchboardConfiguration
                {
                    Origins = new List<OriginServer> { Origin("o1", a.Settings.Origins[0].Port) },
                    Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("only", "o1", "/api/users") }
                };
                await a.Daemon.ApplyConfigurationAsync(c, ct).ConfigureAwait(false);

                Check.Equal(1, await a.Daemon.Client.OriginServers.CountAsync(ct).ConfigureAwait(false), "first daemon has one origin");
                Check.Equal(2, await b.Daemon.Client.OriginServers.CountAsync(ct).ConfigureAwait(false), "second daemon still has two");
                Check.Equal("test-endpoint", (await b.Daemon.Client.ApiEndpoints.AllAsync().ConfigureAwait(false)).Single().Identifier, "second daemon keeps its endpoint");
                Check.Equal(200, (await V6IntKit.GetAsync(b, "/api/data").ConfigureAwait(false)).Status, "second daemon still serves its routes");
                V6Response unmatcheda = await V6IntKit.GetAsync(a, "/api/data").ConfigureAwait(false);
                Check.True(unmatcheda.Status >= 400 && unmatcheda.OriginId == null, "first daemon serves only its applied route (status " + unmatcheda.Status + ")");
            }
        }

        // The working directory is compared recursively (paths and write times). The temp directory is shared with
        // every other process on the machine, so only new top-level names this daemon could create count there: SQLite
        // temp files (etilqs_*), database files and their journals, Switchboard and log names, except the per-test
        // database files other harnesses in this process create and remove meanwhile.
        private static async Task NothingWrittenToDiskAsync(CancellationToken ct)
        {
            string cwd = Directory.GetCurrentDirectory();
            string temp = Path.GetTempPath();
            Dictionary<string, DateTime> cwdBefore = Snapshot(cwd);
            HashSet<string> tempBefore = new HashSet<string>(Directory.GetFileSystemEntries(temp).Select(Path.GetFileName).OfType<string>(), StringComparer.Ordinal);

            int originPort = TestPorts.Next();
            int gatewayPort = TestPorts.Next();
            using (OriginHost origin = new OriginHost("o1", originPort))
            {
                origin.Start();
                SwitchboardSettings s = QuietSettings(gatewayPort);
                using (SwitchboardDaemon d = new SwitchboardDaemon(s, new SwitchboardHostOptions { AutoStart = false, SettingsFilePath = null, PersistGeneratedSecrets = false }))
                {
                    await d.ApplyConfigurationAsync(new SwitchboardConfiguration
                    {
                        Origins = new List<OriginServer> { Origin("o1", originPort) },
                        Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("ep", "o1", "/api/users") }
                    }, ct).ConfigureAwait(false);
                    await d.StartAsync(ct).ConfigureAwait(false);
                    await WaitFor(() => s.Origins.All(o => o.Healthy), "origin healthy").ConfigureAwait(false);
                    for (int i = 0; i < 5; i++)
                    {
                        V6Response r = await V6IntKit.SendUrlAsync("http://127.0.0.1:" + gatewayPort + "/api/users", HttpMethod.Get, null, null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "request " + i);
                    }
                    await d.StopAsync(ct).ConfigureAwait(false);
                }
            }

            Dictionary<string, DateTime> cwdAfter = Snapshot(cwd);
            List<string> changed = cwdAfter.Where(kvp => !cwdBefore.TryGetValue(kvp.Key, out DateTime t) || t != kvp.Value).Select(kvp => kvp.Key).ToList();
            Check.True(changed.Count == 0, "working directory unchanged: " + String.Join(", ", changed.Take(10)));

            List<string> created = Directory.GetFileSystemEntries(temp).Select(Path.GetFileName).OfType<string>()
                .Where(n => !tempBefore.Contains(n) && CouldBeOurs(n)).ToList();
            Check.True(created.Count == 0, "nothing new in the temp directory: " + String.Join(", ", created.Take(10)));
        }

        private static async Task ApplySwapsEndpointUnderLoadAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2), configure: s =>
            {
                s.Endpoints.Clear();
                s.Endpoints.Add(V6IntKit.Endpoint("ep", "o1", "/api/users"));
            }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                OriginServer o1 = h.Settings.Origins.Single(o => o.Identifier == "o1");

                int failures = 0;
                int total = 0;
                string lastFailure = "";
                int servedByO2 = 0;
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    List<Task> workers = new List<Task>();
                    for (int w = 0; w < 4; w++)
                    {
                        workers.Add(Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                V6Response r = await V71OriginsSuites.LoadGetAsync(h, "/api/users").ConfigureAwait(false);
                                Interlocked.Increment(ref total);
                                if (r.Status != 200) { Interlocked.Increment(ref failures); lastFailure = r.Status + " " + r.Body; }
                                else if (r.OriginId == "o2") Interlocked.Increment(ref servedByO2);
                            }
                        }));
                    }

                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    Check.Equal(0, Volatile.Read(ref servedByO2), "o2 serves nothing before the apply");

                    SwitchboardConfiguration c = new SwitchboardConfiguration
                    {
                        Origins = h.Settings.Origins.Select(o => Origin(o.Identifier, o.Port)).ToList(),
                        Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("ep", "o2", "/api/users") }
                    };
                    await h.Daemon!.ApplyConfigurationAsync(c, ct).ConfigureAwait(false);
                    await WaitFor(() => Volatile.Read(ref servedByO2) > 0, "o2 serving").ConfigureAwait(false);
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    stop.Cancel();
                    await Task.WhenAll(workers).ConfigureAwait(false);
                }

                Check.True(total > 20, "load ran (" + total + " requests)");
                Check.Equal(0, failures, "no failed request (" + total + " sent; last failure: " + lastFailure + ")");
                for (int i = 0; i < 6; i++)
                    V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "after the apply " + i);
                Check.True(ReferenceEquals(o1, h.Settings.Origins.Single(o => o.Identifier == "o1")), "o1 kept its runtime object");
            }
        }

        private static async Task HealthAndDrainSurviveApplyAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2), enableManagement: true))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                OriginServer o1 = h.Settings.Origins.Single(o => o.Identifier == "o1");
                OriginServer o2 = h.Settings.Origins.Single(o => o.Identifier == "o2");
                await d.Origins.DrainAsync("o2", ct).ConfigureAwait(false);
                int checksBefore = h.Origins[0].HealthCheckCount;

                SwitchboardConfiguration c = new SwitchboardConfiguration
                {
                    Origins = h.Settings.Origins.Select(o => Origin(o.Identifier, o.Port)).ToList(),
                    Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("ep", "o1", "/api/users") }
                };
                c.Origins[0].Name = "renamed";
                c.Origins[0].MaxParallelRequests = 77;
                await d.ApplyConfigurationAsync(c, ct).ConfigureAwait(false);

                OriginServer o1After = h.Settings.Origins.Single(o => o.Identifier == "o1");
                Check.True(ReferenceEquals(o1, o1After), "o1 kept its runtime object");
                Check.True(o1After.Healthy, "o1 still healthy right after the apply");
                Check.Equal("renamed", o1After.Name, "the new settings apply to the kept object");
                Check.Equal(77, o1After.MaxParallelRequests, "new limit applied");
                Check.True(ReferenceEquals(o2, h.Settings.Origins.Single(o => o.Identifier == "o2")), "o2 kept its runtime object");
                Check.True(o2.Draining, "o2 still draining");
                Check.True((await d.Client.OriginServers.GetByIdentifierAsync("o2", ct).ConfigureAwait(false))!.Draining, "the stored drain survives the apply");
                V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "served at once by the kept, healthy origin");
                await WaitFor(() => h.Origins[0].HealthCheckCount > checksBefore, "health checks continue").ConfigureAwait(false);
            }
        }

        private static async Task RemovedStaysRemovedAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2), enableManagement: true, hostOptions: new SwitchboardHostOptions { SettingsFilePath = null }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;

                // A database origin created through the API is replaced too: the applied configuration is the whole set.
                V6Response created = await Mgmt(h, HttpMethod.Post, "/origins", "{\"Identifier\":\"api-made\",\"Hostname\":\"127.0.0.1\",\"Port\":1}").ConfigureAwait(false);
                Check.Equal(201, created.Status, "API origin created: " + created.Body);

                SwitchboardConfiguration c = new SwitchboardConfiguration
                {
                    Origins = new List<OriginServer> { Origin("o1", h.Settings.Origins.Single(o => o.Identifier == "o1").Port) },
                    Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("only", "o1", "/api/users") },
                    BlockedHeaders = new List<string> { "x-applied" }
                };
                await d.ApplyConfigurationAsync(c, ct).ConfigureAwait(false);

                for (int round = 0; round < 2; round++)
                {
                    Check.Equal("o1", String.Join(",", h.Settings.Origins.Select(o => o.Identifier)), "running origins (round " + round + ")");
                    Check.Equal("only", String.Join(",", h.Settings.Endpoints.Select(e => e.Identifier)), "running endpoints (round " + round + ")");
                    Check.Equal("x-applied", String.Join(",", h.Settings.BlockedHeaders), "running blocked headers (round " + round + ")");
                    Check.Equal(1, await d.Client.OriginServers.CountAsync(ct).ConfigureAwait(false), "stored origins (round " + round + ")");
                    Check.Equal(1, await d.Client.ApiEndpoints.CountAsync(ct).ConfigureAwait(false), "stored endpoints (round " + round + ")");
                    Check.Equal(1, await d.Client.BlockedHeaders.CountAsync(ct).ConfigureAwait(false), "stored blocked headers (round " + round + ")");

                    // A change elsewhere in the database forces a full projection on the next reload.
                    await d.Client.OriginServers.CreateAsync(new OriginServerConfig("probe-" + round) { Hostname = "127.0.0.1", Port = 1 }, ct).ConfigureAwait(false);
                    Check.True(await d.ReloadConfigurationAsync(ct).ConfigureAwait(false), "reload ran (round " + round + ")");
                    await d.Client.OriginServers.DeleteByIdentifierAsync("probe-" + round, ct).ConfigureAwait(false);
                    await d.ReloadConfigurationAsync(ct).ConfigureAwait(false);
                }

                V6Response list = await Mgmt(h, HttpMethod.Get, "/origins", null).ConfigureAwait(false);
                Check.Contains(list.Body, "\"SettingsFile\"", "applied origin reported as the host's own: " + list.Body);
                V6Response delete = await Mgmt(h, HttpMethod.Delete, "/origins/" + new OriginServerConfig("o1").GUID, null).ConfigureAwait(false);
                Check.Equal(409, delete.Status, "the API cannot delete an applied origin");
                V6Response drain = await Mgmt(h, HttpMethod.Post, "/origins/o1/drain", null).ConfigureAwait(false);
                Check.Equal(200, drain.Status, "but can drain it");
            }
        }

        private static async Task FailedValidationChangesNothingAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2)))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                List<OriginServer> originsBefore = h.Settings.Origins;
                List<ApiEndpoint> endpointsBefore = h.Settings.Endpoints;
                int storedOrigins = await d.Client.OriginServers.CountAsync(ct).ConfigureAwait(false);
                int storedRoutes = await d.Client.EndpointRoutes.CountAsync(ct).ConfigureAwait(false);

                SwitchboardConfiguration bad = new SwitchboardConfiguration
                {
                    Origins = new List<OriginServer> { Origin("o1", 1) },
                    Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("ep", "ghost", "/api/users"), V6IntKit.Endpoint("ep2", "o1", "/{**rest}/bad") }
                };
                SwitchboardConfigurationException? thrown = null;
                try
                {
                    await d.ApplyConfigurationAsync(bad, ct).ConfigureAwait(false);
                }
                catch (SwitchboardConfigurationException e)
                {
                    thrown = e;
                }

                Check.True(thrown != null, "SwitchboardConfigurationException thrown");
                Check.True(thrown!.Errors.Any(i => i.Code == "OriginNotFound" && i.Endpoint == "ep" && i.Origin == "ghost"), "OriginNotFound: " + thrown.Message);
                Check.True(thrown.Errors.Any(i => i.Code == "InvalidRoutePattern" && i.Endpoint == "ep2"), "InvalidRoutePattern: " + thrown.Message);
                Check.True(ReferenceEquals(originsBefore, h.Settings.Origins), "running origins untouched");
                Check.True(ReferenceEquals(endpointsBefore, h.Settings.Endpoints), "running endpoints untouched");
                Check.Equal(storedOrigins, await d.Client.OriginServers.CountAsync(ct).ConfigureAwait(false), "stored origins unchanged");
                Check.Equal(storedRoutes, await d.Client.EndpointRoutes.CountAsync(ct).ConfigureAwait(false), "stored routes unchanged");
                Check.Equal(200, (await V6IntKit.GetAsync(h, "/api/data").ConfigureAwait(false)).Status, "still serving the old configuration");

                await Check.ThrowsAsync<ArgumentNullException>(() => d.ApplyConfigurationAsync(null!, ct), "null configuration");
            }
        }

        private static async Task NoRowsNoLoopsWhenOffAsync(CancellationToken ct)
        {
            using (TestDatabaseLease lease = await TestDatabaseLease.CreateAsync(null, ct).ConfigureAwait(false))
            {
                using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, database: lease, configure: s =>
                {
                    s.RequestHistory.Enable = false;
                    s.TcpSessionHistory.Enable = false;
                    s.ManagementHistory.Enable = false;
                    s.Analytics.Enable = false;
                }))
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    SwitchboardDaemon d = h.Daemon!;
                    for (int i = 0; i < 5; i++)
                        Check.Equal(200, (await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false)).Status, "gateway request " + i);
                    for (int i = 0; i < 3; i++)
                        Check.Equal(200, (await Mgmt(h, HttpMethod.Get, "/origins", null).ConfigureAwait(false)).Status, "management request " + i);
                    await Task.Delay(1500, ct).ConfigureAwait(false);

                    Check.False(d.AnalyticsFlush.IsRunning, "analytics flush and janitor loop not started");
                    Check.False(d.AnalyticsSampler.IsRunning, "analytics sampler not started");
                    Check.False(d.AnalyticsStorage.IsRunning, "storage measurement not started");
                    Check.True(d.TcpProxy.Sessions != null && !d.TcpProxy.Sessions.IsRunning, "TCP session writer and cleanup not started");
                    Check.True(d.ManagementHistoryService != null && !d.ManagementHistoryService.IsRunning, "management history writer and cleanup not started");
                    Check.True(GetRequestHistoryService(d) == null, "no request history service");
                }

                // After disposal too: a daemon that never started the flush loop writes no final flush or instance row.
                foreach (string table in new[] { "request_history", "tcp_session_history", "management_history", "analytics_counters", "analytics_dimension_counts", "analytics_instances", "analytics_rollups", "analytics_samples", "analytics_setup_rollups", "analytics_slow_requests" })
                    Check.Equal(0L, await lease.ScalarRawAsync("SELECT COUNT(*) FROM " + table, ct).ConfigureAwait(false), table + " is empty");
            }
        }

        private static object? GetRequestHistoryService(SwitchboardDaemon d)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return field?.GetValue(d);
        }

        private static void InMemory(SwitchboardSettings s)
        {
            s.Database.Type = DatabaseTypeEnum.Sqlite;
            s.Database.ConnectionString = null;
            s.Database.Filename = DatabaseSettings.InMemoryFilename;
        }

        private static SwitchboardSettings QuietSettings(int gatewayPort)
        {
            SwitchboardSettings s = new SwitchboardSettings();
            s.Listeners.Http.Add(new HttpListenerSettings("default", "127.0.0.1", gatewayPort));
            s.Management.Enable = false;
            s.Logging.ConsoleLogging = false;
            s.Logging.LogDirectory = "";
            s.Logging.LogFilename = "";
            s.RequestHistory.Enable = false;
            s.TcpSessionHistory.Enable = false;
            s.ManagementHistory.Enable = false;
            s.Analytics.Enable = false;
            InMemory(s);
            return s;
        }

        private static Dictionary<string, DateTime> Snapshot(string root)
        {
            Dictionary<string, DateTime> ret = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
            {
                try { ret[path] = File.GetLastWriteTimeUtc(path); } catch (IOException) { }
            }
            return ret;
        }

        private static bool CouldBeOurs(string name)
        {
            // Other test harnesses in this process create and delete switchboard_harness_* and switchboard_test_* files
            // (and their -wal and -shm) at any time; this daemon has no file name to derive one from.
            string n = name.ToLowerInvariant();
            if (n.StartsWith("switchboard_harness_") || n.StartsWith("switchboard_test_")) return false;
            return n.StartsWith("etilqs_") || n.StartsWith("sb-") || n.StartsWith("switchboard") || n.StartsWith("logs")
                || n.EndsWith(".db") || n.EndsWith("-wal") || n.EndsWith("-shm") || n.EndsWith("-journal") || n.EndsWith(".log")
                || n == "sb.json";
        }

        private static OriginServer Origin(string id, int port)
        {
            return new OriginServer
            {
                Identifier = id,
                Name = id,
                Hostname = "127.0.0.1",
                Port = port,
                HealthCheckIntervalMs = 1000,
                HealthyThreshold = 1,
                UnhealthyThreshold = 2
            };
        }

        private static string? MemoryName(SqliteDatabaseDriver driver)
        {
            System.Reflection.FieldInfo field = typeof(SqliteDatabaseDriver).GetField("_InMemoryName", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            return (string?)field.GetValue(driver);
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, HttpMethod method, string path, string? body)
        {
            return V6IntKit.SendUrlAsync(h.ManagementUrl(Base + path), method, null, body, "Authorization", "Bearer " + AdminToken);
        }

        #endregion
    }
}
