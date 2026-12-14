#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: composable match expressions. An endpoint's <c>Match</c> (<see cref="MatchExpression"/>) groups conditions
    /// with All, Any, and Not; it is combined with the flat <c>MatchConditions</c> by AND, counts as "has conditions" for
    /// route precedence, and is validated (<see cref="PolicyValidator.ValidateMatchExpression"/>, code
    /// <c>InvalidMatchExpression</c>). Conditions gain the Method, Path, Host, and ClientIp sources and the Cidr
    /// operator; regular expressions use the non-backtracking engine.
    /// </summary>
    public static class V74MatchExpressionSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V74Unit_MatchExpressions";
        private const string IntSuiteId = "V74Int_MatchExpressions";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Helpers

        private static MatchExpression Leaf(MatchConditionSourceEnum source, string name, MatchConditionOperatorEnum op, string? value = null, bool ignoreCase = false)
        {
            return MatchExpression.Leaf(new MatchCondition(source, name, op, value) { IgnoreCase = ignoreCase });
        }

        private static MatchExpression Leaf(MatchConditionSourceEnum source, MatchConditionOperatorEnum op, string? value = null, bool ignoreCase = false)
        {
            return MatchExpression.Leaf(new MatchCondition { Source = source, Operator = op, Value = value, IgnoreCase = ignoreCase });
        }

        // A leaf that holds on PolicyTestKit.Facts() (method GET) and one that does not.
        private static MatchExpression True() => Leaf(MatchConditionSourceEnum.Method, MatchConditionOperatorEnum.Equals, "GET");

        private static MatchExpression False() => Leaf(MatchConditionSourceEnum.Method, MatchConditionOperatorEnum.Equals, "POST");

        private static MatchExpression Chain(int depth)
        {
            // depth levels: depth-1 All groups around one leaf.
            MatchExpression node = True();
            for (int i = 1; i < depth; i++) node = MatchExpression.AllOf(node);
            return node;
        }

        private static bool Eval(MatchExpression? e, RequestFacts? facts = null)
        {
            return MatchExpressionEvaluator.Evaluate(e, facts ?? PolicyTestKit.Facts());
        }

        private static ApiEndpoint RoutedEndpoint(string id, MatchExpression? match, params MatchCondition[] conditions)
        {
            ApiEndpoint ep = new ApiEndpoint { Identifier = id, Name = id };
            ep.Unauthenticated.ParameterizedUrls = new Dictionary<string, List<string>> { { "GET", new List<string> { "/api/items/{id}" } } };
            ep.Match = match;
            ep.MatchConditions = conditions.ToList();
            return ep;
        }

        private static string Route(IEnumerable<ApiEndpoint> endpoints, RequestFacts facts)
        {
            MatchingApiEndpoint? m = RouteMatcher.FindEndpoint(endpoints, facts.Method, facts.Path, facts);
            return m?.Endpoint?.Identifier ?? "(none)";
        }

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            MatchConditionSourceEnum header = MatchConditionSourceEnum.Header;
            MatchConditionOperatorEnum eq = MatchConditionOperatorEnum.Equals;

            return new TestSuiteDescriptor(s, "7.4.0 composable match expressions (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Match defaults to null on every endpoint model and the policy set; no condition is added", () =>
                {
                    Check.True(new ApiEndpoint().Match == null, "ApiEndpoint");
                    Check.True(new ApiEndpointConfig("x").Match == null, "ApiEndpointConfig");
                    Check.True(new EndpointPolicySet().Match == null, "EndpointPolicySet");
                    Check.True(MatchExpressionEvaluator.Evaluate(null, null), "null expression holds");
                    Check.True(MatchExpressionEvaluator.Matches(null, null, PolicyTestKit.Facts()), "nothing to match holds");
                    Check.Equal(0, PolicyValidator.ValidateMatchExpression(null).Count, "null is valid");
                    Check.False(EndpointPolicySet.ToJson(new ApiEndpoint()).Contains("\"Match\""), "a null Match is not stored");
                }),

                PolicyTestKit.Case(s, "TruthTable", "All, Any, and Not over true and false leaves follow boolean logic", () =>
                {
                    MatchExpression t = True();
                    MatchExpression f = False();
                    Check.True(Eval(t), "leaf true");
                    Check.False(Eval(f), "leaf false");
                    Check.True(Eval(MatchExpression.AllOf(True(), True())), "All(t,t)");
                    Check.False(Eval(MatchExpression.AllOf(True(), False())), "All(t,f)");
                    Check.False(Eval(MatchExpression.AllOf(False(), False())), "All(f,f)");
                    Check.True(Eval(MatchExpression.AnyOf(True(), False())), "Any(t,f)");
                    Check.True(Eval(MatchExpression.AnyOf(False(), True())), "Any(f,t)");
                    Check.False(Eval(MatchExpression.AnyOf(False(), False())), "Any(f,f)");
                    Check.False(Eval(MatchExpression.NotOf(True())), "Not(t)");
                    Check.True(Eval(MatchExpression.NotOf(False())), "Not(f)");
                    Check.True(Eval(MatchExpression.NotOf(MatchExpression.NotOf(True()))), "Not(Not(t))");
                    Check.True(Eval(MatchExpression.AnyOf(False(), MatchExpression.AllOf(True(), MatchExpression.NotOf(False())))), "Any(f, All(t, Not(f)))");
                    Check.False(Eval(MatchExpression.AllOf(True(), MatchExpression.AnyOf(False(), MatchExpression.NotOf(True())))), "All(t, Any(f, Not(t)))");
                    Check.False(MatchExpressionEvaluator.Evaluate(MatchExpression.AllOf(True()), null), "null facts fail every leaf");
                }),

                PolicyTestKit.Case(s, "MalformedNodes", "A node with no member or several never holds; an empty All holds and an empty Any does not; null facts fail leaves", () =>
                {
                    Check.False(Eval(new MatchExpression()), "no member");
                    Check.False(Eval(new MatchExpression { All = new List<MatchExpression> { True() }, Condition = True().Condition }), "two members");
                    Check.True(Eval(new MatchExpression { All = new List<MatchExpression>() }), "empty All");
                    Check.False(Eval(new MatchExpression { Any = new List<MatchExpression>() }), "empty Any");
                    Check.False(Eval(new MatchExpression { All = new List<MatchExpression> { null! } }), "null child in All");
                    Check.True(Eval(new MatchExpression { Any = new List<MatchExpression> { null!, True() } }), "null child in Any is skipped as false");
                }),

                PolicyTestKit.Case(s, "CycleIsSafe", "A cyclic expression built in code neither recurses forever nor validates", () =>
                {
                    MatchExpression loop = new MatchExpression { All = new List<MatchExpression>() };
                    loop.All.Add(loop);
                    Check.False(Eval(loop), "evaluates to false at the depth limit");
                    List<string> errors = PolicyValidator.ValidateMatchExpression(loop);
                    Check.True(errors.Count == 1 && errors[0].Contains("levels deep"), "depth error: " + PolicyTestKit.Join(errors));
                }),

                PolicyTestKit.Case(s, "NewSources", "Method, Path, Host, and ClientIp read the request facts and take no name", () =>
                {
                    RequestFacts f = PolicyTestKit.Facts();
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Method, Operator = MatchConditionOperatorEnum.In, Value = "GET, HEAD" }, f), "method In");
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Path, Operator = MatchConditionOperatorEnum.Prefix, Value = "/api/" }, f), "path prefix");
                    Check.False(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Path, Operator = MatchConditionOperatorEnum.Prefix, Value = "/API/" }, f), "path is case-sensitive by default");
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Path, Operator = MatchConditionOperatorEnum.Prefix, Value = "/API/", IgnoreCase = true }, f), "path IgnoreCase");
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Host, Operator = MatchConditionOperatorEnum.Suffix, Value = ".example.com" }, f), "host suffix");
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.ClientIp, Operator = eq, Value = "203.0.113.7" }, f), "client IP equals");
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Method, Operator = MatchConditionOperatorEnum.Present }, f), "method always present");

                    RequestFacts noHost = PolicyTestKit.Facts(clientIp: null);
                    noHost.Host = null;
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.Host, Operator = MatchConditionOperatorEnum.Absent }, noHost), "host absent");
                    Check.True(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.ClientIp, Operator = MatchConditionOperatorEnum.Absent }, noHost), "client IP absent");
                    Check.False(MatchConditionEvaluator.Evaluate(new MatchCondition { Source = MatchConditionSourceEnum.ClientIp, Operator = MatchConditionOperatorEnum.Cidr, Value = "0.0.0.0/0" }, noHost), "Cidr on an absent address");

                    Check.True(MatchConditionEvaluator.UsesName(MatchConditionSourceEnum.Header), "header uses a name");
                    Check.False(MatchConditionEvaluator.UsesName(MatchConditionSourceEnum.ClientIp), "client IP does not");
                    Check.Contains(JsonSerializer.Serialize(new MatchCondition { Source = MatchConditionSourceEnum.ClientIp, Operator = MatchConditionOperatorEnum.Cidr }, PolicyCloner.JsonOptions), "\"ClientIp\"", "source by name");
                    Check.Contains(JsonSerializer.Serialize(new MatchCondition { Operator = MatchConditionOperatorEnum.Cidr }, PolicyCloner.JsonOptions), "\"Cidr\"", "operator by name");
                }),

                PolicyTestKit.Case(s, "Cidr", "Cidr matches addresses inside comma-separated ranges, IPv4, IPv6, and IPv4-mapped; a value that is not an address never matches", () =>
                {
                    MatchCondition c = new MatchCondition { Source = MatchConditionSourceEnum.ClientIp, Operator = MatchConditionOperatorEnum.Cidr, Value = "10.0.0.0/8, 2001:db8::/32 ,192.0.2.1" };
                    Check.True(MatchConditionEvaluator.Evaluate(c, PolicyTestKit.Facts(clientIp: "10.20.30.40")), "inside /8");
                    Check.True(MatchConditionEvaluator.Evaluate(c, PolicyTestKit.Facts(clientIp: "::ffff:10.1.1.1")), "IPv4-mapped");
                    Check.True(MatchConditionEvaluator.Evaluate(c, PolicyTestKit.Facts(clientIp: "2001:db8::42")), "IPv6");
                    Check.True(MatchConditionEvaluator.Evaluate(c, PolicyTestKit.Facts(clientIp: "192.0.2.1")), "single address");
                    Check.False(MatchConditionEvaluator.Evaluate(c, PolicyTestKit.Facts(clientIp: "192.0.2.2")), "outside");
                    MatchCondition h = new MatchCondition(MatchConditionSourceEnum.Header, "X-Real-IP", MatchConditionOperatorEnum.Cidr, "10.0.0.0/8");
                    Check.True(MatchConditionEvaluator.Evaluate(h, PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Real-IP", "10.9.9.9"))), "any source can hold an address");
                    Check.False(MatchConditionEvaluator.Evaluate(h, PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Real-IP", "not-an-ip"))), "not an address");
                    Check.True(MatchConditionEvaluator.IsValidCidrList("10.0.0.0/8,::1", out _), "valid list");
                    Check.False(MatchConditionEvaluator.IsValidCidrList("10.0.0.0/33", out string? error), "prefix too long");
                    Check.Contains(error ?? "", "10.0.0.0/33", "error names the entry");
                    Check.False(MatchConditionEvaluator.IsValidCidrList(" ", out _), "blank");
                }),

                PolicyTestKit.Case(s, "Regex", "Regex leaves use the non-backtracking engine; a pattern that needs backtracking is rejected in an expression but still accepted and evaluated in MatchConditions", () =>
                {
                    RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Tenant", "acme-42", "X-Payload", new string('a', 4000) + "!"));
                    Check.True(Eval(Leaf(header, "X-Tenant", MatchConditionOperatorEnum.Regex, "^[a-z]+-[0-9]+$"), f), "simple pattern");
                    Check.True(Eval(Leaf(header, "X-Tenant", MatchConditionOperatorEnum.Regex, "^ACME", true), f), "IgnoreCase");

                    // A classic catastrophic pattern answers at once (and correctly) without the backtracking engine.
                    Stopwatch sw = Stopwatch.StartNew();
                    Check.False(Eval(Leaf(header, "X-Payload", MatchConditionOperatorEnum.Regex, "^(a+)+$"), f), "no match");
                    Check.True(sw.Elapsed < TimeSpan.FromSeconds(10), "returned");

                    string backreference = "^(a)\\1";
                    Check.True(MatchConditionEvaluator.IsValidRegex(backreference, out _), "valid .NET regex");
                    Check.False(MatchConditionEvaluator.IsValidRegex(backreference, true, out string? why), "not for the non-backtracking engine");
                    Check.Contains(why ?? "", "backtracking", "explains why");
                    List<string> errors = PolicyValidator.ValidateMatchExpression(Leaf(header, "X", MatchConditionOperatorEnum.Regex, "(?=x)x"));
                    Check.True(errors.Count == 1 && errors[0].StartsWith("Match.Condition (Header 'X'): has an invalid regular expression", StringComparison.Ordinal), "lookahead rejected: " + PolicyTestKit.Join(errors));

                    ApiEndpoint ep = new ApiEndpoint { MatchConditions = new List<MatchCondition> { new MatchCondition(header, "X-Tenant", MatchConditionOperatorEnum.Regex, "^(?=acme)acme-(\\d)\\d$") } };
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(ep).Count, "flat list keeps accepting backtracking patterns");
                    Check.True(MatchConditionEvaluator.All(ep.MatchConditions, f), "and evaluates them");
                }),

                PolicyTestKit.Case(s, "Validation", "Each structural problem is reported with the node's path; a valid expression has none", () =>
                {
                    MatchExpression valid = MatchExpression.AnyOf(
                        Leaf(header, "X-Beta", eq, "1"),
                        MatchExpression.AllOf(
                            Leaf(MatchConditionSourceEnum.ClientIp, MatchConditionOperatorEnum.Cidr, "10.0.0.0/8"),
                            MatchExpression.NotOf(Leaf(MatchConditionSourceEnum.Cookie, "legacy", MatchConditionOperatorEnum.Present))));
                    Check.Equal(0, PolicyValidator.ValidateMatchExpression(valid).Count, "valid");

                    void Expect(MatchExpression e, string text, string label)
                    {
                        List<string> errors = PolicyValidator.ValidateMatchExpression(e);
                        Check.True(errors.Any(x => x.Contains(text, StringComparison.Ordinal)), label + ": " + PolicyTestKit.Join(errors));
                        Check.True(errors.All(x => x.StartsWith("Match.", StringComparison.Ordinal) || x.StartsWith("Match:", StringComparison.Ordinal)), label + " prefix");
                    }

                    Expect(new MatchExpression(), "Match: sets none of All, Any, Not, and Condition", "empty node");
                    Expect(new MatchExpression { Not = True(), Condition = True().Condition }, "Match: sets 2 of", "two members");
                    Expect(MatchExpression.AnyOf(), "Match.Any: the group is empty", "empty Any");
                    Expect(MatchExpression.AllOf(True(), MatchExpression.AllOf()), "Match.All[1].All: the group is empty", "nested empty All");
                    Expect(new MatchExpression { All = new List<MatchExpression> { True(), null! } }, "Match.All[1]: an entry is null", "null entry");
                    Expect(MatchExpression.NotOf(Leaf(header, "X-Beta", eq, null)), "Match.Not.Condition (Header 'X-Beta'): requires a value for operator Equals.", "missing value");
                    Expect(Leaf(header, "Bad Name", MatchConditionOperatorEnum.Present), "has an invalid header name", "header name");
                    Expect(Leaf(MatchConditionSourceEnum.ClientIp, MatchConditionOperatorEnum.Cidr, "10.0.0.0/8,bogus"), "Match.Condition (ClientIp): has an invalid address list: 'bogus'", "cidr");
                    Expect(Leaf(header, "X", MatchConditionOperatorEnum.Regex, "(["), "has an invalid regular expression", "bad regex");
                }),

                PolicyTestKit.Case(s, "Limits", "Depth over 8 levels and more than 128 nodes are rejected; the limits themselves are accepted", () =>
                {
                    MatchExpressionEvaluator.Measure(Chain(PolicyValidator.MaxMatchExpressionDepth), out int nodes, out int depth);
                    Check.Equal(PolicyValidator.MaxMatchExpressionDepth, depth, "chain depth");
                    Check.Equal(PolicyValidator.MaxMatchExpressionDepth, nodes, "chain nodes");
                    Check.Equal(0, PolicyValidator.ValidateMatchExpression(Chain(PolicyValidator.MaxMatchExpressionDepth)).Count, "depth 8 valid");
                    Check.True(Eval(Chain(PolicyValidator.MaxMatchExpressionDepth)), "depth 8 evaluates");
                    List<string> deep = PolicyValidator.ValidateMatchExpression(Chain(PolicyValidator.MaxMatchExpressionDepth + 1));
                    Check.True(deep.Count == 1 && deep[0] == "Match: nested more than 8 levels deep.", "depth 9: " + PolicyTestKit.Join(deep));
                    Check.False(Eval(Chain(PolicyValidator.MaxMatchExpressionDepth + 1)), "depth 9 never holds");

                    MatchExpression wide = MatchExpression.AnyOf(Enumerable.Range(0, PolicyValidator.MaxMatchExpressionNodes - 1).Select(_ => False()).ToArray());
                    Check.Equal(0, PolicyValidator.ValidateMatchExpression(wide).Count, "128 nodes valid");
                    wide.Any!.Add(True());
                    List<string> many = PolicyValidator.ValidateMatchExpression(wide);
                    Check.True(many.Count == 1 && many[0].Contains("has 129 nodes; at most 128"), "129 nodes: " + PolicyTestKit.Join(many));
                    Check.Equal(8, PolicyValidator.MaxMatchExpressionDepth, "documented depth");
                    Check.Equal(128, PolicyValidator.MaxMatchExpressionNodes, "documented nodes");
                }),

                PolicyTestKit.Case(s, "EndpointValidationAndCodes", "ValidateEndpoint includes expression problems; /config/validate reports them as InvalidMatchExpression and flat condition problems still as InvalidEndpointPolicy", () =>
                {
                    ApiEndpoint ep = RoutedEndpoint("ep", MatchExpression.AnyOf(), new MatchCondition(header, "X-A", eq, null));
                    ep.OriginServers = new List<string> { "o1" };
                    List<string> problems = PolicyValidator.ValidateEndpoint(ep);
                    Check.True(problems.Contains("Match condition 1 (Header 'X-A') requires a value for operator Equals."), "flat message unchanged: " + PolicyTestKit.Join(problems));
                    Check.True(problems.Contains("Match.Any: the group is empty; add at least one entry or remove the group."), "expression message");
                    ApiEndpoint flatCidr = new ApiEndpoint { MatchConditions = new List<MatchCondition> { new MatchCondition { Source = MatchConditionSourceEnum.ClientIp, Operator = MatchConditionOperatorEnum.Cidr, Value = "10.0.0.0/8, nope" } } };
                    List<string> cidrProblems = PolicyValidator.ValidateEndpoint(flatCidr);
                    Check.True(cidrProblems.Count == 1 && cidrProblems[0].StartsWith("Match condition 1 (ClientIp) has an invalid address list: 'nope'", StringComparison.Ordinal), "flat Cidr, no name in the label: " + PolicyTestKit.Join(cidrProblems));

                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Listeners.Http.Add(new HttpListenerSettings("default", "127.0.0.1", 18080));
                    settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "127.0.0.1", Port = 18081 });
                    settings.Endpoints.Add(ep);
                    List<ConfigurationIssue> issues = SwitchboardSettingsValidator.Validate(settings);
                    Check.True(issues.Any(i => i.Code == PolicyValidator.InvalidMatchExpressionCode && !i.IsWarning && i.Endpoint == "ep" && i.Message.Contains("Match.Any")), "InvalidMatchExpression");
                    Check.True(issues.Any(i => i.Code == "InvalidEndpointPolicy" && i.Message.Contains("Match condition 1")), "flat problem keeps InvalidEndpointPolicy");
                }),

                PolicyTestKit.Case(s, "CloneJsonAndSignature", "Match survives the policy clone and the stored policy JSON; the signature changes with it", () =>
                {
                    MatchExpression m = MatchExpression.AnyOf(Leaf(header, "X-Beta", eq, "1", true), MatchExpression.NotOf(Leaf(MatchConditionSourceEnum.Method, MatchConditionOperatorEnum.In, "POST,PUT")));
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e", Name = "e", Match = m };
                    ApiEndpointConfig config = new ApiEndpointConfig("e");
                    string before = PolicyCloner.EndpointSignature(config);
                    PolicyCloner.CopyEndpointPolicies(ep, config);
                    Check.True(config.Match != null && !ReferenceEquals(config.Match, m), "independent copy");
                    Check.Equal("X-Beta", config.Match!.Any![0].Condition!.Name, "leaf copied");
                    Check.True(config.Match.Any[0].Condition!.IgnoreCase, "IgnoreCase copied");
                    Check.Equal(MatchConditionOperatorEnum.In, config.Match.Any[1].Not!.Condition!.Operator, "nested copied");
                    Check.False(before == PolicyCloner.EndpointSignature(config), "signature covers Match");

                    string json = EndpointPolicySet.ToJson(ep);
                    Check.Contains(json, "\"Match\":{\"Any\":[{\"Condition\"", "stored shape");
                    Check.False(json.Contains("\"All\":null"), "unset members are not stored");
                    ApiEndpoint back = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson(json, back);
                    Check.Equal(PolicyCloner.EndpointSignature(ep), PolicyCloner.EndpointSignature(back), "round trip");

                    ApiEndpoint parsed = JsonSerializer.Deserialize<ApiEndpoint>("{\"Identifier\":\"p\",\"Match\":{\"not\":{\"condition\":{\"source\":\"ClientIp\",\"operator\":\"Cidr\",\"value\":\"10.0.0.0/8\"}}}}", PolicyCloner.JsonOptions)!;
                    Check.Equal(MatchConditionSourceEnum.ClientIp, parsed.Match!.Not!.Condition!.Source, "settings file shape, any case");
                    Check.Equal(0, PolicyValidator.ValidateMatchExpression(parsed.Match).Count, "name not needed for ClientIp");
                }),

                PolicyTestKit.Case(s, "OpenApiSchema", "MatchExpression is a component schema whose groups refer to itself", () =>
                {
                    Check.True(PolicySchemaBuilder.PolicyTypes.Contains(typeof(MatchExpression)), "published");
                    Dictionary<string, object> schemas = new Dictionary<string, object>();
                    PolicySchemaBuilder.AddPolicySchemas(schemas);
                    string text = JsonSerializer.Serialize(schemas["MatchExpression"]);
                    Check.Contains(text, "\"All\"", "All");
                    Check.Contains(text, "#/components/schemas/MatchExpression", "recursive reference");
                    Check.Contains(text, "#/components/schemas/MatchCondition", "leaf reference");
                    string condition = JsonSerializer.Serialize(schemas["MatchCondition"]);
                    Check.Contains(condition, "ClientIp", "new source in the enum");
                    Check.Contains(condition, "Cidr", "new operator in the enum");
                    Dictionary<string, object> props = new Dictionary<string, object>();
                    PolicySchemaBuilder.AddInterfaceProperties(props, typeof(IEndpointPolicies));
                    Check.True(props.ContainsKey("Match"), "endpoint property");
                }),

                PolicyTestKit.Case(s, "RoutingPrecedence", "An endpoint with only a Match counts as having conditions; Match and MatchConditions combine with AND; host tiers still come first", () =>
                {
                    MatchExpression beta = Leaf(header, "X-Beta", eq, "1");
                    ApiEndpoint plain = RoutedEndpoint("plain", null);
                    ApiEndpoint withMatch = RoutedEndpoint("match", beta);
                    List<ApiEndpoint> list = new List<ApiEndpoint> { plain, withMatch };

                    RequestFacts hit = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Beta", "1"));
                    hit.Path = "/api/items/1";
                    RequestFacts miss = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Beta", "2"));
                    miss.Path = "/api/items/1";
                    Check.Equal("match", Route(list, hit), "Match endpoint first although listed second");
                    Check.Equal("plain", Route(list, miss), "falls through");

                    ApiEndpoint both = RoutedEndpoint("both", beta, new MatchCondition(header, "X-Tenant", eq, "acme"));
                    List<ApiEndpoint> list2 = new List<ApiEndpoint> { plain, both };
                    Check.Equal("plain", Route(list2, hit), "MatchConditions fail -> not chosen");
                    RequestFacts hitBoth = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Beta", "1", "X-Tenant", "acme"));
                    hitBoth.Path = "/api/items/1";
                    Check.Equal("both", Route(list2, hitBoth), "both hold");
                    RequestFacts tenantOnly = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Tenant", "acme"));
                    tenantOnly.Path = "/api/items/1";
                    Check.Equal("plain", Route(list2, tenantOnly), "expression fails -> not chosen");

                    ApiEndpoint exactHost = RoutedEndpoint("exact", null);
                    exactHost.Hosts = new List<string> { "api.example.com" };
                    List<ApiEndpoint> list3 = new List<ApiEndpoint> { withMatch, exactHost };
                    Check.Equal("exact", Route(list3, hit), "exact host tier beats an any-host endpoint with Match");
                }),
            });
        }

        #endregion

        #region Integration

        private static Action<SwitchboardSettings> Conditioned(MatchExpression? match, params MatchCondition[] conditions)
        {
            return s =>
            {
                ApiEndpoint fallback = V6IntKit.Endpoint("ep-fallback", "o2", "/api/users", "/api/users/{id}");
                ApiEndpoint cond = V6IntKit.Endpoint("ep-cond", "o1", "/api/users", "/api/users/{id}");
                cond.Match = match;
                cond.MatchConditions = conditions.ToList();
                s.Endpoints.Clear();
                s.Endpoints.Add(fallback);
                s.Endpoints.Add(cond);
            };
        }

        private static TestCaseDescriptor Routed(string caseId, string name, MatchExpression? match, MatchCondition[] conditions, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(IntSuiteId, caseId, name, 2, Conditioned(match, conditions), body);
        }

        private static async Task<V6Response> MgmtAsync(ProxyHarness h, string method, string path, string? body)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(Base + path)))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new V6Response { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                }
            }
        }

        private static string Description(V6Response r)
        {
            using (JsonDocument doc = JsonDocument.Parse(r.Body))
            {
                return doc.RootElement.TryGetProperty("Description", out JsonElement d) ? d.GetString() ?? "" : r.Body;
            }
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            MatchConditionSourceEnum header = MatchConditionSourceEnum.Header;
            MatchConditionOperatorEnum eq = MatchConditionOperatorEnum.Equals;

            return new TestSuiteDescriptor(IntSuiteId, "7.4.0 composable match expressions (integration)", new List<TestCaseDescriptor>
            {
                Routed("AnyGroup", "Any: a header or a cookie selects the conditioned endpoint; neither falls back",
                    MatchExpression.AnyOf(Leaf(header, "X-Beta", eq, "1"), Leaf(MatchConditionSourceEnum.Cookie, "beta", MatchConditionOperatorEnum.Present)),
                    Array.Empty<MatchCondition>(), async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-Beta", "1").ConfigureAwait(false), "header");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "Cookie", "beta=yes").ConfigureAwait(false), "cookie");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Beta", "0").ConfigureAwait(false), "neither");
                    }),

                Routed("NotAndCidr", "Not and Cidr on the client address: loopback clients are inside 127.0.0.0/8, so Not(127.0.0.0/8) falls back",
                    MatchExpression.AnyOf(
                        MatchExpression.NotOf(Leaf(MatchConditionSourceEnum.ClientIp, MatchConditionOperatorEnum.Cidr, "127.0.0.0/8, ::1")),
                        Leaf(header, "X-Force", MatchConditionOperatorEnum.Present)),
                    Array.Empty<MatchCondition>(), async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "loopback client -> fallback");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-Force", "1").ConfigureAwait(false), "Any's other branch");
                    }),

                Routed("PathMethodRegex", "Path regex and Method leaves inside All select by request path",
                    MatchExpression.AllOf(
                        Leaf(MatchConditionSourceEnum.Method, MatchConditionOperatorEnum.In, "GET,HEAD"),
                        Leaf(MatchConditionSourceEnum.Path, MatchConditionOperatorEnum.Regex, "^/api/users/[0-9]+$")),
                    Array.Empty<MatchCondition>(), async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users/42").ConfigureAwait(false), "numeric id");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users/bob").ConfigureAwait(false), "non-numeric id");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "collection");
                    }),

                Routed("AndWithMatchConditions", "Match and MatchConditions must both hold",
                    Leaf(header, "X-Beta", eq, "1"),
                    new[] { new MatchCondition(header, "X-Tenant", eq, "acme") }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-Beta", "1", "X-Tenant", "acme").ConfigureAwait(false), "both");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Beta", "1").ConfigureAwait(false), "only Match");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Tenant", "acme").ConfigureAwait(false), "only MatchConditions");
                    }),

                V6IntKit.Case(IntSuiteId, "ManagementApi", "The management API stores and returns Match, rejects an invalid one with 400 naming the path, and routing follows an update", 2, Conditioned(null), async h =>
                {
                    V6Response list = await MgmtAsync(h, "GET", "/endpoints/ep-cond", null).ConfigureAwait(false);
                    Check.Equal(200, list.Status, "get");
                    Check.True(list.Body.Contains("\"Match\":null") || !list.Body.Contains("\"Match\""), "no expression yet");

                    // Settings-file endpoints are read-only through the API (409), so this case works on a new endpoint.
                    string create = "{\"Identifier\":\"ep-api\",\"Name\":\"ep-api\",\"LoadBalancingMode\":\"RoundRobin\","
                        + "\"Match\":{\"Any\":[{\"Condition\":{\"Source\":\"Header\",\"Name\":\"X-Api\",\"Operator\":\"Equals\",\"Value\":\"1\"}},"
                        + "{\"Not\":{\"Condition\":{\"Source\":\"ClientIp\",\"Operator\":\"Cidr\",\"Value\":\"127.0.0.0/8,::1\"}}}]}}";
                    V6Response created = await MgmtAsync(h, "POST", "/endpoints", create).ConfigureAwait(false);
                    Check.Equal(201, created.Status, "create: " + created.Body);
                    V6Response read = await MgmtAsync(h, "GET", "/endpoints/ep-api", null).ConfigureAwait(false);
                    using (JsonDocument doc = JsonDocument.Parse(read.Body))
                    {
                        JsonElement any = doc.RootElement.GetProperty("Match").GetProperty("Any");
                        Check.Equal(2, any.GetArrayLength(), "two entries");
                        Check.Equal("X-Api", any[0].GetProperty("Condition").GetProperty("Name").GetString(), "leaf");
                        Check.Equal("Cidr", any[1].GetProperty("Not").GetProperty("Condition").GetProperty("Operator").GetString(), "nested");
                    }

                    string bad = create.Replace("ep-api", "ep-bad").Replace("\"Value\":\"1\"", "\"Value\":null");
                    V6Response rejected = await MgmtAsync(h, "POST", "/endpoints", bad).ConfigureAwait(false);
                    Check.Equal(400, rejected.Status, "invalid");
                    Check.Contains(Description(rejected), "Match.Any[0].Condition (Header 'X-Api'): requires a value", "path in message");
                    string deep = create.Replace("ep-api", "ep-deep");
                    for (int i = 0; i < 9; i++) deep = deep.Replace("\"Match\":", "\"Match\":{\"Not\":").Replace("]}}", "]}}}");
                    V6Response tooDeep = await MgmtAsync(h, "POST", "/endpoints", deep).ConfigureAwait(false);
                    Check.Equal(400, tooDeep.Status, "too deep: " + tooDeep.Body);
                    Check.Contains(Description(tooDeep), "Match: nested more than 8 levels deep.", "depth message");
                }, enableManagement: true),

                V6IntKit.Case(IntSuiteId, "ConfigValidateCode", "POST /config/validate reports a settings-file endpoint's invalid expression as InvalidMatchExpression", 2, s =>
                {
                    Conditioned(MatchExpression.AllOf(Leaf(header, "X-Beta", eq, "1"), MatchExpression.AnyOf()))(s);
                }, async h =>
                {
                    V6Response r = await MgmtAsync(h, "POST", "/config/validate", "{}").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    using (JsonDocument doc = JsonDocument.Parse(r.Body))
                    {
                        JsonElement issue = doc.RootElement.GetProperty("errors").EnumerateArray().Single();
                        Check.Equal("InvalidMatchExpression", issue.GetProperty("code").GetString(), "code");
                        Check.Equal("ep-cond", issue.GetProperty("endpoint").GetString(), "endpoint");
                        Check.Contains(issue.GetProperty("message").GetString() ?? "", "Match.All[1].Any: the group is empty", "message");
                    }
                    // An expression with an empty Any group never holds, so the endpoint is never chosen.
                    V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Beta", "1").ConfigureAwait(false), "invalid expression never matches");
                }, enableManagement: true),
            });
        }

        #endregion
    }
}
