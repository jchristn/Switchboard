namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Integration suites for the v6 management API surface: policy validation on endpoint and origin
    /// create/update (400 with a descriptive message), policy round-trips, credential API-key scopes,
    /// global settings masking/validation/hot-apply, the <c>/config/validate</c> policy checks, the
    /// OpenAPI policy schemas, and policies created through the API taking effect on the proxy after the
    /// configuration reload monitor picks them up. Each case boots its own management-enabled harness.
    /// </summary>
    public static class V6ManagementIntegrationSuites
    {
        #region Private-Members

        private const string ValidationSuiteId = "V6Int_MgmtPolicyValidation";
        private const string SettingsSuiteId = "V6Int_MgmtSettings";
        private const string ReloadSuiteId = "V6Int_MgmtReload";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";
        private const string AffinitySecret = "affinity-secret-for-v6-integration-tests";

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
        /// All management integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { ValidationSuite(), SettingsSuite(), ReloadSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Endpoint/origin/credential policy validation and round-trip suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ValidationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                InvalidEndpoint("BadCidr", "IP filter with an invalid CIDR", e =>
                {
                    e.IpFilter = new IpFilterPolicy { Enabled = true, Cidrs = new List<string> { "10.0.0.0/99" } };
                }, "IP filter entry"),

                InvalidEndpoint("BadCidrText", "IP filter with a non-address entry", e =>
                {
                    e.IpFilter = new IpFilterPolicy { Enabled = true, Cidrs = new List<string> { "not-an-ip" } };
                }, "not a valid address or CIDR"),

                InvalidEndpoint("BadRegex", "match condition with an invalid regular expression", e =>
                {
                    e.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Tenant", MatchConditionOperatorEnum.Regex, "([unclosed") };
                }, "invalid regular expression"),

                InvalidEndpoint("MatchConditionMissingValue", "Equals match condition without a value", e =>
                {
                    e.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Tenant", MatchConditionOperatorEnum.Equals, null) };
                }, "requires a value"),

                InvalidEndpoint("ProtectedHeaderRule", "header rule targeting Transfer-Encoding", e =>
                {
                    e.HeaderRules = new List<HeaderRule> { new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "Transfer-Encoding", "chunked") };
                }, "protected"),

                InvalidEndpoint("ProtectedHeaderRuleConnection", "response header rule targeting Connection", e =>
                {
                    e.HeaderRules = new List<HeaderRule> { new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, "Connection") };
                }, "protected"),

                InvalidEndpoint("HeaderRuleUnknownVariable", "header rule with an unknown template variable", e =>
                {
                    e.HeaderRules = new List<HeaderRule> { new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Thing", "{no_such_variable}") };
                }, "unknown template variable"),

                InvalidEndpoint("HeaderRuleBadName", "header rule with an invalid header name", e =>
                {
                    e.HeaderRules = new List<HeaderRule> { new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "Bad Name", "v") };
                }, "invalid header name"),

                InvalidEndpoint("JwtShortSecret", "JWT with a SigningKey shorter than 32 bytes", e =>
                {
                    e.Authentication.Jwt = new JwtAuthSettings { Enabled = true, SigningKey = "too-short" };
                }, "at least 32 bytes"),

                InvalidEndpoint("JwtNoKeySource", "JWT enabled without SigningKey or JwksUrl", e =>
                {
                    e.Authentication.Jwt = new JwtAuthSettings { Enabled = true };
                }, "requires JwksUrl or SigningKey"),

                InvalidEndpoint("JwtBadJwksUrl", "JWT with a non-http JwksUrl", e =>
                {
                    e.Authentication.Jwt = new JwtAuthSettings { Enabled = true, JwksUrl = "ftp://keys.example.com/jwks" };
                }, "absolute http or https URL"),

                InvalidEndpoint("JwtBadBase64", "JWT with an invalid base64: SigningKey", e =>
                {
                    e.Authentication.Jwt = new JwtAuthSettings { Enabled = true, SigningKey = "base64:%%%not-base64%%%" };
                }, "not valid Base64"),

                InvalidEndpoint("JwtAlgNone", "JWT allowing algorithm none", e =>
                {
                    e.Authentication.Jwt = new JwtAuthSettings { Enabled = true, SigningKey = new string('k', 40), AllowedAlgorithms = new List<string> { "none" } };
                }, "cannot be allowed"),

                InvalidEndpoint("JwtForwardProtectedHeader", "JWT forwarding a claim into a protected header", e =>
                {
                    e.Authentication.Jwt = new JwtAuthSettings { Enabled = true, SigningKey = new string('k', 40), ForwardClaims = new Dictionary<string, string> { { "sub", "Content-Length" } } };
                }, "protected header"),

                InvalidEndpoint("CorsCredentialsWithStar", "CORS AllowCredentials combined with '*'", e =>
                {
                    e.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "*" }, AllowCredentials = true };
                }, "AllowCredentials"),

                InvalidEndpoint("CorsOriginWithoutScheme", "CORS origin without a scheme", e =>
                {
                    e.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "app.example.com" } };
                }, "must include a scheme"),

                InvalidEndpoint("ApiKeyTooShort", "static API key shorter than 16 characters", e =>
                {
                    e.Authentication.ApiKey = new ApiKeyAuthSettings { Enabled = true, Keys = new List<StaticApiKey> { new StaticApiKey("short", "abc") } };
                }, "at least 16 characters"),

                InvalidEndpoint("ApiKeyBadHash", "static API key with a malformed KeySha256", e =>
                {
                    e.Authentication.ApiKey = new ApiKeyAuthSettings { Enabled = true, Keys = new List<StaticApiKey> { new StaticApiKey { Name = "h", KeySha256 = "abc123" } } };
                }, "64 hexadecimal"),

                InvalidEndpoint("ApiKeyNoSource", "API key auth with no keys and the credential store disabled", e =>
                {
                    e.Authentication.ApiKey = new ApiKeyAuthSettings { Enabled = true, UseCredentialStore = false };
                }, "no keys are configured"),

                InvalidEndpoint("BadHost", "host pattern containing a path", e =>
                {
                    e.Hosts = new List<string> { "api.example.com/path" };
                }, "is not valid"),

                InvalidEndpoint("RateLimitHeaderWithoutKeyName", "header-keyed rate limit without KeyName", e =>
                {
                    e.RateLimit = new RateLimitPolicy { Enabled = true, KeySource = RequestKeySourceEnum.Header };
                }, "requires KeyName"),

                InvalidEndpoint("RetryCodeOutOfRange", "retry status code 700", e =>
                {
                    e.RetryPolicy = new RetryPolicy { RetryOnStatusCodes = new List<int> { 700 } };
                }, "not a valid HTTP status code"),

                InvalidEndpoint("MaintenanceBodyUnknownVariable", "maintenance body with an unknown variable", e =>
                {
                    e.Maintenance = new MaintenancePolicy { Enabled = true, Body = "down {bogus}" };
                }, "Maintenance body"),

                InvalidEndpoint("AffinityGlobalKey", "affinity keyed on Global", e =>
                {
                    e.Affinity = new AffinityPolicy { KeySource = RequestKeySourceEnum.Global };
                }, "Global"),

                MgmtCase(ValidationSuiteId, "MultipleProblemsReported", "Every problem is reported in a single 400 message", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-multi");
                    e.IpFilter = new IpFilterPolicy { Enabled = true, Cidrs = new List<string> { "999.1.1.1" } };
                    e.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Query, "q", MatchConditionOperatorEnum.Regex, "(") };
                    e.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "*" }, AllowCredentials = true };
                    V6Response r = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(400, r.Status, "status");
                    string d = Description(r);
                    Check.Contains(d, "Invalid endpoint policies", "prefix");
                    Check.Contains(d, "IP filter entry", "CIDR problem");
                    Check.Contains(d, "invalid regular expression", "regex problem");
                    Check.Contains(d, "AllowCredentials", "CORS problem");
                    Check.True(d.Split(';').Length >= 3, "problems joined with '; '");
                }),

                MgmtCase(ValidationSuiteId, "InvalidCreateNotPersisted", "A rejected endpoint create stores nothing", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-not-stored");
                    e.IpFilter = new IpFilterPolicy { Enabled = true, Cidrs = new List<string> { "bogus" } };
                    V6Response r = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(400, r.Status, "status");
                    V6Response g = await Mgmt(h, "GET", "/endpoints/" + e.GUID, null).ConfigureAwait(false);
                    Check.Equal(404, g.Status, "not stored");
                }),

                MgmtCase(ValidationSuiteId, "InvalidUpdateKeepsStored", "A rejected endpoint update leaves the stored endpoint unchanged", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-upd-keep");
                    e.IpFilter = new IpFilterPolicy { Enabled = true, Cidrs = new List<string> { "10.0.0.0/8" } };
                    Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false)).Status, "create");
                    e.IpFilter.Cidrs = new List<string> { "10.0.0.0/8", "nope/33" };
                    e.Name = "changed";
                    V6Response u = await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false);
                    Check.Equal(400, u.Status, "update status");
                    Check.Contains(Description(u), "nope/33", "offending entry named");
                    ApiEndpointConfig stored = await GetEndpoint(h, e.GUID).ConfigureAwait(false);
                    Check.Equal(1, stored.IpFilter.Cidrs.Count, "CIDRs unchanged");
                    Check.True(stored.Name != "changed", "name unchanged");
                }),

                MgmtCase(ValidationSuiteId, "UpdateInvalidPolicy", "Updating an endpoint with an invalid regex returns 400", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-upd-regex");
                    Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false)).Status, "create");
                    e.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Query, "q", MatchConditionOperatorEnum.Regex, "[") };
                    V6Response u = await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false);
                    Check.Equal(400, u.Status, "status");
                    Check.Contains(Description(u), "invalid regular expression", "message");
                }),

                MgmtCase(ValidationSuiteId, "CreatePinningUnboundAllowed", "On create (no bindings yet) a pinning rule to any origin is accepted", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-pin-create");
                    e.PinningRules = new List<PinningRule> { Pin("Server 2") };
                    V6Response r = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(201, r.Status, "status: " + r.Body);
                }),

                MgmtCase(ValidationSuiteId, "UpdatePinningUnbound", "On update a pinning rule to an origin not bound to the endpoint is rejected; a bound one is accepted", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-pin-update");
                    Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false)).Status, "create");
                    V6Response m = await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = e.Identifier, EndpointGUID = e.GUID, OriginIdentifier = "Server 1", OriginGUID = OriginGuid("Server 1") }).ConfigureAwait(false);
                    Check.Equal(201, m.Status, "mapping: " + m.Body);

                    e.PinningRules = new List<PinningRule> { Pin("Server 2") };
                    V6Response bad = await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false);
                    Check.Equal(400, bad.Status, "unbound status");
                    Check.Contains(Description(bad), "not bound to this endpoint", "message");

                    e.PinningRules = new List<PinningRule> { Pin("Server 1") };
                    V6Response ok = await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false);
                    Check.Equal(200, ok.Status, "bound status: " + ok.Body);
                    ApiEndpointConfig stored = await GetEndpoint(h, e.GUID).ConfigureAwait(false);
                    Check.Equal(1, stored.PinningRules.Count, "pinning persisted");
                    Check.Equal("Server 1", stored.PinningRules[0].Origin, "pinning origin");
                }),

                MgmtCase(ValidationSuiteId, "PinningNeedsValues", "A pinning rule without values is rejected", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-pin-novalues");
                    PinningRule p = Pin("Server 1");
                    p.Values = new List<string>();
                    e.PinningRules = new List<PinningRule> { p };
                    V6Response r = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(400, r.Status, "status");
                    Check.Contains(Description(r), "at least one value", "message");
                }),

                MgmtCase(ValidationSuiteId, "ValidPoliciesRoundTrip", "Valid policies on create round-trip through GET", async h =>
                {
                    ApiEndpointConfig e = FullPolicyEndpoint("v6-roundtrip");
                    V6Response c = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(201, c.Status, "create: " + c.Body);
                    AssertFullPolicies(await GetEndpoint(h, e.GUID).ConfigureAwait(false));
                }),

                MgmtCase(ValidationSuiteId, "UpdatePoliciesRoundTrip", "Policies added on update round-trip through GET and list", async h =>
                {
                    ApiEndpointConfig plain = NewEndpoint("v6-roundtrip-upd");
                    Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", plain).ConfigureAwait(false)).Status, "create");
                    ApiEndpointConfig e = FullPolicyEndpoint("v6-roundtrip-upd");
                    V6Response u = await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false);
                    Check.Equal(200, u.Status, "update: " + u.Body);
                    AssertFullPolicies(await GetEndpoint(h, e.GUID).ConfigureAwait(false));

                    V6Response list = await Mgmt(h, "GET", "/endpoints?maxResults=1000", null).ConfigureAwait(false);
                    List<ApiEndpointConfig> all = JsonSerializer.Deserialize<EnumerationResult<ApiEndpointConfig>>(list.Body, _Json)!.Objects;
                    AssertFullPolicies(all.First(x => x.Identifier == "v6-roundtrip-upd"));
                }),

                MgmtCase(ValidationSuiteId, "ClearPoliciesOnUpdate", "Updating with default policies clears previously stored ones", async h =>
                {
                    ApiEndpointConfig e = FullPolicyEndpoint("v6-clear");
                    Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false)).Status, "create");
                    ApiEndpointConfig plain = NewEndpoint("v6-clear");
                    Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + plain.GUID, plain).ConfigureAwait(false)).Status, "update");
                    ApiEndpointConfig stored = await GetEndpoint(h, plain.GUID).ConfigureAwait(false);
                    Check.False(stored.RateLimit.Enabled, "rate limit cleared");
                    Check.True(stored.Cors == null, "CORS back to inherit (null)");
                    Check.Equal(0, stored.HeaderRules.Count, "header rules cleared");
                    Check.False(stored.Authentication.Jwt.Enabled, "JWT cleared");
                }),

                InvalidOrigin("OriginBadStatusText", "ExpectedStatusCodes 'abc'", "abc"),
                InvalidOrigin("OriginStatusOutOfRange", "ExpectedStatusCodes '700'", "700"),
                InvalidOrigin("OriginStatusBelowRange", "ExpectedStatusCodes '99'", "99"),
                InvalidOrigin("OriginReversedRange", "ExpectedStatusCodes '300-200'", "300-200"),
                InvalidOrigin("OriginBadRangeEnd", "ExpectedStatusCodes '200-'", "200-"),

                MgmtCase(ValidationSuiteId, "OriginEmptyStatusCodesAllowed", "Empty/whitespace ExpectedStatusCodes means default and is accepted", async h =>
                {
                    OriginServerConfig o = NewOrigin("v6-origin-empty");
                    o.HealthCheckRules.ExpectedStatusCodes = "  ";
                    V6Response r = await Mgmt(h, "POST", "/origins", o).ConfigureAwait(false);
                    Check.Equal(201, r.Status, "status: " + r.Body);
                }),

                MgmtCase(ValidationSuiteId, "OriginBadHealthHeader", "An invalid health-check header name is rejected", async h =>
                {
                    OriginServerConfig o = NewOrigin("v6-origin-hdr");
                    o.HealthCheckRules.Headers = new Dictionary<string, string> { { "Bad Header", "x" } };
                    V6Response r = await Mgmt(h, "POST", "/origins", o).ConfigureAwait(false);
                    Check.Equal(400, r.Status, "status");
                    Check.Contains(Description(r), "Invalid origin policies", "prefix");
                    Check.Contains(Description(r), "not a valid header name", "message");
                }),

                MgmtCase(ValidationSuiteId, "OriginBadHostHeader", "A health-check HostHeader containing a space is rejected", async h =>
                {
                    OriginServerConfig o = NewOrigin("v6-origin-host");
                    o.HealthCheckRules.HostHeader = "bad host";
                    V6Response r = await Mgmt(h, "POST", "/origins", o).ConfigureAwait(false);
                    Check.Equal(400, r.Status, "status");
                    Check.Contains(Description(r), "HostHeader", "message");
                }),

                MgmtCase(ValidationSuiteId, "OriginUpdateInvalid", "Updating an origin with invalid ExpectedStatusCodes returns 400 and keeps the stored rules", async h =>
                {
                    OriginServerConfig o = NewOrigin("v6-origin-upd");
                    o.HealthCheckRules.ExpectedStatusCodes = "200";
                    Check.Equal(201, (await Mgmt(h, "POST", "/origins", o).ConfigureAwait(false)).Status, "create");
                    o.HealthCheckRules.ExpectedStatusCodes = "2xx";
                    V6Response u = await Mgmt(h, "PUT", "/origins/" + o.GUID, o).ConfigureAwait(false);
                    Check.Equal(400, u.Status, "status");
                    Check.Contains(Description(u), "ExpectedStatusCodes", "message");
                    V6Response g = await Mgmt(h, "GET", "/origins/" + o.GUID, null).ConfigureAwait(false);
                    OriginServerConfig stored = JsonSerializer.Deserialize<OriginServerConfig>(g.Body, _Json)!;
                    Check.Equal("200", stored.HealthCheckRules.ExpectedStatusCodes, "stored rules unchanged");
                }),

                MgmtCase(ValidationSuiteId, "OriginHealthRulesRoundTrip", "Origin HealthCheckRules and Connection settings round-trip on create and update", async h =>
                {
                    OriginServerConfig o = NewOrigin("v6-origin-rt");
                    o.HealthCheckRules = new HealthCheckRules
                    {
                        ExpectedStatusCodes = "200-299,301",
                        BodyContains = "OK",
                        Headers = new Dictionary<string, string> { { "X-Probe", "1" } },
                        HostHeader = "health.example.test",
                        Port = 9999,
                        TimeoutMs = 2500
                    };
                    V6Response c = await Mgmt(h, "POST", "/origins", o).ConfigureAwait(false);
                    Check.Equal(201, c.Status, "create: " + c.Body);
                    OriginServerConfig stored = JsonSerializer.Deserialize<OriginServerConfig>((await Mgmt(h, "GET", "/origins/" + o.GUID, null).ConfigureAwait(false)).Body, _Json)!;
                    Check.Equal("200-299,301", stored.HealthCheckRules.ExpectedStatusCodes, "status codes");
                    Check.Equal("OK", stored.HealthCheckRules.BodyContains, "body contains");
                    Check.Equal("1", stored.HealthCheckRules.Headers["X-Probe"], "headers");
                    Check.Equal("health.example.test", stored.HealthCheckRules.HostHeader, "host header");
                    Check.Equal(9999, stored.HealthCheckRules.Port, "port");
                    Check.Equal(2500, stored.HealthCheckRules.TimeoutMs, "timeout");

                    o.HealthCheckRules.ExpectedStatusCodes = "204";
                    o.HealthCheckRules.BodyContains = null;
                    Check.Equal(200, (await Mgmt(h, "PUT", "/origins/" + o.GUID, o).ConfigureAwait(false)).Status, "update");
                    stored = JsonSerializer.Deserialize<OriginServerConfig>((await Mgmt(h, "GET", "/origins/" + o.GUID, null).ConfigureAwait(false)).Body, _Json)!;
                    Check.Equal("204", stored.HealthCheckRules.ExpectedStatusCodes, "updated status codes");
                    Check.True(stored.HealthCheckRules.BodyContains == null, "body contains cleared");
                }),

                MgmtCase(ValidationSuiteId, "CredentialApiKeyEndpointsRoundTrip", "Credential ApiKeyEndpoints round-trip on create, get, and update", async h =>
                {
                    string user = "v6-cred-user";
                    V6Response u = await Mgmt(h, "POST", "/users", new { Username = user, Email = user + "@example.com", FirstName = "A", LastName = "B", Active = true, IsAdmin = false }).ConfigureAwait(false);
                    Check.Equal(201, u.Status, "user");
                    string userGuid = JsonSerializer.Deserialize<GuidRef>(u.Body, _Json)!.GUID;

                    V6Response c = await Mgmt(h, "POST", "/credentials", new { UserGUID = userGuid, Name = "scoped", Active = true, ApiKeyEndpoints = new List<string> { "test-endpoint", "other" } }).ConfigureAwait(false);
                    Check.Equal(201, c.Status, "create: " + c.Body);
                    CredentialView created = JsonSerializer.Deserialize<CredentialView>(c.Body, _Json)!;
                    Check.Equal(2, created.ApiKeyEndpoints.Count, "created scopes");

                    CredentialView got = JsonSerializer.Deserialize<CredentialView>((await Mgmt(h, "GET", "/credentials/" + created.GUID, null).ConfigureAwait(false)).Body, _Json)!;
                    Check.True(got.ApiKeyEndpoints.SequenceEqual(new[] { "test-endpoint", "other" }), "GET scopes");

                    V6Response up = await Mgmt(h, "PUT", "/credentials/" + created.GUID, new { UserGUID = userGuid, Name = "scoped", Active = true, BearerToken = created.BearerToken, ApiKeyEndpoints = new List<string> { "*" } }).ConfigureAwait(false);
                    Check.Equal(200, up.Status, "update: " + up.Body);
                    got = JsonSerializer.Deserialize<CredentialView>((await Mgmt(h, "GET", "/credentials/" + created.GUID, null).ConfigureAwait(false)).Body, _Json)!;
                    Check.True(got.ApiKeyEndpoints.SequenceEqual(new[] { "*" }), "updated scopes");
                }),

                MgmtCase(ValidationSuiteId, "CredentialDefaultNoScopes", "A credential created without ApiKeyEndpoints has an empty list", async h =>
                {
                    V6Response u = await Mgmt(h, "POST", "/users", new { Username = "v6-cred-plain", Email = "p@example.com", FirstName = "A", LastName = "B", Active = true, IsAdmin = false }).ConfigureAwait(false);
                    string userGuid = JsonSerializer.Deserialize<GuidRef>(u.Body, _Json)!.GUID;
                    V6Response c = await Mgmt(h, "POST", "/credentials", new { UserGUID = userGuid, Name = "plain", Active = true }).ConfigureAwait(false);
                    Check.Equal(201, c.Status, "create");
                    CredentialView created = JsonSerializer.Deserialize<CredentialView>(c.Body, _Json)!;
                    CredentialView got = JsonSerializer.Deserialize<CredentialView>((await Mgmt(h, "GET", "/credentials/" + created.GUID, null).ConfigureAwait(false)).Body, _Json)!;
                    Check.Equal(0, got.ApiKeyEndpoints.Count, "no scopes");
                }),

                MgmtCase(ValidationSuiteId, "ValidateReportsEndpointPolicy", "POST /config/validate reports InvalidEndpointPolicy for a posted endpoint", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-val-ep");
                    e.IpFilter = new IpFilterPolicy { Enabled = true, Cidrs = new List<string> { "300.0.0.1" } };
                    ValidationResult v = await Validate(h, new
                    {
                        Endpoints = new List<ApiEndpointConfig> { e },
                        Origins = new List<OriginServerConfig> { NewOrigin("v6-val-o") },
                        Routes = new List<object> { new { EndpointIdentifier = e.Identifier, HttpMethod = "GET", UrlPattern = "/x" } },
                        Mappings = new List<object> { new { EndpointIdentifier = e.Identifier, OriginIdentifier = "v6-val-o" } }
                    }).ConfigureAwait(false);
                    Check.False(v.Valid, "invalid");
                    ValidationIssue? issue = v.Errors.FirstOrDefault(x => x.Code == "InvalidEndpointPolicy");
                    Check.True(issue != null, "InvalidEndpointPolicy reported");
                    Check.Contains(issue!.Message, "300.0.0.1", "message names the entry");
                    Check.Equal("v6-val-ep", issue.Endpoint, "endpoint field");
                }),

                MgmtCase(ValidationSuiteId, "ValidateReportsUnboundPinning", "POST /config/validate checks pinning targets against posted mappings", async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("v6-val-pin");
                    e.PinningRules = new List<PinningRule> { Pin("v6-val-other") };
                    ValidationResult v = await Validate(h, new
                    {
                        Endpoints = new List<ApiEndpointConfig> { e },
                        Origins = new List<OriginServerConfig> { NewOrigin("v6-val-o"), NewOrigin("v6-val-other", 9102) },
                        Routes = new List<object> { new { EndpointIdentifier = e.Identifier, HttpMethod = "GET", UrlPattern = "/x" } },
                        Mappings = new List<object> { new { EndpointIdentifier = e.Identifier, OriginIdentifier = "v6-val-o" } }
                    }).ConfigureAwait(false);
                    Check.True(v.Errors.Any(x => x.Code == "InvalidEndpointPolicy" && x.Message.Contains("not bound")), "unbound pinning reported");
                }),

                MgmtCase(ValidationSuiteId, "ValidateReportsOriginPolicy", "POST /config/validate reports InvalidOriginPolicy for a posted origin", async h =>
                {
                    OriginServerConfig o = NewOrigin("v6-val-origin");
                    o.HealthCheckRules.ExpectedStatusCodes = "abc";
                    ApiEndpointConfig e = NewEndpoint("v6-val-ep2");
                    ValidationResult v = await Validate(h, new
                    {
                        Endpoints = new List<ApiEndpointConfig> { e },
                        Origins = new List<OriginServerConfig> { o },
                        Routes = new List<object> { new { EndpointIdentifier = e.Identifier, HttpMethod = "GET", UrlPattern = "/x" } },
                        Mappings = new List<object> { new { EndpointIdentifier = e.Identifier, OriginIdentifier = o.Identifier } }
                    }).ConfigureAwait(false);
                    Check.False(v.Valid, "invalid");
                    ValidationIssue? issue = v.Errors.FirstOrDefault(x => x.Code == "InvalidOriginPolicy");
                    Check.True(issue != null, "InvalidOriginPolicy reported");
                    Check.Equal("v6-val-origin", issue!.Origin, "origin field");
                    Check.Contains(issue.Message, "ExpectedStatusCodes", "message");
                }),

                MgmtCase(ValidationSuiteId, "ValidateCleanPolicies", "POST /config/validate reports no policy errors for valid policies", async h =>
                {
                    ApiEndpointConfig e = FullPolicyEndpoint("v6-val-clean");
                    OriginServerConfig o = NewOrigin("v6-val-clean-o");
                    o.HealthCheckRules.ExpectedStatusCodes = "200-299";
                    ValidationResult v = await Validate(h, new
                    {
                        Endpoints = new List<ApiEndpointConfig> { e },
                        Origins = new List<OriginServerConfig> { o },
                        Routes = new List<object> { new { EndpointIdentifier = e.Identifier, HttpMethod = "GET", UrlPattern = "/x" } },
                        Mappings = new List<object> { new { EndpointIdentifier = e.Identifier, OriginIdentifier = o.Identifier } }
                    }).ConfigureAwait(false);
                    Check.False(v.Errors.Any(x => x.Code == "InvalidEndpointPolicy" || x.Code == "InvalidOriginPolicy"),
                        "no policy errors: " + String.Join(" | ", v.Errors.Select(x => x.Message)));
                }),

                MgmtCase(ValidationSuiteId, "OpenApiPolicySchemas", "The management OpenAPI document contains every policy schema", async h =>
                {
                    using (JsonDocument doc = await OpenApi(h).ConfigureAwait(false))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        foreach (Type t in PolicySchemaBuilder.PolicyTypes)
                            Check.True(schemas.TryGetProperty(t.Name, out _), "schema " + t.Name + " present");
                        JsonElement headerRule = schemas.GetProperty("HeaderRule").GetProperty("properties");
                        Check.True(headerRule.TryGetProperty("Phase", out _), "HeaderRule.Phase");
                        Check.True(headerRule.TryGetProperty("Action", out _), "HeaderRule.Action");
                        JsonElement rate = schemas.GetProperty("RateLimitPolicy").GetProperty("properties");
                        Check.True(rate.TryGetProperty("PermitLimit", out _), "RateLimitPolicy.PermitLimit");
                        Check.True(rate.TryGetProperty("KeySource", out _), "RateLimitPolicy.KeySource");
                    }
                }, s => s.OpenApi.Enable = false),

                MgmtCase(ValidationSuiteId, "OpenApiEndpointPolicyProperties", "ApiEndpointConfig, OriginServerConfig and Credential schemas expose the v6 policy properties", async h =>
                {
                    using (JsonDocument doc = await OpenApi(h).ConfigureAwait(false))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        JsonElement ep = schemas.GetProperty("ApiEndpointConfig").GetProperty("properties");
                        foreach (string p in new[] { "Hosts", "MatchConditions", "HeaderRules", "RateLimit", "Cors", "Affinity", "Authentication", "IpFilter", "Maintenance", "RetryPolicy", "Timeouts", "PinningRules" })
                            Check.True(ep.TryGetProperty(p, out _), "ApiEndpointConfig." + p);
                        JsonElement origin = schemas.GetProperty("OriginServerConfig").GetProperty("properties");
                        Check.True(origin.TryGetProperty("HealthCheckRules", out _), "OriginServerConfig.HealthCheckRules");
                        Check.True(origin.TryGetProperty("Connection", out _), "OriginServerConfig.Connection");
                        JsonElement cred = schemas.GetProperty("Credential").GetProperty("properties");
                        Check.True(cred.TryGetProperty("ApiKeyEndpoints", out _), "Credential.ApiKeyEndpoints");
                    }
                }, s => s.OpenApi.Enable = false),

                MgmtCase(ValidationSuiteId, "OpenApiBasePathWithGatewayDocument", "With the gateway OpenAPI document at /openapi.json, the management document is served under the base path and the root stays the gateway's", async h =>
                {
                    V6Response mgmt = await Send(h, "GET", "/_sb/v1.0/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, mgmt.Status, "management document under base path");
                    Check.True(IsManagementDocument(mgmt.Body), "base path serves the management document");
                    V6Response root = await Send(h, "GET", "/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, root.Status, "root document");
                    Check.False(IsManagementDocument(root.Body), "root serves the gateway document, not the management one");
                }, s => s.OpenApi.Enable = true),

                MgmtCase(ValidationSuiteId, "OpenApiBothPathsWithoutGatewayDocument", "With the gateway OpenAPI document disabled, the management document is served at the base path and at /openapi.json", async h =>
                {
                    V6Response mgmt = await Send(h, "GET", "/_sb/v1.0/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, mgmt.Status, "base path status");
                    Check.True(IsManagementDocument(mgmt.Body), "base path document");
                    V6Response root = await Send(h, "GET", "/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, root.Status, "root status");
                    Check.True(IsManagementDocument(root.Body), "root document");
                }, s => s.OpenApi.Enable = false),

                MgmtCase(ValidationSuiteId, "OpenApiBasePathCors", "The base-path management document keeps permissive CORS for the dashboard API Explorer", async h =>
                {
                    V6Response r = await Send(h, "GET", "/_sb/v1.0/openapi.json", null, "Origin", "http://dashboard.example:3000").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("*", r.Header("Access-Control-Allow-Origin"), "ACAO");
                }, s => s.OpenApi.Enable = true),

                MgmtCase(ValidationSuiteId, "OpenApiBasePathNoAuth", "The base-path management document does not require a token", async h =>
                {
                    V6Response r = await Send(h, "GET", "/_sb/v1.0/openapi.json", null).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "anonymous status");
                }, s => s.OpenApi.Enable = false),

                MgmtCase(ValidationSuiteId, "SwaggerBasePathPointsAtBasePathDocument", "The base-path Swagger UI loads the base-path management document", async h =>
                {
                    V6Response r = await Send(h, "GET", "/_sb/v1.0/swagger", null).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "swagger status");
                    Check.True(r.Body.Contains("/_sb/v1.0/openapi.json"), "swagger references the base-path document");
                }, s => s.OpenApi.Enable = true)
            };

            return new TestSuiteDescriptor(
                suiteId: ValidationSuiteId,
                displayName: "v6 integration: management API policy validation and round-trips",
                cases: cases);
        }

        /// <summary>
        /// Global settings suite (masking, validation, hot-apply observed through the proxy).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor SettingsSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: SettingsSuiteId,
                displayName: "v6 integration: management API global settings",
                cases: new List<TestCaseDescriptor>
                {
                    MgmtCase(SettingsSuiteId, "AffinitySecretMasked", "GET /settings masks AffinityCookieSecret", async h =>
                    {
                        V6Response r = await Mgmt(h, "GET", "/settings", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        JsonNode node = JsonNode.Parse(r.Body)!;
                        Check.Equal("********", (string?)node["AffinityCookieSecret"], "masked");
                        Check.False(r.Body.Contains(AffinitySecret), "raw secret absent");
                        Check.Equal(AffinitySecret, h.Settings.AffinityCookieSecret, "live secret unchanged by GET");
                    }, s => s.AffinityCookieSecret = AffinitySecret),

                    MgmtCase(SettingsSuiteId, "RedisPasswordMasked", "GET /settings masks ResponseCache.Redis.Password, and PUT /settings with the mask keeps it", async h =>
                    {
                        V6Response r = await Mgmt(h, "GET", "/settings", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.False(r.Body.Contains("redis-cache-password-value", StringComparison.Ordinal), "raw password absent");
                        JsonNode node = JsonNode.Parse(r.Body)!;
                        Check.Equal("********", (string?)node["ResponseCache"]!["Redis"]!["Password"], "masked");
                        node["ResponseCache"]!["Redis"]!["KeyPrefix"] = "edited:";
                        V6Response put = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(200, put.Status, "status: " + put.Body);
                        Check.Equal("redis-cache-password-value", h.Settings.ResponseCache.Redis.Password, "password preserved");
                        Check.Equal("edited:", h.Settings.ResponseCache.Redis.KeyPrefix, "other change saved");
                    }, s => s.ResponseCache.Redis.Password = "redis-cache-password-value"),

                    MgmtCase(SettingsSuiteId, "AffinitySecretUnsetNotMasked", "GET /settings does not invent a mask when no secret is set", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        Check.True(node["AffinityCookieSecret"] == null || (string?)node["AffinityCookieSecret"] == null, "no secret value");
                    }),

                    MgmtCase(SettingsSuiteId, "MaskedSecretKept", "PUT /settings with the masked secret keeps the existing secret", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        V6Response r = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status: " + r.Body);
                        Check.Equal(AffinitySecret, h.Settings.AffinityCookieSecret, "secret preserved");
                        Check.Equal("********", (string?)JsonNode.Parse(r.Body)!["AffinityCookieSecret"], "response still masked");
                    }, s => s.AffinityCookieSecret = AffinitySecret),

                    MgmtCase(SettingsSuiteId, "NewSecretApplied", "PUT /settings with a new secret replaces it live", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["AffinityCookieSecret"] = "a-brand-new-affinity-secret-value";
                        V6Response r = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status");
                        Check.Equal("a-brand-new-affinity-secret-value", h.Settings.AffinityCookieSecret, "secret replaced");
                    }, s => s.AffinityCookieSecret = AffinitySecret),

                    MgmtCase(SettingsSuiteId, "GlobalCorsLive", "PUT /settings enabling global CORS adds Access-Control-Allow-Origin on proxied responses", async h =>
                    {
                        V6Response before = await Send(h, "GET", "/api/users", null, "Origin", "https://app.example.com").ConfigureAwait(false);
                        Check.Equal(200, before.Status, "before status");
                        Check.True(before.Header("Access-Control-Allow-Origin") == null, "no CORS by default");

                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["Cors"] = JsonSerializer.SerializeToNode(new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example.com" } });
                        Check.Equal(200, (await PutSettings(h, node).ConfigureAwait(false)).Status, "put");

                        V6Response after = await Send(h, "GET", "/api/users", null, "Origin", "https://app.example.com").ConfigureAwait(false);
                        Check.Equal("https://app.example.com", after.Header("Access-Control-Allow-Origin"), "ACAO added");
                        V6Response other = await Send(h, "GET", "/api/users", null, "Origin", "https://evil.example.com").ConfigureAwait(false);
                        Check.True(other.Header("Access-Control-Allow-Origin") == null, "unlisted origin gets no ACAO");
                    }),

                    MgmtCase(SettingsSuiteId, "GlobalCorsEndpointOverride", "An endpoint with its own (disabled) CORS policy ignores the global policy", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["Cors"] = JsonSerializer.SerializeToNode(new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "*" } });
                        Check.Equal(200, (await PutSettings(h, node).ConfigureAwait(false)).Status, "put");
                        V6Response r = await Send(h, "GET", "/api/users", null, "Origin", "https://app.example.com").ConfigureAwait(false);
                        Check.True(r.Header("Access-Control-Allow-Origin") == null, "endpoint policy wins");
                    }, s => s.Endpoints[0].Cors = new CorsPolicy { Enabled = false }),

                    MgmtCase(SettingsSuiteId, "ErrorResponsesLive", "PUT /settings error templates change proxy error bodies live", async h =>
                    {
                        V6Response before = await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        Check.Equal(401, before.Status, "before status");
                        Check.False(before.Body.Contains("custom-401"), "default body before");

                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["ErrorResponses"] = JsonSerializer.SerializeToNode(new List<ErrorResponseTemplate>
                        {
                            new ErrorResponseTemplate(401, "text/plain", "custom-401 {status} {error}")
                        });
                        Check.Equal(200, (await PutSettings(h, node).ConfigureAwait(false)).Status, "put");

                        V6Response after = await Send(h, "GET", "/api/secure", null).ConfigureAwait(false);
                        Check.Equal(401, after.Status, "after status");
                        Check.Equal("custom-401 401 AuthenticationFailed", after.Body, "templated body");
                        Check.Contains(after.Header("Content-Type") ?? "", "text/plain", "template content type");
                    }),

                    MgmtCase(SettingsSuiteId, "ForwardingLive", "PUT /settings Forwarding (SendXForwardedFor false) applies to the next proxied request", async h =>
                    {
                        V6Response before = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        Check.Equal(200, before.Status, "before");
                        Check.True(ServedBy(h, before).LastRequestHeader("X-Forwarded-For") != null, "XFF sent by default");

                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["Forwarding"]!["SendXForwardedFor"] = false;
                        Check.Equal(200, (await PutSettings(h, node).ConfigureAwait(false)).Status, "put");

                        V6Response after = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        Check.Equal(200, after.Status, "after");
                        Check.True(ServedBy(h, after).LastRequestHeader("X-Forwarded-For") == null, "XFF no longer sent");
                        Check.False(h.Settings.Forwarding.SendXForwardedFor, "live setting updated");
                    }),

                    MgmtCase(SettingsSuiteId, "TrustedProxiesLive", "PUT /settings adding 127.0.0.1 as a trusted proxy makes client X-Forwarded-For the client IP", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["Forwarding"]!["TrustedProxies"] = new JsonArray("127.0.0.1");
                        Check.Equal(200, (await PutSettings(h, node).ConfigureAwait(false)).Status, "put");
                        V6Response r = await Send(h, "GET", "/api/users", null, "X-Forwarded-For", "198.51.100.23").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "request");
                        Check.Contains(ServedBy(h, r).LastRequestHeader("X-Forwarded-For") ?? "", "198.51.100.23", "client address from the trusted chain");
                    }),

                    MgmtCase(SettingsSuiteId, "InvalidTrustedProxy", "PUT /settings with an invalid trusted proxy returns 400 and changes nothing", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["Forwarding"]!["TrustedProxies"] = new JsonArray("10.0.0.0/8", "not-a-cidr");
                        node["Cors"] = JsonSerializer.SerializeToNode(new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "*" } });
                        V6Response r = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(400, r.Status, "status");
                        Check.Contains(Description(r), "Trusted proxy", "message");
                        Check.Contains(Description(r), "not-a-cidr", "offending entry");
                        Check.Equal(0, h.Settings.Forwarding.TrustedProxies.Count, "trusted proxies unchanged");
                        Check.False(h.Settings.Cors.Enabled, "CORS not applied from a rejected PUT");
                    }),

                    MgmtCase(SettingsSuiteId, "InvalidErrorTemplate", "PUT /settings with an unknown error template variable returns 400", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["ErrorResponses"] = JsonSerializer.SerializeToNode(new List<ErrorResponseTemplate> { new ErrorResponseTemplate(503, "text/plain", "down {nonsense}") });
                        V6Response r = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(400, r.Status, "status");
                        Check.Contains(Description(r), "unknown variable", "message");
                        Check.Equal(0, h.Settings.ErrorResponses.Count, "templates unchanged");
                    }),

                    MgmtCase(SettingsSuiteId, "DuplicateErrorTemplate", "PUT /settings with two templates for the same status returns 400", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["ErrorResponses"] = JsonSerializer.SerializeToNode(new List<ErrorResponseTemplate>
                        {
                            new ErrorResponseTemplate(503, "text/plain", "a"),
                            new ErrorResponseTemplate(503, "text/plain", "b")
                        });
                        V6Response r = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(400, r.Status, "status");
                        Check.Contains(Description(r), "more than once", "message");
                    }),

                    MgmtCase(SettingsSuiteId, "InvalidGlobalCors", "PUT /settings with global CORS credentials + '*' returns 400", async h =>
                    {
                        JsonNode node = await GetSettings(h).ConfigureAwait(false);
                        node["Cors"] = JsonSerializer.SerializeToNode(new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "*" }, AllowCredentials = true });
                        V6Response r = await PutSettings(h, node).ConfigureAwait(false);
                        Check.Equal(400, r.Status, "status");
                        Check.Contains(Description(r), "AllowCredentials", "message");
                        Check.False(h.Settings.Cors.Enabled, "global CORS unchanged");
                    })
                });
        }

        /// <summary>
        /// Policies created through the management API take effect on the proxy after reload.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ReloadSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: ReloadSuiteId,
                displayName: "v6 integration: management API policies applied by the reload monitor",
                cases: new List<TestCaseDescriptor>
                {
                    MgmtCase(ReloadSuiteId, "MaintenanceToggle", "Enabling maintenance on a database endpoint yields 503 after reload; disabling restores 200", async h =>
                    {
                        ApiEndpointConfig e = await CreateDbEndpoint(h, "v6-reload-maint", "/dbmaint/ping").ConfigureAwait(false);
                        await WaitForStatus(h, "/dbmaint/ping", 200).ConfigureAwait(false);

                        e.Maintenance = new MaintenancePolicy { Enabled = true, RetryAfterSeconds = 30 };
                        Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false)).Status, "enable maintenance");
                        V6Response down = await WaitForStatus(h, "/dbmaint/ping", 503).ConfigureAwait(false);
                        Check.Equal("30", down.Header("Retry-After"), "Retry-After");

                        e.Maintenance = new MaintenancePolicy { Enabled = false };
                        Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false)).Status, "disable maintenance");
                        await WaitForStatus(h, "/dbmaint/ping", 200).ConfigureAwait(false);
                    }),

                    MgmtCase(ReloadSuiteId, "IpFilterDeny", "A deny IP filter for 127.0.0.1 added via the API yields 403 after reload", async h =>
                    {
                        ApiEndpointConfig e = await CreateDbEndpoint(h, "v6-reload-ip", "/dbip/ping").ConfigureAwait(false);
                        await WaitForStatus(h, "/dbip/ping", 200).ConfigureAwait(false);
                        e.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.0/8" } };
                        Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false)).Status, "update");
                        await WaitForStatus(h, "/dbip/ping", 403).ConfigureAwait(false);
                    }),

                    MgmtCase(ReloadSuiteId, "HeaderRuleApplied", "A request header rule added via the API reaches the origin after reload", async h =>
                    {
                        ApiEndpointConfig e = await CreateDbEndpoint(h, "v6-reload-hdr", "/dbhdr/ping").ConfigureAwait(false);
                        await WaitForStatus(h, "/dbhdr/ping", 200).ConfigureAwait(false);
                        e.HeaderRules = new List<HeaderRule> { new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Injected", "endpoint={endpoint}") };
                        Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false)).Status, "update");
                        await WaitUntil(async () =>
                        {
                            V6Response r = await Send(h, "GET", "/dbhdr/ping", null).ConfigureAwait(false);
                            return r.Status == 200 && h.Origins[0].LastRequestHeader("X-Injected") == "endpoint=v6-reload-hdr";
                        }, "injected header observed").ConfigureAwait(false);
                    }),

                    MgmtCase(ReloadSuiteId, "ApiKeyAuthApplied", "API key auth added via the API protects an authenticated route after reload", async h =>
                    {
                        ApiEndpointConfig e = await CreateDbEndpoint(h, "v6-reload-key", "/dbkey/ping", true).ConfigureAwait(false);
                        e.Authentication.ApiKey = new ApiKeyAuthSettings { Enabled = true, Keys = new List<StaticApiKey> { new StaticApiKey("k", "reload-static-key-0123456789") } };
                        Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false)).Status, "update");
                        await WaitUntil(async () =>
                        {
                            V6Response r = await Send(h, "GET", "/dbkey/ping", null, "x-api-key", "reload-static-key-0123456789").ConfigureAwait(false);
                            return r.Status == 200;
                        }, "key accepted").ConfigureAwait(false);
                        Check.Equal(401, (await Send(h, "GET", "/dbkey/ping", null, "x-api-key", "wrong-key-0123456789").ConfigureAwait(false)).Status, "wrong key");
                        Check.Equal(401, (await Send(h, "GET", "/dbkey/ping", null).ConfigureAwait(false)).Status, "no key");
                    }),

                    MgmtCase(ReloadSuiteId, "RateLimitApplied", "A rate limit added via the API is enforced after reload", async h =>
                    {
                        ApiEndpointConfig e = await CreateDbEndpoint(h, "v6-reload-rl", "/dbrl/ping").ConfigureAwait(false);
                        await WaitForStatus(h, "/dbrl/ping", 200).ConfigureAwait(false);
                        e.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 2, WindowSeconds = 3600 };
                        Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e).ConfigureAwait(false)).Status, "update");
                        V6Response limited = await WaitForStatus(h, "/dbrl/ping", 429).ConfigureAwait(false);
                        Check.True(limited.Header("Retry-After") != null, "Retry-After present");
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor MgmtCase(string suiteId, string caseId, string displayName, Func<ProxyHarness, Task> body, Action<SwitchboardSettings>? configure = null)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, enableManagement: true, configure: configure);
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

        private static TestCaseDescriptor InvalidEndpoint(string caseId, string what, Action<ApiEndpointConfig> mutate, string expected)
        {
            return MgmtCase(ValidationSuiteId, "Create" + caseId, "Creating an endpoint with " + what + " returns 400", async h =>
            {
                ApiEndpointConfig e = NewEndpoint("v6-bad-" + caseId.ToLowerInvariant());
                mutate(e);
                V6Response r = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                Check.Equal(400, r.Status, "status: " + r.Body);
                Check.Contains(r.Body, "BadRequest", "error code");
                Check.Contains(Description(r), "Invalid endpoint policies", "prefix");
                Check.Contains(Description(r), expected, "message");
            });
        }

        private static TestCaseDescriptor InvalidOrigin(string caseId, string what, string codes)
        {
            return MgmtCase(ValidationSuiteId, caseId, "Creating an origin with " + what + " returns 400", async h =>
            {
                OriginServerConfig o = NewOrigin("v6-bad-" + caseId.ToLowerInvariant());
                o.HealthCheckRules.ExpectedStatusCodes = codes;
                V6Response r = await Mgmt(h, "POST", "/origins", o).ConfigureAwait(false);
                Check.Equal(400, r.Status, "status: " + r.Body);
                Check.Contains(Description(r), "Invalid origin policies", "prefix");
                Check.Contains(Description(r), "ExpectedStatusCodes", "message");
                Check.Equal(404, (await Mgmt(h, "GET", "/origins/" + o.GUID, null).ConfigureAwait(false)).Status, "not stored");
            });
        }

        private static ApiEndpointConfig NewEndpoint(string id)
        {
            return new ApiEndpointConfig { Identifier = id, Name = id, LoadBalancingMode = "RoundRobin" };
        }

        private static OriginServerConfig NewOrigin(string id, int port = 9101)
        {
            return new OriginServerConfig { Identifier = id, Name = id, Hostname = "localhost", Port = port };
        }

        private static string OriginGuid(string id)
        {
            return new OriginServerConfig { Identifier = id }.GUID.ToString();
        }

        private static PinningRule Pin(string origin)
        {
            return new PinningRule { Name = "tenant", KeySource = RequestKeySourceEnum.Header, KeyName = "X-Tenant", Values = new List<string> { "acme" }, Origin = origin };
        }

        private static ApiEndpointConfig FullPolicyEndpoint(string id)
        {
            ApiEndpointConfig e = NewEndpoint(id);
            e.Hosts = new List<string> { "api.example.com", "*.example.org" };
            e.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Version", MatchConditionOperatorEnum.Regex, "^v[0-9]+$") { IgnoreCase = true } };
            e.HeaderRules = new List<HeaderRule>
            {
                new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Request-Source", "{client_ip}"),
                new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, "x-sb-origin-id")
            };
            e.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 50, WindowSeconds = 10, Burst = 70, KeySource = RequestKeySourceEnum.Header, KeyName = "X-Client" };
            e.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example.com", "https://*.example.net" }, AllowCredentials = true, MaxAgeSeconds = 600 };
            e.Authentication = new EndpointAuthenticationPolicy
            {
                ApiKey = new ApiKeyAuthSettings { Enabled = true, HeaderName = "X-Key", QueryParameter = "k", StripFromRequest = false, Keys = new List<StaticApiKey> { new StaticApiKey("svc", "a-sixteen-plus-character-key") } },
                Jwt = new JwtAuthSettings { Enabled = true, SigningKey = new string('s', 48), ValidIssuers = new List<string> { "https://issuer" }, ForwardClaims = new Dictionary<string, string> { { "sub", "X-User" } } },
                InvokeCallback = true
            };
            e.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "10.0.0.0/8", "2001:db8::/32" } };
            e.Maintenance = new MaintenancePolicy { Enabled = false, StatusCode = 503, Body = "Down for {endpoint}", RetryAfterSeconds = 120 };
            e.RetryPolicy = new RetryPolicy { RetryOnStatusCodes = new List<int> { 502, 503 } };
            return e;
        }

        private static void AssertFullPolicies(ApiEndpointConfig s)
        {
            Check.True(s.Hosts.SequenceEqual(new[] { "api.example.com", "*.example.org" }), "hosts");
            Check.Equal(1, s.MatchConditions.Count, "match conditions");
            Check.Equal(MatchConditionOperatorEnum.Regex, s.MatchConditions[0].Operator, "match operator");
            Check.True(s.MatchConditions[0].IgnoreCase, "match ignore case");
            Check.Equal(2, s.HeaderRules.Count, "header rules");
            Check.Equal(HeaderRulePhaseEnum.Response, s.HeaderRules[1].Phase, "header rule phase");
            Check.Equal(HeaderRuleActionEnum.Remove, s.HeaderRules[1].Action, "header rule action");
            Check.Equal("{client_ip}", s.HeaderRules[0].Value, "header rule value");
            Check.True(s.RateLimit.Enabled, "rate limit enabled");
            Check.Equal(50, s.RateLimit.PermitLimit, "permit limit");
            Check.Equal(10, s.RateLimit.WindowSeconds, "window");
            Check.Equal(70, s.RateLimit.Burst, "burst");
            Check.Equal(RequestKeySourceEnum.Header, s.RateLimit.KeySource, "key source");
            Check.Equal("X-Client", s.RateLimit.KeyName, "key name");
            Check.True(s.Cors != null && s.Cors.Enabled, "cors enabled");
            Check.Equal(2, s.Cors!.AllowedOrigins.Count, "cors origins");
            Check.True(s.Cors.AllowCredentials, "cors credentials");
            Check.Equal(600, s.Cors.MaxAgeSeconds, "cors max age");
            Check.True(s.Authentication.ApiKey.Enabled, "api key enabled");
            Check.Equal("X-Key", s.Authentication.ApiKey.HeaderName, "api key header");
            Check.Equal("k", s.Authentication.ApiKey.QueryParameter, "api key query");
            Check.False(s.Authentication.ApiKey.StripFromRequest, "api key strip");
            Check.Equal(1, s.Authentication.ApiKey.Keys.Count, "api keys");
            Check.True(s.Authentication.Jwt.Enabled, "jwt enabled");
            Check.Equal("https://issuer", s.Authentication.Jwt.ValidIssuers[0], "jwt issuer");
            Check.Equal("X-User", s.Authentication.Jwt.ForwardClaims["sub"], "jwt forward claims");
            Check.True(s.Authentication.InvokeCallback, "invoke callback");
            Check.True(s.IpFilter.Enabled, "ip filter enabled");
            Check.Equal(IpFilterModeEnum.Deny, s.IpFilter.Mode, "ip filter mode");
            Check.Equal(2, s.IpFilter.Cidrs.Count, "ip filter cidrs");
            Check.Equal("Down for {endpoint}", s.Maintenance.Body, "maintenance body");
            Check.Equal(120, s.Maintenance.RetryAfterSeconds, "retry after");
            Check.True(s.RetryPolicy.RetryOnStatusCodes.SequenceEqual(new[] { 502, 503 }), "retry codes");
        }

        private static async Task<ApiEndpointConfig> CreateDbEndpoint(ProxyHarness h, string id, string path, bool authenticated = false)
        {
            ApiEndpointConfig e = NewEndpoint(id);
            V6Response c = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
            Check.Equal(201, c.Status, "create endpoint: " + c.Body);
            V6Response r = await Mgmt(h, "POST", "/routes", new { EndpointIdentifier = id, EndpointGUID = e.GUID.ToString(), HttpMethod = "GET", UrlPattern = path, RequiresAuthentication = authenticated }).ConfigureAwait(false);
            Check.Equal(201, r.Status, "create route: " + r.Body);
            V6Response m = await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = id, EndpointGUID = e.GUID.ToString(), OriginIdentifier = "Server 1", OriginGUID = OriginGuid("Server 1") }).ConfigureAwait(false);
            Check.Equal(201, m.Status, "create mapping: " + m.Body);
            return e;
        }

        private static async Task<V6Response> WaitForStatus(ProxyHarness h, string path, int status)
        {
            V6Response? last = null;
            await WaitUntil(async () =>
            {
                last = await Send(h, "GET", path, null).ConfigureAwait(false);
                return last.Status == status;
            }, path + " returns " + status).ConfigureAwait(false);
            return last!;
        }

        private static async Task WaitUntil(Func<Task<bool>> condition, string label)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                if (await condition().ConfigureAwait(false)) return;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + label);
                await Task.Delay(250).ConfigureAwait(false);
            }
        }

        private static async Task<ApiEndpointConfig> GetEndpoint(ProxyHarness h, Guid guid)
        {
            V6Response g = await Mgmt(h, "GET", "/endpoints/" + guid, null).ConfigureAwait(false);
            Check.Equal(200, g.Status, "get endpoint");
            return JsonSerializer.Deserialize<ApiEndpointConfig>(g.Body, _Json)!;
        }

        private static async Task<JsonNode> GetSettings(ProxyHarness h)
        {
            V6Response r = await Mgmt(h, "GET", "/settings", null).ConfigureAwait(false);
            Check.Equal(200, r.Status, "get settings");
            return JsonNode.Parse(r.Body)!;
        }

        private static Task<V6Response> PutSettings(ProxyHarness h, JsonNode node)
        {
            return Mgmt(h, "PUT", "/settings", node.ToJsonString());
        }

        private static async Task<ValidationResult> Validate(ProxyHarness h, object body)
        {
            V6Response r = await Mgmt(h, "POST", "/config/validate", body).ConfigureAwait(false);
            Check.Equal(200, r.Status, "validate status: " + r.Body);
            return JsonSerializer.Deserialize<ValidationResult>(r.Body, _Json)!;
        }

        private static bool IsManagementDocument(string body)
        {
            return body.Contains("\"/_sb/v1.0/origins") || body.Contains("\"/_sb/v1.0/endpoints");
        }

        private static async Task<JsonDocument> OpenApi(ProxyHarness h)
        {
            V6Response r = await Send(h, "GET", "/openapi.json", null).ConfigureAwait(false);
            Check.Equal(200, r.Status, "openapi status");
            return JsonDocument.Parse(r.Body);
        }

        private static OriginHost ServedBy(ProxyHarness h, V6Response r)
        {
            string? name = r.Header("X-Origin-Server");
            OriginHost? host = h.Origins.FirstOrDefault(o => o.ServerName == name);
            Check.True(host != null, "response identifies its origin (" + name + ")");
            return host!;
        }

        private static string Description(V6Response r)
        {
            try
            {
                ErrorBody? e = JsonSerializer.Deserialize<ErrorBody>(r.Body, _Json);
                return e?.Description ?? r.Body;
            }
            catch (JsonException)
            {
                return r.Body;
            }
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            string? payload = body == null ? null : (body is string s ? s : JsonSerializer.Serialize(body, body.GetType()));
            return Send(h, method, Base + path, payload, "Authorization", "Bearer " + AdminToken);
        }

        private static async Task<V6Response> Send(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    V6Response ret = new V6Response();
                    ret.Status = (int)resp.StatusCode;
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Headers.NonValidated)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Content.Headers.NonValidated)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    return ret;
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class V6Response
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? v) ? v : null;
            }
        }

        private sealed class GuidRef
        {
            public string GUID { get; set; } = "";
        }

        private sealed class CredentialView
        {
            public string GUID { get; set; } = "";

            public string? BearerToken { get; set; }

            public List<string> ApiKeyEndpoints { get; set; } = new List<string>();
        }

        private sealed class ErrorBody
        {
            public string? Description { get; set; }
        }

        private sealed class ValidationResult
        {
            public bool Valid { get; set; }

            public List<ValidationIssue> Errors { get; set; } = new List<ValidationIssue>();
        }

        private sealed class ValidationIssue
        {
            public string Code { get; set; } = "";

            public string Message { get; set; } = "";

            public string? Endpoint { get; set; }

            public string? Origin { get; set; }
        }

        #endregion
    }
}
