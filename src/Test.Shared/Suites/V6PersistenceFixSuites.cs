namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;

    using Microsoft.Data.Sqlite;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Database.Sqlite;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Persistence fixes: URL rewrite <see cref="UrlRewrite.SortOrder"/> is stored, migrated, imported,
    /// and applied at request time (SortOrder, then creation order); SQLite enforces foreign keys so
    /// deleting an endpoint, origin, or user cascades to its child rows; and orphan rows left by earlier
    /// versions are removed when the database is opened. Timestamps read back as UTC on every provider and match
    /// the SQLite driver's.
    /// </summary>
    public static class V6PersistenceFixSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V6Unit_PersistenceFix";
        private const string IntSuiteId = "V6Int_PersistenceFix";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";
        private const int TimestampFieldCount = 16;

        private static readonly DateTime TimestampBase = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        private static readonly Guid TimestampUserGuid = new Guid("7d0c2a51-0000-4000-8000-000000000001");
        private static readonly Guid TimestampCredentialGuid = new Guid("7d0c2a51-0000-4000-8000-000000000002");
        private static readonly Guid TimestampRequestId = new Guid("7d0c2a51-0000-4000-8000-000000000003");

        private static readonly LoggingModule _Logging = CreateQuietLogging();

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitSuite() }; }
        }

        /// <summary>
        /// Integration suites in this file (bind loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { IntegrationSuite() }; }
        }

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return Unit.Concat(Integration).ToList(); }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Network-free persistence-fix suite over temporary SQLite databases.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                #region SortOrder-Round-Trip

                Case("SortOrderCreateRead", "A rewrite's SortOrder is stored on create and read back by id and by list", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite created = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a/{id}", "/b/{id}", 7));
                    Check.True(created.Id > 0, "id assigned");
                    Check.Equal(7, (await db.Client.UrlRewrites.GetByIdAsync(created.Id))!.SortOrder, "by id");
                    Check.Equal(7, (await db.Client.UrlRewrites.AllAsync()).Single().SortOrder, "get all");
                    Check.Equal(7, (await db.Client.UrlRewrites.AllAsync(new RewriteEnumerationQuery { EndpointIdentifier = "ep-a" })).Single().SortOrder, "by endpoint");
                }),

                Case("SortOrderDefaultZero", "A rewrite created without SortOrder reads back as 0", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite created = await db.Client.UrlRewrites.CreateAsync(new UrlRewrite("ep-a", "GET", "/a", "/b"));
                    Check.Equal(0, (await db.Client.UrlRewrites.GetByIdAsync(created.Id))!.SortOrder, "default");
                }),

                Case("SortOrderUpdate", "Updating a rewrite persists SortOrder changes, including negative and large values", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite created = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a", "/b", 1));
                    foreach (int value in new[] { 3, -2, 0, Int32.MaxValue, Int32.MinValue })
                    {
                        UrlRewrite read = (await db.Client.UrlRewrites.GetByIdAsync(created.Id))!;
                        read.SortOrder = value;
                        await db.Client.UrlRewrites.UpdateAsync(read);
                        Check.Equal(value, (await db.Client.UrlRewrites.GetByIdAsync(created.Id))!.SortOrder, "updated to " + value);
                    }
                }),

                Case("SortOrderUpdateKeepsOtherFields", "Updating SortOrder leaves the other rewrite fields and other rows intact", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite one = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "POST", "/one/{x}", "/uno/{x}", 1));
                    UrlRewrite two = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "", "/two", "/dos", 2));
                    one.SortOrder = 50;
                    await db.Client.UrlRewrites.UpdateAsync(one);
                    UrlRewrite r1 = (await db.Client.UrlRewrites.GetByIdAsync(one.Id))!;
                    Check.True(r1.EndpointIdentifier == "ep-a" && r1.HttpMethod == "POST" && r1.SourcePattern == "/one/{x}" && r1.TargetPattern == "/uno/{x}", "fields intact");
                    Check.Equal(50, r1.SortOrder, "sort updated");
                    UrlRewrite r2 = (await db.Client.UrlRewrites.GetByIdAsync(two.Id))!;
                    Check.True(r2.HttpMethod == "" && r2.SortOrder == 2, "other row untouched");
                }),

                Case("RoutesByEndpointGuid", "Route counts and deletes by endpoint GUID work although the GUID is not stored (it is derived from the identifier)", async db =>
                {
                    await SeedGraphAsync(db);
                    Guid a = DeterministicGuid.FromString("ep-a");
                    List<EndpointRoute> routes = await db.Client.EndpointRoutes.AllAsync(new RouteEnumerationQuery { EndpointIdentifier = "ep-a" });
                    Check.Equal("/a1,/a2", String.Join(",", routes.Select(r => r.UrlPattern).OrderBy(x => x)), "ep-a routes");
                    Check.True(routes.All(r => r.EndpointGUID == a), "endpoint GUID populated");
                    Check.Equal(2, await db.Client.EndpointRoutes.CountByEndpointGuidAsync(a), "count");
                    Check.Equal(0, await db.Client.EndpointRoutes.CountByEndpointGuidAsync(Guid.NewGuid()), "unknown endpoint");
                    await db.Client.EndpointRoutes.DeleteByEndpointGuidAsync(a);
                    Check.Equal("/b1", String.Join(",", (await db.Client.EndpointRoutes.AllAsync()).Select(r => r.UrlPattern)), "only ep-a routes deleted");
                }),

                Case("MappingsByGuid", "Mapping filters by endpoint and origin, and existence by both GUIDs, work although the GUIDs are not stored", async db =>
                {
                    await SeedGraphAsync(db);
                    Guid a = DeterministicGuid.FromString("ep-a");
                    Guid o1 = DeterministicGuid.FromString("o1");
                    Check.Equal("o1,o2", String.Join(",", (await db.Client.EndpointOriginMappings.AllAsync(new MappingEnumerationQuery { EndpointIdentifier = "ep-a" })).Select(m => m.OriginIdentifier).OrderBy(x => x)), "by endpoint");
                    Check.Equal("ep-a,ep-b", String.Join(",", (await db.Client.EndpointOriginMappings.AllAsync(new MappingEnumerationQuery { OriginIdentifier = "o1" })).Select(m => m.EndpointIdentifier).OrderBy(x => x)), "by origin");
                    Check.True(await db.Client.EndpointOriginMappings.ExistsAsync(a, o1), "exists ep-a/o1");
                    Check.False(await db.Client.EndpointOriginMappings.ExistsAsync(a, Guid.NewGuid()), "unknown origin");
                }),

                Case("HistoryByGuid", "Request history lookups and counts by endpoint and origin GUID match on the stored identifiers", async db =>
                {
                    foreach (string[] row in new[] { new[] { "ep-a", "o1" }, new[] { "ep-a", "o2" }, new[] { "ep-b", "o1" } })
                    {
                        RequestHistory h = new RequestHistory(Guid.NewGuid()) { EndpointIdentifier = row[0], OriginIdentifier = row[1], HttpMethod = "GET", RequestPath = "/x", StatusCode = 200 };
                        await db.Client.RequestHistory.CreateAsync(h);
                    }
                    await db.Client.RequestHistory.CreateAsync(new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/none", StatusCode = 400 });
                    Guid a = DeterministicGuid.FromString("ep-a");
                    Guid o1 = DeterministicGuid.FromString("o1");
                    Check.Equal(2, (await db.Client.RequestHistory.AllAsync(new RequestHistoryEnumerationQuery { EndpointGUID = a })).Count, "by endpoint");
                    Check.Equal(2, (await db.Client.RequestHistory.AllAsync(new RequestHistoryEnumerationQuery { OriginGUID = o1 })).Count, "by origin");
                    Check.Equal(2L, await db.Client.RequestHistory.CountByEndpointGuidAsync(a), "count by endpoint");
                    Check.Equal(2L, await db.Client.RequestHistory.CountByOriginGuidAsync(o1), "count by origin");
                    Check.Equal(2, await db.Client.RequestHistory.DeleteByEndpointGuidAsync(a), "delete by endpoint");
                    Check.Equal(0L, await db.Client.RequestHistory.CountByEndpointGuidAsync(a), "gone");
                }),

                Case("GetByEndpointOrdered", "The endpoint filter returns only that endpoint's rewrites; SortOrder then creation order ranks them", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await CreateEndpointAsync(db, "ep-b");
                    UrlRewrite w5 = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/5", "/x", 5));
                    UrlRewrite w1a = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/1a", "/x", 1));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-b", "GET", "/other", "/x", 0));
                    UrlRewrite w3 = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/3", "/x", 3));
                    UrlRewrite w1b = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/1b", "/x", 1));
                    Guid guid = DeterministicGuid.FromString("ep-a");
                    List<UrlRewrite> list = (await db.Client.UrlRewrites.AllAsync(new RewriteEnumerationQuery { EndpointIdentifier = "ep-a", Ordering = EnumerationOrderEnum.CreatedAscending }))
                        .OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
                    Check.Equal(String.Join(",", new[] { w1a.Id, w1b.Id, w3.Id, w5.Id }), String.Join(",", list.Select(r => r.Id)), "order");
                    Check.True(list.All(r => r.EndpointGUID == guid), "endpoint GUID populated");
                    Check.Equal(4, await db.Client.UrlRewrites.CountByEndpointGuidAsync(guid), "count by endpoint");
                    Check.Equal(0, await db.Client.UrlRewrites.CountByEndpointGuidAsync(Guid.NewGuid()), "unknown endpoint");
                }),

                Case("DeleteByEndpointGuid", "DeleteByEndpointGuidAsync removes only that endpoint's rewrites", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await CreateEndpointAsync(db, "ep-b");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a1", "/x", 0));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a2", "/x", 1));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-b", "GET", "/b1", "/x", 0));
                    await db.Client.UrlRewrites.DeleteByEndpointGuidAsync(DeterministicGuid.FromString("ep-a"));
                    List<UrlRewrite> left = await db.Client.UrlRewrites.AllAsync();
                    Check.Equal("ep-b", String.Join(",", left.Select(r => r.EndpointIdentifier)), "remaining");
                }),

                Case("GetAllCreationOrderPaged", "EnumerateAsync lists rewrites in creation order, with skip and maxResults", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    List<int> ids = new List<int>();
                    foreach (int sort in new[] { 9, 1, 5, 1, 0 })
                        ids.Add((await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/p" + ids.Count, "/x", sort))).Id);
                    Check.Equal(String.Join(",", ids), String.Join(",", (await db.Client.UrlRewrites.AllAsync()).Select(r => r.Id)), "all");
                    Check.Equal(String.Join(",", ids.Skip(1).Take(2)), String.Join(",", (await db.Client.UrlRewrites.EnumerateAsync(new RewriteEnumerationQuery { Ordering = EnumerationOrderEnum.CreatedAscending, Skip = 1, MaxResults = 2 })).Objects.Select(r => r.Id)), "paged");
                    Check.Equal("9,1,5,1,0", String.Join(",", (await db.Client.UrlRewrites.AllAsync()).Select(r => r.SortOrder)), "sort values");
                }),

                #endregion

                #region Migration

                Case("MigrationAddsSortOrderColumn", "Opening a database whose url_rewrites lacks sort_order adds the column; rows read 0 and become writable", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite existing = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/old", "/new", 4));
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();

                    await ExecRawAsync(db, "ALTER TABLE url_rewrites DROP COLUMN sort_order");
                    Check.False(await HasColumnAsync(db, "url_rewrites", "sort_order"), "column removed (pre-fix schema)");

                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        Check.True(await HasColumnAsync(db, "url_rewrites", "sort_order"), "column added by migration");
                        UrlRewrite read = (await client.UrlRewrites.GetByIdAsync(existing.Id))!;
                        Check.True(read.SourcePattern == "/old" && read.TargetPattern == "/new", "existing row intact");
                        Check.Equal(0, read.SortOrder, "existing row defaults to 0");
                        read.SortOrder = 12;
                        await client.UrlRewrites.UpdateAsync(read);
                        Check.Equal(12, (await client.UrlRewrites.GetByIdAsync(existing.Id))!.SortOrder, "writable after migration");
                        UrlRewrite added = await client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/more", "/x", 3));
                        Check.Equal(3, (await client.UrlRewrites.GetByIdAsync(added.Id))!.SortOrder, "new row after migration");
                    });
                }),

                Case("MigrationIdempotent", "Re-running schema initialization repeatedly keeps one sort_order column and the stored values", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite w = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a", "/b", 8));
                    await db.Driver.InitializeSchemaAsync();
                    await db.Driver.InitializeSchemaAsync();
                    Check.Equal(8, (await db.Client.UrlRewrites.GetByIdAsync(w.Id))!.SortOrder, "value kept");
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    Check.Equal(1L, await db.CountColumnsAsync("url_rewrites", "sort_order"), "single column");
                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        Check.Equal(8, (await client.UrlRewrites.GetByIdAsync(w.Id))!.SortOrder, "value kept after reopen");
                    });
                }),

                Case("FreshSchemaHasSortOrder", "A freshly created database has url_rewrites.sort_order INTEGER NOT NULL DEFAULT 0", async db =>
                {
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    if (db.IsPostgres)
                    {
                        Check.Equal(1L, await db.ScalarRawAsync("SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'url_rewrites' AND column_name = 'sort_order' AND data_type = 'integer' AND is_nullable = 'NO' AND column_default = '0'"), "INTEGER NOT NULL DEFAULT 0");
                        return;
                    }
                    using (SqliteConnection conn = OpenRaw(db.DbPath))
                    using (SqliteCommand cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT type, \"notnull\", dflt_value FROM pragma_table_info('url_rewrites') WHERE name='sort_order'";
                        using (SqliteDataReader reader = await cmd.ExecuteReaderAsync())
                        {
                            Check.True(await reader.ReadAsync(), "column exists");
                            Check.Equal("INTEGER", reader.GetString(0).ToUpperInvariant(), "type");
                            Check.Equal(1L, reader.GetInt64(1), "not null");
                            Check.Equal("0", reader.GetString(2), "default");
                        }
                    }
                }),

                #endregion

                #region Request-Time-Ordering

                Case("ReloadAppliesSortOrder", "After reload the lowest SortOrder wins among overlapping rewrites, regardless of creation order", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{id}", "/first/{id}", 5));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{key}", "/second/{key}", 1));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        Check.Equal("/second/42", UrlTools.RewriteUrl("GET", "/items/42", Endpoint(settings, "ep-a")), "lower SortOrder wins");
                        await Task.CompletedTask;
                    });
                }),

                Case("ReloadDetectsSortOrderChange", "Changing only SortOrder is detected by reload and flips which rewrite applies", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    UrlRewrite first = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{id}", "/first/{id}", 1));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{key}", "/second/{key}", 2));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        Check.Equal("/first/7", UrlTools.RewriteUrl("GET", "/items/7", Endpoint(settings, "ep-a")), "initial");
                        Check.False(await svc.ReloadAsync(), "no-op reload");
                        first.SortOrder = 3;
                        await db.Client.UrlRewrites.UpdateAsync(first);
                        Check.True(await svc.ReloadAsync(), "SortOrder-only change detected");
                        Check.Equal("/second/7", UrlTools.RewriteUrl("GET", "/items/7", Endpoint(settings, "ep-a")), "after change");
                        Check.False(await svc.ReloadAsync(), "no-op again");
                    });
                }),

                Case("TiesKeepCreationOrder", "Rewrites with equal SortOrder are evaluated in creation order", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{a}", "/created-first/{a}", 0));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{b}", "/created-second/{b}", 0));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/items/{c}", "/created-third/{c}", 0));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        ApiEndpoint ep = Endpoint(settings, "ep-a");
                        Check.Equal("/created-first/1", UrlTools.RewriteUrl("GET", "/items/1", ep), "tie -> first created");
                        Check.Equal("/items/{a}|/items/{b}|/items/{c}", String.Join("|", ep.RewriteUrls["GET"].Keys), "projected order");
                        await Task.CompletedTask;
                    });
                }),

                Case("TieBrokenWithinSortGroup", "A lower SortOrder beats creation order; equal values among the rest keep creation order", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/r/{a}", "/a/{a}", 2));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/r/{b}", "/b/{b}", 1));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/r/{c}", "/c/{c}", 2));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/r/{d}", "/d/{d}", 1));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        ApiEndpoint ep = Endpoint(settings, "ep-a");
                        Check.Equal("/r/{b}|/r/{d}|/r/{a}|/r/{c}", String.Join("|", ep.RewriteUrls["GET"].Keys), "projected order");
                        Check.Equal("/b/9", UrlTools.RewriteUrl("GET", "/r/9", ep), "lowest SortOrder, first created");
                        await Task.CompletedTask;
                    });
                }),

                Case("MethodSpecificBeforeAnyMethod", "Method-specific rewrites are checked before any-method rewrites even with a higher SortOrder", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "", "/m/{x}", "/any/{x}", 0));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/m/{x}", "/get/{x}", 100));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        ApiEndpoint ep = Endpoint(settings, "ep-a");
                        Check.Equal("/get/1", UrlTools.RewriteUrl("GET", "/m/1", ep), "GET uses method-specific");
                        Check.Equal("/any/1", UrlTools.RewriteUrl("POST", "/m/1", ep), "POST falls back to any-method");
                        await Task.CompletedTask;
                    });
                }),

                Case("CatchAllSpecificityNotSortOrder", "Non-catch-all rules come first; among catch-alls the most specific wins regardless of SortOrder", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/api/{*rest}", "/generic/{rest}", 0));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/api/v1/{*rest}", "/v1/{rest}", 9));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/api/v1/exact", "/exact", 50));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        ApiEndpoint ep = Endpoint(settings, "ep-a");
                        Check.Equal("/v1/a/b", UrlTools.RewriteUrl("GET", "/api/v1/a/b", ep), "more specific catch-all");
                        Check.Equal("/generic/v2/a", UrlTools.RewriteUrl("GET", "/api/v2/a", ep), "generic catch-all");
                        Check.Equal("/exact", UrlTools.RewriteUrl("GET", "/api/v1/exact", ep), "non-catch-all first");
                        await Task.CompletedTask;
                    });
                }),

                Case("RewritesScopedPerEndpoint", "Each endpoint projects only its own rewrites, each in its own SortOrder", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await CreateEndpointAsync(db, "ep-b");
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/s/{x}", "/a1/{x}", 2));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-b", "GET", "/s/{x}", "/b1/{x}", 1));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/s/{y}", "/a2/{y}", 1));
                    await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-b", "GET", "/s/{y}", "/b2/{y}", 2));
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        Check.Equal("/a2/0", UrlTools.RewriteUrl("GET", "/s/0", Endpoint(settings, "ep-a")), "ep-a");
                        Check.Equal("/b1/0", UrlTools.RewriteUrl("GET", "/s/0", Endpoint(settings, "ep-b")), "ep-b");
                        await Task.CompletedTask;
                    });
                }),

                #endregion

                #region Import

                Case("ImportAssignsSortOrder", "Settings import stores each rewrite's position in the file as SortOrder", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep-imp" };
                    ep.RewriteUrls = new Dictionary<string, Dictionary<string, string>>
                    {
                        ["GET"] = new Dictionary<string, string> { ["/items/{id}"] = "/a/{id}", ["/items/{key}"] = "/b/{key}" },
                        [""] = new Dictionary<string, string> { ["/any/{*rest}"] = "/c/{rest}" },
                        ["POST"] = new Dictionary<string, string> { ["/p"] = "/q" }
                    };
                    settings.Endpoints.Add(ep);
                    ImportResult result = await new SettingsImportService(settings, db.Client, _Logging).ImportAsync();
                    Check.Equal(4, result.RewritesImported, "imported count");
                    List<UrlRewrite> rows = await db.Client.UrlRewrites.AllAsync();
                    Check.Equal("/items/{id}=0|/items/{key}=1|/any/{*rest}=2|/p=3", String.Join("|", rows.Select(r => r.SourcePattern + "=" + r.SortOrder)), "sort orders");
                }),

                Case("ImportPerEndpointSortOrder", "Imported SortOrder restarts at 0 for each endpoint", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    foreach (string id in new[] { "ep-1", "ep-2" })
                    {
                        ApiEndpoint ep = new ApiEndpoint { Identifier = id };
                        ep.RewriteUrls["GET"] = new Dictionary<string, string> { ["/x"] = "/y", ["/z"] = "/w" };
                        settings.Endpoints.Add(ep);
                    }
                    await new SettingsImportService(settings, db.Client, _Logging).ImportAsync();
                    foreach (string id in new[] { "ep-1", "ep-2" })
                    {
                        List<UrlRewrite> rows = (await db.Client.UrlRewrites.AllAsync(new RewriteEnumerationQuery { EndpointIdentifier = id })).OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
                        Check.Equal("/x=0|/z=1", String.Join("|", rows.Select(r => r.SourcePattern + "=" + r.SortOrder)), id);
                    }
                }),

                Case("ImportSkipsInvalidWithoutGaps", "An invalid rewrite pattern is skipped on import and the next valid rule keeps the next SortOrder", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep-inv" };
                    ep.RewriteUrls["GET"] = new Dictionary<string, string> { ["/ok1"] = "/a", ["/{*bad}/tail"] = "/b", ["/ok2"] = "/c" };
                    settings.Endpoints.Add(ep);
                    ImportResult result = await new SettingsImportService(settings, db.Client, _Logging).ImportAsync();
                    Check.Equal(1, result.InvalidPatternsSkipped, "invalid skipped");
                    List<UrlRewrite> rows = await db.Client.UrlRewrites.AllAsync();
                    Check.Equal("/ok1=0|/ok2=1", String.Join("|", rows.Select(r => r.SourcePattern + "=" + r.SortOrder)), "sort orders");
                }),

                Case("ImportThenReloadMatchesFileOrder", "An imported endpoint rewrites exactly like the settings-file endpoint it came from", async db =>
                {
                    SwitchboardSettings source = new SwitchboardSettings();
                    ApiEndpoint fileEp = new ApiEndpoint { Identifier = "ep-cycle" };
                    fileEp.RewriteUrls["GET"] = new Dictionary<string, string>
                    {
                        ["/items/{b}"] = "/second/{b}",
                        ["/items/{a}"] = "/first/{a}",
                        ["/items/{*rest}"] = "/all/{rest}"
                    };
                    source.Endpoints.Add(fileEp);
                    await new SettingsImportService(source, db.Client, _Logging).ImportAsync();
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        ApiEndpoint dbEp = Endpoint(settings, "ep-cycle");
                        foreach (string url in new[] { "/items/1", "/items/1/2", "/other" })
                            Check.Equal(UrlTools.RewriteUrl("GET", url, fileEp), UrlTools.RewriteUrl("GET", url, dbEp), url);
                        Check.Equal("/second/1", UrlTools.RewriteUrl("GET", "/items/1", dbEp), "file order kept");
                        await Task.CompletedTask;
                    });
                }),

                Case("ImportWithForeignKeysOn", "A full settings import (origins, endpoints, routes, mappings, rewrites) succeeds with foreign keys enforced", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 9001 });
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep-full", OriginServers = new List<string> { "o1", "o-missing" } };
                    ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/a", "/b/{id}" };
                    ep.Authenticated.ParameterizedUrls["POST"] = new List<string> { "/c" };
                    ep.RewriteUrls["GET"] = new Dictionary<string, string> { ["/a"] = "/aa" };
                    settings.Endpoints.Add(ep);
                    settings.BlockedHeaders.Add("x-blocked-test");
                    ImportResult result = await new SettingsImportService(settings, db.Client, _Logging).ImportAsync();
                    Check.True(result.OriginsImported == 1 && result.EndpointsImported == 1 && result.RoutesImported == 3 && result.RewritesImported == 1, "counts");
                    Check.Equal(1, (await db.Client.EndpointOriginMappings.AllAsync()).Count, "mapping to unknown origin skipped, known one stored");
                }),

                #endregion

                #region Foreign-Keys

                Case("ForeignKeysPragmaOn", "The SQLite driver's connection has PRAGMA foreign_keys enabled after open", SqliteOnly("checks the SQLite foreign_keys pragma on the driver's connection"), async db =>
                {
                    Check.Equal(1L, await DriverPragmaAsync(db.Driver, "foreign_keys"), "foreign_keys on");
                    await db.Driver.InitializeSchemaAsync();
                    Check.Equal(1L, await DriverPragmaAsync(db.Driver, "foreign_keys"), "still on after re-initialize");
                }),

                Case("ForeignKeysOnAfterReopen", "Closing and reopening the driver re-enables foreign keys on the new connection", SqliteOnly("checks the SQLite foreign_keys pragma on the driver's connection"), async db =>
                {
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await db.Driver.OpenAsync();
                    Check.Equal(1L, await DriverPragmaAsync(db.Driver, "foreign_keys"), "on after reopen");
                    await Check.ThrowsAsync<DbException>(() => db.Client.EndpointRoutes.CreateAsync(Route("ep-none", "/x")), "enforced after reopen");
                }),

                Case("ForeignKeysOnWithConnectionString", "A driver built from a full connection string also enables foreign keys", SqliteOnly("checks the SQLite foreign_keys pragma on the driver's connection"), async db =>
                {
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    using (SqliteDatabaseDriver driver = new SqliteDatabaseDriver("Data Source=" + db.DbPath + ";Pooling=False"))
                    {
                        await driver.OpenAsync();
                        Check.Equal(1L, await DriverPragmaAsync(driver, "foreign_keys"), "on");
                        await driver.CloseAsync();
                    }
                }),

                Case("CreatesMissingDirectory", "A database file path in a folder that does not exist yet opens: the driver creates the folder", SqliteOnly("builds a SqliteDatabaseDriver on a new path"), async db =>
                {
                    string root = Path.Combine(Path.GetTempPath(), "sb-missing-" + Guid.NewGuid().ToString("N"));
                    string path = Path.Combine(root, "nested", "sb.db");
                    try
                    {
                        using (SqliteDatabaseDriver driver = new SqliteDatabaseDriver("Data Source=" + path + ";Pooling=False"))
                        {
                            await driver.OpenAsync();
                            await driver.InitializeSchemaAsync();
                            Check.True(File.Exists(path), "database file created");
                            await driver.CloseAsync();
                        }
                    }
                    finally
                    {
                        TestDatabaseLease.ClearPools();
                        if (Directory.Exists(root)) Directory.Delete(root, true);
                    }
                }),

                Case("ForeignKeysOnOverridesConnectionString", "Foreign keys are enabled even when the connection string turns them off (as SQLite builds without the default do)", SqliteOnly("builds a SqliteDatabaseDriver with the SQLite Foreign Keys connection option"), async db =>
                {
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    using (SqliteDatabaseDriver driver = new SqliteDatabaseDriver("Data Source=" + db.DbPath + ";Pooling=False;Foreign Keys=False"))
                    {
                        await driver.OpenAsync();
                        Check.Equal(1L, await DriverPragmaAsync(driver, "foreign_keys"), "on");
                        Switchboard.Core.Client.SwitchboardClient client = new Switchboard.Core.Client.SwitchboardClient(driver);
                        await client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-x"));
                        await client.UrlRewrites.CreateAsync(Rewrite("ep-x", "GET", "/a", "/b", 0));
                        await client.ApiEndpoints.DeleteByIdentifierAsync("ep-x");
                        Check.Equal(0, (await client.UrlRewrites.AllAsync()).Count, "cascade applied");
                        await driver.CloseAsync();
                    }
                }),

                Case("InsertReturnsGeneratedIds", "Creating routes, rewrites, mappings, and blocked headers returns their generated ids", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await CreateOriginAsync(db, "o1");
                    EndpointRoute r1 = await db.Client.EndpointRoutes.CreateAsync(Route("ep-a", "/1"));
                    EndpointRoute r2 = await db.Client.EndpointRoutes.CreateAsync(Route("ep-a", "/2"));
                    UrlRewrite w1 = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/1", "/x", 0));
                    UrlRewrite w2 = await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/2", "/x", 0));
                    EndpointOriginMapping m = await db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-a", "o1", 0));
                    BlockedHeader h = await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-pf-test"));
                    Check.True(r1.Id > 0 && r2.Id == r1.Id + 1, "route ids " + r1.Id + "," + r2.Id);
                    Check.True(w1.Id > 0 && w2.Id == w1.Id + 1, "rewrite ids " + w1.Id + "," + w2.Id);
                    Check.True(m.Id > 0 && h.Id > 0, "mapping and header ids");
                    Check.Equal("/2", (await db.Client.EndpointRoutes.GetByIdAsync(r2.Id))!.UrlPattern, "route by returned id");
                    Check.Equal("/2", (await db.Client.UrlRewrites.GetByIdAsync(w2.Id))!.SourcePattern, "rewrite by returned id");
                }),

                Case("RouteWithoutEndpointRejected", "Inserting a route for an endpoint that does not exist fails", async db =>
                {
                    await Check.ThrowsAsync<DbException>(() => db.Client.EndpointRoutes.CreateAsync(Route("ep-none", "/x")), "route");
                    Check.Equal(0, (await db.Client.EndpointRoutes.AllAsync()).Count, "nothing stored");
                }),

                Case("RewriteWithoutEndpointRejected", "Inserting a rewrite for an endpoint that does not exist fails", async db =>
                {
                    await Check.ThrowsAsync<DbException>(() => db.Client.UrlRewrites.CreateAsync(Rewrite("ep-none", "GET", "/x", "/y", 0)), "rewrite");
                    Check.Equal(0, (await db.Client.UrlRewrites.AllAsync()).Count, "nothing stored");
                }),

                Case("MappingWithoutParentRejected", "Inserting a mapping whose endpoint or origin does not exist fails", async db =>
                {
                    await CreateEndpointAsync(db, "ep-a");
                    await CreateOriginAsync(db, "o1");
                    await Check.ThrowsAsync<DbException>(() => db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-a", "o-none", 0)), "missing origin");
                    await Check.ThrowsAsync<DbException>(() => db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-none", "o1", 0)), "missing endpoint");
                    await db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-a", "o1", 0));
                    Check.Equal(1, (await db.Client.EndpointOriginMappings.AllAsync()).Count, "valid mapping stored");
                }),

                Case("CredentialWithoutUserRejected", "Inserting a credential for a user that does not exist fails", async db =>
                {
                    await Check.ThrowsAsync<DbException>(() => db.Client.Credentials.CreateAsync(new Credential(Guid.NewGuid())), "credential");
                    Check.Equal(0, await db.Client.Credentials.CountAsync(), "nothing stored");
                }),

                Case("EndpointDeleteCascades", "Deleting an endpoint removes its routes, rewrites, and mappings, and nothing else", async db =>
                {
                    await SeedGraphAsync(db);
                    await db.Client.ApiEndpoints.DeleteByIdentifierAsync("ep-a");
                    Check.True((await db.Client.EndpointRoutes.AllAsync()).All(r => r.EndpointIdentifier == "ep-b"), "routes");
                    Check.True((await db.Client.UrlRewrites.AllAsync()).All(r => r.EndpointIdentifier == "ep-b"), "rewrites");
                    Check.True((await db.Client.EndpointOriginMappings.AllAsync()).All(m => m.EndpointIdentifier == "ep-b"), "mappings");
                    Check.Equal(1, (await db.Client.EndpointRoutes.AllAsync()).Count, "ep-b route kept");
                    Check.Equal(1, (await db.Client.UrlRewrites.AllAsync()).Count, "ep-b rewrite kept");
                    Check.Equal(2, (await db.Client.EndpointOriginMappings.AllAsync()).Count, "ep-b mappings kept");
                    Check.Equal(2, (await db.Client.OriginServers.AllAsync()).Count, "origins kept");
                    Check.Equal(2, await db.Client.Credentials.CountAsync(), "credentials kept");
                }),

                Case("EndpointDeleteByGuidCascades", "Deleting an endpoint by GUID cascades the same way", async db =>
                {
                    await SeedGraphAsync(db);
                    await db.Client.ApiEndpoints.DeleteByGuidAsync(DeterministicGuid.FromString("ep-b"));
                    Check.True((await db.Client.EndpointRoutes.AllAsync()).All(r => r.EndpointIdentifier == "ep-a"), "routes");
                    Check.True((await db.Client.UrlRewrites.AllAsync()).All(r => r.EndpointIdentifier == "ep-a"), "rewrites");
                    Check.True((await db.Client.EndpointOriginMappings.AllAsync()).All(m => m.EndpointIdentifier == "ep-a"), "mappings");
                }),

                Case("OriginDeleteCascades", "Deleting an origin removes its mappings only; endpoints, routes, and rewrites stay", async db =>
                {
                    await SeedGraphAsync(db);
                    await db.Client.OriginServers.DeleteByIdentifierAsync("o1");
                    List<EndpointOriginMapping> mappings = await db.Client.EndpointOriginMappings.AllAsync();
                    Check.True(mappings.Count == 2 && mappings.All(m => m.OriginIdentifier == "o2"), "o1 mappings removed");
                    Check.Equal(2, (await db.Client.ApiEndpoints.AllAsync()).Count, "endpoints kept");
                    Check.Equal(3, (await db.Client.EndpointRoutes.AllAsync()).Count, "routes kept");
                    Check.Equal(3, (await db.Client.UrlRewrites.AllAsync()).Count, "rewrites kept");
                }),

                Case("UserDeleteCascades", "Deleting a user removes that user's credentials only", async db =>
                {
                    await SeedGraphAsync(db);
                    UserMaster alice = (await db.Client.Users.GetByUsernameAsync("alice"))!;
                    UserMaster bob = (await db.Client.Users.GetByUsernameAsync("bob"))!;
                    await db.Client.Users.DeleteByGuidAsync(alice.GUID);
                    Check.Equal(0, await db.Client.Credentials.CountByUserGuidAsync(alice.GUID), "alice's credentials removed");
                    Check.Equal(1, await db.Client.Credentials.CountByUserGuidAsync(bob.GUID), "bob's credential kept");
                }),

                Case("ChildDeleteDoesNotTouchParent", "Deleting routes, rewrites, mappings, and credentials leaves their parents in place", async db =>
                {
                    await SeedGraphAsync(db);
                    foreach (EndpointRoute r in await db.Client.EndpointRoutes.AllAsync()) await db.Client.EndpointRoutes.DeleteByIdAsync(r.Id);
                    foreach (UrlRewrite w in await db.Client.UrlRewrites.AllAsync()) await db.Client.UrlRewrites.DeleteByIdAsync(w.Id);
                    foreach (EndpointOriginMapping m in await db.Client.EndpointOriginMappings.AllAsync()) await db.Client.EndpointOriginMappings.DeleteByIdAsync(m.Id);
                    foreach (Credential c in await db.Client.Credentials.AllAsync()) await db.Client.Credentials.DeleteByGuidAsync(c.GUID);
                    Check.Equal(2, (await db.Client.ApiEndpoints.AllAsync()).Count, "endpoints");
                    Check.Equal(2, (await db.Client.OriginServers.AllAsync()).Count, "origins");
                    Check.Equal(2, await db.Client.Users.CountAsync(), "users");
                }),

                Case("EndpointUpdateKeepsChildren", "Updating an endpoint does not cascade-delete its children", async db =>
                {
                    await SeedGraphAsync(db);
                    ApiEndpointConfig ep = (await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-a"))!;
                    ep.TimeoutMs = 1234;
                    await db.Client.ApiEndpoints.UpdateAsync(ep);
                    OriginServerConfig o = (await db.Client.OriginServers.GetByIdentifierAsync("o1"))!;
                    o.Port = 9999;
                    await db.Client.OriginServers.UpdateAsync(o);
                    Check.Equal(3, (await db.Client.EndpointRoutes.AllAsync()).Count, "routes");
                    Check.Equal(3, (await db.Client.UrlRewrites.AllAsync()).Count, "rewrites");
                    Check.Equal(4, (await db.Client.EndpointOriginMappings.AllAsync()).Count, "mappings");
                }),

                Case("DeleteCascadeThenReload", "After an endpoint is deleted, reload projects no trace of it or its rewrites", async db =>
                {
                    await SeedGraphAsync(db);
                    await WithReloadAsync(db, async (settings, svc) =>
                    {
                        Check.True(settings.Endpoints.Any(e => e.Identifier == "ep-a"), "present");
                        await db.Client.ApiEndpoints.DeleteByIdentifierAsync("ep-a");
                        Check.True(await svc.ReloadAsync(), "change detected");
                        Check.False(settings.Endpoints.Any(e => e.Identifier == "ep-a"), "removed");
                        Check.Equal(1, Endpoint(settings, "ep-b").RewriteUrls.Values.Sum(v => v.Count), "ep-b rewrites intact");
                    });
                }),

                #endregion

                #region Orphan-Cleanup

                Case("OrphanCleanupOnOpen", "Opening a database removes orphan routes, rewrites, mappings, and credentials, and reports the counts", SqliteOnly("foreign keys cannot be turned off on PostgreSQL, so the orphan rows the SQLite repair removes cannot exist"), async db =>
                {
                    await SeedGraphAsync(db);
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();

                    // Simulate a pre-fix database: delete parents on a connection without foreign keys.
                    await ExecRawAsync(db, "DELETE FROM api_endpoints WHERE identifier = 'ep-a'");
                    await ExecRawAsync(db, "DELETE FROM origin_servers WHERE identifier = 'o2'");
                    await ExecRawAsync(db, "DELETE FROM user_master WHERE username = 'alice'");
                    Check.Equal(2L, await ScalarAsync(db, "SELECT COUNT(*) FROM endpoint_routes WHERE endpoint_identifier = 'ep-a'"), "orphan routes exist");

                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        IReadOnlyDictionary<string, int> removed = driver.OrphanRowsRemoved;
                        Check.Equal(2, Get(removed, "endpoint_routes"), "routes removed");
                        Check.Equal(2, Get(removed, "url_rewrites"), "rewrites removed");
                        // ep-a's two mappings (o1, o2) plus ep-b's mapping to the deleted o2.
                        Check.Equal(3, Get(removed, "endpoint_origin_mappings"), "mappings removed");
                        Check.Equal(1, Get(removed, "credentials"), "credentials removed");

                        Check.Equal("ep-b", String.Join(",", (await client.EndpointRoutes.AllAsync()).Select(r => r.EndpointIdentifier)), "remaining routes");
                        Check.Equal("ep-b", String.Join(",", (await client.UrlRewrites.AllAsync()).Select(r => r.EndpointIdentifier)), "remaining rewrites");
                        List<EndpointOriginMapping> mappings = await client.EndpointOriginMappings.AllAsync();
                        Check.True(mappings.Count == 1 && mappings[0].EndpointIdentifier == "ep-b" && mappings[0].OriginIdentifier == "o1", "remaining mapping");
                        Check.Equal(1, await client.Credentials.CountAsync(), "remaining credential");
                    });

                    Check.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM pragma_foreign_key_check"), "no foreign key violations left");
                }),

                Case("OrphanCleanupIdempotent", "A second open removes nothing and reports nothing", SqliteOnly("foreign keys cannot be turned off on PostgreSQL, so the orphan rows the SQLite repair removes cannot exist"), async db =>
                {
                    await SeedGraphAsync(db);
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await ExecRawAsync(db, "DELETE FROM api_endpoints WHERE identifier = 'ep-b'");
                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        Check.True(driver.OrphanRowsRemoved.Count > 0, "first open removed rows");
                        await driver.InitializeSchemaAsync();
                        Dictionary<string, int> again = await ((SqliteDatabaseDriver)driver).RemoveOrphanRowsAsync();
                        Check.True(again.Values.All(v => v == 0), "explicit cleanup finds nothing");
                        Check.Equal(8, again.Count, "every table reported (routes, rewrites, mappings, origin labels, request history tags, credentials, TCP endpoint origins and CIDRs)");
                    });
                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        Check.Equal(0, driver.OrphanRowsRemoved.Count, "second open removed nothing");
                        await Task.CompletedTask;
                    });
                }),

                Case("OrphanCleanupCleanDatabase", "A consistent database loses no rows and reports nothing", async db =>
                {
                    await SeedGraphAsync(db);
                    Check.Equal(0, db.Driver.OrphanRowsRemoved.Count, "nothing on create");
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        Check.Equal(0, driver.OrphanRowsRemoved.Count, "nothing on reopen");
                        Check.Equal(3, (await client.EndpointRoutes.AllAsync()).Count, "routes");
                        Check.Equal(3, (await client.UrlRewrites.AllAsync()).Count, "rewrites");
                        Check.Equal(4, (await client.EndpointOriginMappings.AllAsync()).Count, "mappings");
                        Check.Equal(2, await client.Credentials.CountAsync(), "credentials");
                    });
                }),

                Case("OrphanCleanupAccumulates", "OrphanRowsRemoved accumulates across schema initializations of one driver", SqliteOnly("foreign keys cannot be turned off on PostgreSQL, so the orphan rows the SQLite repair removes cannot exist"), async db =>
                {
                    await SeedGraphAsync(db);
                    Check.Equal(0, db.Driver.OrphanRowsRemoved.Count, "start");
                    // Turn foreign keys off on the driver's own connection to create orphans while open.
                    await DriverExecAsync(db.Driver, "PRAGMA foreign_keys = OFF");
                    await DriverExecAsync(db.Driver, "DELETE FROM api_endpoints WHERE identifier = 'ep-b'");
                    await DriverExecAsync(db.Driver, "PRAGMA foreign_keys = ON");
                    await db.Driver.InitializeSchemaAsync();
                    Check.Equal(1, Get(db.Driver.OrphanRowsRemoved, "endpoint_routes"), "first pass");
                    await DriverExecAsync(db.Driver, "PRAGMA foreign_keys = OFF");
                    await DriverExecAsync(db.Driver, "DELETE FROM api_endpoints WHERE identifier = 'ep-a'");
                    await DriverExecAsync(db.Driver, "PRAGMA foreign_keys = ON");
                    await db.Driver.InitializeSchemaAsync();
                    Check.Equal(3, Get(db.Driver.OrphanRowsRemoved, "endpoint_routes"), "accumulated");
                    Check.Equal(0, (await db.Client.EndpointRoutes.AllAsync()).Count, "all routes gone");
                }),

                Case("OrphanCleanupThenMigrationTogether", "A pre-fix database with orphans and no sort_order column is repaired in one open", SqliteOnly("foreign keys cannot be turned off on PostgreSQL, so the orphan rows the SQLite repair removes cannot exist"), async db =>
                {
                    await SeedGraphAsync(db);
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await ExecRawAsync(db, "ALTER TABLE url_rewrites DROP COLUMN sort_order");
                    await ExecRawAsync(db, "DELETE FROM api_endpoints WHERE identifier = 'ep-a'");
                    await WithDriverAsync(db, async (driver, client) =>
                    {
                        Check.Equal(2, Get(driver.OrphanRowsRemoved, "url_rewrites"), "orphan rewrites removed");
                        List<UrlRewrite> left = await client.UrlRewrites.AllAsync();
                        Check.True(left.Count == 1 && left[0].EndpointIdentifier == "ep-b" && left[0].SortOrder == 0, "remaining rewrite migrated");
                    });
                }),

                #endregion

                #region Timestamp-Kinds

                Case("TimestampsReadAsUtc", "Every stored timestamp reads back as the same instant with DateTimeKind.Utc, whether it was written as UTC, local, or unspecified", async db =>
                {
                    await WriteTimestampRowsAsync(db.Driver);
                    List<KeyValuePair<string, DateTime>> read = await ReadTimestampRowsAsync(db.Driver);
                    Check.Equal(TimestampFieldCount, read.Count, "timestamp fields read");
                    for (int i = 0; i < read.Count; i++)
                    {
                        Check.Equal(DateTimeKind.Utc, read[i].Value.Kind, read[i].Key + " kind");
                        Check.Equal(TimestampBase.AddMinutes(i), read[i].Value, read[i].Key + " instant");
                    }

                    SchemaVersion? version = await db.Driver.SelectByIdAsync<SchemaVersion>(1);
                    Check.True(version != null, "schema version row");
                    Check.Equal(DateTimeKind.Utc, version!.AppliedUtc.Kind, "schema version kind");
                    Check.True(Math.Abs((DateTime.UtcNow - version.AppliedUtc).TotalMinutes) < 10, "schema version applied now in UTC, got " + version.AppliedUtc.ToString("o"));
                }),

                Case("TimestampsMatchSqlite", "The provider's driver returns the same timestamps, with the same kind, as the SQLite driver for the same rows", async db =>
                {
                    await WriteTimestampRowsAsync(db.Driver);
                    List<KeyValuePair<string, DateTime>> provider = await ReadTimestampRowsAsync(db.Driver);

                    string path = Path.Combine(Path.GetTempPath(), "switchboard_test_" + Guid.NewGuid().ToString("N") + ".db");
                    List<KeyValuePair<string, DateTime>> sqlite;
                    try
                    {
                        using (SqliteDatabaseDriver driver = new SqliteDatabaseDriver("Data Source=" + path + ";Pooling=False"))
                        {
                            await driver.OpenAsync();
                            await driver.InitializeSchemaAsync();
                            await WriteTimestampRowsAsync(driver);
                            sqlite = await ReadTimestampRowsAsync(driver);
                            await driver.CloseAsync();
                        }
                    }
                    finally
                    {
                        if (File.Exists(path)) File.Delete(path);
                    }

                    Check.Equal(sqlite.Count, provider.Count, "same fields");
                    for (int i = 0; i < sqlite.Count; i++)
                    {
                        Check.Equal(sqlite[i].Key, provider[i].Key, "field " + i);
                        Check.Equal(sqlite[i].Value.Kind, provider[i].Value.Kind, provider[i].Key + " kind matches SQLite");
                        Check.Equal(sqlite[i].Value, provider[i].Value, provider[i].Key + " instant matches SQLite");
                    }
                })

                #endregion
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v6 persistence fixes: rewrite SortOrder and SQLite foreign keys", cases: cases);
        }

        /// <summary>
        /// Integration suite: the same fixes observed through the management API and the proxy.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                MgmtCase("RewriteSortOrderViaApi", "SortOrder sent through the management API is stored and returned on create, get, list, and update", async h =>
                {
                    await CreateDbEndpointAsync(h, "pf-api", "/pfapi/{id}");
                    Resp c = await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-api", HttpMethod = "GET", SourcePattern = "/pfapi/{id}", TargetPattern = "/x/{id}", SortOrder = 17 });
                    Check.Equal(201, c.Status, "create: " + c.Body);
                    RewriteView created = JsonSerializer.Deserialize<RewriteView>(c.Body, _Json)!;
                    Check.Equal(17, created.SortOrder, "create response");
                    Check.Equal(17, (await GetRewriteAsync(h, created.Id)).SortOrder, "get");
                    Check.Equal(17, (await ListRewritesAsync(h)).Single(r => r.Id == created.Id).SortOrder, "list");

                    Resp u = await Mgmt(h, "PUT", "/rewrites/" + created.Id, new { EndpointIdentifier = "pf-api", HttpMethod = "GET", SourcePattern = "/pfapi/{id}", TargetPattern = "/x/{id}", SortOrder = -4 });
                    Check.Equal(200, u.Status, "update: " + u.Body);
                    Check.Equal(-4, (await GetRewriteAsync(h, created.Id)).SortOrder, "get after update");
                }),

                MgmtCase("RewriteOrderAppliedAtRequestTime", "The proxy applies the rewrite with the lowest SortOrder, and follows SortOrder changes made through the API", async h =>
                {
                    await CreateDbEndpointAsync(h, "pf-order", "/pford/items/{id}");
                    Resp a = await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-order", HttpMethod = "GET", SourcePattern = "/pford/items/{id}", TargetPattern = "/first/{id}", SortOrder = 5 });
                    Resp b = await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-order", HttpMethod = "GET", SourcePattern = "/pford/items/{key}", TargetPattern = "/second/{key}", SortOrder = 1 });
                    Check.True(a.Status == 201 && b.Status == 201, "rewrites created");
                    RewriteView rb = JsonSerializer.Deserialize<RewriteView>(b.Body, _Json)!;

                    await WaitForOriginPathAsync(h, "/pford/items/42", "/second/42");

                    Resp u = await Mgmt(h, "PUT", "/rewrites/" + rb.Id, new { EndpointIdentifier = "pf-order", HttpMethod = "GET", SourcePattern = "/pford/items/{key}", TargetPattern = "/second/{key}", SortOrder = 9 });
                    Check.Equal(200, u.Status, "update");
                    await WaitForOriginPathAsync(h, "/pford/items/42", "/first/42");
                }),

                MgmtCase("RewriteTieUsesCreationOrder", "With equal SortOrder the proxy applies the rewrite created first", async h =>
                {
                    await CreateDbEndpointAsync(h, "pf-tie", "/pftie/{id}");
                    Check.Equal(201, (await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-tie", HttpMethod = "GET", SourcePattern = "/pftie/{id}", TargetPattern = "/older/{id}", SortOrder = 0 })).Status, "first");
                    Check.Equal(201, (await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-tie", HttpMethod = "GET", SourcePattern = "/pftie/{key}", TargetPattern = "/newer/{key}", SortOrder = 0 })).Status, "second");
                    await WaitForOriginPathAsync(h, "/pftie/3", "/older/3");
                }),

                MgmtCase("EndpointDeleteCascadesViaApi", "DELETE /endpoints removes the endpoint's routes, mappings, and rewrites", async h =>
                {
                    await CreateDbEndpointAsync(h, "pf-del", "/pfdel/ping");
                    Check.Equal(201, (await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-del", HttpMethod = "GET", SourcePattern = "/pfdel/ping", TargetPattern = "/pong" })).Status, "rewrite");
                    await CreateDbEndpointAsync(h, "pf-keep", "/pfkeep/ping");
                    Check.Equal(201, (await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-keep", HttpMethod = "GET", SourcePattern = "/pfkeep/ping", TargetPattern = "/pong" })).Status, "rewrite keep");

                    Check.Equal(204, (await Mgmt(h, "DELETE", "/endpoints/" + DeterministicGuid.FromString("pf-del"), null)).Status, "delete");
                    Check.Equal(0, await CountForAsync(h, "/routes", "pf-del"), "routes");
                    Check.Equal(0, await CountForAsync(h, "/mappings", "pf-del"), "mappings");
                    Check.Equal(0, await CountForAsync(h, "/rewrites", "pf-del"), "rewrites");
                    Check.Equal(1, await CountForAsync(h, "/routes", "pf-keep"), "other routes kept");
                    Check.Equal(1, await CountForAsync(h, "/mappings", "pf-keep"), "other mappings kept");
                    Check.Equal(1, await CountForAsync(h, "/rewrites", "pf-keep"), "other rewrites kept");
                }),

                MgmtCase("OriginDeleteCascadesViaApi", "DELETE /origins removes that origin's mappings but not the endpoint or its routes", async h =>
                {
                    OriginServerConfig o = new OriginServerConfig { Identifier = "pf-origin", Name = "pf-origin", Hostname = "localhost", Port = 9101 };
                    Check.Equal(201, (await Mgmt(h, "POST", "/origins", o)).Status, "origin");
                    await CreateDbEndpointAsync(h, "pf-oep", "/pfoep/ping");
                    Check.Equal(201, (await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = "pf-oep", EndpointGUID = DeterministicGuid.FromString("pf-oep").ToString(), OriginIdentifier = "pf-origin", OriginGUID = DeterministicGuid.FromString("pf-origin").ToString(), SortOrder = 1 })).Status, "mapping");
                    Check.Equal(2, await CountForAsync(h, "/mappings", "pf-oep"), "two mappings");

                    Check.Equal(204, (await Mgmt(h, "DELETE", "/origins/" + o.GUID, null)).Status, "delete origin");
                    List<MappingView> mappings = JsonSerializer.Deserialize<EnumerationResult<MappingView>>((await Mgmt(h, "GET", "/mappings?maxResults=1000&ordering=CreatedAscending", null)).Body, _Json)!.Objects;
                    Check.False(mappings.Any(m => m.OriginIdentifier == "pf-origin"), "origin mappings removed");
                    Check.Equal(1, await CountForAsync(h, "/mappings", "pf-oep"), "other mapping kept");
                    Check.Equal(1, await CountForAsync(h, "/routes", "pf-oep"), "route kept");
                    Check.Equal(200, (await Mgmt(h, "GET", "/endpoints/" + DeterministicGuid.FromString("pf-oep"), null)).Status, "endpoint kept");
                }),

                MgmtCase("UserDeleteCascadesViaApi", "DELETE /users removes the user's credentials, which then no longer authenticate", async h =>
                {
                    Resp u = await Mgmt(h, "POST", "/users", new { Username = "pf-user", IsAdmin = true, Active = true });
                    Check.Equal(201, u.Status, "user: " + u.Body);
                    GuidView user = JsonSerializer.Deserialize<GuidView>(u.Body, _Json)!;
                    Resp c = await Mgmt(h, "POST", "/credentials", new { UserGUID = user.GUID, Name = "pf-cred" });
                    Check.Equal(201, c.Status, "credential: " + c.Body);
                    CredentialView cred = JsonSerializer.Deserialize<CredentialView>(c.Body, _Json)!;
                    Check.Equal(200, (await Send(h, "GET", Base + "/endpoints", null, "Authorization", "Bearer " + cred.BearerToken)).Status, "credential works");

                    Check.Equal(204, (await Mgmt(h, "DELETE", "/users/" + user.GUID, null)).Status, "delete user");
                    List<CredentialView> creds = JsonSerializer.Deserialize<EnumerationResult<CredentialView>>((await Mgmt(h, "GET", "/credentials?maxResults=1000&ordering=CreatedAscending", null)).Body, _Json)!.Objects;
                    Check.False(creds.Any(x => x.GUID == cred.GUID), "credential removed");
                    Check.Equal(404, (await Mgmt(h, "GET", "/credentials/" + cred.GUID, null)).Status, "credential 404");
                    Check.Equal(401, (await Send(h, "GET", Base + "/endpoints", null, "Authorization", "Bearer " + cred.BearerToken)).Status, "credential no longer authenticates");
                }),

                MgmtCase("ChildWithoutParentNotStoredViaApi", "Creating a route, rewrite, or mapping for a missing endpoint or origin is rejected and stores nothing", async h =>
                {
                    Resp r = await Mgmt(h, "POST", "/routes", new { EndpointIdentifier = "pf-ghost", EndpointGUID = DeterministicGuid.FromString("pf-ghost").ToString(), HttpMethod = "GET", UrlPattern = "/ghost" });
                    Resp w = await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "pf-ghost", HttpMethod = "GET", SourcePattern = "/ghost", TargetPattern = "/x" });
                    Resp m = await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = "pf-ghost", EndpointGUID = DeterministicGuid.FromString("pf-ghost").ToString(), OriginIdentifier = "Server 1", OriginGUID = DeterministicGuid.FromString("Server 1").ToString() });
                    Resp m2 = await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = "test-endpoint", EndpointGUID = DeterministicGuid.FromString("test-endpoint").ToString(), OriginIdentifier = "pf-no-origin", OriginGUID = DeterministicGuid.FromString("pf-no-origin").ToString() });
                    foreach (Resp x in new[] { r, w, m }) Check.True(x.Status == 400 && x.Body.Contains("pf-ghost") && x.Body.Contains("does not exist"), "400 naming the missing endpoint: " + x.Status + " " + x.Body);
                    Check.True(m2.Status == 400 && m2.Body.Contains("pf-no-origin") && m2.Body.Contains("does not exist"), "400 naming the missing origin: " + m2.Status + " " + m2.Body);
                    Check.Equal(0, await CountForAsync(h, "/routes", "pf-ghost"), "no route");
                    Check.Equal(0, await CountForAsync(h, "/rewrites", "pf-ghost"), "no rewrite");
                    Check.Equal(0, await CountForAsync(h, "/mappings", "pf-ghost"), "no mapping");
                    List<MappingView> all = JsonSerializer.Deserialize<EnumerationResult<MappingView>>((await Mgmt(h, "GET", "/mappings?maxResults=1000&ordering=CreatedAscending", null)).Body, _Json)!.Objects;
                    Check.False(all.Any(x => x.OriginIdentifier == "pf-no-origin"), "no mapping to missing origin");
                }),

                MgmtCase("ChildCreatedWithoutGuidsViaApi", "Creating a route or mapping with only identifiers (no GUIDs) succeeds and derives the GUIDs", async h =>
                {
                    Resp o = await Mgmt(h, "POST", "/origins", new { Identifier = "pf-guidless-origin", Hostname = "localhost", Port = 1 });
                    Check.True(o.Status == 200 || o.Status == 201, "origin created: " + o.Status + " " + o.Body);
                    // A database endpoint: children of the settings-file endpoint cannot be created through the API (L3.7).
                    Resp e = await Mgmt(h, "POST", "/endpoints", new ApiEndpointConfig { Identifier = "pf-guidless-ep", Name = "pf-guidless-ep", LoadBalancingMode = "RoundRobin" });
                    Check.Equal(201, e.Status, "endpoint created: " + e.Body);
                    Resp r = await Mgmt(h, "POST", "/routes", new { EndpointIdentifier = "pf-guidless-ep", HttpMethod = "GET", UrlPattern = "/pf-guidless" });
                    Check.True(r.Status == 200 || r.Status == 201, "route created: " + r.Status + " " + r.Body);
                    Check.True(r.Body.Contains(DeterministicGuid.FromString("pf-guidless-ep").ToString(), StringComparison.OrdinalIgnoreCase), "route GUID derived: " + r.Body);
                    Resp m = await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = "pf-guidless-ep", OriginIdentifier = "pf-guidless-origin" });
                    Check.True(m.Status == 200 || m.Status == 201, "mapping created: " + m.Status + " " + m.Body);
                    Check.True(m.Body.Contains(DeterministicGuid.FromString("pf-guidless-origin").ToString(), StringComparison.OrdinalIgnoreCase), "origin GUID derived: " + m.Body);
                }),

                MgmtCase("CredentialWithoutUserRejectedViaApi", "Creating a credential for a user that does not exist returns 400 naming the user", async h =>
                {
                    string ghost = Guid.NewGuid().ToString();
                    Resp c = await Mgmt(h, "POST", "/credentials", new { UserGUID = ghost, Name = "ghost", Active = true });
                    Check.True(c.Status == 400 && c.Body.Contains(ghost) && c.Body.Contains("does not exist"), "400 naming the missing user: " + c.Status + " " + c.Body);
                })
            };

            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v6 integration: rewrite SortOrder and cascading deletes", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static EndpointRoute Route(string endpoint, string path)
        {
            return new EndpointRoute(endpoint, "GET", path, false) { EndpointGUID = DeterministicGuid.FromString(endpoint) };
        }

        private static EndpointOriginMapping Mapping(string endpoint, string origin, int sortOrder)
        {
            return new EndpointOriginMapping(endpoint, origin, sortOrder)
            {
                EndpointGUID = DeterministicGuid.FromString(endpoint),
                OriginGUID = DeterministicGuid.FromString(origin)
            };
        }

        private static UrlRewrite Rewrite(string endpoint, string method, string source, string target, int sortOrder)
        {
            return new UrlRewrite(endpoint, method, source, target) { SortOrder = sortOrder };
        }

        private static ApiEndpoint Endpoint(SwitchboardSettings settings, string id)
        {
            ApiEndpoint? ep = settings.Endpoints.FirstOrDefault(e => e.Identifier == id);
            Check.True(ep != null, "endpoint " + id + " projected");
            return ep!;
        }

        private static int Get(IReadOnlyDictionary<string, int> map, string key)
        {
            return map.TryGetValue(key, out int v) ? v : 0;
        }

        private static async Task CreateEndpointAsync(TempDatabase db, string id)
        {
            await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig(id)).ConfigureAwait(false);
        }

        private static async Task CreateOriginAsync(TempDatabase db, string id)
        {
            await db.Client.OriginServers.CreateAsync(new OriginServerConfig(id) { Hostname = "localhost", Port = 9001 }).ConfigureAwait(false);
        }

        /// <summary>
        /// ep-a: 2 routes, 2 rewrites, mappings to o1 and o2. ep-b: 1 route, 1 rewrite, mappings to o1
        /// and o2. Users alice (1 credential) and bob (1 credential).
        /// </summary>
        private static async Task SeedGraphAsync(TempDatabase db)
        {
            await CreateOriginAsync(db, "o1").ConfigureAwait(false);
            await CreateOriginAsync(db, "o2").ConfigureAwait(false);
            await CreateEndpointAsync(db, "ep-a").ConfigureAwait(false);
            await CreateEndpointAsync(db, "ep-b").ConfigureAwait(false);
            await db.Client.EndpointRoutes.CreateAsync(Route("ep-a", "/a1")).ConfigureAwait(false);
            await db.Client.EndpointRoutes.CreateAsync(Route("ep-a", "/a2")).ConfigureAwait(false);
            await db.Client.EndpointRoutes.CreateAsync(Route("ep-b", "/b1")).ConfigureAwait(false);
            await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a1", "/x1", 0)).ConfigureAwait(false);
            await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-a", "GET", "/a2", "/x2", 1)).ConfigureAwait(false);
            await db.Client.UrlRewrites.CreateAsync(Rewrite("ep-b", "GET", "/b1", "/y1", 0)).ConfigureAwait(false);
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-a", "o1", 0)).ConfigureAwait(false);
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-a", "o2", 1)).ConfigureAwait(false);
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-b", "o1", 0)).ConfigureAwait(false);
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("ep-b", "o2", 1)).ConfigureAwait(false);
            UserMaster alice = await db.Client.Users.CreateAsync(new UserMaster("alice")).ConfigureAwait(false);
            UserMaster bob = await db.Client.Users.CreateAsync(new UserMaster("bob")).ConfigureAwait(false);
            await db.Client.Credentials.CreateAsync(new Credential(alice.GUID)).ConfigureAwait(false);
            await db.Client.Credentials.CreateAsync(new Credential(bob.GUID)).ConfigureAwait(false);
        }

        private static async Task WithReloadAsync(TempDatabase db, Func<SwitchboardSettings, ConfigurationReloadService, Task> body)
        {
            SwitchboardSettings settings = new SwitchboardSettings();
            using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _Logging))
            {
                Check.True(await svc.ReloadAsync().ConfigureAwait(false), "initial reload");
                await body(settings, svc).ConfigureAwait(false);
            }
        }

        private static async Task WithDriverAsync(TempDatabase db, Func<IDatabaseDriver, Switchboard.Core.Client.SwitchboardClient, Task> body)
        {
            IDatabaseDriver driver = await db.OpenDriverAsync().ConfigureAwait(false);
            Switchboard.Core.Client.SwitchboardClient client = new Switchboard.Core.Client.SwitchboardClient(driver);
            try
            {
                await body(driver, client).ConfigureAwait(false);
            }
            finally
            {
                await driver.CloseAsync().ConfigureAwait(false);
                driver.Dispose();
                TestDatabaseLease.ClearPools();
            }
        }

        private static SqliteConnection OpenRaw(string dbPath)
        {
            // A separate, unpooled connection with foreign keys explicitly off, as the driver's connection
            // could be before the fix, so parents can be deleted to leave orphans behind.
            SqliteConnection conn = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False;Foreign Keys=False");
            conn.Open();
            return conn;
        }

        private static async Task ExecRawAsync(TempDatabase db, string sql)
        {
            if (db.IsPostgres)
            {
                await db.ExecuteRawAsync(sql).ConfigureAwait(false);
                return;
            }

            using (SqliteConnection conn = OpenRaw(db.DbPath))
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        private static async Task<long> ScalarAsync(TempDatabase db, string sql)
        {
            if (db.IsPostgres) return await db.ScalarRawAsync(sql).ConfigureAwait(false);

            using (SqliteConnection conn = OpenRaw(db.DbPath))
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                return Convert.ToInt64(await cmd.ExecuteScalarAsync().ConfigureAwait(false));
            }
        }

        private static async Task<bool> HasColumnAsync(TempDatabase db, string table, string column)
        {
            return await db.CountColumnsAsync(table, column).ConfigureAwait(false) > 0;
        }

        private static SqliteConnection DriverConnection(IDatabaseDriver driver)
        {
            // The driver keeps its single connection private; read it to inspect per-connection pragmas.
            System.Reflection.FieldInfo? field = typeof(SqliteDatabaseDriver).GetField("_Connection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Check.True(field != null, "driver connection field");
            SqliteConnection? conn = field!.GetValue(driver) as SqliteConnection;
            Check.True(conn != null, "driver connection open");
            return conn!;
        }

        private static async Task<long> DriverPragmaAsync(IDatabaseDriver driver, string pragma)
        {
            using (SqliteCommand cmd = DriverConnection(driver).CreateCommand())
            {
                cmd.CommandText = "PRAGMA " + pragma;
                return Convert.ToInt64(await cmd.ExecuteScalarAsync().ConfigureAwait(false));
            }
        }

        private static async Task DriverExecAsync(IDatabaseDriver driver, string sql)
        {
            using (SqliteCommand cmd = DriverConnection(driver).CreateCommand())
            {
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return Case(caseId, displayName, null, body);
        }

        private static DateTime TimestampValue(int index)
        {
            // Field i holds TimestampBase plus i minutes, written as UTC, local, or unspecified in turn. An
            // unspecified value is taken to be UTC, so every field reads back as TimestampBase plus i minutes.
            DateTime utc = TimestampBase.AddMinutes(index);
            if (index % 3 == 1) return utc.ToLocalTime();
            if (index % 3 == 2) return DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
            return utc;
        }

        private static async Task WriteTimestampRowsAsync(IDatabaseDriver driver)
        {
            UserMaster user = new UserMaster("ts-user")
            {
                GUID = TimestampUserGuid,
                CreatedUtc = TimestampValue(0),
                ModifiedUtc = TimestampValue(1),
                LastLoginUtc = TimestampValue(2),
                PasswordChangedUtc = TimestampValue(3)
            };
            await driver.InsertAsync(user).ConfigureAwait(false);

            Credential credential = new Credential(TimestampUserGuid, "ts-token")
            {
                GUID = TimestampCredentialGuid,
                CreatedUtc = TimestampValue(4),
                ExpiresUtc = TimestampValue(5),
                LastUsedUtc = TimestampValue(6)
            };
            await driver.InsertAsync(credential).ConfigureAwait(false);

            OriginServerConfig origin = new OriginServerConfig("ts-origin")
            {
                Hostname = "localhost",
                Port = 8000,
                CreatedUtc = TimestampValue(7),
                ModifiedUtc = TimestampValue(8),
                Draining = true,
                DrainStartedUtc = TimestampValue(9)
            };
            await driver.InsertAsync(origin).ConfigureAwait(false);

            ApiEndpointConfig endpoint = new ApiEndpointConfig("ts-endpoint")
            {
                CreatedUtc = TimestampValue(10),
                ModifiedUtc = TimestampValue(11)
            };
            await driver.InsertAsync(endpoint).ConfigureAwait(false);

            TcpEndpointConfig tcp = new TcpEndpointConfig
            {
                Identifier = "ts-tcp",
                Listener = "tcp",
                CreatedUtc = TimestampValue(12),
                ModifiedUtc = TimestampValue(13)
            };
            await driver.InsertAsync(tcp).ConfigureAwait(false);

            RequestHistory history = new RequestHistory
            {
                RequestId = TimestampRequestId,
                TimestampUtc = TimestampValue(14),
                HttpMethod = "GET",
                RequestPath = "/ts"
            };
            await driver.InsertAsync(history).ConfigureAwait(false);

            AcmeRecord acme = new AcmeRecord("ts-acme", "value")
            {
                UpdatedUtc = TimestampValue(15)
            };
            await driver.InsertAsync(acme).ConfigureAwait(false);
        }

        private static async Task<List<KeyValuePair<string, DateTime>>> ReadTimestampRowsAsync(IDatabaseDriver driver)
        {
            UserMaster? user = await driver.SelectByIdAsync<UserMaster>(TimestampUserGuid.ToString()).ConfigureAwait(false);
            Credential? credential = await driver.SelectByIdAsync<Credential>(TimestampCredentialGuid.ToString()).ConfigureAwait(false);
            OriginServerConfig? origin = await driver.SelectByIdAsync<OriginServerConfig>("ts-origin").ConfigureAwait(false);
            ApiEndpointConfig? endpoint = await driver.SelectByIdAsync<ApiEndpointConfig>("ts-endpoint").ConfigureAwait(false);
            TcpEndpointConfig? tcp = await driver.SelectByIdAsync<TcpEndpointConfig>("ts-tcp").ConfigureAwait(false);
            RequestHistory? history = await driver.SelectByIdAsync<RequestHistory>(TimestampRequestId.ToString()).ConfigureAwait(false);
            AcmeRecord? acme = await driver.SelectByIdAsync<AcmeRecord>("ts-acme").ConfigureAwait(false);
            Check.True(user != null && credential != null && origin != null && endpoint != null && tcp != null && history != null && acme != null, "timestamp rows read back");

            List<KeyValuePair<string, DateTime>> read = new List<KeyValuePair<string, DateTime>>();
            AddTimestamp(read, "user.CreatedUtc", user!.CreatedUtc);
            AddTimestamp(read, "user.ModifiedUtc", user.ModifiedUtc);
            AddTimestamp(read, "user.LastLoginUtc", user.LastLoginUtc);
            AddTimestamp(read, "user.PasswordChangedUtc", user.PasswordChangedUtc);
            AddTimestamp(read, "credential.CreatedUtc", credential!.CreatedUtc);
            AddTimestamp(read, "credential.ExpiresUtc", credential.ExpiresUtc);
            AddTimestamp(read, "credential.LastUsedUtc", credential.LastUsedUtc);
            AddTimestamp(read, "origin.CreatedUtc", origin!.CreatedUtc);
            AddTimestamp(read, "origin.ModifiedUtc", origin.ModifiedUtc);
            AddTimestamp(read, "origin.DrainStartedUtc", origin.DrainStartedUtc);
            AddTimestamp(read, "endpoint.CreatedUtc", endpoint!.CreatedUtc);
            AddTimestamp(read, "endpoint.ModifiedUtc", endpoint.ModifiedUtc);
            AddTimestamp(read, "tcp.CreatedUtc", tcp!.CreatedUtc);
            AddTimestamp(read, "tcp.ModifiedUtc", tcp.ModifiedUtc);
            AddTimestamp(read, "history.TimestampUtc", history!.TimestampUtc);
            AddTimestamp(read, "acme.UpdatedUtc", acme!.UpdatedUtc);
            return read;
        }

        private static void AddTimestamp(List<KeyValuePair<string, DateTime>> read, string field, DateTime? value)
        {
            Check.True(value != null, field + " stored");
            read.Add(new KeyValuePair<string, DateTime>(field, value!.Value));
        }

        private static string? SqliteOnly(string why)
        {
            return TestDatabaseProvider.SqliteOnly(why);
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, string? skipReason, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
                skipReason: skipReason,
                executeAsync: async ct =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await body(db).ConfigureAwait(false);
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                        TestDatabaseLease.ClearPools();
                    }
                });
        }

        private static TestCaseDescriptor MgmtCase(string caseId, string displayName, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: IntSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, enableManagement: true);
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

        private static async Task CreateDbEndpointAsync(ProxyHarness h, string id, string path)
        {
            ApiEndpointConfig e = new ApiEndpointConfig { Identifier = id, Name = id, LoadBalancingMode = "RoundRobin" };
            Resp c = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
            Check.Equal(201, c.Status, "create endpoint: " + c.Body);
            Resp r = await Mgmt(h, "POST", "/routes", new { EndpointIdentifier = id, EndpointGUID = DeterministicGuid.FromString(id).ToString(), HttpMethod = "GET", UrlPattern = path }).ConfigureAwait(false);
            Check.Equal(201, r.Status, "create route: " + r.Body);
            Resp m = await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = id, EndpointGUID = DeterministicGuid.FromString(id).ToString(), OriginIdentifier = "Server 1", OriginGUID = DeterministicGuid.FromString("Server 1").ToString() }).ConfigureAwait(false);
            Check.Equal(201, m.Status, "create mapping: " + m.Body);
        }

        private static async Task WaitForOriginPathAsync(ProxyHarness h, string requestPath, string expectedOriginPath)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            string? last = null;
            while (true)
            {
                Resp r = await Send(h, "GET", requestPath, null).ConfigureAwait(false);
                last = r.Status + " " + h.Origins[0].LastRequestUrl;
                if (r.Status == 200 && h.Origins[0].LastRequestUrl == expectedOriginPath) return;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for origin path " + expectedOriginPath + " (last: " + last + ")");
                await Task.Delay(250).ConfigureAwait(false);
            }
        }

        private static async Task<RewriteView> GetRewriteAsync(ProxyHarness h, int id)
        {
            Resp r = await Mgmt(h, "GET", "/rewrites/" + id, null).ConfigureAwait(false);
            Check.Equal(200, r.Status, "get rewrite");
            return JsonSerializer.Deserialize<RewriteView>(r.Body, _Json)!;
        }

        private static async Task<List<RewriteView>> ListRewritesAsync(ProxyHarness h)
        {
            Resp r = await Mgmt(h, "GET", "/rewrites?maxResults=1000&ordering=CreatedAscending", null).ConfigureAwait(false);
            Check.Equal(200, r.Status, "list rewrites");
            return JsonSerializer.Deserialize<EnumerationResult<RewriteView>>(r.Body, _Json)!.Objects;
        }

        private static async Task<int> CountForAsync(ProxyHarness h, string resource, string endpointIdentifier)
        {
            Resp r = await Mgmt(h, "GET", resource + "?maxResults=1000", null).ConfigureAwait(false);
            Check.Equal(200, r.Status, "list " + resource);
            List<ChildView> rows = JsonSerializer.Deserialize<EnumerationResult<ChildView>>(r.Body, _Json)!.Objects;
            return rows.Count(x => x.EndpointIdentifier == endpointIdentifier);
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            string? payload = body == null ? null : JsonSerializer.Serialize(body, body.GetType());
            return Send(h, method, Base + path, payload, "Authorization", "Bearer " + AdminToken);
        }

        private static async Task<Resp> Send(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new Resp
                    {
                        Status = (int)resp.StatusCode,
                        Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                    };
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        private sealed class RewriteView
        {
            public int Id { get; set; }

            public string EndpointIdentifier { get; set; } = "";

            public int SortOrder { get; set; }
        }

        private sealed class ChildView
        {
            public string EndpointIdentifier { get; set; } = "";
        }

        private sealed class MappingView
        {
            public string EndpointIdentifier { get; set; } = "";

            public string OriginIdentifier { get; set; } = "";
        }

        private sealed class GuidView
        {
            public string GUID { get; set; } = "";
        }

        private sealed class CredentialView
        {
            public string GUID { get; set; } = "";

            public string? BearerToken { get; set; }
        }

        #endregion
    }
}
