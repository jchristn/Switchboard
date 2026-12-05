namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for the v6 routing predicates: <see cref="MatchConditionEvaluator"/>,
    /// <see cref="HostMatcher"/>, host/condition-aware <see cref="RouteMatcher.FindEndpoint(IEnumerable{ApiEndpoint}, string, string, RequestFacts)"/>,
    /// <see cref="QueryStringTools"/>, and <see cref="RequestFacts"/>.
    /// </summary>
    public static class V6RoutingPredicateUnitSuites
    {
        #region Private-Members

        private const string ConditionSuiteId = "V6Unit_MatchConditions";
        private const string HostSuiteId = "V6Unit_HostMatcher";
        private const string RouteSuiteId = "V6Unit_RouteTiers";
        private const string QuerySuiteId = "V6Unit_QueryStringTools";
        private const string FactsSuiteId = "V6Unit_RequestFacts";

        #endregion

        #region Public-Members

        /// <summary>
        /// All routing predicate unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    ConditionSuite(),
                    HostSuite(),
                    RouteSuite(),
                    QuerySuite(),
                    FactsSuite()
                };
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the match condition suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ConditionSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // Every source x every operator, with the attribute present as "Alpha-Beta" and absent.
            MatchConditionSourceEnum[] sources = new[] { MatchConditionSourceEnum.Header, MatchConditionSourceEnum.Query, MatchConditionSourceEnum.Cookie };
            foreach (MatchConditionSourceEnum source in sources)
            {
                MatchConditionSourceEnum s = source;
                string p = s.ToString();

                OperatorRow(cases, s, p + "_Equals_Hit", MatchConditionOperatorEnum.Equals, "Alpha-Beta", false, true, false);
                OperatorRow(cases, s, p + "_Equals_CaseMiss", MatchConditionOperatorEnum.Equals, "alpha-beta", false, false, false);
                OperatorRow(cases, s, p + "_Equals_IgnoreCase", MatchConditionOperatorEnum.Equals, "alpha-beta", true, true, false);
                OperatorRow(cases, s, p + "_Equals_Miss", MatchConditionOperatorEnum.Equals, "Alpha", false, false, false);

                OperatorRow(cases, s, p + "_NotEquals_Same", MatchConditionOperatorEnum.NotEquals, "Alpha-Beta", false, false, true);
                OperatorRow(cases, s, p + "_NotEquals_Diff", MatchConditionOperatorEnum.NotEquals, "Gamma", false, true, true);
                OperatorRow(cases, s, p + "_NotEquals_CaseDiff", MatchConditionOperatorEnum.NotEquals, "alpha-beta", false, true, true);
                OperatorRow(cases, s, p + "_NotEquals_IgnoreCase", MatchConditionOperatorEnum.NotEquals, "alpha-beta", true, false, true);

                OperatorRow(cases, s, p + "_Present", MatchConditionOperatorEnum.Present, null, false, true, false);
                OperatorRow(cases, s, p + "_Absent", MatchConditionOperatorEnum.Absent, null, false, false, true);

                OperatorRow(cases, s, p + "_Prefix_Hit", MatchConditionOperatorEnum.Prefix, "Alpha", false, true, false);
                OperatorRow(cases, s, p + "_Prefix_CaseMiss", MatchConditionOperatorEnum.Prefix, "alpha", false, false, false);
                OperatorRow(cases, s, p + "_Prefix_IgnoreCase", MatchConditionOperatorEnum.Prefix, "ALPHA", true, true, false);
                OperatorRow(cases, s, p + "_Prefix_Miss", MatchConditionOperatorEnum.Prefix, "Beta", false, false, false);

                OperatorRow(cases, s, p + "_Suffix_Hit", MatchConditionOperatorEnum.Suffix, "-Beta", false, true, false);
                OperatorRow(cases, s, p + "_Suffix_CaseMiss", MatchConditionOperatorEnum.Suffix, "-beta", false, false, false);
                OperatorRow(cases, s, p + "_Suffix_IgnoreCase", MatchConditionOperatorEnum.Suffix, "-BETA", true, true, false);
                OperatorRow(cases, s, p + "_Suffix_Miss", MatchConditionOperatorEnum.Suffix, "Alpha", false, false, false);

                OperatorRow(cases, s, p + "_Contains_Hit", MatchConditionOperatorEnum.Contains, "ha-Be", false, true, false);
                OperatorRow(cases, s, p + "_Contains_CaseMiss", MatchConditionOperatorEnum.Contains, "HA-BE", false, false, false);
                OperatorRow(cases, s, p + "_Contains_IgnoreCase", MatchConditionOperatorEnum.Contains, "HA-BE", true, true, false);
                OperatorRow(cases, s, p + "_Contains_Miss", MatchConditionOperatorEnum.Contains, "zzz", false, false, false);

                OperatorRow(cases, s, p + "_In_Hit", MatchConditionOperatorEnum.In, "Gamma,Alpha-Beta,Delta", false, true, false);
                OperatorRow(cases, s, p + "_In_Spaces", MatchConditionOperatorEnum.In, " Gamma ,  Alpha-Beta , Delta", false, true, false);
                OperatorRow(cases, s, p + "_In_CaseMiss", MatchConditionOperatorEnum.In, "gamma,alpha-beta", false, false, false);
                OperatorRow(cases, s, p + "_In_IgnoreCase", MatchConditionOperatorEnum.In, "gamma,alpha-beta", true, true, false);
                OperatorRow(cases, s, p + "_In_Miss", MatchConditionOperatorEnum.In, "Gamma,Alpha", false, false, false);

                OperatorRow(cases, s, p + "_Regex_Hit", MatchConditionOperatorEnum.Regex, "^Alpha-[A-Z][a-z]+$", false, true, false);
                OperatorRow(cases, s, p + "_Regex_CaseMiss", MatchConditionOperatorEnum.Regex, "^alpha", false, false, false);
                OperatorRow(cases, s, p + "_Regex_IgnoreCase", MatchConditionOperatorEnum.Regex, "^alpha", true, true, false);
                OperatorRow(cases, s, p + "_Regex_Unanchored", MatchConditionOperatorEnum.Regex, "a-B", false, true, false);
                OperatorRow(cases, s, p + "_Regex_Miss", MatchConditionOperatorEnum.Regex, "^Beta", false, false, false);
                OperatorRow(cases, s, p + "_Regex_Invalid", MatchConditionOperatorEnum.Regex, "(unclosed", false, false, false);
            }

            cases.Add(M("EvaluateNullConditionThrows", "Evaluate throws for a null condition", () =>
            {
                Check.Throws<ArgumentNullException>(() => MatchConditionEvaluator.Evaluate(null!, Facts()), "null condition");
            }));

            cases.Add(M("EvaluateNullFactsFalse", "Evaluate returns false for null facts, for every operator (even Absent/NotEquals)", () =>
            {
                foreach (MatchConditionOperatorEnum op in Enum.GetValues<MatchConditionOperatorEnum>())
                    Check.False(MatchConditionEvaluator.Evaluate(new MatchCondition(MatchConditionSourceEnum.Header, "X-A", op, "v"), null), op + " with null facts");
            }));

            cases.Add(M("AllNullConditions", "All with null conditions holds (even with null facts)", () =>
            {
                Check.True(MatchConditionEvaluator.All(null, null), "null/null");
                Check.True(MatchConditionEvaluator.All(null, Facts()), "null conditions");
            }));

            cases.Add(M("AllEmptyConditions", "All with an empty list holds (even with null facts)", () =>
            {
                Check.True(MatchConditionEvaluator.All(new List<MatchCondition>(), null), "empty/null");
            }));

            cases.Add(M("AllNullFactsFails", "All with conditions fails for null facts", () =>
            {
                List<MatchCondition> c = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Absent) };
                Check.False(MatchConditionEvaluator.All(c, null), "null facts");
            }));

            cases.Add(M("AllRequiresEvery", "All requires every condition to hold", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "1", "X-B", "2"));
                MatchCondition a = new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Equals, "1");
                MatchCondition b = new MatchCondition(MatchConditionSourceEnum.Header, "X-B", MatchConditionOperatorEnum.Equals, "2");
                MatchCondition c = new MatchCondition(MatchConditionSourceEnum.Header, "X-B", MatchConditionOperatorEnum.Equals, "3");
                Check.True(MatchConditionEvaluator.All(new List<MatchCondition> { a, b }, f), "both hold");
                Check.False(MatchConditionEvaluator.All(new List<MatchCondition> { a, c }, f), "second fails");
                Check.False(MatchConditionEvaluator.All(new List<MatchCondition> { c, a }, f), "first fails");
            }));

            cases.Add(M("AllSkipsNullEntries", "All skips null entries", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "1"));
                List<MatchCondition> c = new List<MatchCondition> { null!, new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Present) };
                Check.True(MatchConditionEvaluator.All(c, f), "null skipped");
            }));

            cases.Add(M("AbsentOperatorsOnMissing", "On a missing attribute only Absent and NotEquals hold", () =>
            {
                RequestFacts f = Facts();
                foreach (MatchConditionSourceEnum s in new[] { MatchConditionSourceEnum.Header, MatchConditionSourceEnum.Query, MatchConditionSourceEnum.Cookie })
                {
                    foreach (MatchConditionOperatorEnum op in Enum.GetValues<MatchConditionOperatorEnum>())
                    {
                        bool expected = op == MatchConditionOperatorEnum.Absent || op == MatchConditionOperatorEnum.NotEquals;
                        MatchCondition c = new MatchCondition(s, "missing", op, op == MatchConditionOperatorEnum.Regex ? ".*" : "");
                        Check.Equal(expected, MatchConditionEvaluator.Evaluate(c, f), s + "/" + op + " on missing");
                    }
                }
            }));

            cases.Add(M("EmptyValuePresent", "An empty header value counts as present", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-Empty", ""));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-Empty", MatchConditionOperatorEnum.Present, null), "present");
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-Empty", MatchConditionOperatorEnum.Absent, null), "not absent");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-Empty", MatchConditionOperatorEnum.Equals, ""), "equals empty");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-Empty", MatchConditionOperatorEnum.Equals, null), "equals null value (treated as empty)");
            }));

            cases.Add(M("EmptyCookieValuePresent", "A cookie with an empty value counts as present", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("Cookie", "flag="));
                Check.True(Eval(f, MatchConditionSourceEnum.Cookie, "flag", MatchConditionOperatorEnum.Present, null), "present");
                Check.True(Eval(f, MatchConditionSourceEnum.Cookie, "flag", MatchConditionOperatorEnum.Equals, ""), "equals empty");
            }));

            cases.Add(M("NullValueOperators", "A null condition value is treated as empty for string operators", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "abc"));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Prefix, null), "prefix empty");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Suffix, null), "suffix empty");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Contains, null), "contains empty");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, null), "empty regex matches");
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.In, null), "in empty list");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.NotEquals, null), "not equals empty");
            }));

            cases.Add(M("HeaderNameCaseInsensitive", "Header condition names are case-insensitive", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-Tenant", "acme"));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "x-TENANT", MatchConditionOperatorEnum.Equals, "acme"), "case-insensitive name");
            }));

            cases.Add(M("CookieNameCaseSensitive", "Cookie condition names are case-sensitive", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("Cookie", "Session=1"));
                Check.True(Eval(f, MatchConditionSourceEnum.Cookie, "Session", MatchConditionOperatorEnum.Present, null), "exact");
                Check.False(Eval(f, MatchConditionSourceEnum.Cookie, "session", MatchConditionOperatorEnum.Present, null), "different case");
            }));

            cases.Add(M("MultiValueHeaderJoined", "Multi-value headers are compared as their comma-joined value", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "one", "X-A", "two"));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Equals, "one,two"), "equals joined");
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Equals, "one"), "not equal to first value");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Contains, "two"), "contains second");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Prefix, "one,"), "prefix");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, "^one,two$"), "regex sees joined");
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.In, "one,two"), "In compares the joined value to each entry");
            }));

            cases.Add(M("MultiValueQueryJoined", "Repeated query parameters are compared as their comma-joined value", () =>
            {
                RequestFacts f = Facts(null, PolicyTestKit.Nvc("tag", "a", "tag", "b"));
                Check.True(Eval(f, MatchConditionSourceEnum.Query, "tag", MatchConditionOperatorEnum.Equals, "a,b"), "joined");
                Check.True(Eval(f, MatchConditionSourceEnum.Query, "tag", MatchConditionOperatorEnum.Suffix, ",b"), "suffix");
            }));

            cases.Add(M("CookieDuplicateFirstWins", "With duplicate cookie names the first value is evaluated", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("Cookie", "v=1; v=2"));
                Check.True(Eval(f, MatchConditionSourceEnum.Cookie, "v", MatchConditionOperatorEnum.Equals, "1"), "first wins");
            }));

            cases.Add(M("InEmptyEntries", "In with empty list entries: empty entries match only an empty value", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "b", "X-E", ""));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.In, "a,,b"), "listed among empties");
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.In, ",,"), "only empties");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-E", MatchConditionOperatorEnum.In, "a,,b"), "empty value matches empty entry");
            }));

            cases.Add(M("InSingleEntry", "In with a single entry behaves like Equals", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "b"));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.In, "b"), "single");
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.In, "  b  "), "single with spaces");
            }));

            cases.Add(M("RegexTimeoutSafe", "A catastrophic regex times out and counts as no match without throwing", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", new string('a', 40) + "!"));
                Stopwatch sw = Stopwatch.StartNew();
                bool result = Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, "^(a+)+$");
                sw.Stop();
                Check.False(result, "no match");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(10), "bounded by the regex timeout, took " + sw.ElapsedMilliseconds + " ms");
            }));

            cases.Add(M("RegexTimeoutValue", "RegexTimeout is 100 ms", () =>
            {
                Check.Equal(TimeSpan.FromMilliseconds(100), MatchConditionEvaluator.RegexTimeout, "timeout");
            }));

            cases.Add(M("RegexCacheIndependentOfCase", "The same pattern is cached separately for case-sensitive and case-insensitive use", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "HELLO"));
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, "^hello$"), "sensitive first");
                MatchCondition ci = new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, "^hello$") { IgnoreCase = true };
                Check.True(MatchConditionEvaluator.Evaluate(ci, f), "insensitive second");
                Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, "^hello$"), "sensitive again");
            }));

            cases.Add(M("RegexInvalidRepeatable", "An invalid regex fails repeatedly without throwing", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "x"));
                for (int i = 0; i < 3; i++)
                    Check.False(Eval(f, MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Regex, "[z-a]"), "invalid range, iteration " + i);
            }));

            cases.Add(M("IsValidRegex", "IsValidRegex: valid, invalid, and null patterns", () =>
            {
                Check.True(MatchConditionEvaluator.IsValidRegex("^v[0-9]+$", out string? e1), "valid");
                Check.Equal<string?>(null, e1, "no error");
                Check.True(MatchConditionEvaluator.IsValidRegex("", out _), "empty pattern is valid");
                Check.False(MatchConditionEvaluator.IsValidRegex("(", out string? e2), "invalid");
                Check.True(!String.IsNullOrEmpty(e2), "error message");
                Check.False(MatchConditionEvaluator.IsValidRegex(null, out string? e3), "null");
                Check.Equal<string?>("Regex value is required.", e3, "null message");
            }));

            cases.Add(M("UnknownSourceFalse", "An undefined source value never matches", () =>
            {
                MatchCondition c = new MatchCondition { Source = (MatchConditionSourceEnum)99, Name = "X-A", Operator = MatchConditionOperatorEnum.Absent };
                Check.False(MatchConditionEvaluator.Evaluate(c, Facts()), "unknown source");
            }));

            cases.Add(M("UnknownOperatorFalse", "An undefined operator value never matches", () =>
            {
                MatchCondition c = new MatchCondition { Source = MatchConditionSourceEnum.Header, Name = "X-A", Operator = (MatchConditionOperatorEnum)99 };
                Check.False(MatchConditionEvaluator.Evaluate(c, Facts(PolicyTestKit.Nvc("X-A", "1"))), "unknown operator");
            }));

            cases.Add(M("ConditionDefaults", "MatchCondition defaults: Header source, Equals, case-sensitive, null value", () =>
            {
                MatchCondition c = new MatchCondition();
                Check.Equal(MatchConditionSourceEnum.Header, c.Source, "source");
                Check.Equal(MatchConditionOperatorEnum.Equals, c.Operator, "operator");
                Check.False(c.IgnoreCase, "ignore case");
                Check.Equal<string?>(null, c.Value, "value");
            }));

            cases.Add(M("ConditionNameValidation", "MatchCondition name is required and trimmed", () =>
            {
                Check.Throws<ArgumentNullException>(() => new MatchCondition { Name = "" }, "empty");
                Check.Throws<ArgumentNullException>(() => new MatchCondition(MatchConditionSourceEnum.Query, " ", MatchConditionOperatorEnum.Present), "whitespace ctor");
                Check.Equal("X-A", new MatchCondition { Name = " X-A " }.Name, "trimmed");
            }));

            cases.Add(M("ConditionNameTrimmedMatches", "A trimmed condition name matches the header", () =>
            {
                RequestFacts f = Facts(PolicyTestKit.Nvc("X-A", "1"));
                Check.True(Eval(f, MatchConditionSourceEnum.Header, "  X-A  ", MatchConditionOperatorEnum.Equals, "1"), "trimmed name");
            }));

            return new TestSuiteDescriptor(
                suiteId: ConditionSuiteId,
                displayName: "v6 MatchConditionEvaluator (unit)",
                cases: cases);
        }

        /// <summary>
        /// Build the host matcher suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor HostSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            ScoreRow(cases, "NullListAny", "Null host list serves any host", null, "api.example.com", HostMatcher.AnyHost);
            ScoreRow(cases, "EmptyListAny", "Empty host list serves any host", new string[0], "api.example.com", HostMatcher.AnyHost);
            ScoreRow(cases, "EmptyListNullHost", "Empty host list matches a null request host", new string[0], null, HostMatcher.AnyHost);
            ScoreRow(cases, "StarAny", "'*' scores AnyHost", new[] { "*" }, "api.example.com", HostMatcher.AnyHost);
            ScoreRow(cases, "StarNullHost", "'*' matches a null request host", new[] { "*" }, null, HostMatcher.AnyHost);
            ScoreRow(cases, "StarPadded", "' * ' is trimmed to '*'", new[] { " * " }, "x.com", HostMatcher.AnyHost);
            ScoreRow(cases, "Exact", "Exact host scores ExactHost", new[] { "api.example.com" }, "api.example.com", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactCaseInsensitive", "Exact host comparison ignores case on both sides", new[] { "API.Example.COM" }, "api.EXAMPLE.com", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactRequestPort", "A port on the request host is ignored", new[] { "api.example.com" }, "api.example.com:8443", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactPatternPort", "A port on the pattern is ignored", new[] { "api.example.com:8080" }, "api.example.com:9090", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactTrailingDotRequest", "A trailing dot on the request host is ignored", new[] { "api.example.com" }, "api.example.com.", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactTrailingDotPattern", "A trailing dot on the pattern is ignored", new[] { "api.example.com." }, "api.example.com", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactTrailingDotAndPort", "A trailing dot before a port is ignored", new[] { "api.example.com" }, "api.example.com.:443", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactPadded", "Pattern whitespace is trimmed", new[] { "  api.example.com  " }, "api.example.com", HostMatcher.ExactHost);
            ScoreRow(cases, "ExactMiss", "A different host scores NoMatch", new[] { "api.example.com" }, "www.example.com", HostMatcher.NoMatch);
            ScoreRow(cases, "ExactNoSubdomain", "An exact host does not match its subdomains", new[] { "example.com" }, "api.example.com", HostMatcher.NoMatch);
            ScoreRow(cases, "ExactNullHost", "An exact list does not match a null request host", new[] { "api.example.com" }, null, HostMatcher.NoMatch);
            ScoreRow(cases, "ExactEmptyHost", "An exact list does not match an empty request host", new[] { "api.example.com" }, "  ", HostMatcher.NoMatch);
            ScoreRow(cases, "Ipv4", "IPv4 hosts match exactly, ignoring the port", new[] { "10.0.0.1" }, "10.0.0.1:8080", HostMatcher.ExactHost);
            ScoreRow(cases, "Ipv4Miss", "A different IPv4 host scores NoMatch", new[] { "10.0.0.1" }, "10.0.0.2", HostMatcher.NoMatch);
            ScoreRow(cases, "Ipv6Bracketed", "Bracketed IPv6 matches with and without a port", new[] { "[::1]" }, "[::1]:8443", HostMatcher.ExactHost);
            ScoreRow(cases, "Ipv6BracketedNoPort", "Bracketed IPv6 matches without a port", new[] { "[2001:db8::1]" }, "[2001:DB8::1]", HostMatcher.ExactHost);
            ScoreRow(cases, "Ipv6PatternPort", "A port on a bracketed IPv6 pattern is ignored", new[] { "[::1]:80" }, "[::1]", HostMatcher.ExactHost);
            ScoreRow(cases, "Ipv6Miss", "A different IPv6 host scores NoMatch", new[] { "[::1]" }, "[::2]:80", HostMatcher.NoMatch);
            ScoreRow(cases, "Wildcard", "Wildcard matches a subdomain", new[] { "*.example.com" }, "api.example.com", HostMatcher.WildcardHost);
            ScoreRow(cases, "WildcardMultiLevel", "Wildcard matches multi-level subdomains", new[] { "*.example.com" }, "a.b.example.com", HostMatcher.WildcardHost);
            ScoreRow(cases, "WildcardApex", "Wildcard does not match the apex domain", new[] { "*.example.com" }, "example.com", HostMatcher.NoMatch);
            ScoreRow(cases, "WildcardLookalike", "Wildcard does not match a look-alike domain", new[] { "*.example.com" }, "badexample.com", HostMatcher.NoMatch);
            ScoreRow(cases, "WildcardCase", "Wildcard comparison ignores case", new[] { "*.EXAMPLE.com" }, "Api.Example.COM", HostMatcher.WildcardHost);
            ScoreRow(cases, "WildcardPort", "Wildcard ignores the request port", new[] { "*.example.com" }, "api.example.com:8080", HostMatcher.WildcardHost);
            ScoreRow(cases, "WildcardTrailingDot", "Wildcard ignores trailing dots", new[] { "*.example.com." }, "api.example.com.", HostMatcher.WildcardHost);
            ScoreRow(cases, "WildcardNullHost", "Wildcard does not match a null request host", new[] { "*.example.com" }, null, HostMatcher.NoMatch);
            ScoreRow(cases, "ExactBeatsWildcard", "Exact beats wildcard in the same list regardless of order", new[] { "*.example.com", "api.example.com" }, "api.example.com", HostMatcher.ExactHost);
            ScoreRow(cases, "WildcardBeatsStar", "Wildcard beats '*' in the same list regardless of order", new[] { "*", "*.example.com" }, "api.example.com", HostMatcher.WildcardHost);
            ScoreRow(cases, "ExactBeatsStar", "Exact beats '*' in the same list", new[] { "*", "api.example.com" }, "api.example.com", HostMatcher.ExactHost);
            ScoreRow(cases, "StarFallback", "'*' in a list still matches an unlisted host", new[] { "api.example.com", "*" }, "other.com", HostMatcher.AnyHost);
            ScoreRow(cases, "StarWithNullHost", "'*' in a mixed list matches a null request host", new[] { "api.example.com", "*" }, null, HostMatcher.AnyHost);
            ScoreRow(cases, "BlankEntriesOnly", "A list of only blank entries matches nothing", new[] { "", "  " }, "api.example.com", HostMatcher.NoMatch);
            ScoreRow(cases, "BlankEntriesSkipped", "Blank entries are skipped among valid ones", new[] { " ", "api.example.com" }, "api.example.com", HostMatcher.ExactHost);
            ScoreRow(cases, "SecondEntryMatches", "Any entry in the list can match", new[] { "a.com", "b.com" }, "b.com", HostMatcher.ExactHost);

            cases.Add(H("ScoreConstants", "Score constants are ordered NoMatch < AnyHost < WildcardHost < ExactHost", () =>
            {
                Check.Equal(0, HostMatcher.NoMatch, "no match");
                Check.Equal(1, HostMatcher.AnyHost, "any");
                Check.Equal(2, HostMatcher.WildcardHost, "wildcard");
                Check.Equal(3, HostMatcher.ExactHost, "exact");
            }));

            ValidRow(cases, "ValidNull", null, false);
            ValidRow(cases, "ValidEmpty", "", false);
            ValidRow(cases, "ValidWhitespace", "   ", false);
            ValidRow(cases, "ValidStar", "*", true);
            ValidRow(cases, "ValidStarPadded", " * ", true);
            ValidRow(cases, "ValidExact", "api.example.com", true);
            ValidRow(cases, "ValidSingleLabel", "localhost", true);
            ValidRow(cases, "ValidWildcard", "*.example.com", true);
            ValidRow(cases, "ValidIpv4", "10.0.0.1", true);
            ValidRow(cases, "ValidIpv6", "[::1]", true);
            ValidRow(cases, "ValidWithPort", "api.example.com:8080", true);
            ValidRow(cases, "ValidTrailingDot", "api.example.com.", true);
            ValidRow(cases, "InvalidDoubleWildcard", "*.*.example.com", false);
            ValidRow(cases, "InvalidInnerWildcard", "api.*.example.com", false);
            ValidRow(cases, "InvalidPartialWildcard", "a*.example.com", false);
            ValidRow(cases, "InvalidWildcardNoDot", "*example.com", false);
            ValidRow(cases, "InvalidBareWildcardDot", "*.", false);
            ValidRow(cases, "InvalidDoubleStar", "**", false);
            ValidRow(cases, "InvalidPath", "example.com/api", false);
            ValidRow(cases, "InvalidScheme", "https://example.com", false);
            ValidRow(cases, "InvalidSpace", "exa mple.com", false);

            return new TestSuiteDescriptor(
                suiteId: HostSuiteId,
                displayName: "v6 HostMatcher (unit)",
                cases: cases);
        }

        /// <summary>
        /// Build the host/condition tier routing suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RouteSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(R("NullEndpoints", "Null endpoints return null", () =>
            {
                Check.True(RouteMatcher.FindEndpoint(null!, "GET", "/a", HostFacts("a.com")) == null, "null");
            }));

            cases.Add(R("NoMatchNull", "No matching route returns null", () =>
            {
                Check.True(Find(Eps(Ep("a", "/a")), "GET", "/b", HostFacts("x.com")) == null, "null");
            }));

            cases.Add(R("NullFactsIgnoresHosts", "Null facts ignore host lists (legacy behavior)", () =>
            {
                ApiEndpoint ep = Ep("h", "/a");
                ep.Hosts = new List<string> { "only.example.com" };
                MatchingApiEndpoint? m = RouteMatcher.FindEndpoint(Eps(ep), "GET", "/a", null!);
                Check.Equal("h", m?.Endpoint.Identifier, "matched despite host list");
            }));

            cases.Add(R("NullFactsIgnoresConditions", "Null facts ignore match conditions (legacy behavior)", () =>
            {
                ApiEndpoint ep = Ep("c", "/a");
                ep.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Never", MatchConditionOperatorEnum.Present) };
                MatchingApiEndpoint? m = RouteMatcher.FindEndpoint(Eps(ep), "GET", "/a", null!);
                Check.Equal("c", m?.Endpoint.Identifier, "matched despite failing condition");
            }));

            cases.Add(R("NullFactsConfigOrder", "Null facts use configuration order even when a later endpoint has an exact host", () =>
            {
                ApiEndpoint any = Ep("any", "/a");
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                Check.Equal("any", RouteMatcher.FindEndpoint(Eps(any, exact), "GET", "/a", null!)?.Endpoint.Identifier, "first configured");
            }));

            cases.Add(R("LegacyOverloadIgnoresHosts", "The three-argument overload ignores hosts and conditions", () =>
            {
                ApiEndpoint ep = Ep("h", "/a");
                ep.Hosts = new List<string> { "only.example.com" };
                ep.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Query, "x", MatchConditionOperatorEnum.Present) };
                Check.Equal("h", RouteMatcher.FindEndpoint(Eps(ep), "GET", "/a")?.Endpoint.Identifier, "legacy");
            }));

            cases.Add(R("HostMismatchExcluded", "An endpoint whose host does not match is never selected", () =>
            {
                ApiEndpoint ep = Ep("h", "/a");
                ep.Hosts = new List<string> { "only.example.com" };
                Check.True(Find(Eps(ep), "GET", "/a", HostFacts("other.com")) == null, "excluded");
            }));

            cases.Add(R("HostMismatchFallsBack", "A host-mismatched endpoint is skipped in favor of an any-host endpoint", () =>
            {
                ApiEndpoint h = Ep("h", "/a");
                h.Hosts = new List<string> { "only.example.com" };
                ApiEndpoint any = Ep("any", "/a");
                Check.Equal("any", Find(Eps(h, any), "GET", "/a", HostFacts("other.com"))?.Endpoint.Identifier, "any-host");
            }));

            cases.Add(R("ExactBeatsAnyLaterInConfig", "An exact-host endpoint beats an earlier any-host endpoint", () =>
            {
                ApiEndpoint any = Ep("any", "/a");
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                Check.Equal("exact", Find(Eps(any, exact), "GET", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "exact");
            }));

            cases.Add(R("WildcardBeatsAny", "A wildcard-host endpoint beats an earlier any-host endpoint", () =>
            {
                ApiEndpoint any = Ep("any", "/a");
                ApiEndpoint wild = Ep("wild", "/a");
                wild.Hosts = new List<string> { "*.example.com" };
                Check.Equal("wild", Find(Eps(any, wild), "GET", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "wildcard");
            }));

            cases.Add(R("ExactBeatsWildcard", "An exact-host endpoint beats an earlier wildcard-host endpoint", () =>
            {
                ApiEndpoint wild = Ep("wild", "/a");
                wild.Hosts = new List<string> { "*.example.com" };
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                Check.Equal("exact", Find(Eps(wild, exact), "GET", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "exact");
            }));

            cases.Add(R("StarSameTierAsEmpty", "'*' and an empty host list share the any-host tier (configuration order)", () =>
            {
                ApiEndpoint star = Ep("star", "/a");
                star.Hosts = new List<string> { "*" };
                ApiEndpoint empty = Ep("empty", "/a");
                Check.Equal("star", Find(Eps(star, empty), "GET", "/a", HostFacts("x.com"))?.Endpoint.Identifier, "star first");
                Check.Equal("empty", Find(Eps(empty, star), "GET", "/a", HostFacts("x.com"))?.Endpoint.Identifier, "empty first");
            }));

            cases.Add(R("ConditionsBeatPlainSameTier", "Within a host tier, an endpoint with conditions beats one without", () =>
            {
                ApiEndpoint plain = Ep("plain", "/a");
                ApiEndpoint cond = Ep("cond", "/a");
                cond.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Beta", MatchConditionOperatorEnum.Equals, "1") };
                Check.Equal("cond", Find(Eps(plain, cond), "GET", "/a", HostFacts("x.com", PolicyTestKit.Nvc("X-Beta", "1")))?.Endpoint.Identifier, "conditions win");
            }));

            cases.Add(R("FailingConditionFallsBack", "A failing condition falls back to the plain endpoint", () =>
            {
                ApiEndpoint plain = Ep("plain", "/a");
                ApiEndpoint cond = Ep("cond", "/a");
                cond.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Beta", MatchConditionOperatorEnum.Equals, "1") };
                Check.Equal("plain", Find(Eps(cond, plain), "GET", "/a", HostFacts("x.com", PolicyTestKit.Nvc("X-Beta", "2")))?.Endpoint.Identifier, "plain");
            }));

            cases.Add(R("FailingConditionOnlyEndpoint", "A failing condition on the only endpoint yields no match", () =>
            {
                ApiEndpoint cond = Ep("cond", "/a");
                cond.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-Beta", MatchConditionOperatorEnum.Present) };
                Check.True(Find(Eps(cond), "GET", "/a", HostFacts("x.com")) == null, "null");
            }));

            cases.Add(R("AllConditionsRequired", "Every condition must hold for the endpoint to be eligible", () =>
            {
                ApiEndpoint plain = Ep("plain", "/a");
                ApiEndpoint cond = Ep("cond", "/a");
                cond.MatchConditions = new List<MatchCondition>
                {
                    new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Present),
                    new MatchCondition(MatchConditionSourceEnum.Query, "beta", MatchConditionOperatorEnum.Equals, "on")
                };
                RequestFacts partial = HostFacts("x.com", PolicyTestKit.Nvc("X-A", "1"));
                Check.Equal("plain", Find(Eps(cond, plain), "GET", "/a", partial)?.Endpoint.Identifier, "one condition missing");
                RequestFacts full = HostFacts("x.com", PolicyTestKit.Nvc("X-A", "1"));
                full.Query = PolicyTestKit.Nvc("beta", "on");
                Check.Equal("cond", Find(Eps(cond, plain), "GET", "/a", full)?.Endpoint.Identifier, "all hold");
            }));

            cases.Add(R("ExactPlainBeatsWildcardConditions", "Exact host without conditions beats wildcard host with conditions", () =>
            {
                ApiEndpoint wildCond = Ep("wildCond", "/a");
                wildCond.Hosts = new List<string> { "*.example.com" };
                wildCond.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Present) };
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                Check.Equal("exact", Find(Eps(wildCond, exact), "GET", "/a", HostFacts("api.example.com", PolicyTestKit.Nvc("X-A", "1")))?.Endpoint.Identifier, "exact");
            }));

            cases.Add(R("WildcardPlainBeatsAnyConditions", "Wildcard host without conditions beats any host with conditions", () =>
            {
                ApiEndpoint anyCond = Ep("anyCond", "/a");
                anyCond.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Present) };
                ApiEndpoint wild = Ep("wild", "/a");
                wild.Hosts = new List<string> { "*.example.com" };
                Check.Equal("wild", Find(Eps(anyCond, wild), "GET", "/a", HostFacts("api.example.com", PolicyTestKit.Nvc("X-A", "1")))?.Endpoint.Identifier, "wildcard");
            }));

            cases.Add(R("ExactConditionsTopTier", "Exact host with conditions beats exact host without conditions", () =>
            {
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                ApiEndpoint exactCond = Ep("exactCond", "/a");
                exactCond.Hosts = new List<string> { "api.example.com" };
                exactCond.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Cookie, "beta", MatchConditionOperatorEnum.Equals, "1") };
                RequestFacts f = HostFacts("api.example.com", PolicyTestKit.Nvc("Cookie", "beta=1"));
                Check.Equal("exactCond", Find(Eps(exact, exactCond), "GET", "/a", f)?.Endpoint.Identifier, "exact+conditions");
            }));

            cases.Add(R("FullTierOrder", "All six tiers are ordered exact+cond > exact > wildcard+cond > wildcard > any+cond > any", () =>
            {
                List<ApiEndpoint> eps = new List<ApiEndpoint>();
                string[] ids = new[] { "any", "anyCond", "wild", "wildCond", "exact", "exactCond" };
                foreach (string id in ids)
                {
                    ApiEndpoint ep = Ep(id, "/a");
                    if (id.StartsWith("wild", StringComparison.Ordinal)) ep.Hosts = new List<string> { "*.example.com" };
                    if (id.StartsWith("exact", StringComparison.Ordinal)) ep.Hosts = new List<string> { "api.example.com" };
                    if (id.EndsWith("Cond", StringComparison.Ordinal)) ep.MatchConditions = new List<MatchCondition> { new MatchCondition(MatchConditionSourceEnum.Header, "X-A", MatchConditionOperatorEnum.Present) };
                    eps.Add(ep);
                }

                RequestFacts f = HostFacts("api.example.com", PolicyTestKit.Nvc("X-A", "1"));
                for (int i = ids.Length - 1; i >= 0; i--)
                {
                    Check.Equal(ids[i], Find(eps, "GET", "/a", f)?.Endpoint.Identifier, "tier " + i);
                    eps.RemoveAll(e => e.Identifier == ids[i]);
                }
                Check.True(Find(eps, "GET", "/a", f) == null, "nothing left");
            }));

            cases.Add(R("TierPreferredOverPathSpecificity", "A higher tier's catch-all beats a lower tier's exact path", () =>
            {
                ApiEndpoint any = Ep("any", "/api/users");
                ApiEndpoint exact = Ep("exact", "/{*rest}");
                exact.Hosts = new List<string> { "api.example.com" };
                MatchingApiEndpoint? m = Find(Eps(any, exact), "GET", "/api/users", HostFacts("api.example.com"));
                Check.Equal("exact", m?.Endpoint.Identifier, "host tier wins");
                Check.Equal("api/users", m?.Parameters["rest"], "catch-all captured");
            }));

            cases.Add(R("HigherTierNoRouteFallsThrough", "When the higher tier has no matching route, a lower tier is used", () =>
            {
                ApiEndpoint exact = Ep("exact", "/admin");
                exact.Hosts = new List<string> { "api.example.com" };
                ApiEndpoint any = Ep("any", "/a");
                Check.Equal("any", Find(Eps(exact, any), "GET", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "fell through");
            }));

            cases.Add(R("HigherTierWrongMethodFallsThrough", "A method mismatch in the higher tier falls through", () =>
            {
                ApiEndpoint exact = Ep("exact", "/a", "POST");
                exact.Hosts = new List<string> { "api.example.com" };
                ApiEndpoint any = Ep("any", "/a");
                Check.Equal("any", Find(Eps(exact, any), "GET", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "GET falls through");
                Check.Equal("exact", Find(Eps(exact, any), "POST", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "POST matches exact");
            }));

            cases.Add(R("WithinTierConfigOrder", "Within a tier, non-catch-all routes match in configuration order", () =>
            {
                ApiEndpoint first = Ep("first", "/users/{id}");
                ApiEndpoint second = Ep("second", "/users/{id}");
                first.Hosts = new List<string> { "api.example.com" };
                second.Hosts = new List<string> { "api.example.com" };
                Check.Equal("first", Find(Eps(first, second), "GET", "/users/1", HostFacts("api.example.com"))?.Endpoint.Identifier, "first");
            }));

            cases.Add(R("WithinTierNonCatchAllBeatsCatchAll", "Within a tier, a non-catch-all route beats an earlier catch-all", () =>
            {
                ApiEndpoint catchAll = Ep("catch", "/api/{*rest}");
                ApiEndpoint specific = Ep("specific", "/api/users");
                Check.Equal("specific", Find(Eps(catchAll, specific), "GET", "/api/users", HostFacts("x.com"))?.Endpoint.Identifier, "specific");
            }));

            cases.Add(R("WithinTierMostSpecificCatchAll", "Within a tier, the most specific catch-all wins", () =>
            {
                ApiEndpoint broad = Ep("broad", "/{*rest}");
                ApiEndpoint narrow = Ep("narrow", "/api/v1/{*rest}");
                Check.Equal("narrow", Find(Eps(broad, narrow), "GET", "/api/v1/x/y", HostFacts("x.com"))?.Endpoint.Identifier, "narrow");
            }));

            cases.Add(R("CatchAllNotCrossTier", "A lower-tier specific catch-all does not beat a higher-tier broad catch-all", () =>
            {
                ApiEndpoint anyNarrow = Ep("anyNarrow", "/api/v1/{*rest}");
                ApiEndpoint exactBroad = Ep("exactBroad", "/{*rest}");
                exactBroad.Hosts = new List<string> { "api.example.com" };
                Check.Equal("exactBroad", Find(Eps(anyNarrow, exactBroad), "GET", "/api/v1/x", HostFacts("api.example.com"))?.Endpoint.Identifier, "tier first");
            }));

            cases.Add(R("NullHostOnlyAnyTier", "A request without a host only reaches any-host endpoints", () =>
            {
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                ApiEndpoint wild = Ep("wild", "/a");
                wild.Hosts = new List<string> { "*.example.com" };
                ApiEndpoint any = Ep("any", "/a");
                Check.Equal("any", Find(Eps(exact, wild, any), "GET", "/a", HostFacts(null))?.Endpoint.Identifier, "any");
                Check.True(Find(Eps(exact, wild), "GET", "/a", HostFacts(null)) == null, "no any-host endpoint");
            }));

            cases.Add(R("HostWithPortAndCase", "Request host port and case do not affect tiering", () =>
            {
                ApiEndpoint any = Ep("any", "/a");
                ApiEndpoint exact = Ep("exact", "/a");
                exact.Hosts = new List<string> { "api.example.com" };
                Check.Equal("exact", Find(Eps(any, exact), "GET", "/a", HostFacts("API.Example.com:8443"))?.Endpoint.Identifier, "exact");
            }));

            cases.Add(R("AuthenticatedGroup", "Routes in the authenticated group report AuthRequired", () =>
            {
                ApiEndpoint ep = new ApiEndpoint { Identifier = "sec", Name = "sec" };
                ep.Hosts = new List<string> { "api.example.com" };
                ep.Authenticated.ParameterizedUrls["GET"] = new List<string> { "/secure/{id}" };
                MatchingApiEndpoint? m = Find(Eps(ep), "GET", "/secure/9", HostFacts("api.example.com"));
                Check.True(m != null && m.AuthRequired, "auth required");
                Check.Equal("9", m?.Parameters["id"], "parameter");
                Check.Equal("/secure/{id}", m?.ParameterizedUrl, "pattern");
            }));

            cases.Add(R("NullEndpointSkipped", "Null entries in the endpoint list are skipped", () =>
            {
                List<ApiEndpoint> eps = new List<ApiEndpoint> { null!, Ep("a", "/a") };
                Check.Equal("a", Find(eps, "GET", "/a", HostFacts("x.com"))?.Endpoint.Identifier, "skipped");
            }));

            cases.Add(R("MultipleHostsOnEndpoint", "An endpoint scores by its best matching host entry", () =>
            {
                ApiEndpoint wild = Ep("wild", "/a");
                wild.Hosts = new List<string> { "*.example.com" };
                ApiEndpoint multi = Ep("multi", "/a");
                multi.Hosts = new List<string> { "other.com", "api.example.com" };
                Check.Equal("multi", Find(Eps(wild, multi), "GET", "/a", HostFacts("api.example.com"))?.Endpoint.Identifier, "exact via second entry");
            }));

            return new TestSuiteDescriptor(
                suiteId: RouteSuiteId,
                displayName: "v6 RouteMatcher host/condition tiers (unit)",
                cases: cases);
        }

        /// <summary>
        /// Build the query string tools suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor QuerySuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            QueryRow(cases, "NullQuery", "Null query yields empty", null, "k", "");
            QueryRow(cases, "EmptyQuery", "Empty query yields empty", "", "k", "");
            QueryRow(cases, "NullName", "Null name returns the query unchanged (without '?')", "?a=1&b=2", null, "a=1&b=2");
            QueryRow(cases, "EmptyName", "Empty name returns the query unchanged", "a=1&b=2", "", "a=1&b=2");
            QueryRow(cases, "RemoveMiddle", "Removes a parameter in the middle", "a=1&key=2&c=3", "key", "a=1&c=3");
            QueryRow(cases, "RemoveFirst", "Removes the first parameter", "key=1&a=2", "key", "a=2");
            QueryRow(cases, "RemoveLast", "Removes the last parameter", "a=2&key=1", "key", "a=2");
            QueryRow(cases, "RemoveOnly", "Removing the only parameter yields empty", "key=1", "key", "");
            QueryRow(cases, "RemoveRepeated", "Removes every occurrence of a repeated parameter", "key=1&a=2&key=3&key=", "key", "a=2");
            QueryRow(cases, "LeadingQuestionMark", "A leading '?' is dropped", "?key=1&a=2", "key", "a=2");
            QueryRow(cases, "NotPresent", "A missing parameter leaves the query as-is", "a=1&b=2", "key", "a=1&b=2");
            QueryRow(cases, "CaseSensitive", "Name comparison is case-sensitive", "Key=1&key=2&KEY=3", "key", "Key=1&KEY=3");
            QueryRow(cases, "EncodedName", "A percent-encoded name is decoded for comparison", "api%5Fkey=1&x=2", "api_key", "x=2");
            QueryRow(cases, "EncodedNameUpper", "Percent-encoding is decoded regardless of hex case", "api%5fkey=1&x=2", "api_key", "x=2");
            QueryRow(cases, "PlusAsSpace", "'+' in a name decodes to a space", "api+key=1&x=2", "api key", "x=2");
            QueryRow(cases, "PercentSpace", "'%20' in a name decodes to a space", "api%20key=1&x=2", "api key", "x=2");
            QueryRow(cases, "EncodingPreserved", "Remaining parameters keep their original encoding", "x=a%20b+c&key=1&y=%2F", "key", "x=a%20b+c&y=%2F");
            QueryRow(cases, "FlagWithoutValue", "A parameter without '=' is matched by name", "debug&a=1", "debug", "a=1");
            QueryRow(cases, "EmptyValueRemoved", "A parameter with an empty value is removed", "key=&a=1", "key", "a=1");
            QueryRow(cases, "ValueNotMatched", "A parameter value equal to the name is not removed", "a=key&key2=1", "key", "a=key&key2=1");
            QueryRow(cases, "PrefixNotMatched", "Names that merely start with the name are kept", "keyx=1&xkey=2", "key", "keyx=1&xkey=2");
            QueryRow(cases, "EmptyPairsDropped", "Empty pairs from '&&' are dropped", "a=1&&b=2&", "zzz", "a=1&b=2");
            QueryRow(cases, "EmptyNamePairKept", "A pair with an empty name is kept", "=v&key=1", "key", "=v");
            QueryRow(cases, "InvalidEscape", "An invalid escape sequence is compared literally", "%ZZ=1&a=2", "%ZZ", "a=2");
            QueryRow(cases, "ValueWithEquals", "Values containing '=' are preserved", "a=b=c&key=1", "key", "a=b=c");
            QueryRow(cases, "OnlyQuestionMark", "A query of only '?' yields empty", "?", "key", "");

            return new TestSuiteDescriptor(
                suiteId: QuerySuiteId,
                displayName: "v6 QueryStringTools (unit)",
                cases: cases);
        }

        /// <summary>
        /// Build the request facts suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor FactsSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            HostRow(cases, "HostNull", null, null);
            HostRow(cases, "HostEmpty", "", null);
            HostRow(cases, "HostWhitespace", "   ", null);
            HostRow(cases, "HostLower", "API.Example.COM", "api.example.com");
            HostRow(cases, "HostTrim", "  api.example.com  ", "api.example.com");
            HostRow(cases, "HostPort", "api.example.com:8080", "api.example.com");
            HostRow(cases, "HostTrailingDot", "api.example.com.", "api.example.com");
            HostRow(cases, "HostTrailingDotPort", "api.example.com.:443", "api.example.com");
            HostRow(cases, "HostOnlyDot", ".", null);
            HostRow(cases, "HostIpv4Port", "10.0.0.1:80", "10.0.0.1");
            HostRow(cases, "HostIpv6Bracketed", "[::1]", "[::1]");
            HostRow(cases, "HostIpv6BracketedPort", "[::1]:8443", "[::1]");
            HostRow(cases, "HostIpv6Lower", "[2001:DB8::1]:80", "[2001:db8::1]");
            HostRow(cases, "HostIpv6Unbracketed", "2001:DB8::1", "2001:db8::1");
            HostRow(cases, "HostIpv6Loopback", "::1", "::1");
            HostRow(cases, "HostIpv6Unclosed", "[::1", "[::1");
            HostRow(cases, "HostLocalhostPort", "localhost:5000", "localhost");

            cases.Add(F("ParseCookiesNull", "ParseCookies(null) returns an empty dictionary", () =>
            {
                Check.Equal(0, RequestFacts.ParseCookies(null).Count, "empty");
            }));

            cases.Add(F("ParseCookiesBasic", "ParseCookies splits on ';'", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "a=1; b=2;c=3" });
                Check.Equal(3, c.Count, "count");
                Check.Equal("1", c["a"], "a");
                Check.Equal("2", c["b"], "b");
                Check.Equal("3", c["c"], "c");
            }));

            cases.Add(F("ParseCookiesWhitespace", "Names and values are trimmed", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "  a  =  1  ;   b=2  " });
                Check.Equal("1", c["a"], "a");
                Check.Equal("2", c["b"], "b");
            }));

            cases.Add(F("ParseCookiesQuoted", "Surrounding double quotes are removed", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "a=\"hello world\"; b=\"\"" });
                Check.Equal("hello world", c["a"], "quoted");
                Check.Equal("", c["b"], "empty quoted");
            }));

            cases.Add(F("ParseCookiesUnbalancedQuote", "A lone or unbalanced quote is kept", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "a=\"; b=\"x; c=x\"" });
                Check.Equal("\"", c["a"], "lone quote");
                Check.Equal("\"x", c["b"], "leading only");
                Check.Equal("x\"", c["c"], "trailing only");
            }));

            cases.Add(F("ParseCookiesDuplicateFirstWins", "The first occurrence of a name wins", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "a=1; a=2" });
                Check.Equal("1", c["a"], "first");
            }));

            cases.Add(F("ParseCookiesDuplicateAcrossValues", "The first occurrence wins across multiple header values", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "a=1", "a=2; b=3" });
                Check.Equal("1", c["a"], "first");
                Check.Equal("3", c["b"], "second header parsed");
            }));

            cases.Add(F("ParseCookiesCaseSensitive", "Cookie names are case-sensitive", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "A=1; a=2" });
                Check.Equal(2, c.Count, "two cookies");
                Check.Equal("1", c["A"], "upper");
                Check.Equal("2", c["a"], "lower");
                Check.False(RequestFacts.ParseCookies(new[] { "a=1" }).ContainsKey("A"), "lookup is case-sensitive");
            }));

            cases.Add(F("ParseCookiesSkipsMalformed", "Segments without '=' or with an empty name are skipped", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "flag; =v;  =w; a=1; ;" });
                Check.Equal(1, c.Count, "only a");
                Check.Equal("1", c["a"], "a");
            }));

            cases.Add(F("ParseCookiesEmptyValue", "A cookie with an empty value is kept", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "a=" });
                Check.True(c.ContainsKey("a"), "present");
                Check.Equal("", c["a"], "empty");
            }));

            cases.Add(F("ParseCookiesValueWithEquals", "Values may contain '='", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "tok=a=b==" });
                Check.Equal("a=b==", c["tok"], "value");
            }));

            cases.Add(F("ParseCookiesEmptyHeaderValues", "Null and empty header values are skipped", () =>
            {
                Dictionary<string, string> c = RequestFacts.ParseCookies(new[] { "", null!, "a=1" });
                Check.Equal(1, c.Count, "count");
            }));

            cases.Add(F("CookiesFromHeaders", "Cookies are parsed from the Cookie header (name case-insensitive)", () =>
            {
                RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("cookie", "sid=abc") };
                Check.Equal("abc", f.Cookies["sid"], "parsed");
            }));

            cases.Add(F("CookiesMultipleHeaders", "Multiple Cookie header values are all parsed", () =>
            {
                RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "a=1", "Cookie", "b=2") };
                Check.Equal(2, f.Cookies.Count, "count");
                Check.Equal("2", f.Cookies["b"], "second header value");
            }));

            cases.Add(F("CookiesNoHeader", "Without a Cookie header, Cookies is empty and never null", () =>
            {
                RequestFacts f = new RequestFacts();
                Check.True(f.Cookies != null && f.Cookies.Count == 0, "empty");
            }));

            cases.Add(F("CookiesCached", "Cookies are parsed once and cached", () =>
            {
                RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "a=1") };
                IReadOnlyDictionary<string, string> first = f.Cookies;
                Check.True(Object.ReferenceEquals(first, f.Cookies), "same instance");
            }));

            cases.Add(F("CookiesResetOnHeadersReplaced", "Replacing Headers resets the cookie cache", () =>
            {
                RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "a=1") };
                Check.Equal("1", f.Cookies["a"], "initial");
                f.Headers = PolicyTestKit.Nvc("Cookie", "a=2; b=3");
                Check.Equal("2", f.Cookies["a"], "re-parsed");
                Check.Equal("3", f.Cookies["b"], "new cookie");
            }));

            cases.Add(F("CookiesResetOnHeadersNulled", "Setting Headers to null clears cookies", () =>
            {
                RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "a=1") };
                Check.Equal(1, f.Cookies.Count, "initial");
                f.Headers = null!;
                Check.Equal(0, f.Cookies.Count, "cleared");
            }));

            cases.Add(F("Defaults", "RequestFacts defaults", () =>
            {
                RequestFacts f = new RequestFacts();
                Check.Equal("GET", f.Method, "method");
                Check.Equal("/", f.Path, "path");
                Check.Equal<string?>(null, f.Host, "host");
                Check.Equal<int?>(null, f.Port, "port");
                Check.Equal("http", f.Scheme, "scheme");
                Check.Equal<string?>(null, f.PeerIp, "peer");
                Check.Equal<string?>(null, f.ClientIp, "client");
                Check.False(f.PeerTrusted, "peer trusted");
                Check.Equal<string?>(null, f.TrustedForwardedFor, "xff");
                Check.Equal<string?>(null, f.Identity, "identity");
                Check.Equal<string?>(null, f.RequestId, "request id");
                Check.Equal<string?>(null, f.EndpointId, "endpoint id");
                Check.Equal<string?>(null, f.OriginId, "origin id");
                Check.Equal(0, f.Headers.Count + f.Query.Count + f.RouteParameters.Count + f.Cookies.Count, "empty collections");
            }));

            cases.Add(F("MethodNormalized", "Method is upper-cased; null or empty becomes GET", () =>
            {
                RequestFacts f = new RequestFacts { Method = "post" };
                Check.Equal("POST", f.Method, "upper");
                f.Method = "";
                Check.Equal("GET", f.Method, "empty");
                f.Method = null!;
                Check.Equal("GET", f.Method, "null");
            }));

            cases.Add(F("PathNormalized", "Path null or empty becomes '/'", () =>
            {
                RequestFacts f = new RequestFacts { Path = "/x" };
                Check.Equal("/x", f.Path, "set");
                f.Path = "";
                Check.Equal("/", f.Path, "empty");
                f.Path = null!;
                Check.Equal("/", f.Path, "null");
            }));

            cases.Add(F("SchemeNormalized", "Scheme is lower-cased; null or empty becomes http", () =>
            {
                RequestFacts f = new RequestFacts { Scheme = "HTTPS" };
                Check.Equal("https", f.Scheme, "lower");
                f.Scheme = "";
                Check.Equal("http", f.Scheme, "empty");
                f.Scheme = null!;
                Check.Equal("http", f.Scheme, "null");
            }));

            cases.Add(F("HostSetterNormalizes", "The Host setter normalizes the value", () =>
            {
                RequestFacts f = new RequestFacts { Host = "API.Example.com.:8443" };
                Check.Equal<string?>("api.example.com", f.Host, "normalized");
                f.Host = "  ";
                Check.Equal<string?>(null, f.Host, "blank becomes null");
            }));

            cases.Add(F("NullCollectionsSafe", "Assigning null collections yields empty, case-insensitive collections", () =>
            {
                RequestFacts f = new RequestFacts { Headers = null!, Query = null!, RouteParameters = null! };
                Check.True(f.Headers != null && f.Query != null && f.RouteParameters != null, "never null");
                f.Headers!.Add("X-A", "1");
                f.Query!.Add("Page", "2");
                f.RouteParameters!.Add("Id", "3");
                Check.Equal("1", f.Headers.Get("x-a"), "headers case-insensitive");
                Check.Equal("2", f.Query.Get("page"), "query case-insensitive");
                Check.Equal("3", f.RouteParameters.Get("ID"), "route parameters case-insensitive");
            }));

            cases.Add(F("DefaultHeadersCaseInsensitive", "Default Headers collection is case-insensitive", () =>
            {
                RequestFacts f = new RequestFacts();
                f.Headers.Add("Cookie", "a=1");
                Check.Equal("1", f.Cookies["a"], "parsed from default collection");
                Check.Equal("a=1", f.Headers.Get("COOKIE"), "case-insensitive");
            }));

            return new TestSuiteDescriptor(
                suiteId: FactsSuiteId,
                displayName: "v6 RequestFacts (unit)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static void OperatorRow(
            List<TestCaseDescriptor> cases,
            MatchConditionSourceEnum source,
            string caseId,
            MatchConditionOperatorEnum op,
            string? value,
            bool ignoreCase,
            bool expectedPresent,
            bool expectedAbsent)
        {
            string display = source + " " + op + (ignoreCase ? " (IgnoreCase)" : "") + " '" + (value ?? "null") + "': present=" + expectedPresent + ", absent=" + expectedAbsent;
            cases.Add(M(caseId, display, () =>
            {
                MatchCondition c = new MatchCondition(source, "Name", op, value) { IgnoreCase = ignoreCase };
                Check.Equal(expectedPresent, MatchConditionEvaluator.Evaluate(c, FactsWith(source, "Alpha-Beta")), caseId + " with attribute present");
                Check.Equal(expectedAbsent, MatchConditionEvaluator.Evaluate(c, FactsWith(source, null)), caseId + " with attribute absent");
            }));
        }

        private static RequestFacts FactsWith(MatchConditionSourceEnum source, string? value)
        {
            RequestFacts f = PolicyTestKit.Facts(PolicyTestKit.Nvc("X-Other", "1", "Cookie", "other=1"), PolicyTestKit.Nvc("other", "1"));
            if (value == null) return f;
            switch (source)
            {
                case MatchConditionSourceEnum.Header:
                    f.Headers.Add("Name", value);
                    break;
                case MatchConditionSourceEnum.Query:
                    f.Query.Add("Name", value);
                    break;
                case MatchConditionSourceEnum.Cookie:
                    f.Headers = PolicyTestKit.Nvc("X-Other", "1", "Cookie", "other=1; Name=" + value);
                    break;
            }
            return f;
        }

        private static bool Eval(RequestFacts f, MatchConditionSourceEnum source, string name, MatchConditionOperatorEnum op, string? value)
        {
            return MatchConditionEvaluator.Evaluate(new MatchCondition(source, name, op, value), f);
        }

        private static RequestFacts Facts(NameValueCollection? headers = null, NameValueCollection? query = null)
        {
            return PolicyTestKit.Facts(headers, query);
        }

        private static RequestFacts HostFacts(string? host, NameValueCollection? headers = null)
        {
            RequestFacts f = PolicyTestKit.Facts(headers);
            f.Host = host;
            return f;
        }

        private static void ScoreRow(List<TestCaseDescriptor> cases, string caseId, string displayName, string[]? hosts, string? requestHost, int expected)
        {
            cases.Add(H("Score_" + caseId, displayName, () =>
            {
                List<string>? list = hosts == null ? null : new List<string>(hosts);
                Check.Equal(expected, HostMatcher.Score(list, requestHost), caseId);
            }));
        }

        private static void ValidRow(List<TestCaseDescriptor> cases, string caseId, string? pattern, bool expected)
        {
            cases.Add(H(caseId, "IsValidPattern('" + (pattern ?? "null") + "') is " + expected, () =>
            {
                Check.Equal(expected, HostMatcher.IsValidPattern(pattern), "pattern '" + pattern + "'");
            }));
        }

        private static void QueryRow(List<TestCaseDescriptor> cases, string caseId, string displayName, string? query, string? name, string expected)
        {
            cases.Add(PolicyTestKit.Case(QuerySuiteId, caseId, displayName, () =>
            {
                Check.Equal(expected, QueryStringTools.Remove(query, name), caseId);
            }));
        }

        private static void HostRow(List<TestCaseDescriptor> cases, string caseId, string? input, string? expected)
        {
            cases.Add(F("Normalize_" + caseId, "NormalizeHost('" + (input ?? "null") + "') = " + (expected ?? "null"), () =>
            {
                Check.Equal(expected, RequestFacts.NormalizeHost(input), caseId);
            }));
        }

        private static MatchingApiEndpoint? Find(List<ApiEndpoint> endpoints, string method, string url, RequestFacts facts)
        {
            return RouteMatcher.FindEndpoint(endpoints, method, url, facts);
        }

        private static List<ApiEndpoint> Eps(params ApiEndpoint[] endpoints)
        {
            return new List<ApiEndpoint>(endpoints);
        }

        private static ApiEndpoint Ep(string identifier, string pattern, string method = "GET")
        {
            ApiEndpoint ep = new ApiEndpoint { Identifier = identifier, Name = identifier };
            ep.Unauthenticated.ParameterizedUrls[method] = new List<string> { pattern };
            return ep;
        }

        private static TestCaseDescriptor M(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(ConditionSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor H(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(HostSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor R(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(RouteSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor F(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(FactsSuiteId, caseId, displayName, body);
        }

        #endregion
    }
}
