namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;

    using Microsoft.Data.Sqlite;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Network-free persistence tests for v6 policies: every endpoint and origin policy field and
    /// <see cref="Credential.ApiKeyEndpoints"/> round-trip through a temporary SQLite database, legacy rows
    /// load defaults, <see cref="ConfigurationReloadService"/> projects policies onto live objects, and
    /// <see cref="SettingsImportService"/> copies them.
    /// </summary>
    public static class V6PersistenceSuites
    {
        private const string SuiteId = "V6Unit_Persistence";

        private static readonly LoggingModule _Logging = CreateQuietLogging();

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { Suite() }; }
        }

        /// <summary>
        /// Build the persistence suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Suite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("EndpointCreateRead", "Every endpoint policy field round-trips through create and read", async db =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("ep-full");
                    V6ModelUnitSuites.PopulateEndpoint(cfg);
                    await db.Client.ApiEndpoints.CreateAsync(cfg);
                    ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-full");
                    Check.True(read != null, "read");
                    V6ModelUnitSuites.AssertEndpoint(read!, "by identifier");
                    ApiEndpointConfig? byGuid = await db.Client.ApiEndpoints.GetByGuidAsync(cfg.GUID);
                    V6ModelUnitSuites.AssertEndpoint(byGuid!, "by guid");
                    List<ApiEndpointConfig> all = await db.Client.ApiEndpoints.GetAllAsync();
                    V6ModelUnitSuites.AssertEndpoint(all.Single(e => e.Identifier == "ep-full"), "get all");
                }),
                Case("EndpointDefaultsPersist", "An endpoint with default policies reads back with defaults (Cors inherits)", async db =>
                {
                    await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-default"));
                    ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-default");
                    V6ModelUnitSuites.AssertEndpointDefaults(read!, "defaults");
                }),
                Case("EndpointUpdate", "Updating an endpoint persists policy changes", async db =>
                {
                    await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep-up"));
                    ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-up");
                    V6ModelUnitSuites.PopulateEndpoint(read!);
                    await db.Client.ApiEndpoints.UpdateAsync(read!);
                    ApiEndpointConfig? updated = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-up");
                    V6ModelUnitSuites.AssertEndpoint(updated!, "after update");

                    updated!.RateLimit.PermitLimit = 9;
                    updated.Hosts.Add("third.example.com");
                    updated.Authentication.Jwt.RequiredClaims["tenant"] = "*";
                    await db.Client.ApiEndpoints.UpdateAsync(updated);
                    ApiEndpointConfig? again = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-up");
                    Check.Equal(9, again!.RateLimit.PermitLimit, "permit updated");
                    Check.Equal(3, again.Hosts.Count, "host added");
                    Check.Equal("*", again.Authentication.Jwt.RequiredClaims["tenant"], "claim added");
                }),
                Case("EndpointUpdateClearsPolicies", "Updating back to defaults clears stored policies, including Cors", async db =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("ep-clear");
                    V6ModelUnitSuites.PopulateEndpoint(cfg);
                    await db.Client.ApiEndpoints.CreateAsync(cfg);
                    ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-clear");
                    PolicyCloner.CopyEndpointPolicies(new EndpointPolicySet(), read!);
                    await db.Client.ApiEndpoints.UpdateAsync(read!);
                    ApiEndpointConfig? cleared = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-clear");
                    V6ModelUnitSuites.AssertEndpointDefaults(cleared!, "cleared");
                }),
                Case("EndpointNonPolicyFieldsIntact", "Policies coexist with the existing endpoint columns", async db =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("ep-mixed") { TimeoutMs = 4321, BlockHttp10 = true, MaxRetries = 2 };
                    V6ModelUnitSuites.PopulateEndpoint(cfg);
                    await db.Client.ApiEndpoints.CreateAsync(cfg);
                    ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-mixed");
                    Check.True(read!.TimeoutMs == 4321 && read.BlockHttp10 && read.MaxRetries == 2, "legacy columns");
                    V6ModelUnitSuites.AssertEndpoint(read, "policies");
                }),
                Case("OriginCreateRead", "Every origin policy field round-trips through create and read", async db =>
                {
                    OriginServerConfig cfg = new OriginServerConfig("o-full") { Hostname = "localhost", Port = 8001 };
                    V6ModelUnitSuites.PopulateOrigin(cfg);
                    await db.Client.OriginServers.CreateAsync(cfg);
                    OriginServerConfig? read = await db.Client.OriginServers.GetByIdentifierAsync("o-full");
                    V6ModelUnitSuites.AssertOrigin(read!, "by identifier");
                    Check.Equal(8001, read!.Port, "port intact");
                    List<OriginServerConfig> all = await db.Client.OriginServers.GetAllAsync();
                    V6ModelUnitSuites.AssertOrigin(all.Single(o => o.Identifier == "o-full"), "get all");
                }),
                Case("OriginUpdate", "Updating an origin persists policy changes and resets", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("o-up") { Hostname = "localhost", Port = 8001 });
                    OriginServerConfig? read = await db.Client.OriginServers.GetByIdentifierAsync("o-up");
                    V6ModelUnitSuites.AssertOriginDefaults(read!, "initial defaults");
                    V6ModelUnitSuites.PopulateOrigin(read!);
                    await db.Client.OriginServers.UpdateAsync(read!);
                    OriginServerConfig? updated = await db.Client.OriginServers.GetByIdentifierAsync("o-up");
                    V6ModelUnitSuites.AssertOrigin(updated!, "after update");
                    PolicyCloner.CopyOriginPolicies(new OriginPolicySet(), updated!);
                    await db.Client.OriginServers.UpdateAsync(updated!);
                    V6ModelUnitSuites.AssertOriginDefaults((await db.Client.OriginServers.GetByIdentifierAsync("o-up"))!, "after reset");
                }),
                Case("CredentialApiKeyEndpoints", "Credential.ApiKeyEndpoints round-trips through create, read, and update", async db =>
                {
                    UserMaster user = await db.Client.Users.CreateAsync(new UserMaster("keyowner"));
                    Credential cred = new Credential(user.GUID) { Name = "ci", ApiKeyEndpoints = new List<string> { "ep-1", "*" } };
                    await db.Client.Credentials.CreateAsync(cred);
                    Credential? read = await db.Client.Credentials.GetByGuidAsync(cred.GUID);
                    Check.Equal("ep-1|*", String.Join("|", read!.ApiKeyEndpoints), "created");
                    Credential? byToken = await db.Client.Credentials.ValidateBearerTokenAsync(cred.BearerToken);
                    Check.Equal("ep-1|*", String.Join("|", byToken!.ApiKeyEndpoints), "via token lookup");

                    read.ApiKeyEndpoints = new List<string> { "ep-2" };
                    await db.Client.Credentials.UpdateAsync(read);
                    Check.Equal("ep-2", String.Join("|", (await db.Client.Credentials.GetByGuidAsync(cred.GUID))!.ApiKeyEndpoints), "updated");

                    Credential? again = await db.Client.Credentials.GetByGuidAsync(cred.GUID);
                    again!.ApiKeyEndpoints = new List<string>();
                    await db.Client.Credentials.UpdateAsync(again);
                    Check.Equal(0, (await db.Client.Credentials.GetByGuidAsync(cred.GUID))!.ApiKeyEndpoints.Count, "cleared");
                }),
                Case("CredentialDefaultUnscoped", "A credential created without ApiKeyEndpoints reads back unscoped", async db =>
                {
                    UserMaster user = await db.Client.Users.CreateAsync(new UserMaster("plain"));
                    Credential cred = new Credential(user.GUID);
                    await db.Client.Credentials.CreateAsync(cred);
                    Credential? read = await db.Client.Credentials.GetByGuidAsync(cred.GUID);
                    Check.True(read!.ApiKeyEndpoints != null && read.ApiKeyEndpoints.Count == 0, "empty");
                    Check.False(ApiKeyAuthenticator.IsScopedTo(read, "ep-1"), "not usable as an API key");
                }),
                Case("LegacyEndpointRow", "An endpoint row without policies_json (pre-v6) loads default policies", async db =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("ep-legacy") { TimeoutMs = 1234 };
                    V6ModelUnitSuites.PopulateEndpoint(cfg);
                    await db.Client.ApiEndpoints.CreateAsync(cfg);
                    await ExecSqlAsync(db, "UPDATE api_endpoints SET policies_json = NULL");
                    ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-legacy");
                    Check.True(read != null, "row loads");
                    Check.Equal(1234, read!.TimeoutMs, "legacy columns intact");
                    V6ModelUnitSuites.AssertEndpointDefaults(read, "legacy");
                }),
                Case("LegacyOriginRow", "An origin row without policies_json (pre-v6) loads default policies", async db =>
                {
                    OriginServerConfig cfg = new OriginServerConfig("o-legacy") { Hostname = "localhost", Port = 8002 };
                    V6ModelUnitSuites.PopulateOrigin(cfg);
                    await db.Client.OriginServers.CreateAsync(cfg);
                    await ExecSqlAsync(db, "UPDATE origin_servers SET policies_json = NULL");
                    OriginServerConfig? read = await db.Client.OriginServers.GetByIdentifierAsync("o-legacy");
                    Check.Equal(8002, read!.Port, "legacy columns intact");
                    V6ModelUnitSuites.AssertOriginDefaults(read, "legacy");
                }),
                Case("LegacyCredentialRow", "A credential row without api_key_endpoints (pre-v6) loads unscoped", async db =>
                {
                    UserMaster user = await db.Client.Users.CreateAsync(new UserMaster("legacy"));
                    Credential cred = new Credential(user.GUID) { ApiKeyEndpoints = new List<string> { "*" } };
                    await db.Client.Credentials.CreateAsync(cred);
                    await ExecSqlAsync(db, "UPDATE credentials SET api_key_endpoints = NULL");
                    Credential? read = await db.Client.Credentials.GetByGuidAsync(cred.GUID);
                    Check.True(read != null && read.ApiKeyEndpoints.Count == 0, "unscoped");
                }),
                Case("CorruptPolicyJson", "Corrupt policies_json and api_key_endpoints load defaults instead of failing", async db =>
                {
                    ApiEndpointConfig ep = new ApiEndpointConfig("ep-corrupt");
                    V6ModelUnitSuites.PopulateEndpoint(ep);
                    await db.Client.ApiEndpoints.CreateAsync(ep);
                    OriginServerConfig o = new OriginServerConfig("o-corrupt") { Hostname = "localhost", Port = 8003 };
                    V6ModelUnitSuites.PopulateOrigin(o);
                    await db.Client.OriginServers.CreateAsync(o);
                    UserMaster user = await db.Client.Users.CreateAsync(new UserMaster("corrupt"));
                    Credential cred = new Credential(user.GUID) { ApiKeyEndpoints = new List<string> { "*" } };
                    await db.Client.Credentials.CreateAsync(cred);
                    await ExecSqlAsync(db, "UPDATE api_endpoints SET policies_json = '{not json'");
                    await ExecSqlAsync(db, "UPDATE origin_servers SET policies_json = '[1,2,3]'");
                    await ExecSqlAsync(db, "UPDATE credentials SET api_key_endpoints = 'garbage'");
                    V6ModelUnitSuites.AssertEndpointDefaults((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-corrupt"))!, "endpoint");
                    V6ModelUnitSuites.AssertOriginDefaults((await db.Client.OriginServers.GetByIdentifierAsync("o-corrupt"))!, "origin");
                    Check.Equal(0, (await db.Client.Credentials.GetByGuidAsync(cred.GUID))!.ApiKeyEndpoints.Count, "credential");
                }),
                Case("ReloadProjectsEndpointPolicies", "ConfigurationReloadService projects every endpoint policy onto the live ApiEndpoint", async db =>
                {
                    await SeedAsync(db, true);
                    SwitchboardSettings settings = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _Logging))
                    {
                        Check.True(await svc.ReloadAsync(), "changed");
                        ApiEndpoint ep = settings.Endpoints.Single(e => e.Identifier == "ep-live");
                        V6ModelUnitSuites.AssertEndpoint(ep, "live endpoint");
                        Check.True(ep.OriginServers.Contains("o1") && ep.OriginServers.Contains("o2"), "origins mapped");
                    }
                }),
                Case("ReloadProjectsOriginPolicies", "ConfigurationReloadService projects origin policies onto the live OriginServer", async db =>
                {
                    await SeedAsync(db, true);
                    SwitchboardSettings settings = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _Logging))
                    {
                        await svc.ReloadAsync();
                        V6ModelUnitSuites.AssertOrigin(settings.Origins.Single(o => o.Identifier == "o1"), "live origin");
                        V6ModelUnitSuites.AssertOriginDefaults(settings.Origins.Single(o => o.Identifier == "o2"), "default origin");
                    }
                }),
                Case("ReloadDetectsEndpointPolicyChange", "Reload reports a change when only an endpoint policy changes", async db =>
                {
                    await SeedAsync(db, false);
                    SwitchboardSettings settings = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _Logging))
                    {
                        Check.True(await svc.ReloadAsync(), "initial");
                        Check.False(await svc.ReloadAsync(), "no-op");
                        ApiEndpointConfig? cfg = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-live");
                        cfg!.Maintenance.Enabled = true;
                        await db.Client.ApiEndpoints.UpdateAsync(cfg);
                        Check.True(await svc.ReloadAsync(), "policy-only change detected");
                        Check.True(settings.Endpoints.Single(e => e.Identifier == "ep-live").Maintenance.Enabled, "projected");
                        Check.False(await svc.ReloadAsync(), "no-op again");

                        cfg.Authentication.Jwt.ClockSkewSeconds = 61;
                        await db.Client.ApiEndpoints.UpdateAsync(cfg);
                        Check.True(await svc.ReloadAsync(), "deeply nested change detected");
                        Check.Equal(61, settings.Endpoints.Single(e => e.Identifier == "ep-live").Authentication.Jwt.ClockSkewSeconds, "nested projected");

                        cfg.Cors = new CorsPolicy();
                        await db.Client.ApiEndpoints.UpdateAsync(cfg);
                        Check.True(await svc.ReloadAsync(), "cors inherit -> explicit detected");
                        Check.True(settings.Endpoints.Single(e => e.Identifier == "ep-live").Cors != null, "cors projected");
                    }
                }),
                Case("ReloadDetectsOriginPolicyChange", "Reload reports a change when only an origin policy changes", async db =>
                {
                    await SeedAsync(db, false);
                    SwitchboardSettings settings = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _Logging))
                    {
                        await svc.ReloadAsync();
                        Check.False(await svc.ReloadAsync(), "no-op");
                        OriginServerConfig? o = await db.Client.OriginServers.GetByIdentifierAsync("o1");
                        o!.Connection.MaxConnections = 12;
                        await db.Client.OriginServers.UpdateAsync(o);
                        Check.True(await svc.ReloadAsync(), "connection change detected");
                        Check.Equal(12, settings.Origins.Single(x => x.Identifier == "o1").Connection.MaxConnections, "projected");
                        o.HealthCheckRules.BodyContains = "UP";
                        await db.Client.OriginServers.UpdateAsync(o);
                        Check.True(await svc.ReloadAsync(), "health rule change detected");
                        Check.Equal("UP", settings.Origins.Single(x => x.Identifier == "o1").HealthCheckRules.BodyContains, "projected");
                    }
                }),
                Case("ReloadProjectionIsCopy", "Live policies are independent copies of the stored configuration", async db =>
                {
                    await SeedAsync(db, true);
                    SwitchboardSettings settings = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(settings, db.Client, _Logging))
                    {
                        await svc.ReloadAsync();
                        ApiEndpoint live = settings.Endpoints.Single(e => e.Identifier == "ep-live");
                        live.RateLimit.PermitLimit = 1;
                        live.Hosts.Clear();
                        ApiEndpointConfig? stored = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-live");
                        V6ModelUnitSuites.AssertEndpoint(stored!, "stored untouched");
                    }
                }),
                Case("FindPolicyProblems", "FindPolicyProblems prefixes endpoint and origin problems with identifiers", async db =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "bad-ep", OriginServers = new List<string> { "o1" } };
                    ep.PinningRules.Add(new PinningRule { KeyName = "x-t", Values = new List<string> { "a" }, Origin = "o9" });
                    OriginServer origin = new OriginServer { Identifier = "bad-origin" };
                    origin.HealthCheckRules.ExpectedStatusCodes = "nope";
                    List<string> problems = ConfigurationReloadService.FindPolicyProblems(new List<ApiEndpoint> { ep, null! }, new List<OriginServer> { origin, null! });
                    Check.True(problems.Any(p => p.StartsWith("endpoint 'bad-ep': ", StringComparison.Ordinal) && p.Contains("o9")), "endpoint problem: " + PolicyTestKit.Join(problems));
                    Check.True(problems.Any(p => p.StartsWith("origin 'bad-origin': ", StringComparison.Ordinal)), "origin problem");
                    Check.Equal(0, ConfigurationReloadService.FindPolicyProblems(null!, null!).Count, "nulls tolerated");
                    await Task.CompletedTask;
                }),
                Case("ImportCopiesEndpointPolicies", "SettingsImportService copies every endpoint policy into the database", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 9001 });
                    settings.Origins.Add(new OriginServer { Identifier = "o2", Hostname = "localhost", Port = 9002 });
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep-import", OriginServers = new List<string> { "o1", "o2" } };
                    V6ModelUnitSuites.PopulateEndpoint(ep);
                    settings.Endpoints.Add(ep);
                    settings.Endpoints.Add(new ApiEndpoint { Identifier = "ep-plain", OriginServers = new List<string> { "o1" } });
                    SettingsImportService svc = new SettingsImportService(settings, db.Client, _Logging);
                    await svc.ImportAsync();
                    V6ModelUnitSuites.AssertEndpoint((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-import"))!, "imported");
                    V6ModelUnitSuites.AssertEndpointDefaults((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-plain"))!, "plain imported");
                    ep.Hosts.Clear();
                    V6ModelUnitSuites.AssertEndpoint((await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-import"))!, "independent of settings object");
                }),
                Case("ImportCopiesOriginPolicies", "SettingsImportService copies origin policies into the database", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    OriginServer o = new OriginServer { Identifier = "o-import", Hostname = "localhost", Port = 9003 };
                    V6ModelUnitSuites.PopulateOrigin(o);
                    settings.Origins.Add(o);
                    settings.Origins.Add(new OriginServer { Identifier = "o-plain", Hostname = "localhost", Port = 9004 });
                    SettingsImportService svc = new SettingsImportService(settings, db.Client, _Logging);
                    await svc.ImportAsync();
                    V6ModelUnitSuites.AssertOrigin((await db.Client.OriginServers.GetByIdentifierAsync("o-import"))!, "imported");
                    V6ModelUnitSuites.AssertOriginDefaults((await db.Client.OriginServers.GetByIdentifierAsync("o-plain"))!, "plain imported");
                }),
                Case("ImportThenReload", "Imported policies survive a full import-then-reload cycle", async db =>
                {
                    SwitchboardSettings source = new SwitchboardSettings();
                    OriginServer o1 = new OriginServer { Identifier = "o1", Hostname = "localhost", Port = 9001 };
                    V6ModelUnitSuites.PopulateOrigin(o1);
                    source.Origins.Add(o1);
                    source.Origins.Add(new OriginServer { Identifier = "o2", Hostname = "localhost", Port = 9002 });
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep-cycle", OriginServers = new List<string> { "o1", "o2" } };
                    V6ModelUnitSuites.PopulateEndpoint(ep);
                    source.Endpoints.Add(ep);
                    await new SettingsImportService(source, db.Client, _Logging).ImportAsync();

                    SwitchboardSettings live = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(live, db.Client, _Logging))
                    {
                        await svc.ReloadAsync();
                        V6ModelUnitSuites.AssertEndpoint(live.Endpoints.Single(e => e.Identifier == "ep-cycle"), "reloaded endpoint");
                        V6ModelUnitSuites.AssertOrigin(live.Origins.Single(x => x.Identifier == "o1"), "reloaded origin");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: SuiteId, displayName: "v6 Policy Persistence (SQLite)", cases: cases);
        }

        #region Private-Methods

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static async Task SeedAsync(TempDatabase db, bool populate)
        {
            OriginServerConfig o1 = new OriginServerConfig("o1") { Hostname = "localhost", Port = 9001 };
            if (populate) V6ModelUnitSuites.PopulateOrigin(o1);
            o1 = await db.Client.OriginServers.CreateAsync(o1).ConfigureAwait(false);
            OriginServerConfig o2 = await db.Client.OriginServers.CreateAsync(new OriginServerConfig("o2") { Hostname = "localhost", Port = 9002 }).ConfigureAwait(false);

            ApiEndpointConfig ep = new ApiEndpointConfig("ep-live") { LoadBalancingMode = "RoundRobin" };
            if (populate) V6ModelUnitSuites.PopulateEndpoint(ep);
            ep = await db.Client.ApiEndpoints.CreateAsync(ep).ConfigureAwait(false);
            await db.Client.EndpointRoutes.CreateAsync(new EndpointRoute("ep-live", "GET", "/live", requiresAuthentication: false) { EndpointGUID = ep.GUID }).ConfigureAwait(false);
            await db.Client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("ep-live", "o1", 0) { EndpointGUID = ep.GUID, OriginGUID = o1.GUID }).ConfigureAwait(false);
            await db.Client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("ep-live", "o2", 1) { EndpointGUID = ep.GUID, OriginGUID = o2.GUID }).ConfigureAwait(false);
        }

        private static async Task ExecSqlAsync(TempDatabase db, string sql)
        {
            using (SqliteConnection conn = new SqliteConnection("Data Source=" + db.DbPath + ";Pooling=False"))
            {
                await conn.OpenAsync().ConfigureAwait(false);
                using (SqliteCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    int rows = await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                    Check.True(rows > 0, "SQL affected rows: " + sql);
                }
            }
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: SuiteId,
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
                    }
                });
        }

        #endregion
    }
}
