namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;

    using Microsoft.Data.Sqlite;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Enumeration standard: every collection is paged in SQL (maxResults clamped to 1-1000, skip, keyset
    /// continuation tokens), ordered by creation time or name with primary-key tie-breaks, filtered, and counted;
    /// the management API exposes each collection through GET (query string) and POST .../enumerate (JSON body)
    /// with the same results, rejects malformed parameters with 400, and caps time series and embedded lists.
    /// </summary>
    public static class V6EnumerationSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V6Unit_Enumeration";
        private const string IntSuiteId = "V6Int_Enumeration";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";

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
        /// Network-free enumeration suite over temporary SQLite databases.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                #region Query-and-Result

                Plain("MaxResultsClamped", "MaxResults defaults to 100 and is clamped to 1-1000; Skip is clamped to 0", () =>
                {
                    EnumerationQuery q = new EnumerationQuery();
                    Check.Equal(100, q.MaxResults, "default");
                    Check.Equal(EnumerationOrderEnum.CreatedDescending, q.Ordering, "default ordering");
                    q.MaxResults = 0;
                    Check.Equal(1, q.MaxResults, "below minimum");
                    q.MaxResults = -50;
                    Check.Equal(1, q.MaxResults, "negative");
                    q.MaxResults = 5000;
                    Check.Equal(1000, q.MaxResults, "above maximum");
                    q.Skip = -3;
                    Check.Equal(0, q.Skip, "negative skip");
                }),

                Plain("ResultJsonOrder", "EnumerationResult serializes its members in the standard order with string orderings", () =>
                {
                    EnumerationResult<string> r = EnumerationResult<string>.Build(new EnumerationQuery(), 0, new List<string>(), null);
                    string json = JsonSerializer.Serialize(r);
                    string[] names = new[] { "Success", "MaxResults", "Skip", "ContinuationToken", "EndOfResults", "TotalRecords", "RecordsRemaining", "TotalMs", "Objects" };
                    int last = -1;
                    foreach (string name in names)
                    {
                        int at = json.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
                        Check.True(at > last, name + " in order: " + json);
                        last = at;
                    }
                    Check.Contains(json, "\"ContinuationToken\":null", "null token written");
                    Check.Contains(JsonSerializer.Serialize(new EnumerationQuery { Ordering = EnumerationOrderEnum.NameAscending }), "\"NameAscending\"", "ordering as string");
                }),

                Plain("TokenCodec", "Continuation tokens round-trip and malformed tokens are rejected naming continuationToken", () =>
                {
                    string token = ContinuationTokenCodec.Encode("origin-1");
                    Check.Equal("origin-1", ContinuationTokenCodec.Decode(token), "round trip");
                    Check.False(token.Contains("origin-1"), "opaque");
                    EnumerationQueryException? ex = null;
                    try { ContinuationTokenCodec.Decode("not a token!"); } catch (EnumerationQueryException e) { ex = e; }
                    Check.True(ex != null && ex.Parameter == "continuationToken", "malformed token rejected");
                }),

                #endregion

                #region Parser

                Plain("ParserDefaultsAndNames", "The shared parser reads every documented name, case-insensitive orderings, and typed filters", () =>
                {
                    NameValueCollection nv = new NameValueCollection
                    {
                        ["maxResults"] = "25", ["skip"] = "5", ["continuationToken"] = "abc", ["ordering"] = "namedescending",
                        ["createdAfterUtc"] = "2026-01-02T03:04:05Z", ["createdBeforeUtc"] = "2026-02-01T00:00:00%2B00:00", ["search"] = "x%20y",
                        ["endpoint"] = "ep", ["origin"] = "o", ["endpointGuid"] = Guid.Empty.ToString(), ["method"] = "get",
                        ["status"] = "4xx,!404", ["success"] = "false"
                    };
                    Check.True(EnumerationQueryParser.TryParse(nv, out RequestHistoryEnumerationQuery q, out string? err), "parsed: " + err);
                    Check.Equal(25, q.MaxResults, "maxResults");
                    Check.Equal(5, q.Skip, "skip");
                    Check.Equal("abc", q.ContinuationToken, "token");
                    Check.Equal(EnumerationOrderEnum.NameDescending, q.Ordering, "ordering");
                    Check.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), q.CreatedAfterUtc!.Value, "after");
                    Check.Equal(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), q.CreatedBeforeUtc!.Value, "before (percent-encoded)");
                    Check.Equal("x y", q.Search, "search decoded");
                    Check.Equal("ep", q.EndpointIdentifier, "endpoint");
                    Check.Equal("o", q.OriginIdentifier, "origin");
                    Check.Equal(Guid.Empty, q.EndpointGUID!.Value, "endpointGuid");
                    Check.Equal("get", q.HttpMethod, "method");
                    Check.Equal("4xx,!404", q.StatusFilter, "status");
                    Check.Equal(false, q.Success!.Value, "success");

                    Check.True(EnumerationQueryParser.TryParse(new NameValueCollection { ["maxResults"] = "99999" }, out EnumerationQuery big, out _), "large maxResults parses");
                    Check.Equal(1000, big.MaxResults, "and clamps");
                    Check.True(EnumerationQueryParser.TryParse((NameValueCollection?)null, out EnumerationQuery empty, out _), "null collection");
                    Check.Equal(100, empty.MaxResults, "defaults");

                    Check.True(EnumerationQueryParser.TryParse(new NameValueCollection { ["user"] = Guid.Empty.ToString(), ["active"] = "TRUE" }, out CredentialEnumerationQuery cq, out _), "credential filters");
                    Check.True(cq.UserGUID == Guid.Empty && cq.Active == true, "credential values");
                }),

                Plain("ParserRejectsMalformed", "Malformed values fail with a message naming the parameter", () =>
                {
                    (string Name, string Value)[] bad = new[]
                    {
                        ("maxResults", "ten"), ("skip", "1.5"), ("ordering", "Newest"), ("ordering", "1"),
                        ("createdAfterUtc", "yesterday"), ("createdBeforeUtc", "2026-13-45"),
                        ("success", "maybe"), ("endpointGuid", "not-a-guid"), ("status", "abc"), ("status", "6xx")
                    };
                    foreach ((string name, string value) in bad)
                    {
                        NameValueCollection nv = new NameValueCollection { [name] = value };
                        bool ok = EnumerationQueryParser.TryParse(nv, out RequestHistoryEnumerationQuery _, out string? err);
                        Check.False(ok, name + "=" + value + " rejected");
                        Check.Contains(err ?? "", "'" + name + "'", "message names " + name);
                    }
                    Check.True(EnumerationQueryParser.TryParse(new NameValueCollection { ["take"] = "10", ["count"] = "10" }, out EnumerationQuery unknown, out _), "unrecognized parameters are ignored");
                    Check.Equal(EnumerationQuery.DefaultMaxResults, unknown.MaxResults, "unrecognized parameters do not change paging");
                    Check.False(EnumerationQueryParser.TryParse(new NameValueCollection { ["active"] = "yes" }, out UserEnumerationQuery _, out _), "user active=yes");
                    Check.False(EnumerationQueryParser.TryParse(new NameValueCollection { ["user"] = "bob" }, out CredentialEnumerationQuery _, out _), "credential user=bob");
                    Check.True(EnumerationQueryParser.TryParse(new NameValueCollection { ["type"] = "tcp" }, out OriginEnumerationQuery tcpQuery, out _), "origin type=tcp");
                    Check.Equal(OriginTypeEnum.Tcp, tcpQuery.Type, "origin type is case-insensitive");
                    Check.True(EnumerationQueryParser.TryParse(new NameValueCollection(), out OriginEnumerationQuery anyType, out _), "no origin type");
                    Check.True(anyType.Type == null, "no origin type means every type");
                    foreach (string badType in new[] { "Udp", "1", "-0" })
                    {
                        Check.False(EnumerationQueryParser.TryParse(new NameValueCollection { ["type"] = badType }, out OriginEnumerationQuery _, out string? typeError), "origin type=" + badType);
                        Check.Contains(typeError ?? "", "'type'", "message names type for " + badType);
                    }
                }),

                Plain("StatusFilterGrammar", "The status filter grammar matches dashboard/src/utils/statusFilter.js", () =>
                {
                    Check.True(StatusCodeFilter.TryParse("200", out StatusCodeFilter? exact, out _) && exact!.Matches(200) && !exact.Matches(201), "exact");
                    Check.True(StatusCodeFilter.TryParse("403-429", out StatusCodeFilter? range, out _) && range!.Matches(403) && range.Matches(429) && !range.Matches(430), "range");
                    Check.True(StatusCodeFilter.TryParse("4xx", out StatusCodeFilter? cls, out _) && cls!.Matches(404) && !cls.Matches(500), "class");
                    Check.True(StatusCodeFilter.TryParse(">=200,<300", out StatusCodeFilter? cmp, out _) && cmp!.Matches(204) && !cmp.Matches(300) && !cmp.Matches(199), "comparisons AND");
                    Check.True(StatusCodeFilter.TryParse("!2xx", out StatusCodeFilter? ex, out _) && ex!.Matches(500) && !ex.Matches(200), "exclusion only");
                    Check.True(StatusCodeFilter.TryParse("4xx,!404", out StatusCodeFilter? mix, out _) && mix!.Matches(403) && !mix.Matches(404) && !mix.Matches(200), "class minus code");
                    Check.True(StatusCodeFilter.TryParse("200, 5xx", out StatusCodeFilter? alt, out _) && alt!.Matches(200) && alt.Matches(503) && !alt.Matches(404), "alternatives");
                    Check.False(StatusCodeFilter.TryParse("2xx,abc", out _, out string? term), "invalid term");
                    Check.Equal("abc", term, "invalid term reported");
                }),

                #endregion

                #region Paging

                Case("EmptySet", "An empty collection returns no objects, zero counts, EndOfResults, and no token", async db =>
                {
                    EnumerationResult<BlockedHeader> r = await db.Client.BlockedHeaders.EnumerateAsync();
                    Check.True(r.Success, "success");
                    Check.Equal(0, r.Objects.Count, "objects");
                    Check.Equal(0L, r.TotalRecords, "total");
                    Check.Equal(0L, r.RecordsRemaining, "remaining");
                    Check.True(r.EndOfResults, "end");
                    Check.True(r.ContinuationToken == null, "no token");
                    Check.Equal(100, r.MaxResults, "effective maxResults");
                }),

                Case("DefaultPageSkipAndCounts", "The default page is 100; skip, TotalRecords, RecordsRemaining, and EndOfResults are consistent", async db =>
                {
                    for (int i = 0; i < 105; i++) await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-h-" + i.ToString("D3")));

                    EnumerationResult<BlockedHeader> first = await db.Client.BlockedHeaders.EnumerateAsync();
                    Check.Equal(100, first.Objects.Count, "default page");
                    Check.Equal(105L, first.TotalRecords, "total");
                    Check.Equal(5L, first.RecordsRemaining, "remaining");
                    Check.False(first.EndOfResults, "not end");
                    Check.True(first.ContinuationToken != null, "token");

                    EnumerationResult<BlockedHeader> rest = await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { Skip = 100 });
                    Check.Equal(5, rest.Objects.Count, "skip 100");
                    Check.Equal(100, rest.Skip, "skip echoed");
                    Check.Equal(0L, rest.RecordsRemaining, "none remaining");
                    Check.True(rest.EndOfResults && rest.ContinuationToken == null, "end without token");
                    Check.Equal(0, first.Objects.Select(h => h.Id).Intersect(rest.Objects.Select(h => h.Id)).Count(), "pages disjoint");

                    EnumerationResult<BlockedHeader> beyond = await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { Skip = 500 });
                    Check.True(beyond.Objects.Count == 0 && beyond.EndOfResults && beyond.TotalRecords == 105, "skip past end");

                    EnumerationResult<BlockedHeader> clamped = await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { MaxResults = 0 });
                    Check.Equal(1, clamped.Objects.Count, "maxResults 0 clamps to 1");
                    Check.Equal(1, clamped.MaxResults, "effective value reported");
                }),

                Case("TokenPagingAcrossTies", "Continuation tokens walk every record exactly once when sort keys tie, in both directions", async db =>
                {
                    DateTime same = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
                    List<string> ids = new List<string>();
                    for (int i = 0; i < 7; i++)
                    {
                        RequestHistory h = new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/same", StatusCode = 200, Success = true, TimestampUtc = same };
                        await db.Driver.InsertAsync(h);
                        ids.Add(h.RequestId.ToString());
                    }
                    RequestHistory later = new RequestHistory(Guid.NewGuid()) { HttpMethod = "GET", RequestPath = "/later", StatusCode = 200, Success = true, TimestampUtc = same.AddMinutes(1) };
                    await db.Driver.InsertAsync(later);

                    foreach (EnumerationOrderEnum order in Enum.GetValues<EnumerationOrderEnum>())
                    {
                        List<string> seen = new List<string>();
                        RequestHistoryEnumerationQuery q = new RequestHistoryEnumerationQuery { MaxResults = 3, Ordering = order };
                        int pages = 0;
                        long expectedRemaining = 8;
                        while (true)
                        {
                            EnumerationResult<RequestHistory> page = await db.Client.RequestHistory.EnumerateAsync(q);
                            pages++;
                            Check.Equal(8L, page.TotalRecords, order + " total");
                            expectedRemaining -= page.Objects.Count;
                            Check.Equal(expectedRemaining, page.RecordsRemaining, order + " remaining after page " + pages);
                            Check.Equal(0, page.Skip, order + " skip");
                            seen.AddRange(page.Objects.Select(o => o.RequestId.ToString()));
                            if (page.EndOfResults) { Check.True(page.ContinuationToken == null, "no token at end"); break; }
                            q.ContinuationToken = page.ContinuationToken;
                            Check.True(pages < 10, "terminates");
                        }
                        Check.Equal(8, seen.Count, order + " count");
                        Check.Equal(8, seen.Distinct().Count(), order + " no duplicates");
                        List<string> tied = seen.Where(s => s != later.RequestId.ToString()).ToList();
                        List<string> byKey = tied.OrderBy(s => s, StringComparer.Ordinal).ToList();
                        bool descending = order == EnumerationOrderEnum.CreatedDescending || order == EnumerationOrderEnum.NameDescending;
                        if (descending) byKey.Reverse();
                        Check.Equal(String.Join(",", byKey), String.Join(",", tied), order + " ties break on the primary key");
                    }
                }),

                Case("StaleToken", "A token for a deleted record, or for a different collection, is rejected", async db =>
                {
                    await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-a"));
                    await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-b"));
                    EnumerationResult<BlockedHeader> page = await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { MaxResults = 1 });
                    await db.Client.BlockedHeaders.DeleteByIdAsync(page.Objects[0].Id);
                    EnumerationQueryException? ex = null;
                    try { await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { ContinuationToken = page.ContinuationToken }); }
                    catch (EnumerationQueryException e) { ex = e; }
                    Check.True(ex != null && ex.Parameter == "continuationToken", "stale token rejected");

                    ex = null;
                    try { await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { ContinuationToken = ContinuationTokenCodec.Encode("not-a-number") }); }
                    catch (EnumerationQueryException e) { ex = e; }
                    Check.True(ex != null, "token with a key of the wrong type rejected");
                }),

                #endregion

                #region Ordering

                Case("OrderingEveryCollection", "Created and Name orderings sort each collection in both directions with primary-key tie-breaks", async db =>
                {
                    await SeedAsync(db);

                    await CheckOrderingAsync("origins", db.Client.OriginServers.EnumerateAsync, o => o.Name ?? "", o => o.Identifier);
                    await CheckOrderingAsync("endpoints", db.Client.ApiEndpoints.EnumerateAsync, e => e.Name ?? "", e => e.Identifier);
                    await CheckOrderingAsync<RouteEnumerationQuery, EndpointRoute>("routes", db.Client.EndpointRoutes.EnumerateAsync, r => r.UrlPattern, r => r.Id.ToString("D8"));
                    await CheckOrderingAsync<MappingEnumerationQuery, EndpointOriginMapping>("mappings", db.Client.EndpointOriginMappings.EnumerateAsync, m => m.EndpointIdentifier, m => m.Id.ToString("D8"));
                    await CheckOrderingAsync<RewriteEnumerationQuery, UrlRewrite>("rewrites", db.Client.UrlRewrites.EnumerateAsync, r => r.SourcePattern, r => r.Id.ToString("D8"));
                    await CheckOrderingAsync("headers", db.Client.BlockedHeaders.EnumerateAsync, h => h.HeaderName, h => h.Id.ToString("D8"));
                    await CheckOrderingAsync<UserEnumerationQuery, UserMaster>("users", db.Client.Users.EnumerateAsync, u => u.Username, u => u.GUID.ToString());
                    await CheckOrderingAsync<CredentialEnumerationQuery, Credential>("credentials", db.Client.Credentials.EnumerateAsync, c => c.Name ?? "", c => c.GUID.ToString());
                    await CheckOrderingAsync<RequestHistoryEnumerationQuery, RequestHistory>("history", db.Client.RequestHistory.EnumerateAsync, h => h.RequestPath ?? "", h => h.RequestId.ToString());

                    // Created ordering follows insertion: the first-created origin comes first ascending.
                    EnumerationResult<OriginServerConfig> asc = await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.CreatedAscending });
                    Check.Equal("o-c", asc.Objects[0].Identifier, "first created first");
                    EnumerationResult<OriginServerConfig> desc = await db.Client.OriginServers.EnumerateAsync();
                    Check.Equal("o-c", desc.Objects[desc.Objects.Count - 1].Identifier, "default is newest first");
                    EnumerationResult<BlockedHeader> headersAsc = await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.CreatedAscending });
                    Check.True(headersAsc.Objects.Select(h => h.Id).SequenceEqual(headersAsc.Objects.Select(h => h.Id).OrderBy(i => i)), "no created column: ordered by primary key");
                }),

                #endregion

                #region Filters

                Case("SearchAndCreatedFilters", "Search is a case-insensitive substring over the documented columns; LIKE wildcards are literal; created filters bound the range", async db =>
                {
                    await SeedAsync(db);
                    Check.Equal(1L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { Search = "ALPHA.EXAMPLE" })).TotalRecords, "origin hostname");
                    Check.Equal(1L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { Search = "bravo" })).TotalRecords, "origin name");
                    Check.Equal(3L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { Search = "o-" })).TotalRecords, "origin identifier");
                    Check.Equal(0L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { Search = "%" })).TotalRecords, "percent is literal");
                    Check.Equal(0L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { Search = "_" })).TotalRecords, "underscore is literal");
                    Check.Equal(1L, (await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { Search = "100%" })).TotalRecords, "literal percent matches");
                    Check.Equal(1L, (await db.Client.Users.EnumerateAsync(new UserEnumerationQuery { Search = "CAROL@" })).TotalRecords, "user email");
                    Check.Equal(1L, (await db.Client.Credentials.EnumerateAsync(new CredentialEnumerationQuery { Search = "deploy" })).TotalRecords, "credential description");
                    Check.Equal(1L, (await db.Client.UrlRewrites.EnumerateAsync(new RewriteEnumerationQuery { Search = "/target-b" })).TotalRecords, "rewrite target");
                    Check.Equal(2L, (await db.Client.EndpointOriginMappings.EnumerateAsync(new MappingEnumerationQuery { Search = "o-a" })).TotalRecords, "mapping origin identifier");
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Search = "/API/" })).TotalRecords, "history path");

                    List<OriginServerConfig> all = await db.Client.OriginServers.AllAsync();
                    DateTime middle = all.Single(o => o.Identifier == "o-b").CreatedUtc;
                    Check.Equal(2L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { CreatedAfterUtc = middle })).TotalRecords, "created after (inclusive)");
                    Check.Equal(1L, (await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery { CreatedBeforeUtc = middle })).TotalRecords, "created before (exclusive)");
                    Check.Equal(3L, (await db.Client.BlockedHeaders.EnumerateAsync(new EnumerationQuery { CreatedAfterUtc = DateTime.UtcNow.AddDays(1) })).TotalRecords, "ignored without a created column");
                }),

                Case("TypedFilters", "Typed filters narrow routes, mappings, rewrites, users, and credentials, and TotalRecords counts the filtered set", async db =>
                {
                    await SeedAsync(db);
                    Check.Equal(2L, (await db.Client.EndpointRoutes.EnumerateAsync(new RouteEnumerationQuery { EndpointIdentifier = "e-a" })).TotalRecords, "routes by endpoint");
                    Check.Equal(1L, (await db.Client.EndpointRoutes.EnumerateAsync(new RouteEnumerationQuery { EndpointIdentifier = "e-a", HttpMethod = "post" })).TotalRecords, "routes by endpoint + method (case-insensitive)");
                    Check.Equal(2L, (await db.Client.EndpointOriginMappings.EnumerateAsync(new MappingEnumerationQuery { OriginIdentifier = "o-a" })).TotalRecords, "mappings by origin");
                    Check.Equal(1L, (await db.Client.EndpointOriginMappings.EnumerateAsync(new MappingEnumerationQuery { EndpointIdentifier = "e-b", OriginIdentifier = "o-a" })).TotalRecords, "mappings by both");
                    Check.Equal(1L, (await db.Client.UrlRewrites.EnumerateAsync(new RewriteEnumerationQuery { EndpointIdentifier = "e-b" })).TotalRecords, "rewrites by endpoint");
                    Check.Equal(0L, (await db.Client.UrlRewrites.EnumerateAsync(new RewriteEnumerationQuery { EndpointIdentifier = "e-a", HttpMethod = "DELETE" })).TotalRecords, "rewrites by method");
                    Check.Equal(1L, (await db.Client.Users.EnumerateAsync(new UserEnumerationQuery { Active = false })).TotalRecords, "inactive users");
                    Check.Equal(2L, (await db.Client.Users.EnumerateAsync(new UserEnumerationQuery { Active = true })).TotalRecords, "active users");
                    UserMaster alice = (await db.Client.Users.GetByUsernameAsync("alice"))!;
                    Check.Equal(2L, (await db.Client.Credentials.EnumerateAsync(new CredentialEnumerationQuery { UserGUID = alice.GUID })).TotalRecords, "credentials by user");
                    Check.Equal(1L, (await db.Client.Credentials.EnumerateAsync(new CredentialEnumerationQuery { UserGUID = alice.GUID, Active = false })).TotalRecords, "credentials by user + inactive");
                    Check.Equal(2, await db.Client.Credentials.CountByUserGuidAsync(alice.GUID), "count by user uses the filter");
                }),

                Case("OriginTypeFilter", "The origin type filter narrows origins in SQL, combines with search and paging, and rejects undefined types", async db =>
                {
                    await SeedAsync(db);
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("t-a") { Name = "Tcp A", Hostname = "tcp-a.example.com", Port = 6379, Type = OriginTypeEnum.Tcp });
                    await Task.Delay(5);
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("t-b") { Name = "Tcp B", Hostname = "tcp-b.example.com", Port = 6379, Type = OriginTypeEnum.Tcp });

                    EnumerationResult<OriginServerConfig> tcp = await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery { Type = OriginTypeEnum.Tcp, Ordering = EnumerationOrderEnum.CreatedAscending });
                    Check.Equal(2L, tcp.TotalRecords, "Tcp origins");
                    Check.Equal("t-a,t-b", String.Join(",", tcp.Objects.Select(o => o.Identifier)), "only Tcp origins, in order");
                    Check.True(tcp.Objects.All(o => o.Type == OriginTypeEnum.Tcp), "every object is Tcp");
                    Check.Equal(3L, (await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery { Type = OriginTypeEnum.Http })).TotalRecords, "Http origins");
                    Check.Equal(5L, (await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery())).TotalRecords, "no type: every origin");
                    Check.Equal(1L, (await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery { Type = OriginTypeEnum.Tcp, Search = "tcp-b" })).TotalRecords, "type and search");

                    EnumerationResult<OriginServerConfig> first = await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery { Type = OriginTypeEnum.Tcp, MaxResults = 1, Ordering = EnumerationOrderEnum.NameAscending });
                    Check.Equal(1L, first.RecordsRemaining, "first Tcp page leaves one");
                    EnumerationResult<OriginServerConfig> second = await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery { Type = OriginTypeEnum.Tcp, MaxResults = 1, Ordering = EnumerationOrderEnum.NameAscending, ContinuationToken = first.ContinuationToken });
                    Check.Equal("t-b", second.Objects.Single().Identifier, "continuation token pages within the type");
                    Check.True(second.EndOfResults, "end of Tcp origins");

                    bool threw = false;
                    try
                    {
                        await db.Client.OriginServers.EnumerateAsync(new OriginEnumerationQuery { Type = (OriginTypeEnum)7 });
                    }
                    catch (EnumerationQueryException e)
                    {
                        threw = e.Parameter == "type";
                    }
                    Check.True(threw, "undefined type is rejected naming 'type'");
                }),

                Case("HistoryFilters", "History filters: identifiers, GUIDs, method, status grammar, success, and the timestamp range", async db =>
                {
                    await SeedAsync(db);
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { EndpointIdentifier = "e-a" })).TotalRecords, "endpoint");
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { EndpointGUID = DeterministicGuid.FromString("e-a") })).TotalRecords, "endpoint GUID");
                    Check.Equal(0L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { EndpointGUID = Guid.NewGuid() })).TotalRecords, "unknown endpoint GUID");
                    Check.Equal(1L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { OriginIdentifier = "o-b" })).TotalRecords, "origin");
                    Check.Equal(1L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { OriginGUID = DeterministicGuid.FromString("o-b") })).TotalRecords, "origin GUID");
                    Check.Equal(1L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { HttpMethod = "post" })).TotalRecords, "method");
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Success = false })).TotalRecords, "failed");
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { StatusFilter = "2xx" })).TotalRecords, "2xx");
                    Check.Equal(1L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { StatusFilter = "4xx,!404" })).TotalRecords, "4xx except 404");
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { StatusFilter = ">=400,<500" })).TotalRecords, "comparisons");
                    Check.Equal(3L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { StatusFilter = "!201" })).TotalRecords, "exclusion");
                    Check.Equal(2L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { StatusFilter = "200,429" })).TotalRecords, "alternatives");
                    Check.Equal(1L, (await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { CreatedBeforeUtc = DateTime.UtcNow.AddDays(-1) })).TotalRecords, "timestamp range");
                    Check.Equal(2L, await db.Client.RequestHistory.CountFailedAsync(), "CountFailedAsync");

                    EnumerationQueryException? ex = null;
                    try { await db.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { StatusFilter = "9zz" }); }
                    catch (EnumerationQueryException e) { ex = e; }
                    Check.True(ex != null && ex.Parameter == "status", "invalid status filter rejected");
                }),

                Case("InternalWalksAndDeletes", "Predicate deletes and counts walk every page, and the history trim deletes the oldest rows", async db =>
                {
                    await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("e-x"));
                    await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("e-y"));
                    for (int i = 0; i < 1203; i++)
                        await db.Client.EndpointRoutes.CreateAsync(Route(i % 3 == 0 ? "e-x" : "e-y", "GET", "/r" + i));
                    Check.Equal(401, await db.Client.EndpointRoutes.CountByEndpointGuidAsync(DeterministicGuid.FromString("e-x")), "count across pages");
                    await db.Client.EndpointRoutes.DeleteByEndpointGuidAsync(DeterministicGuid.FromString("e-x"));
                    Check.Equal(0, await db.Client.EndpointRoutes.CountByEndpointGuidAsync(DeterministicGuid.FromString("e-x")), "every page deleted");
                    Check.Equal(802L, (await db.Client.EndpointRoutes.EnumerateAsync(new RouteEnumerationQuery { MaxResults = 1 })).TotalRecords, "others kept");
                    Check.Equal(802, (await db.Client.EndpointRoutes.AllAsync()).Count, "walk returns all");
                }),

                #endregion

                #region Caps

                Plain("TimeSeriesBucketCap", "Time series bucket counts are computed exactly and capped at 1000", () =>
                {
                    DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                    Check.Equal(24L, TimeSeriesAggregator.CountBuckets(start, start.AddHours(24), 60), "24 hourly");
                    Check.Equal(25L, TimeSeriesAggregator.CountBuckets(start, start.AddHours(24).AddMinutes(1), 60), "partial bucket");
                    Check.Equal(1000L, TimeSeriesAggregator.CountBuckets(start, start.AddMinutes(1000), 1), "exactly the cap");
                    Check.True(TimeSeriesAggregator.CountBuckets(start, start.AddDays(2), 1) > TimeSeriesAggregator.MaxBuckets, "over the cap");
                    TimeSeriesAggregator agg = new TimeSeriesAggregator(start, start.AddHours(2), 60);
                    agg.Add(new RequestHistory { TimestampUtc = start.AddMinutes(5), Success = true, DurationMs = 10 });
                    agg.Add(new RequestHistory { TimestampUtc = start.AddMinutes(65), Success = false, DurationMs = 30 });
                    agg.Add(new RequestHistory { TimestampUtc = start.AddHours(3), Success = true, DurationMs = 99 });
                    List<TimeSeriesBucket> buckets = agg.Build();
                    Check.True(buckets.Count == 2 && buckets[0].Success == 1 && buckets[1].Failure == 1 && buckets[1].AvgDurationMs == 30, "aggregates and ignores out-of-range rows");
                }),

                Plain("EmbeddedListCaps", "Embedded lists in endpoints, origins, credentials, and global settings have enforced maximums", () =>
                {
                    ApiEndpointConfig ok = new ApiEndpointConfig("cap-ok");
                    ok.Hosts = Enumerable.Range(0, PolicyValidator.MaxHosts).Select(i => "h" + i + ".example.com").ToList();
                    Check.False(PolicyValidator.ValidateEndpoint(ok).Any(e => e.StartsWith("Hosts has", StringComparison.Ordinal)), "at the cap");

                    ApiEndpointConfig over = new ApiEndpointConfig("cap-over");
                    over.Hosts = Enumerable.Range(0, PolicyValidator.MaxHosts + 1).Select(i => "h" + i + ".example.com").ToList();
                    over.RetryPolicy.RetryOnStatusCodes = Enumerable.Range(0, PolicyValidator.MaxRetryStatusCodes + 1).Select(i => 500).ToList();
                    over.IpFilter.Cidrs = Enumerable.Range(0, PolicyValidator.MaxCidrs + 1).Select(i => "10.0.0.1").ToList();
                    over.MatchConditions = Enumerable.Range(0, PolicyValidator.MaxMatchConditions + 1).Select(i => new MatchCondition { Source = MatchConditionSourceEnum.Header, Name = "x-a", Operator = MatchConditionOperatorEnum.Present }).ToList();
                    List<string> errors = PolicyValidator.ValidateEndpoint(over);
                    foreach (string field in new[] { "Hosts", "RetryPolicy.RetryOnStatusCodes", "IpFilter.Cidrs", "MatchConditions" })
                        Check.True(errors.Any(e => e.StartsWith(field + " has", StringComparison.Ordinal)), field + " capped: " + String.Join("; ", errors));

                    Check.Equal(0, PolicyValidator.ValidateCredential(Enumerable.Range(0, PolicyValidator.MaxApiKeyEndpoints).Select(i => "e" + i).ToList()).Count, "credential at the cap");
                    Check.Equal(1, PolicyValidator.ValidateCredential(Enumerable.Range(0, PolicyValidator.MaxApiKeyEndpoints + 1).Select(i => "e" + i).ToList()).Count, "credential over the cap");
                    Check.Equal(0, PolicyValidator.ValidateCredential(null).Count, "null treated as empty");
                })

                #endregion
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v6 unit: enumeration (paging, ordering, filters, caps)", cases: cases);
        }

        /// <summary>
        /// Management API enumeration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                MgmtCase("GetEqualsPost", "GET with query-string parameters and POST .../enumerate with the same JSON query return the same page for every collection", async h =>
                {
                    await SeedApiAsync(h);
                    string[] collections = new[] { "/origins", "/origins/health", "/endpoints", "/routes", "/mappings", "/rewrites", "/headers", "/users", "/credentials", "/history" };
                    foreach (string c in collections)
                    {
                        foreach (string ordering in new[] { "CreatedAscending", "NameDescending" })
                        {
                            Resp get = await Mgmt(h, "GET", c + "?maxResults=2&skip=1&ordering=" + ordering.ToLowerInvariant(), null);
                            Resp post = await Mgmt(h, "POST", c + "/enumerate", new { MaxResults = 2, Skip = 1, Ordering = ordering });
                            Check.Equal(200, get.Status, "GET " + c + ": " + get.Body);
                            Check.Equal(200, post.Status, "POST " + c + "/enumerate: " + post.Body);
                            Check.Equal(Normalize(get.Body), Normalize(post.Body), c + " " + ordering + " GET == POST");
                            JsonObject env = JsonNode.Parse(get.Body)!.AsObject();
                            Check.Equal(2, env["MaxResults"]!.GetValue<int>(), c + " effective maxResults");
                            Check.True(env["Objects"] is JsonArray, c + " has Objects");
                        }
                    }

                    Resp filteredGet = await Mgmt(h, "GET", "/history?success=false&status=5xx&endpoint=enum-ep", null);
                    Resp filteredPost = await Mgmt(h, "POST", "/history/enumerate", new { Success = false, StatusFilter = "5xx", EndpointIdentifier = "enum-ep" });
                    Check.Equal(Normalize(filteredGet.Body), Normalize(filteredPost.Body), "typed filters GET == POST");
                    Check.Equal(1, JsonNode.Parse(filteredGet.Body)!["TotalRecords"]!.GetValue<int>(), "filtered history count");

                    Resp empty = await Mgmt(h, "POST", "/headers/enumerate", null);
                    Check.Equal(200, empty.Status, "empty body uses defaults");
                    Check.Equal(100, JsonNode.Parse(empty.Body)!["MaxResults"]!.GetValue<int>(), "default maxResults");
                }),

                MgmtCase("EnvelopeAndTokenPaging", "The envelope is in the standard order and continuation tokens page through a collection over HTTP", async h =>
                {
                    for (int i = 0; i < 5; i++) Check.Equal(201, (await Mgmt(h, "POST", "/headers", new { HeaderName = "x-enum-" + i })).Status, "create header");
                    Resp first = await Mgmt(h, "GET", "/headers?maxResults=2&ordering=NameAscending&search=x-enum-", null);
                    string body = first.Body;
                    string[] names = new[] { "Success", "MaxResults", "Skip", "ContinuationToken", "EndOfResults", "TotalRecords", "RecordsRemaining", "TotalMs", "Objects" };
                    int last = -1;
                    foreach (string name in names)
                    {
                        int at = body.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
                        Check.True(at > last, name + " in order");
                        last = at;
                    }

                    List<string> seen = new List<string>();
                    string? token = null;
                    for (int guard = 0; guard < 5; guard++)
                    {
                        string path = "/headers?maxResults=2&ordering=NameAscending&search=x-enum-" + (token == null ? "" : "&continuationToken=" + Uri.EscapeDataString(token));
                        JsonNode page = JsonNode.Parse((await Mgmt(h, "GET", path, null)).Body)!;
                        Check.Equal(5, page["TotalRecords"]!.GetValue<int>(), "total");
                        foreach (JsonNode? o in page["Objects"]!.AsArray()) seen.Add(o!["HeaderName"]!.GetValue<string>());
                        Check.Equal(5 - seen.Count, page["RecordsRemaining"]!.GetValue<int>(), "remaining");
                        if (page["EndOfResults"]!.GetValue<bool>()) break;
                        token = page["ContinuationToken"]!.GetValue<string>();
                    }
                    Check.Equal("x-enum-0,x-enum-1,x-enum-2,x-enum-3,x-enum-4", String.Join(",", seen), "all names in order");
                }),

                MgmtCase("MalformedParameters", "Malformed parameters, removed parameters, bad bodies, and bad tokens return 400 naming the parameter", async h =>
                {
                    (string Path, string Name)[] bad = new[]
                    {
                        ("/origins?maxResults=abc", "maxResults"),
                        ("/endpoints?skip=-x", "skip"),
                        ("/routes?ordering=Oldest", "ordering"),
                        ("/users?createdAfterUtc=notadate", "createdAfterUtc"),
                        ("/credentials?createdBeforeUtc=2026-99-01", "createdBeforeUtc"),
                        ("/headers?continuationToken=%%%", "continuationToken"),
                        ("/history?status=abc", "status"),
                        ("/history?success=sometimes", "success"),
                        ("/history?endpointGuid=xyz", "endpointGuid"),
                        ("/users?active=1", "active"),
                        ("/credentials?user=bob", "user"),
                        ("/origins/health?maxResults=lots", "maxResults")
                    };
                    foreach ((string path, string name) in bad)
                    {
                        Resp r = await Mgmt(h, "GET", path, null);
                        Check.Equal(400, r.Status, path);
                        Check.Contains(r.Body, name, path + " names " + name);
                    }

                    Resp badJson = await SendRaw(h, "POST", Base + "/origins/enumerate", "{ not json");
                    Check.Equal(400, badJson.Status, "malformed body");
                    Resp badOrdering = await SendRaw(h, "POST", Base + "/origins/enumerate", "{\"Ordering\":\"Sideways\"}");
                    Check.Equal(400, badOrdering.Status, "unknown ordering in body");
                    Check.Contains(badOrdering.Body, "Ordering", "body error names Ordering");
                    Resp badStatus = await Mgmt(h, "POST", "/history/enumerate", new { StatusFilter = "7xx" });
                    Check.Equal(400, badStatus.Status, "invalid status filter in body");
                    Resp unauth = await SendRaw(h, "GET", Base + "/origins", null, withToken: false);
                    Check.Equal(401, unauth.Status, "enumeration requires authentication");
                }),

                MgmtCase("OriginTypeFilter", "GET /origins?type=Tcp and POST /origins/enumerate with Type return only that type and the same page; an unknown type is 400", async h =>
                {
                    foreach (string id in new[] { "enum-tcp-a", "enum-tcp-b", "enum-tcp-c" })
                        Check.Equal(201, (await Mgmt(h, "POST", "/origins", new { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 6379, Type = "Tcp" })).Status, "create " + id);

                    Resp get = await Mgmt(h, "GET", "/origins?type=tcp&maxResults=2&ordering=NameAscending", null);
                    Resp post = await Mgmt(h, "POST", "/origins/enumerate", new { Type = "Tcp", MaxResults = 2, Ordering = "NameAscending" });
                    Check.Equal(200, get.Status, "GET: " + get.Body);
                    Check.Equal(200, post.Status, "POST: " + post.Body);
                    Check.Equal(Normalize(get.Body), Normalize(post.Body), "GET == POST");
                    JsonNode page = JsonNode.Parse(get.Body)!;
                    Check.Equal(3, page["TotalRecords"]!.GetValue<int>(), "Tcp total");
                    Check.Equal(1, page["RecordsRemaining"]!.GetValue<int>(), "Tcp remaining");
                    List<string> ids = page["Objects"]!.AsArray().Select(o => o!["Identifier"]!.GetValue<string>()).ToList();
                    Check.Equal("enum-tcp-a,enum-tcp-b", String.Join(",", ids), "first Tcp page");

                    JsonNode http = JsonNode.Parse((await Mgmt(h, "GET", "/origins?type=Http", null)).Body)!;
                    Check.True(http["Objects"]!.AsArray().All(o => o!["Type"]!.GetValue<string>() == "Http"), "Http filter returns only Http origins");
                    Check.True(http["Objects"]!.AsArray().Count > 0, "harness origins are Http");
                    JsonNode all = JsonNode.Parse((await Mgmt(h, "GET", "/origins", null)).Body)!;
                    Check.Equal(http["TotalRecords"]!.GetValue<int>() + 3, all["TotalRecords"]!.GetValue<int>(), "no filter returns every type");

                    Resp badGet = await Mgmt(h, "GET", "/origins?type=Udp", null);
                    Check.Equal(400, badGet.Status, "unknown type in the query string");
                    Check.Contains(badGet.Body, "type", "query error names type");
                    Resp badPost = await SendRaw(h, "POST", Base + "/origins/enumerate", "{\"Type\":\"Udp\"}");
                    Check.Equal(400, badPost.Status, "unknown type in the body");
                    Check.Contains(badPost.Body, "Type", "body error names Type");
                    Resp numericPost = await SendRaw(h, "POST", Base + "/origins/enumerate", "{\"Type\":1}");
                    Check.Equal(400, numericPost.Status, "numeric type in the body");
                }),

                MgmtCase("RemovedRoutes","GET /history/recent and /history/failed are gone; ordering and success=false replace them", async h =>
                {
                    Check.True((await Mgmt(h, "GET", "/history/recent", null)).Status != 200, "recent removed");
                    Check.True((await Mgmt(h, "GET", "/history/failed", null)).Status != 200, "failed removed");
                    Check.Equal(200, (await Mgmt(h, "GET", "/history?ordering=CreatedDescending&maxResults=10", null)).Status, "most recent via ordering");
                    Check.Equal(200, (await Mgmt(h, "GET", "/history?success=false", null)).Status, "failed via success=false");
                }),

                MgmtCase("TimeSeriesCap", "History time series rejects more than 1000 buckets and aggregates within the cap", async h =>
                {
                    await SeedApiAsync(h);
                    DateTime end = DateTime.UtcNow.AddMinutes(1);
                    string e = Uri.EscapeDataString(end.ToString("o"));
                    string s2 = Uri.EscapeDataString(end.AddDays(-2).ToString("o"));
                    Resp over = await Mgmt(h, "GET", "/history/timeseries?start=" + s2 + "&end=" + e + "&intervalMinutes=1", null);
                    Check.Equal(400, over.Status, "2880 buckets rejected");
                    Check.Contains(over.Body, "1000", "message states the cap");
                    Resp ok = await Mgmt(h, "GET", "/history/timeseries?start=" + s2 + "&end=" + e + "&intervalMinutes=60", null);
                    Check.Equal(200, ok.Status, "48 buckets accepted");
                    JsonNode node = JsonNode.Parse(ok.Body)!;
                    Check.Equal(48, node["buckets"]!.AsArray().Count, "bucket count");
                    Check.Equal(4, node["buckets"]!.AsArray().Sum(b => b!["total"]!.GetValue<int>()), "rows within the range aggregated");
                    Check.Equal(400, (await Mgmt(h, "GET", "/history/timeseries?intervalMinutes=abc", null)).Status, "bad interval");
                }),

                MgmtCase("SettingsOmitsUnboundedLists", "GET /settings leaves out Endpoints, Origins, and BlockedHeaders, and a PUT round trip keeps the blocked headers", async h =>
                {
                    h.Settings.BlockedHeaders.Add("x-enum-keep");
                    Resp get = await Mgmt(h, "GET", "/settings", null);
                    Check.Equal(200, get.Status, "get settings");
                    JsonObject obj = JsonNode.Parse(get.Body)!.AsObject();
                    Check.False(obj.ContainsKey("Endpoints"), "no Endpoints");
                    Check.False(obj.ContainsKey("Origins"), "no Origins");
                    Check.False(obj.ContainsKey("BlockedHeaders"), "no BlockedHeaders");
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", get.Body);
                    Check.Equal(200, put.Status, "put round trip: " + put.Body);
                    Check.True(h.Settings.BlockedHeaders.Contains("x-enum-keep"), "blocked headers kept");
                }),

                MgmtCase("EmbeddedCapsViaApi", "Creating an endpoint or credential whose embedded list exceeds its maximum returns 400", async h =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig { Identifier = "enum-cap", Name = "enum-cap", LoadBalancingMode = "RoundRobin" };
                    e.Hosts = Enumerable.Range(0, PolicyValidator.MaxHosts + 1).Select(i => "h" + i + ".example.com").ToList();
                    Resp r = await Mgmt(h, "POST", "/endpoints", e);
                    Check.Equal(400, r.Status, "endpoint over the Hosts cap");
                    Check.Contains(r.Body, "Hosts", "names the field");

                    Resp u = await Mgmt(h, "POST", "/users", new { Username = "enum-cap-user", Email = "cap@example.com" });
                    Check.Equal(201, u.Status, "user: " + u.Body);
                    string userGuid = JsonNode.Parse(u.Body)!["GUID"]!.GetValue<string>();
                    Resp c = await Mgmt(h, "POST", "/credentials", new { UserGUID = userGuid, Name = "cap", Active = true, ApiKeyEndpoints = Enumerable.Range(0, PolicyValidator.MaxApiKeyEndpoints + 1).Select(i => "e" + i).ToList() });
                    Check.Equal(400, c.Status, "credential over the ApiKeyEndpoints cap");
                    Check.Contains(c.Body, "ApiKeyEndpoints", "names the field");
                }),

                MgmtCase("HistoryGuidFilters", "History endpointGuid/originGuid filters resolve configuration-file resources", async h =>
                {
                    await SeedApiAsync(h);
                    string endpointId = h.Settings.Endpoints[0].Identifier;
                    await h.Daemon!.Client.RequestHistory.CreateAsync(new RequestHistory { HttpMethod = "GET", RequestPath = "/cfg", StatusCode = 200, Success = true, EndpointIdentifier = endpointId, OriginIdentifier = "Server 2" });
                    Resp byEndpoint = await Mgmt(h, "GET", "/history?endpointGuid=" + DeterministicGuid.FromString(endpointId), null);
                    Check.Equal(1, JsonNode.Parse(byEndpoint.Body)!["TotalRecords"]!.GetValue<int>(), "endpoint GUID: " + byEndpoint.Body);
                    Resp byOrigin = await Mgmt(h, "GET", "/history?originGuid=" + DeterministicGuid.FromString("Server 2"), null);
                    Check.Equal(1, JsonNode.Parse(byOrigin.Body)!["TotalRecords"]!.GetValue<int>(), "origin GUID");
                    Resp unknown = await Mgmt(h, "GET", "/history?originGuid=" + Guid.NewGuid(), null);
                    Check.Equal(0, JsonNode.Parse(unknown.Body)!["TotalRecords"]!.GetValue<int>(), "unknown GUID matches nothing");
                }),

                MgmtCase("OpenApiDocumentsEnumeration", "The OpenAPI document describes the envelope, the parameters, and the enumerate operations", async h =>
                {
                    Resp doc = await Mgmt(h, "GET", "/openapi.json", null);
                    Check.Equal(200, doc.Status, "openapi");
                    JsonNode root = JsonNode.Parse(doc.Body)!;
                    JsonNode paths = root["paths"]!;
                    Check.True(paths[Base + "/history/enumerate"]?["post"] != null, "history enumerate");
                    Check.True(paths[Base + "/origins/health/enumerate"]?["post"] != null, "health enumerate");
                    Check.True(paths[Base + "/history/recent"] == null && paths[Base + "/history/failed"] == null, "removed routes not documented");
                    string listParams = paths[Base + "/users"]!["get"]!["parameters"]!.ToJsonString();
                    foreach (string p in new[] { "maxResults", "skip", "continuationToken", "ordering", "createdAfterUtc", "createdBeforeUtc", "search", "active" })
                        Check.Contains(listParams, "\"" + p + "\"", "users documents " + p);
                    Check.False(listParams.Contains("\"take\""), "take not documented");
                    Check.True(root["components"]!["schemas"]!["RequestHistoryEnumerationResult"] != null, "envelope schema");
                    Check.True(root["components"]!["schemas"]!["RequestHistoryEnumerationQuery"]!["properties"]!["StatusFilter"] != null, "query schema");
                })
            };

            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v6 integration: enumeration over the management API", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static async Task CheckOrderingAsync<TQuery, T>(
            string label,
            Func<TQuery, System.Threading.CancellationToken, Task<EnumerationResult<T>>> fetch,
            Func<T, string> name,
            Func<T, string> key) where TQuery : EnumerationQuery, new()
        {
            Dictionary<EnumerationOrderEnum, List<string>> keys = new Dictionary<EnumerationOrderEnum, List<string>>();
            foreach (EnumerationOrderEnum order in Enum.GetValues<EnumerationOrderEnum>())
            {
                TQuery q = new TQuery();
                q.Ordering = order;
                q.MaxResults = 1000;
                EnumerationResult<T> page = await fetch(q, System.Threading.CancellationToken.None).ConfigureAwait(false);
                Check.True(page.Objects.Count >= 2, label + " has rows");
                keys[order] = page.Objects.Select(key).ToList();
                if (order == EnumerationOrderEnum.NameAscending || order == EnumerationOrderEnum.NameDescending)
                {
                    List<T> expected = page.Objects
                        .OrderBy(name, StringComparer.Ordinal)
                        .ThenBy(key, StringComparer.Ordinal)
                        .ToList();
                    if (order == EnumerationOrderEnum.NameDescending) expected.Reverse();
                    Check.Equal(String.Join("|", expected.Select(key)), String.Join("|", page.Objects.Select(key)), label + " " + order);
                }
            }

            List<string> reversed = new List<string>(keys[EnumerationOrderEnum.CreatedDescending]);
            reversed.Reverse();
            Check.Equal(String.Join("|", keys[EnumerationOrderEnum.CreatedAscending]), String.Join("|", reversed), label + " created directions are mirror images");
        }

        private static Task CheckOrderingAsync<T>(
            string label,
            Func<EnumerationQuery, System.Threading.CancellationToken, Task<EnumerationResult<T>>> fetch,
            Func<T, string> name,
            Func<T, string> key)
        {
            return CheckOrderingAsync<EnumerationQuery, T>(label, fetch, name, key);
        }

        /// <summary>
        /// Origins o-c (Bravo), o-a (Alpha, alpha.example.com), o-b (no name); endpoints e-a, e-b with routes,
        /// rewrites, and mappings; headers including a literal '%'; users alice, bob, carol (inactive) with
        /// credentials; four history rows, one dated two days ago.
        /// </summary>
        private static async Task SeedAsync(TempDatabase db)
        {
            await db.Client.OriginServers.CreateAsync(new OriginServerConfig("o-c") { Name = "Bravo", Hostname = "c.example.com", Port = 1 });
            await Task.Delay(5);
            await db.Client.OriginServers.CreateAsync(new OriginServerConfig("o-b") { Hostname = "b.example.com", Port = 1 });
            await Task.Delay(5);
            await db.Client.OriginServers.CreateAsync(new OriginServerConfig("o-a") { Name = "Alpha", Hostname = "alpha.example.com", Port = 1 });
            await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("e-b") { Name = "same" });
            await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("e-a") { Name = "same" });
            await db.Client.EndpointRoutes.CreateAsync(Route("e-a", "GET", "/z"));
            await db.Client.EndpointRoutes.CreateAsync(Route("e-a", "POST", "/a"));
            await db.Client.EndpointRoutes.CreateAsync(Route("e-b", "GET", "/a"));
            await db.Client.UrlRewrites.CreateAsync(new UrlRewrite("e-a", "GET", "/src-b", "/target-a"));
            await db.Client.UrlRewrites.CreateAsync(new UrlRewrite("e-b", "GET", "/src-a", "/target-b"));
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("e-b", "o-a"));
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("e-a", "o-a"));
            await db.Client.EndpointOriginMappings.CreateAsync(Mapping("e-a", "o-b"));
            await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-zeta"));
            await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-100%"));
            await db.Client.BlockedHeaders.CreateAsync(new BlockedHeader("x-alpha"));
            UserMaster alice = await db.Client.Users.CreateAsync(new UserMaster("alice") { Email = "alice@example.com" });
            UserMaster bob = await db.Client.Users.CreateAsync(new UserMaster("bob") { Email = "bob@example.com" });
            await db.Client.Users.CreateAsync(new UserMaster("carol") { Email = "carol@example.com", Active = false });
            await db.Client.Credentials.CreateAsync(new Credential(alice.GUID) { Name = "zz", Description = "deploy key" });
            await db.Client.Credentials.CreateAsync(new Credential(alice.GUID) { Name = "aa", Active = false });
            await db.Client.Credentials.CreateAsync(new Credential(bob.GUID) { Name = "aa" });
            await db.Client.RequestHistory.CreateAsync(History("GET", "/api/one", 200, "e-a", "o-a"));
            await db.Client.RequestHistory.CreateAsync(History("POST", "/api/two", 201, "e-a", "o-b"));
            await db.Client.RequestHistory.CreateAsync(History("GET", "/other", 404, "e-b", "o-a"));
            RequestHistory old = History("GET", "/old", 429, null, null);
            old.TimestampUtc = DateTime.UtcNow.AddDays(-2);
            await db.Driver.InsertAsync(old);
        }

        private static EndpointRoute Route(string endpoint, string method, string path)
        {
            return new EndpointRoute(endpoint, method, path) { EndpointGUID = DeterministicGuid.FromString(endpoint) };
        }

        private static EndpointOriginMapping Mapping(string endpoint, string origin)
        {
            return new EndpointOriginMapping(endpoint, origin)
            {
                EndpointGUID = DeterministicGuid.FromString(endpoint),
                OriginGUID = DeterministicGuid.FromString(origin)
            };
        }

        private static RequestHistory History(string method, string path, int status, string? endpoint, string? origin)
        {
            return new RequestHistory(Guid.NewGuid())
            {
                HttpMethod = method,
                RequestPath = path,
                StatusCode = status,
                Success = status < 400,
                EndpointIdentifier = endpoint,
                OriginIdentifier = origin
            };
        }

        private static async Task SeedApiAsync(ProxyHarness h)
        {
            Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", new ApiEndpointConfig { Identifier = "enum-ep", Name = "Enum", LoadBalancingMode = "RoundRobin" })).Status, "endpoint");
            Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", new ApiEndpointConfig { Identifier = "enum-ep2", Name = "Enum 2", LoadBalancingMode = "RoundRobin" })).Status, "endpoint 2");
            foreach (string p in new[] { "/enum/a", "/enum/b", "/enum/c" })
                Check.Equal(201, (await Mgmt(h, "POST", "/routes", new { EndpointIdentifier = "enum-ep", EndpointGUID = DeterministicGuid.FromString("enum-ep").ToString(), HttpMethod = "GET", UrlPattern = p })).Status, "route");
            foreach (string o in new[] { "Server 1", "Server 2" })
            {
                Check.Equal(201, (await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = "enum-ep", EndpointGUID = DeterministicGuid.FromString("enum-ep").ToString(), OriginIdentifier = o, OriginGUID = DeterministicGuid.FromString(o).ToString() })).Status, "mapping");
                Check.Equal(201, (await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = "enum-ep2", EndpointGUID = DeterministicGuid.FromString("enum-ep2").ToString(), OriginIdentifier = o, OriginGUID = DeterministicGuid.FromString(o).ToString() })).Status, "mapping 2");
            }
            foreach (string p in new[] { "/enum/a", "/enum/b", "/enum/c" })
                Check.Equal(201, (await Mgmt(h, "POST", "/rewrites", new { EndpointIdentifier = "enum-ep", HttpMethod = "GET", SourcePattern = p, TargetPattern = p + "/x" })).Status, "rewrite");
            foreach (string n in new[] { "x-enum-a", "x-enum-b", "x-enum-c" })
                Check.Equal(201, (await Mgmt(h, "POST", "/headers", new { HeaderName = n })).Status, "header");
            List<string> users = new List<string>();
            foreach (string n in new[] { "enum-u1", "enum-u2", "enum-u3" })
            {
                Resp u = await Mgmt(h, "POST", "/users", new { Username = n, Email = n + "@example.com" });
                Check.Equal(201, u.Status, "user");
                users.Add(JsonNode.Parse(u.Body)!["GUID"]!.GetValue<string>());
            }
            foreach (string g in users)
                Check.Equal(201, (await Mgmt(h, "POST", "/credentials", new { UserGUID = g, Name = "cred-" + g.Substring(0, 4), Active = true })).Status, "credential");
            for (int i = 0; i < 4; i++)
            {
                await h.Daemon!.Client.RequestHistory.CreateAsync(new RequestHistory
                {
                    HttpMethod = "GET",
                    RequestPath = "/enum/" + i,
                    StatusCode = i == 3 ? 503 : 200,
                    Success = i != 3,
                    EndpointIdentifier = "enum-ep",
                    OriginIdentifier = "Server 1"
                });
            }
        }

        // TotalMs differs between calls; everything else in two identical queries must match.
        private static string Normalize(string body)
        {
            JsonObject obj = JsonNode.Parse(body)!.AsObject();
            obj.Remove("TotalMs");
            if (obj["Objects"] is JsonArray arr)
            {
                foreach (JsonNode? item in arr)
                {
                    // Routes, mappings, rewrites, and headers do not store CreatedUtc; the model stamps "now" on read.
                    if (item is JsonObject r) r.Remove("CreatedUtc");

                    // Live health fields change between two calls, so health rows compare by identity only.
                    if (item is JsonObject o && o.ContainsKey("IsHealthy"))
                    {
                        foreach (string name in o.Select(p => p.Key).ToList())
                        {
                            if (name != "Identifier" && name != "GUID" && name != "Name") o.Remove(name);
                        }
                    }
                }
            }
            return obj.ToJsonString();
        }

        private static TestCaseDescriptor Plain(string caseId, string displayName, Action body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: ct =>
                {
                    body();
                    return Task.CompletedTask;
                });
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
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
                        SqliteConnection.ClearAllPools();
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

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            string? payload = body == null ? null : JsonSerializer.Serialize(body, body.GetType());
            return SendRaw(h, method, Base + path, payload);
        }

        private static async Task<Resp> SendRaw(ProxyHarness h, string method, string path, string? body, bool withToken = true)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                if (withToken) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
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

        #endregion
    }
}
