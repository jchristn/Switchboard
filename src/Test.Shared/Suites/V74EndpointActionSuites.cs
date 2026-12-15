namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Text;
    using System.Text.Json;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0 items 6 and 12, network-free parts: endpoint actions (<c>Action</c> Respond and Redirect) and response rules
    /// (<c>ResponseRules</c>): models, validation, template escaping, redirect locations, and rule matching. Integration
    /// suites are in <c>V74EndpointActionSuites.Integration.cs</c>.
    /// </summary>
    public static partial class V74EndpointActionSuites
    {
        #region Private-Members

        private const string StaticUnitSuiteId = "V74Unit_StaticEndpoints";
        private const string RulesUnitSuiteId = "V74Unit_ResponseRules";

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { StaticUnitSuite(), RulesUnitSuite() }; }
        }

        /// <summary>
        /// Integration suites (bind loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { StaticIntegrationSuite(), RulesIntegrationSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the endpoint action unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor StaticUnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(StaticUnitSuiteId, "Defaults", "Endpoints proxy by default with no Respond, Redirect, or response rules; Respond and Redirect defaults and clamps", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint();
                    Check.Equal(EndpointActionEnum.Proxy, ep.Action, "proxy by default");
                    Check.True(ep.Respond == null && ep.Redirect == null, "no static settings");
                    Check.Equal(0, ep.ResponseRules.Count, "no rules");
                    ep.ResponseRules = null!;
                    Check.True(ep.ResponseRules != null, "never null");

                    StaticResponse r = new StaticResponse();
                    Check.Equal(200, r.StatusCode, "status default");
                    Check.Equal("text/plain; charset=utf-8", r.ContentType, "content type default");
                    r.StatusCode = 99;
                    Check.Equal(200, r.StatusCode, "clamped up");
                    r.StatusCode = 700;
                    Check.Equal(599, r.StatusCode, "clamped down");
                    r.Headers = null!;
                    Check.True(r.Headers != null, "headers never null");

                    RedirectResponse d = new RedirectResponse();
                    Check.Equal(302, d.StatusCode, "redirect default");
                    Check.False(d.PreserveQuery, "query not preserved by default");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "JsonRoundTrip", "Action, Respond, Redirect, and ResponseRules serialize with PascalCase names and enum strings, and the cloner copies them", () =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig
                    {
                        Action = EndpointActionEnum.Redirect,
                        Redirect = new RedirectResponse { StatusCode = 301, Location = "https://example.com/docs/{rest}", PreserveQuery = true },
                        ResponseRules = new List<ResponseRule> { new ResponseRule { Name = "r1", Action = ResponseRuleActionEnum.Template } }
                    };
                    string json = JsonSerializer.Serialize(cfg, PolicyCloner.JsonOptions);
                    Check.Contains(json, "\"Action\":\"Redirect\"", "action string");
                    Check.Contains(json, "\"PreserveQuery\":true", "redirect field");
                    Check.Contains(json, "\"Action\":\"Template\"", "rule action string");

                    ApiEndpoint ep = new ApiEndpoint();
                    PolicyCloner.CopyEndpointPolicies(cfg, ep);
                    Check.Equal(EndpointActionEnum.Redirect, ep.Action, "copied action");
                    Check.Equal(301, ep.Redirect!.StatusCode, "copied redirect");
                    Check.Equal("r1", ep.ResponseRules[0].Name, "copied rule");

                    ApiEndpoint other = new ApiEndpoint();
                    PolicyCloner.CopyEndpointPolicies(cfg, other);
                    Check.Equal(PolicyCloner.EndpointSignature(ep), PolicyCloner.EndpointSignature(other), "same signature");
                    other.Redirect!.Location = "/elsewhere";
                    Check.True(PolicyCloner.EndpointSignature(ep) != PolicyCloner.EndpointSignature(other), "a changed redirect changes the signature");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "ProxyConfigUnchanged", "A 7.3.1 endpoint (no new fields) validates and serializes as before: the new fields default and add no errors", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint();
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ep, new[] { "a" }).Count, "valid with origins");
                    Check.Equal(0, PolicyValidator.FindIgnoredForAction(ep).Count, "nothing ignored for a proxy endpoint");
                    ApiEndpointConfig cfg = JsonSerializer.Deserialize<ApiEndpointConfig>("{\"Identifier\":\"x\"}", PolicyCloner.JsonOptions)!;
                    Check.Equal(EndpointActionEnum.Proxy, cfg.Action, "missing Action reads as Proxy");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "ValidationOrigins", "A Respond or Redirect endpoint must not list origins", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Action = EndpointActionEnum.Respond, Respond = new StaticResponse { Body = "ok" } };
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ep, Array.Empty<string>()).Count, "valid without origins");
                    List<string> errors = PolicyValidator.ValidateEndpoint(ep, new[] { "origin-1" });
                    Check.True(errors.Any(e => e.StartsWith("Action", StringComparison.Ordinal) && e.Contains("origin")), "origins refused: " + String.Join(" | ", errors));
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "ValidationRedirect", "Redirect is required for Action Redirect; status must be 301, 302, 303, 307, or 308; Location must be http(s) or a single-slash path", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Action = EndpointActionEnum.Redirect };
                    Check.True(PolicyValidator.ValidateEndpoint(ep).Any(e => e.StartsWith("Redirect", StringComparison.Ordinal)), "missing redirect");

                    foreach (int code in new[] { 301, 302, 303, 307, 308 })
                    {
                        ep.Redirect = new RedirectResponse { StatusCode = code, Location = "/new" };
                        Check.Equal(0, PolicyValidator.ValidateEndpoint(ep).Count, code + " valid");
                    }
                    foreach (int code in new[] { 300, 304, 200, 404 })
                    {
                        ep.Redirect = new RedirectResponse { StatusCode = code, Location = "/new" };
                        Check.True(PolicyValidator.ValidateEndpoint(ep).Count > 0, code + " refused");
                    }
                    foreach (string bad in new[] { "", "//evil.example", "/\\evil.example", "javascript:alert(1)", "ftp://x/y", "https://user@evil.example/", "/a b", "relative/path", "https:///nohost" })
                    {
                        ep.Redirect = new RedirectResponse { Location = bad };
                        Check.True(PolicyValidator.ValidateEndpoint(ep).Count > 0, "refused: '" + bad + "'");
                    }
                    foreach (string good in new[] { "https://example.com/docs/{rest}", "{scheme}://{host}/new", "/new?x={query:x}#top", "http://127.0.0.1:8080/" })
                    {
                        ep.Redirect = new RedirectResponse { Location = good };
                        Check.Equal(0, PolicyValidator.ValidateEndpoint(ep).Count, "accepted: " + good);
                    }
                    ep.Redirect = new RedirectResponse { Location = "/x/{not a var}" };
                    Check.True(PolicyValidator.ValidateEndpoint(ep).Count > 0, "unparseable template refused");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "ValidationRespond", "Respond headers must be tokens without line breaks and not protected; the content type must be one value", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Action = EndpointActionEnum.Respond, Respond = new StaticResponse() };
                    ep.Respond.Headers["Bad Name"] = "x";
                    Check.True(PolicyValidator.ValidateEndpoint(ep).Count > 0, "header name");
                    ep.Respond.Headers.Clear();
                    ep.Respond.Headers["X-Ok"] = "a\r\nSet-Cookie: x=1";
                    Check.True(PolicyValidator.ValidateEndpoint(ep).Count > 0, "header value line break");
                    ep.Respond.Headers.Clear();
                    ep.Respond.ContentType = "text/plain\r\nX-Injected: 1";
                    Check.True(PolicyValidator.ValidateEndpoint(ep).Count > 0, "content type line break");
                    ep.Respond.ContentType = "application/json";
                    ep.Respond.Headers["Cache-Control"] = "max-age=3600";
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ep).Count, "valid");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "IgnoredPolicies", "Origin-only policies on a Respond or Redirect endpoint are listed (warnings, not errors)", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Action = EndpointActionEnum.Respond };
                    ep.Cache.Enabled = true;
                    ep.RetryPolicy.RetryOnStatusCodes = new List<int> { 503 };
                    ep.ResponseRules.Add(new ResponseRule());
                    List<string> ignored = PolicyValidator.FindIgnoredForAction(ep);
                    Check.True(ignored.Contains("Cache") && ignored.Contains("RetryPolicy.RetryOnStatusCodes") && ignored.Contains("ResponseRules"), String.Join(",", ignored));
                    ep.Action = EndpointActionEnum.Proxy;
                    Check.Equal(0, PolicyValidator.FindIgnoredForAction(ep).Count, "none for proxy");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "BodyEscaping", "Body values are JSON-escaped for JSON, HTML-encoded for HTML and XML, and inserted as they are otherwise", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts(query: PolicyTestKit.Nvc("q", "<b>\"x\"</b>\n"));
                    Dictionary<string, string?> vars = StaticResponseRenderer.Variables(facts, 410);
                    string json = StaticResponseRenderer.RenderBody("{\"q\":\"{query:q}\",\"s\":{status}}", "application/json", facts, vars);
                    using (JsonDocument doc = JsonDocument.Parse(json))
                    {
                        Check.Equal("<b>\"x\"</b>\n", doc.RootElement.GetProperty("q").GetString(), "json value round-trips");
                        Check.Equal(410, doc.RootElement.GetProperty("s").GetInt32(), "json status");
                    }
                    Check.False(json.Contains('<'), "HTML-sensitive characters escaped in JSON: " + json);
                    Check.Equal("<p>&lt;b&gt;&quot;x&quot;&lt;/b&gt;\n</p>", StaticResponseRenderer.RenderBody("<p>{query:q}</p>", "text/html; charset=utf-8", facts, vars), "html");
                    Check.Equal("q=<b>\"x\"</b>\n", StaticResponseRenderer.RenderBody("q={query:q}", "text/plain", facts, vars), "plain");
                    Check.Equal("", StaticResponseRenderer.RenderBody(null, "text/plain", facts, vars), "null body");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "RouteParameters", "A bare {name} is the route parameter (catch-all included); built-in names win", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts();
                    facts.RouteParameters = PolicyTestKit.Nvc("rest", "guide/intro", "path", "shadowed");
                    Dictionary<string, string?> vars = StaticResponseRenderer.Variables(facts, 0);
                    Check.Equal("guide/intro|/api/items/42|guide/intro", StaticResponseRenderer.RenderBody("{rest}|{path}|{route:rest}", "text/plain", facts, vars), "rest and built-in path");
                    Check.False(vars.ContainsKey("status"), "no status when 0");
                    Check.True(StaticResponseRenderer.ValidateTemplate("{rest} {status} {host} {header:X-A}", out _), "valid");
                    Check.False(StaticResponseRenderer.ValidateTemplate("{1bad}", out string? unknown), "invalid");
                    Check.Equal("1bad", unknown, "unknown named");
                    // Bare names only: {route:x} is the explicit form and is not reported.
                    List<string> names = StaticResponseRenderer.RouteParameterNames("{rest}/{host}/{route:id}/{status}");
                    Check.True(names.Contains("rest") && !names.Contains("id") && !names.Contains("host") && !names.Contains("status"), String.Join(",", names));
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "HeaderInjection", "Header values never carry control characters, whatever the request puts in a variable", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts(query: PolicyTestKit.Nvc("v", "a\r\nSet-Cookie: evil=1"));
                    string value = StaticResponseRenderer.RenderHeaderValue("x-{query:v}", facts, null);
                    Check.False(value.Contains('\r') || value.Contains('\n'), "no line breaks: " + value);
                    Check.Equal("x-aSet-Cookie: evil=1", value, "stripped");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "LocationBuilding", "Locations: route values percent-encoded in the path, query values encoded, PreserveQuery appends the raw query", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts();
                    facts.RouteParameters = PolicyTestKit.Nvc("rest", "guide/intro page?x#y");
                    Dictionary<string, string?> vars = StaticResponseRenderer.Variables(facts, 301);
                    RedirectResponse r = new RedirectResponse { Location = "https://example.com/docs/{rest}", PreserveQuery = true };
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, "a=1&b=2", vars, out string? loc, out string? err), "built: " + err);
                    Check.Equal("https://example.com/docs/guide/intro%20page%3Fx%23y?a=1&b=2", loc, "encoded path and preserved query");

                    r = new RedirectResponse { Location = "/search?q={rest}&lang=en", PreserveQuery = true };
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, "a=1", vars, out loc, out err), "built: " + err);
                    Check.Equal("/search?q=guide/intro%20page?x%23y&lang=en&a=1", loc!.Replace("%3F", "?"), "query value encoded, raw query appended with &");

                    r = new RedirectResponse { Location = "/new", PreserveQuery = false };
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, "a=1", vars, out loc, out _), "built");
                    Check.Equal("/new", loc, "query dropped without PreserveQuery");

                    r = new RedirectResponse { Location = "{scheme}://{host}/moved" };
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, null, vars, out loc, out _), "scheme and host");
                    Check.Equal("https://api.example.com/moved", loc, "scheme and host expanded");
                }),

                PolicyTestKit.Case(StaticUnitSuiteId, "OpenRedirectGuards", "A value cannot make a relative location protocol-relative, add a host, or inject a line break", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts();
                    facts.RouteParameters = PolicyTestKit.Nvc("rest", "/evil.example/x");
                    Dictionary<string, string?> vars = StaticResponseRenderer.Variables(facts, 302);
                    RedirectResponse r = new RedirectResponse { Location = "/{rest}" };
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, null, vars, out string? loc, out _), "built");
                    Check.False(loc!.StartsWith("//", StringComparison.Ordinal), "not protocol-relative: " + loc);

                    facts.RouteParameters = PolicyTestKit.Nvc("rest", "\\\\evil.example");
                    vars = StaticResponseRenderer.Variables(facts, 302);
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, null, vars, out loc, out _), "built");
                    Check.False(loc!.Contains('\\'), "backslashes encoded: " + loc);

                    facts.RouteParameters = PolicyTestKit.Nvc("tenant", "evil.example/x?");
                    vars = StaticResponseRenderer.Variables(facts, 302);
                    r = new RedirectResponse { Location = "https://{tenant}.example.com/" };
                    Check.False(StaticResponseRenderer.TryBuildLocation(r, facts, null, vars, out loc, out string? err), "host injection refused");
                    Check.True(err != null && loc == null, "error given");

                    facts.RouteParameters = PolicyTestKit.Nvc("tenant", "acme");
                    vars = StaticResponseRenderer.Variables(facts, 302);
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, null, vars, out loc, out _), "a plain label is fine");
                    Check.Equal("https://acme.example.com/", loc, "tenant host");

                    facts.RouteParameters = PolicyTestKit.Nvc("rest", "a\r\nX-Evil: 1");
                    vars = StaticResponseRenderer.Variables(facts, 302);
                    r = new RedirectResponse { Location = "/{rest}" };
                    Check.True(StaticResponseRenderer.TryBuildLocation(r, facts, null, vars, out loc, out _), "built");
                    Check.False(loc!.Contains('\r') || loc.Contains('\n'), "no line break: " + loc);
                })
            };
            return new TestSuiteDescriptor(suiteId: StaticUnitSuiteId, displayName: "v7.4 unit: static response and redirect endpoints", cases: cases);
        }

        /// <summary>
        /// Build the response rule unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RulesUnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(RulesUnitSuiteId, "Defaults", "A rule matches 404 and responds by default; Template status 0 keeps the origin's, others clamp to 400-599", () =>
                {
                    ResponseRule rule = new ResponseRule();
                    Check.Equal("404", rule.Match.StatusCodes, "status default");
                    Check.Equal(ResponseRuleActionEnum.Respond, rule.Action, "respond default");
                    Check.Equal("#3", rule.LabelAt(2), "unnamed label");
                    rule.Name = "friendly";
                    Check.Equal("friendly", rule.LabelAt(2), "named label");
                    ResponseRuleTemplate t = new ResponseRuleTemplate();
                    Check.Equal(0, t.StatusCode, "origin's status");
                    t.StatusCode = 200;
                    Check.Equal(400, t.StatusCode, "clamped up");
                    t.StatusCode = 900;
                    Check.Equal(599, t.StatusCode, "clamped down");
                }),

                PolicyTestKit.Case(RulesUnitSuiteId, "StatusMatching", "Status codes and ranges; first match wins; skip passes a rule over", () =>
                {
                    List<ResponseRule> rules = new List<ResponseRule>
                    {
                        new ResponseRule { Name = "a", Match = new ResponseRuleMatch { StatusCodes = "404,410" } },
                        new ResponseRule { Name = "b", Match = new ResponseRuleMatch { StatusCodes = "500-599" }, Action = ResponseRuleActionEnum.Forward, Forward = new ResponseRuleForward { Origin = "x" } },
                        new ResponseRule { Name = "c", Match = new ResponseRuleMatch { StatusCodes = "400-599" } }
                    };
                    Check.Equal(0, ResponseRuleEvaluator.FindMatch(rules, 404, null), "404");
                    Check.Equal(0, ResponseRuleEvaluator.FindMatch(rules, 410, null), "410");
                    Check.Equal(1, ResponseRuleEvaluator.FindMatch(rules, 503, null), "first match");
                    Check.Equal(2, ResponseRuleEvaluator.FindMatch(rules, 503, null, r => r.Action == ResponseRuleActionEnum.Forward), "forward skipped");
                    Check.Equal(2, ResponseRuleEvaluator.FindMatch(rules, 418, null), "range");
                    Check.Equal(-1, ResponseRuleEvaluator.FindMatch(rules, 200, null), "no match");
                    Check.Equal(-1, ResponseRuleEvaluator.FindMatch(null, 404, null), "no rules");
                }),

                PolicyTestKit.Case(RulesUnitSuiteId, "HeaderMatching", "Optional header condition: present, equals (case-insensitive by default), regex", () =>
                {
                    ResponseRuleMatch m = new ResponseRuleMatch { StatusCodes = "503", Header = "X-Mode" };
                    Check.False(ResponseRuleEvaluator.Matches(m, 503, PolicyTestKit.Nvc()), "absent header");
                    Check.True(ResponseRuleEvaluator.Matches(m, 503, PolicyTestKit.Nvc("x-mode", "any")), "present");
                    Check.False(ResponseRuleEvaluator.Matches(m, 502, PolicyTestKit.Nvc("x-mode", "any")), "status still checked");
                    m.Operator = MatchConditionOperatorEnum.Equals;
                    m.Value = "Maint";
                    Check.True(ResponseRuleEvaluator.Matches(m, 503, PolicyTestKit.Nvc("X-Mode", "maint")), "equals ignore case");
                    m.IgnoreCase = false;
                    Check.False(ResponseRuleEvaluator.Matches(m, 503, PolicyTestKit.Nvc("X-Mode", "maint")), "case-sensitive");
                    m.Operator = MatchConditionOperatorEnum.Regex;
                    m.Value = "^ma(i|x)nt$";
                    m.IgnoreCase = true;
                    Check.True(ResponseRuleEvaluator.Matches(m, 503, PolicyTestKit.Nvc("X-Mode", "MAINT")), "regex");
                }),

                PolicyTestKit.Case(RulesUnitSuiteId, "Validation", "Rules are validated: status list, header name, operator, regex, per-action settings, names, and count", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint();
                    ep.ResponseRules.Add(new ResponseRule { Respond = new StaticResponse { StatusCode = 404, Body = "nope" } });
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ep).Count, "valid default rule");

                    Func<ResponseRule, bool> refused = r =>
                    {
                        ApiEndpoint e = new ApiEndpoint();
                        e.ResponseRules.Add(r);
                        List<string> errors = PolicyValidator.ValidateEndpoint(e);
                        return errors.Count > 0 && errors.All(x => x.StartsWith("ResponseRules", StringComparison.Ordinal));
                    };
                    Check.True(refused(new ResponseRule { Match = new ResponseRuleMatch { StatusCodes = "abc" } }), "status list");
                    Check.True(refused(new ResponseRule { Match = new ResponseRuleMatch { StatusCodes = "" } }), "empty status list");
                    Check.True(refused(new ResponseRule { Match = new ResponseRuleMatch { Header = "Bad Header" } }), "header token");
                    Check.True(refused(new ResponseRule { Match = new ResponseRuleMatch { Header = "X", Operator = MatchConditionOperatorEnum.Equals } }), "value required");
                    Check.True(refused(new ResponseRule { Match = new ResponseRuleMatch { Header = "X", Operator = MatchConditionOperatorEnum.Regex, Value = "(a" } }), "bad regex");
                    Check.True(refused(new ResponseRule { Match = new ResponseRuleMatch { Header = "X", Operator = MatchConditionOperatorEnum.Cidr, Value = "10.0.0.0/8" } }), "cidr not supported");
                    Check.True(refused(new ResponseRule { Action = ResponseRuleActionEnum.Redirect }), "redirect needs Redirect");
                    Check.True(refused(new ResponseRule { Action = ResponseRuleActionEnum.Redirect, Redirect = new RedirectResponse { Location = "//evil" } }), "redirect location");
                    Check.True(refused(new ResponseRule { Action = ResponseRuleActionEnum.Forward }), "forward needs Forward");
                    Check.True(refused(new ResponseRule { Action = ResponseRuleActionEnum.Forward, Forward = new ResponseRuleForward { Origin = "" } }), "forward needs origin");
                    Check.True(refused(new ResponseRule { Action = ResponseRuleActionEnum.Forward, Forward = new ResponseRuleForward { Origin = "b", Path = "no-slash" } }), "forward path");
                    Check.True(refused(new ResponseRule { Name = "bad name!" }), "name characters");

                    ApiEndpoint dup = new ApiEndpoint();
                    dup.ResponseRules.Add(new ResponseRule { Name = "same" });
                    dup.ResponseRules.Add(new ResponseRule { Name = "same" });
                    Check.True(PolicyValidator.ValidateEndpoint(dup).Count > 0, "unique names");

                    ApiEndpoint many = new ApiEndpoint();
                    for (int i = 0; i < PolicyValidator.MaxResponseRules + 1; i++) many.ResponseRules.Add(new ResponseRule());
                    Check.True(PolicyValidator.ValidateEndpoint(many).Count > 0, "too many rules");

                    ApiEndpoint okForward = new ApiEndpoint();
                    okForward.ResponseRules.Add(new ResponseRule { Match = new ResponseRuleMatch { StatusCodes = "500-599" }, Action = ResponseRuleActionEnum.Forward, Forward = new ResponseRuleForward { Origin = "backup", Path = "/fallback/{rest}" } });
                    okForward.ResponseRules.Add(new ResponseRule { Match = new ResponseRuleMatch { StatusCodes = "404" }, Action = ResponseRuleActionEnum.Template });
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(okForward).Count, "forward and template valid");
                }),

                PolicyTestKit.Case(RulesUnitSuiteId, "ForwardPath", "A forward path keeps the request query unless it has its own, and is never protocol-relative", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts();
                    facts.RouteParameters = PolicyTestKit.Nvc("rest", "/evil/x");
                    Dictionary<string, string?> vars = StaticResponseRenderer.Variables(facts, 503);
                    Check.True(StaticResponseRenderer.TryBuildPath("/{rest}", facts, "a=1", vars, out string? p), "built");
                    Check.False(p!.StartsWith("//", StringComparison.Ordinal), "collapsed: " + p);
                    Check.True(p.EndsWith("?a=1", StringComparison.Ordinal), "query kept: " + p);
                    Check.True(StaticResponseRenderer.TryBuildPath("/fallback?s={status}", facts, "a=1", vars, out p), "built");
                    Check.Equal("/fallback?s=503", p, "own query");
                    Check.False(StaticResponseRenderer.TryBuildPath("fallback", facts, null, vars, out _), "relative refused");
                })
            };
            return new TestSuiteDescriptor(suiteId: RulesUnitSuiteId, displayName: "v7.4 unit: response rules", cases: cases);
        }

        #endregion
    }
}
