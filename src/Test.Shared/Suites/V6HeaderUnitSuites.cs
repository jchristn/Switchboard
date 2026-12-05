namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text.RegularExpressions;

    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for <see cref="HeaderTemplate"/> and <see cref="HeaderRuleApplier"/>.
    /// </summary>
    public static class V6HeaderUnitSuites
    {
        #region Private-Members

        private const string TemplateSuiteId = "V6Unit_HeaderTemplate";
        private const string ApplierSuiteId = "V6Unit_HeaderRuleApplier";

        #endregion

        #region Public-Members

        /// <summary>
        /// All header unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { TemplateSuite(), ApplierSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the header template suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor TemplateSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // Every built-in scalar variable.
            AddVariable(cases, "client_ip", "203.0.113.7");
            AddVariable(cases, "peer_ip", "10.0.0.1");
            AddVariable(cases, "request_id", "req-1");
            AddVariable(cases, "host", "api.example.com");
            AddVariable(cases, "scheme", "https");
            AddVariable(cases, "method", "GET");
            AddVariable(cases, "path", "/api/items/42");
            AddVariable(cases, "endpoint", "ep-1");
            AddVariable(cases, "origin", "origin-1");
            AddVariable(cases, "identity", "alice");

            cases.Add(T("NullTemplate", "A null template expands to an empty string", () =>
            {
                Check.Equal("", HeaderTemplate.Expand(null, Facts()), "null template");
            }));

            cases.Add(T("EmptyTemplate", "An empty template expands to an empty string", () =>
            {
                Check.Equal("", HeaderTemplate.Expand("", Facts()), "empty template");
            }));

            cases.Add(T("NoBracesUnchanged", "A template without braces is returned unchanged", () =>
            {
                Check.Equal("plain value", HeaderTemplate.Expand("plain value", Facts()), "plain");
            }));

            cases.Add(T("MixedLiteralAndVariables", "Variables are expanded inside literal text", () =>
            {
                Check.Equal("ip=203.0.113.7;id=req-1;", HeaderTemplate.Expand("ip={client_ip};id={request_id};", Facts()), "mixed");
            }));

            cases.Add(T("RepeatedVariable", "The same variable may appear multiple times", () =>
            {
                Check.Equal("alice/alice", HeaderTemplate.Expand("{identity}/{identity}", Facts()), "repeat");
            }));

            cases.Add(T("VariableNamesCaseInsensitive", "Built-in variable names are case-insensitive", () =>
            {
                Check.Equal("203.0.113.7 GET", HeaderTemplate.Expand("{CLIENT_IP} {Method}", Facts()), "case");
            }));

            cases.Add(T("TimestampFormat", "{timestamp} expands to UTC ISO 8601 with milliseconds", () =>
            {
                string v = HeaderTemplate.Expand("{timestamp}", Facts());
                Check.True(Regex.IsMatch(v, "^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}\\.\\d{3}Z$"), "timestamp format, got " + v);
                DateTime parsed = DateTime.Parse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
                Check.True(Math.Abs((DateTime.UtcNow - parsed).TotalMinutes) < 5, "timestamp is close to now");
            }));

            cases.Add(T("TimestampWithoutFacts", "{timestamp} expands even when facts are null", () =>
            {
                string v = HeaderTemplate.Expand("{timestamp}", null);
                Check.True(v.Length == 24 && v.EndsWith("Z", StringComparison.Ordinal), "timestamp without facts, got " + v);
            }));

            cases.Add(T("NullFactsScalarsEmpty", "Request variables expand to empty when facts are null", () =>
            {
                Check.Equal("[][][][]", HeaderTemplate.Expand("[{client_ip}][{host}][{identity}][{origin}]", null), "null facts");
            }));

            cases.Add(T("NullFactsPrefixedEmpty", "Prefixed variables expand to empty when facts are null", () =>
            {
                Check.Equal("[][][][][]", HeaderTemplate.Expand("[{header:X-A}][{query:a}][{cookie:c}][{route:id}][{route.id}]", null), "null facts prefixed");
            }));

            cases.Add(T("UnsetFactValueEmpty", "A known variable whose value is unset expands to empty", () =>
            {
                RequestFacts f = new RequestFacts();
                Check.Equal("<>", HeaderTemplate.Expand("<{identity}>", f), "unset identity");
                Check.Equal("<>", HeaderTemplate.Expand("<{origin}>", f), "unset origin");
            }));

            cases.Add(T("HeaderVariable", "{header:Name} expands to the request header value", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-Tenant", "acme"));
                Check.Equal("t=acme", HeaderTemplate.Expand("t={header:X-Tenant}", f), "header");
            }));

            cases.Add(T("HeaderVariableCaseInsensitiveName", "Header lookups ignore case of the header name", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-Tenant", "acme"));
                Check.Equal("acme", HeaderTemplate.Expand("{header:x-tenant}", f), "lower-case name");
                Check.Equal("acme", HeaderTemplate.Expand("{HEADER:X-TENANT}", f), "upper-case prefix and name");
            }));

            cases.Add(T("HeaderVariableMultiValue", "A multi-value header expands to its comma-joined values", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "1", "X-A", "2"));
                Check.Equal("1,2", HeaderTemplate.Expand("{header:X-A}", f), "multi-value");
            }));

            cases.Add(T("HeaderVariableMissing", "A missing header expands to empty", () =>
            {
                Check.Equal("x=", HeaderTemplate.Expand("x={header:X-Missing}", Facts()), "missing header");
            }));

            cases.Add(T("QueryVariable", "{query:name} expands to the query parameter", () =>
            {
                RequestFacts f = Facts(null, PolicyTestKit.Nvc("page", "3"));
                Check.Equal("p3", HeaderTemplate.Expand("p{query:page}", f), "query");
            }));

            cases.Add(T("QueryVariableMissing", "A missing query parameter expands to empty", () =>
            {
                Check.Equal("p", HeaderTemplate.Expand("p{query:page}", Facts()), "missing query");
            }));

            cases.Add(T("CookieVariable", "{cookie:name} expands to the cookie value", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("Cookie", "sid=abc; theme=dark"));
                Check.Equal("dark", HeaderTemplate.Expand("{cookie:theme}", f), "cookie");
            }));

            cases.Add(T("CookieVariableCaseSensitive", "Cookie names are case-sensitive", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("Cookie", "sid=abc"));
                Check.Equal("", HeaderTemplate.Expand("{cookie:SID}", f), "different case not found");
                Check.Equal("abc", HeaderTemplate.Expand("{cookie:sid}", f), "exact case found");
            }));

            cases.Add(T("CookieVariableMissing", "A missing cookie expands to empty", () =>
            {
                Check.Equal("[]", HeaderTemplate.Expand("[{cookie:sid}]", Facts()), "missing cookie");
            }));

            cases.Add(T("RouteColonVariable", "{route:name} expands to a route parameter", () =>
            {
                RequestFacts f = Facts();
                f.RouteParameters = PolicyTestKit.Nvc("id", "42");
                Check.Equal("item-42", HeaderTemplate.Expand("item-{route:id}", f), "route colon");
            }));

            cases.Add(T("RouteDotVariable", "{route.name} is an alias for {route:name}", () =>
            {
                RequestFacts f = Facts();
                f.RouteParameters = PolicyTestKit.Nvc("id", "42");
                Check.Equal("item-42", HeaderTemplate.Expand("item-{route.id}", f), "route dot");
                Check.Equal("42", HeaderTemplate.Expand("{ROUTE.id}", f), "route dot case-insensitive prefix");
            }));

            cases.Add(T("RouteVariableMissing", "A missing route parameter expands to empty", () =>
            {
                Check.Equal("x", HeaderTemplate.Expand("x{route:nope}{route.nope}", Facts()), "missing route");
            }));

            cases.Add(T("UnknownVariableLiteral", "Unknown variables are left unchanged", () =>
            {
                Check.Equal("a{nope}b", HeaderTemplate.Expand("a{nope}b", Facts()), "unknown");
            }));

            cases.Add(T("UnknownPrefixLiteral", "An unknown prefix is left unchanged", () =>
            {
                Check.Equal("{env:HOME}", HeaderTemplate.Expand("{env:HOME}", Facts()), "unknown prefix");
            }));

            cases.Add(T("PrefixWithoutArgumentLiteral", "A prefix without an argument is left unchanged", () =>
            {
                Check.Equal("{header:}", HeaderTemplate.Expand("{header:}", Facts()), "header without name");
                Check.Equal("{route.}", HeaderTemplate.Expand("{route.}", Facts()), "route dot without name");
                Check.Equal("{:x}", HeaderTemplate.Expand("{:x}", Facts()), "empty prefix");
            }));

            cases.Add(T("EmptyBracesLiteral", "Empty braces are left unchanged", () =>
            {
                Check.Equal("a{}b", HeaderTemplate.Expand("a{}b", Facts()), "empty braces");
            }));

            cases.Add(T("UnclosedBraceLiteral", "An unclosed brace is left unchanged", () =>
            {
                Check.Equal("a{client_ip", HeaderTemplate.Expand("a{client_ip", Facts()), "unclosed");
                Check.Equal("x}", HeaderTemplate.Expand("x}", Facts()), "lone closing brace");
            }));

            cases.Add(T("DoubleOpenBrace", "A doubled opening brace keeps the outer brace and expands the inner variable", () =>
            {
                Check.Equal("{203.0.113.7}", HeaderTemplate.Expand("{{client_ip}}", Facts()), "nested braces");
            }));

            cases.Add(T("ExtraVariable", "Caller-supplied extra variables are expanded", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "status", "503" } };
                Check.Equal("s=503", HeaderTemplate.Expand("s={status}", Facts(), extra), "extra");
            }));

            cases.Add(T("ExtraVariableCaseInsensitive", "Extra variable names are matched case-insensitively", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "Status", "503" } };
                Check.Equal("503", HeaderTemplate.Expand("{STATUS}", Facts(), extra), "extra case");
            }));

            cases.Add(T("ExtraOverridesBuiltIn", "An extra variable takes precedence over a built-in of the same name", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "host", "override.example" } };
                Check.Equal("override.example", HeaderTemplate.Expand("{host}", Facts(), extra), "override");
            }));

            cases.Add(T("ExtraNullValueEmpty", "An extra variable with a null value expands to empty", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "status", null } };
                Check.Equal("[]", HeaderTemplate.Expand("[{status}]", Facts(), extra), "null extra");
            }));

            cases.Add(T("ExtraWithNullFacts", "Extra variables expand when facts are null", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "message", "down" } };
                Check.Equal("down", HeaderTemplate.Expand("{message}", null, extra), "extra without facts");
            }));

            cases.Add(T("HeaderModeStripsCrLf", "Header mode removes CR and LF from expanded values (injection guard)", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-Evil", "a\r\nSet-Cookie: x=1"));
                string v = HeaderTemplate.Expand("v={header:X-Evil}", f);
                Check.Equal("v=aSet-Cookie: x=1", v, "CR/LF stripped");
                Check.False(v.Contains('\r') || v.Contains('\n'), "no CR or LF");
            }));

            cases.Add(T("HeaderModeIsDefault", "Header mode (CR/LF stripping) is the default", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "x", "a\nb\rc" } };
                Check.Equal("abc", HeaderTemplate.Expand("{x}", null, extra), "default strips");
            }));

            cases.Add(T("BodyModeKeepsCrLf", "Body mode keeps CR and LF in expanded values", () =>
            {
                Dictionary<string, string?> extra = new Dictionary<string, string?> { { "x", "line1\r\nline2" } };
                Check.Equal("<line1\r\nline2>", HeaderTemplate.Expand("<{x}>", null, extra, false), "body keeps");
            }));

            cases.Add(T("BodyModeKeepsLiteralNewlines", "Literal newlines in a body template are preserved", () =>
            {
                Check.Equal("a\nGET\n", HeaderTemplate.Expand("a\n{method}\n", Facts(), null, false), "literal newlines");
            }));

            cases.Add(T("ValidateNullAndEmpty", "Validate accepts null and empty templates", () =>
            {
                Check.True(HeaderTemplate.Validate(null, out string? u1), "null valid");
                Check.Equal<string?>(null, u1, "no unknown for null");
                Check.True(HeaderTemplate.Validate("", out string? u2), "empty valid");
                Check.Equal<string?>(null, u2, "no unknown for empty");
            }));

            cases.Add(T("ValidateAllBuiltIns", "Validate accepts every built-in variable", () =>
            {
                string all = "{client_ip}{peer_ip}{request_id}{host}{scheme}{method}{path}{endpoint}{origin}{identity}{timestamp}";
                Check.True(HeaderTemplate.Validate(all, out string? unknown), "all built-ins valid, unknown=" + unknown);
            }));

            cases.Add(T("ValidateBuiltInsCaseInsensitive", "Validate accepts built-ins in any case", () =>
            {
                Check.True(HeaderTemplate.Validate("{CLIENT_IP} {Timestamp}", out _), "case-insensitive");
            }));

            cases.Add(T("ValidatePrefixed", "Validate accepts header:, query:, cookie:, route: and route. forms", () =>
            {
                Check.True(HeaderTemplate.Validate("{header:X-A}{query:q}{cookie:c}{route:id}{route.id}{HEADER:x}", out string? unknown), "prefixed valid, unknown=" + unknown);
            }));

            cases.Add(T("ValidateUnknown", "Validate rejects an unknown variable and reports it", () =>
            {
                Check.False(HeaderTemplate.Validate("x {nope} y", out string? unknown), "unknown invalid");
                Check.Equal<string?>("nope", unknown, "unknown name");
            }));

            cases.Add(T("ValidateReportsFirstUnknown", "Validate reports the first unknown variable", () =>
            {
                Check.False(HeaderTemplate.Validate("{host}{first}{second}", out string? unknown), "invalid");
                Check.Equal<string?>("first", unknown, "first unknown");
            }));

            cases.Add(T("ValidatePrefixWithoutArgument", "Validate rejects a prefix without an argument", () =>
            {
                Check.False(HeaderTemplate.Validate("{header:}", out string? unknown), "header: invalid");
                Check.Equal<string?>("header:", unknown, "unknown name");
                Check.False(HeaderTemplate.Validate("{route.}", out _), "route. invalid");
            }));

            cases.Add(T("ValidateUnknownPrefix", "Validate rejects an unknown prefix", () =>
            {
                Check.False(HeaderTemplate.Validate("{env:HOME}", out string? unknown), "env: invalid");
                Check.Equal<string?>("env:HOME", unknown, "unknown name");
            }));

            cases.Add(T("ValidateEmptyBracesIgnored", "Validate ignores empty braces and unclosed braces", () =>
            {
                Check.True(HeaderTemplate.Validate("a{}b", out _), "empty braces valid");
                Check.True(HeaderTemplate.Validate("a{nope", out _), "unclosed brace valid");
            }));

            cases.Add(T("ValidateExtras", "Validate accepts caller-supplied extra names (case-insensitive)", () =>
            {
                Check.False(HeaderTemplate.Validate("{status}", out _), "not valid without extras");
                Check.True(HeaderTemplate.Validate("{status}", out _, new[] { "status" }), "valid with extras");
                Check.True(HeaderTemplate.Validate("{STATUS} {host}", out _, new[] { "status" }), "extras case-insensitive alongside built-ins");
                Check.False(HeaderTemplate.Validate("{status} {other}", out string? unknown, new[] { "status" }), "other still unknown");
                Check.Equal<string?>("other", unknown, "unknown name with extras");
            }));

            cases.Add(T("ValidateNullExtras", "Validate treats null extras as none", () =>
            {
                Check.True(HeaderTemplate.Validate("{host}", out _, null), "null extras");
            }));

            return new TestSuiteDescriptor(
                suiteId: TemplateSuiteId,
                displayName: "v6 HeaderTemplate (unit)",
                cases: cases);
        }

        /// <summary>
        /// Build the header rule applier suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ApplierSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(A("NullHeadersThrows", "Apply throws when headers is null", () =>
            {
                Check.Throws<ArgumentNullException>(() => HeaderRuleApplier.Apply(new List<HeaderRule>(), HeaderRulePhaseEnum.Request, null!, null), "null headers");
            }));

            cases.Add(A("NullRulesNoOp", "Null rules apply nothing", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-A", "1");
                Check.Equal(0, HeaderRuleApplier.Apply(null, HeaderRulePhaseEnum.Request, h, null), "count");
                Check.Equal("1", h.Get("X-A"), "unchanged");
            }));

            cases.Add(A("EmptyRulesNoOp", "An empty rule list applies nothing", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                Check.Equal(0, HeaderRuleApplier.Apply(new List<HeaderRule>(), HeaderRulePhaseEnum.Response, h, null), "count");
                Check.Equal(0, h.Count, "unchanged");
            }));

            cases.Add(A("SetAddsWhenAbsent", "Set adds a header that is absent", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Env", "prod")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal(1, n, "count");
                Check.Equal("prod", h.Get("X-Env"), "value");
            }));

            cases.Add(A("SetReplacesAllValues", "Set replaces every existing value of the header", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-Env", "a", "x-env", "b");
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Env", "prod")), HeaderRulePhaseEnum.Request, h, null);
                string[]? values = h.GetValues("X-Env");
                Check.True(values != null && values.Length == 1, "single value");
                Check.Equal("prod", values![0], "replaced");
            }));

            cases.Add(A("AddAppends", "Add appends a value and keeps existing ones", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-Tag", "a");
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Add, "X-Tag", "b")), HeaderRulePhaseEnum.Request, h, null);
                string[]? values = h.GetValues("X-Tag");
                Check.True(values != null && values.Length == 2, "two values");
                Check.Equal("a", values![0], "original first");
                Check.Equal("b", values[1], "appended second");
            }));

            cases.Add(A("AddWhenAbsent", "Add creates the header when absent", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Add, "X-Tag", "b")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal("b", h.Get("X-Tag"), "added");
            }));

            cases.Add(A("RemoveDeletes", "Remove deletes every value of the header (case-insensitive)", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-Secret", "1", "X-Secret", "2", "X-Keep", "k");
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Remove, "x-secret", null)), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal(1, n, "count");
                Check.Equal<string?>(null, h.Get("X-Secret"), "removed");
                Check.Equal("k", h.Get("X-Keep"), "others kept");
            }));

            cases.Add(A("RemoveAbsentCounted", "Remove of an absent header is harmless and still counted as applied", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-Keep", "k");
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Remove, "X-None", null)), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal(1, n, "count");
                Check.Equal(1, h.Count, "unchanged");
            }));

            cases.Add(A("RemoveIgnoresValue", "Remove ignores the rule value", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-A", "1");
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Remove, "X-A", "whatever")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal<string?>(null, h.Get("X-A"), "removed regardless of value");
            }));

            cases.Add(A("PhaseRequestOnly", "Request-phase rules are skipped when applying the response phase", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-A", "1")), HeaderRulePhaseEnum.Response, h, null);
                Check.Equal(0, n, "count");
                Check.Equal(0, h.Count, "unchanged");
            }));

            cases.Add(A("PhaseResponseOnly", "Response-phase rules are skipped when applying the request phase", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRule r = new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-A", "1");
                Check.Equal(0, HeaderRuleApplier.Apply(Rules(r), HeaderRulePhaseEnum.Request, h, null), "request phase");
                Check.Equal(1, HeaderRuleApplier.Apply(Rules(r), HeaderRulePhaseEnum.Response, h, null), "response phase");
                Check.Equal("1", h.Get("X-A"), "applied in response phase");
            }));

            cases.Add(A("MixedPhasesCount", "Only rules of the requested phase are counted", () =>
            {
                List<HeaderRule> rules = Rules(
                    new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Req", "1"),
                    new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Resp", "1"),
                    new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Add, "X-Req2", "2"));
                NameValueCollection h = PolicyTestKit.Nvc();
                Check.Equal(2, HeaderRuleApplier.Apply(rules, HeaderRulePhaseEnum.Request, h, null), "count");
                Check.Equal<string?>(null, h.Get("X-Resp"), "response rule not applied");
            }));

            cases.Add(A("RulesAppliedInOrder", "Rules are applied in list order (Set then Remove leaves nothing)", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-A", "1"), Rule(HeaderRuleActionEnum.Remove, "X-A", null)), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal<string?>(null, h.Get("X-A"), "removed after set");
            }));

            cases.Add(A("RulesAppliedInOrderReverse", "Remove then Add leaves only the added value", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-A", "old");
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Remove, "X-A", null), Rule(HeaderRuleActionEnum.Add, "X-A", "new")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal("new", h.Get("X-A"), "only the new value");
            }));

            cases.Add(A("SetThenAdd", "Set followed by Add yields two values", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-A", "old");
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-A", "1"), Rule(HeaderRuleActionEnum.Add, "X-A", "2")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal("1,2", h.Get("X-A"), "set then add");
            }));

            cases.Add(A("NullRuleSkipped", "A null rule in the list is skipped", () =>
            {
                List<HeaderRule> rules = new List<HeaderRule> { null!, Rule(HeaderRuleActionEnum.Set, "X-A", "1") };
                NameValueCollection h = PolicyTestKit.Nvc();
                Check.Equal(1, HeaderRuleApplier.Apply(rules, HeaderRulePhaseEnum.Request, h, null), "count");
                Check.Equal("1", h.Get("X-A"), "applied");
            }));

            cases.Add(A("TemplateExpanded", "Rule values are expanded as templates", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Client", "{client_ip}|{identity}")), HeaderRulePhaseEnum.Request, h, Facts());
                Check.Equal("203.0.113.7|alice", h.Get("X-Client"), "expanded");
            }));

            cases.Add(A("TemplateNullFacts", "Template variables expand to empty when facts are null", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Client", "ip={client_ip}")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal("ip=", h.Get("X-Client"), "empty expansion");
            }));

            cases.Add(A("TemplateStripsCrLf", "Expanded values never contain CR or LF", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-In", "a\r\nX-Injected: 1"));
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Out", "{header:X-In}")), HeaderRulePhaseEnum.Request, h, f);
                Check.Equal("aX-Injected: 1", h.Get("X-Out"), "stripped");
            }));

            cases.Add(A("NullValueEmpty", "A null rule value is applied as an empty string", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Empty", null)), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal("", h.Get("X-Empty"), "empty value");
            }));

            foreach (string name in new[] { "Connection", "content-length", "Keep-Alive", "proxy-connection", "TE", "trailer", "Transfer-Encoding", "upgrade" })
            {
                string n = name;
                cases.Add(A("ProtectedSet_" + n, "Set on protected header '" + n + "' is ignored", () =>
                {
                    NameValueCollection h = PolicyTestKit.Nvc(n, "orig");
                    int count = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, n, "changed")), HeaderRulePhaseEnum.Request, h, null);
                    Check.Equal(0, count, "count");
                    Check.Equal("orig", h.Get(n), "unchanged");
                }));
                cases.Add(A("ProtectedRemoveAdd_" + n, "Remove and Add on protected header '" + n + "' are ignored", () =>
                {
                    NameValueCollection h = PolicyTestKit.Nvc(n, "orig");
                    int count = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Remove, n, null), Rule(HeaderRuleActionEnum.Add, n, "x")), HeaderRulePhaseEnum.Response, h, null);
                    Check.Equal(0, count, "count");
                    Check.Equal("orig", h.Get(n), "unchanged");
                }));
            }

            cases.Add(A("ProtectedIgnoredOthersApplied", "Protected rules are skipped while other rules still apply", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "Upgrade", "websocket"), Rule(HeaderRuleActionEnum.Set, "X-A", "1")), HeaderRulePhaseEnum.Request, h, null);
                Check.Equal(1, n, "count");
                Check.Equal<string?>(null, h.Get("Upgrade"), "protected not added");
                Check.Equal("1", h.Get("X-A"), "other applied");
            }));

            cases.Add(A("IsProtectedValues", "IsProtected: hop-by-hop and framing names, trimmed and case-insensitive", () =>
            {
                Check.True(HeaderRuleApplier.IsProtected("connection"), "connection");
                Check.True(HeaderRuleApplier.IsProtected(" CONTENT-LENGTH "), "trimmed upper");
                Check.True(HeaderRuleApplier.IsProtected("Transfer-Encoding"), "transfer-encoding");
                Check.False(HeaderRuleApplier.IsProtected("X-Custom"), "custom");
                Check.False(HeaderRuleApplier.IsProtected("Host"), "host is not protected");
                Check.False(HeaderRuleApplier.IsProtected("Proxy-Authenticate"), "proxy-authenticate is response hop-by-hop only");
                Check.False(HeaderRuleApplier.IsProtected("Content-Type"), "content-type");
            }));

            cases.Add(A("IsProtectedEmpty", "IsProtected treats null, empty, and whitespace names as protected", () =>
            {
                Check.True(HeaderRuleApplier.IsProtected(null), "null");
                Check.True(HeaderRuleApplier.IsProtected(""), "empty");
                Check.True(HeaderRuleApplier.IsProtected("   "), "whitespace");
            }));

            cases.Add(A("ProtectedHeadersList", "ProtectedHeaders lists exactly the eight protected names", () =>
            {
                Check.Equal(8, HeaderRuleApplier.ProtectedHeaders.Count, "count");
                foreach (string n in new[] { "connection", "content-length", "keep-alive", "proxy-connection", "te", "trailer", "transfer-encoding", "upgrade" })
                    Check.True(Contains(HeaderRuleApplier.ProtectedHeaders, n), "contains " + n);
            }));

            cases.Add(A("HopByHopList", "HopByHopResponseHeaders lists exactly the seven response hop-by-hop names", () =>
            {
                Check.Equal(7, HeaderRuleApplier.HopByHopResponseHeaders.Count, "count");
                foreach (string n in new[] { "connection", "keep-alive", "proxy-authenticate", "proxy-connection", "te", "trailer", "upgrade" })
                    Check.True(Contains(HeaderRuleApplier.HopByHopResponseHeaders, n), "contains " + n);
            }));

            cases.Add(A("BlockedPreventsSet", "isBlocked prevents Set", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Blocked", "1")), HeaderRulePhaseEnum.Request, h, null, name => name.Equals("x-blocked", StringComparison.OrdinalIgnoreCase));
                Check.Equal(0, n, "count");
                Check.Equal<string?>(null, h.Get("X-Blocked"), "not set");
            }));

            cases.Add(A("BlockedPreventsSetKeepsExisting", "isBlocked Set leaves an existing value in place", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-Blocked", "orig");
                HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Blocked", "1")), HeaderRulePhaseEnum.Request, h, null, name => name == "X-Blocked");
                Check.Equal("orig", h.Get("X-Blocked"), "existing not replaced or removed");
            }));

            cases.Add(A("BlockedPreventsAdd", "isBlocked prevents Add", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Add, "X-Blocked", "1")), HeaderRulePhaseEnum.Request, h, null, name => name == "X-Blocked");
                Check.Equal(0, n, "count");
                Check.Equal<string?>(null, h.Get("X-Blocked"), "not added");
            }));

            cases.Add(A("BlockedAllowsRemove", "isBlocked does not prevent Remove", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("X-Blocked", "1");
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Remove, "X-Blocked", null)), HeaderRulePhaseEnum.Request, h, null, name => true);
                Check.Equal(1, n, "count");
                Check.Equal<string?>(null, h.Get("X-Blocked"), "removed");
            }));

            cases.Add(A("BlockedOnlyAffectsNamed", "isBlocked only affects headers it reports", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                int n = HeaderRuleApplier.Apply(Rules(Rule(HeaderRuleActionEnum.Set, "X-Blocked", "1"), Rule(HeaderRuleActionEnum.Set, "X-Ok", "2")), HeaderRulePhaseEnum.Request, h, null, name => name == "X-Blocked");
                Check.Equal(1, n, "count");
                Check.Equal("2", h.Get("X-Ok"), "other applied");
            }));

            cases.Add(A("RuleDefaults", "HeaderRule defaults: Request phase, Set action, null value", () =>
            {
                HeaderRule r = new HeaderRule();
                Check.Equal(HeaderRulePhaseEnum.Request, r.Phase, "phase");
                Check.Equal(HeaderRuleActionEnum.Set, r.Action, "action");
                Check.Equal<string?>(null, r.Value, "value");
            }));

            cases.Add(A("RuleNameValidation", "HeaderRule name is required and trimmed", () =>
            {
                Check.Throws<ArgumentNullException>(() => new HeaderRule { Name = null! }, "null");
                Check.Throws<ArgumentNullException>(() => new HeaderRule { Name = "  " }, "whitespace");
                Check.Equal("X-A", new HeaderRule { Name = "  X-A " }.Name, "trimmed");
            }));

            cases.Add(A("StripNullNoThrow", "StripHopByHop tolerates null", () =>
            {
                HeaderRuleApplier.StripHopByHop(null);
            }));

            cases.Add(A("StripRemovesAllHopByHop", "StripHopByHop removes every response hop-by-hop header", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc(
                    "Connection", "keep-alive", "Keep-Alive", "timeout=5", "Proxy-Authenticate", "Basic",
                    "Proxy-Connection", "close", "TE", "trailers", "Trailer", "X-Sum", "Upgrade", "h2c",
                    "Content-Type", "text/plain");
                HeaderRuleApplier.StripHopByHop(h);
                foreach (string n in new[] { "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Connection", "TE", "Trailer", "Upgrade" })
                    Check.Equal<string?>(null, h.Get(n), n + " removed");
                Check.Equal("text/plain", h.Get("Content-Type"), "end-to-end header kept");
            }));

            cases.Add(A("StripKeepsFramingHeaders", "StripHopByHop leaves Content-Length and Transfer-Encoding to the web server", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Content-Length", "10", "Transfer-Encoding", "chunked");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal("10", h.Get("Content-Length"), "content-length kept");
                Check.Equal("chunked", h.Get("Transfer-Encoding"), "transfer-encoding kept");
            }));

            cases.Add(A("StripConnectionListedTokens", "StripHopByHop removes headers named in Connection", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Connection", "X-Hop, x-other", "X-Hop", "1", "X-Other", "2", "X-Keep", "3");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal<string?>(null, h.Get("X-Hop"), "X-Hop removed");
                Check.Equal<string?>(null, h.Get("X-Other"), "X-Other removed (case-insensitive)");
                Check.Equal("3", h.Get("X-Keep"), "unlisted kept");
                Check.Equal<string?>(null, h.Get("Connection"), "connection removed");
            }));

            cases.Add(A("StripConnectionCloseToken", "The close token in Connection is not treated as a header name", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Connection", "close", "Close", "literal-header");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal("literal-header", h.Get("Close"), "header named close kept");
                Check.Equal<string?>(null, h.Get("Connection"), "connection removed");
            }));

            cases.Add(A("StripConnectionKeepAliveToken", "The keep-alive token is skipped but the Keep-Alive header is still removed", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Connection", "Keep-Alive, X-Hop", "Keep-Alive", "timeout=5", "X-Hop", "1");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal<string?>(null, h.Get("Keep-Alive"), "keep-alive header removed by list");
                Check.Equal<string?>(null, h.Get("X-Hop"), "listed token removed");
            }));

            cases.Add(A("StripConnectionEmptyTokens", "Empty and whitespace Connection tokens are ignored", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Connection", " , ,X-Hop , ", "X-Hop", "1", "X-Keep", "2");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal<string?>(null, h.Get("X-Hop"), "listed removed");
                Check.Equal("2", h.Get("X-Keep"), "kept");
            }));

            cases.Add(A("StripMultipleConnectionValues", "Tokens from multiple Connection header values are honored", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Connection", "X-One", "Connection", "X-Two", "X-One", "1", "X-Two", "2");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal<string?>(null, h.Get("X-One"), "first value token removed");
                Check.Equal<string?>(null, h.Get("X-Two"), "second value token removed");
            }));

            cases.Add(A("StripNoConnection", "Without Connection only the fixed list is removed", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Upgrade", "websocket", "X-A", "1");
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal<string?>(null, h.Get("Upgrade"), "upgrade removed");
                Check.Equal("1", h.Get("X-A"), "kept");
            }));

            cases.Add(A("StripEmpty", "StripHopByHop on an empty collection is a no-op", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                HeaderRuleApplier.StripHopByHop(h);
                Check.Equal(0, h.Count, "still empty");
            }));

            return new TestSuiteDescriptor(
                suiteId: ApplierSuiteId,
                displayName: "v6 HeaderRuleApplier (unit)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static void AddVariable(List<TestCaseDescriptor> cases, string name, string expected)
        {
            cases.Add(T("Var_" + name, "{" + name + "} expands from request facts", () =>
            {
                Check.Equal("<" + expected + ">", HeaderTemplate.Expand("<{" + name + "}>", Facts()), name);
            }));
        }

        private static RequestFacts Facts(NameValueCollection? headers = null, NameValueCollection? query = null)
        {
            return PolicyTestKit.Facts(headers, query);
        }

        private static HeaderRule Rule(HeaderRuleActionEnum action, string name, string? value)
        {
            return new HeaderRule(HeaderRulePhaseEnum.Request, action, name, value);
        }

        private static List<HeaderRule> Rules(params HeaderRule[] rules)
        {
            return new List<HeaderRule>(rules);
        }

        private static bool Contains(IReadOnlyCollection<string> items, string value)
        {
            foreach (string s in items)
                if (String.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static TestCaseDescriptor T(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(TemplateSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor A(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(ApplierSuiteId, caseId, displayName, body);
        }

        #endregion
    }
}
