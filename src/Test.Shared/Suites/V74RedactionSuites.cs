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
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: request history redaction. Rules in <c>RequestHistory.Redaction</c> and in an endpoint's or listener's
    /// <c>History.Redaction</c> delete, hash, mask, or replace headers, query parameters, the client address, the path,
    /// and bodies when the history record is built; the slow request list, gateway log lines, and spans see the same
    /// values, and the record lists what was changed in <see cref="RequestHistory.Redactions"/>.
    /// </summary>
    public static class V74RedactionSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites (unit plus database).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V74Unit_Redaction";
        private const string IntSuiteId = "V74Int_Redaction";
        private const string AdminToken = "sbadmin";
        private static readonly byte[] _Key = Encoding.UTF8.GetBytes("0123456789abcdef-test-key");
        private static readonly LoggingModule _Logging = QuietLogging();

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 request history redaction (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Nothing is redacted beyond the built-in credentials unless rules are configured", () =>
                {
                    Check.True(new HistoryPolicy().Redaction == null, "policy has no redaction");
                    RequestHistorySettings settings = new RequestHistorySettings();
                    Check.Equal(0, settings.Redaction.Rules.Count, "no global rules");
                    Check.True(settings.Redaction.HashKey == null, "no hash key");
                    settings.Redaction = null!;
                    Check.True(settings.Redaction != null, "null sets the default");
                    RequestHistoryRedactionSettings redaction = settings.Redaction!;
                    redaction.Rules = null!;
                    Check.True(redaction.Rules != null, "null rules set an empty list");
                    redaction.HashKey = "";
                    Check.True(redaction.HashKey == null, "empty key is null");

                    RedactionRule rule = new RedactionRule();
                    Check.Equal(RedactionTargetEnum.RequestHeader, rule.Target, "target default");
                    Check.Equal(RedactionActionEnum.Delete, rule.Action, "action default");
                    Check.Equal(24, rule.IPv4PrefixLength, "v4 default");
                    Check.Equal(64, rule.IPv6PrefixLength, "v6 default");
                    rule.IPv4PrefixLength = 99;
                    rule.IPv6PrefixLength = -3;
                    Check.Equal(32, rule.IPv4PrefixLength, "v4 clamped");
                    Check.Equal(0, rule.IPv6PrefixLength, "v6 clamped");
                    rule.Name = "  X-Email  ";
                    Check.Equal("X-Email", rule.Name, "name trimmed");
                    rule.Name = " ";
                    Check.True(rule.Name == null, "blank name is null");

                    HistoryRedactor none = HistoryRedactor.Create(settings.Redaction, new HistoryPolicy(), null);
                    Check.True(ReferenceEquals(HistoryRedactor.None, none), "no rules, shared instance");
                    Check.False(none.HasRules, "no rules");
                    Dictionary<string, string>? headers = none.RedactHeaders(new Dictionary<string, string> { ["Authorization"] = "Bearer x", ["Accept"] = "*/*" }, RedactionTargetEnum.RequestHeader, null);
                    Check.Equal(SecretRedactor.Redacted, headers!["Authorization"], "built-in redaction still applies");
                    Check.Equal("*/*", headers["Accept"], "others kept");
                    Check.Equal("203.0.113.9", none.RedactClientIp("203.0.113.9"), "client kept");
                    Check.Equal("a=1&b=2", none.RedactQuery("a=1&b=2", null), "query kept");
                    Check.True(none.Marks == null, "no marks");
                }),

                PolicyTestKit.Case(s, "HeaderActions", "Header rules delete, hash, replace, and mask by name (case-insensitive) or pattern, and leave marks", () =>
                {
                    RequestHistoryRedactionSettings settings = new RequestHistoryRedactionSettings
                    {
                        HashKey = "0123456789abcdef-test-key",
                        Rules = new List<RedactionRule>
                        {
                            new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "x-user-email", Action = RedactionActionEnum.Hash },
                            new RedactionRule { Target = RedactionTargetEnum.RequestHeader, NamePattern = "^x-debug-", Action = RedactionActionEnum.Delete },
                            new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-Card", Action = RedactionActionEnum.Replace, Pattern = "\\d{12}(\\d{4})", Replacement = "************$1" },
                            new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-Note", Action = RedactionActionEnum.Replace },
                            new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-Forwarded-For", Action = RedactionActionEnum.Mask, IPv4PrefixLength = 16 },
                            new RedactionRule { Target = RedactionTargetEnum.ResponseHeader, Name = "X-Internal", Action = RedactionActionEnum.Delete }
                        }
                    };
                    HistoryRedactor r = HistoryRedactor.Create(settings, null, null);
                    Dictionary<string, string> request = new Dictionary<string, string>
                    {
                        ["X-User-Email"] = "ann@example.com",
                        ["X-Debug-Trace"] = "on",
                        ["X-Debug-Id"] = "7",
                        ["X-Card"] = "4111111111111111",
                        ["X-Note"] = "free text",
                        ["X-Forwarded-For"] = "198.51.100.23, 2001:db8:1:2:3::9, unknown",
                        ["X-Internal"] = "request copy is kept",
                        ["Accept"] = "*/*"
                    };
                    Dictionary<string, string> red = r.RedactHeaders(request, RedactionTargetEnum.RequestHeader, null)!;
                    string expectedHash = HistoryRedactor.Hash("ann@example.com", _Key);
                    Check.Equal(expectedHash, red["X-User-Email"], "hashed with the configured key");
                    Check.True(expectedHash.StartsWith(HistoryRedactor.HashPrefix, StringComparison.Ordinal), "hash prefix");
                    Check.Equal(HistoryRedactor.HashPrefix.Length + HistoryRedactor.HashHexLength, expectedHash.Length, "hash length");
                    Check.False(red.ContainsKey("X-Debug-Trace") || red.ContainsKey("X-Debug-Id"), "pattern deletes both");
                    Check.Equal("************1111", red["X-Card"], "regex replace with a substitution");
                    Check.Equal(SecretRedactor.Redacted, red["X-Note"], "replace without a pattern replaces the whole value");
                    Check.Equal("198.51.0.0/16, 2001:db8:1:2::/64, " + SecretRedactor.Redacted, red["X-Forwarded-For"], "each address masked, a non-address redacted");
                    Check.Equal("request copy is kept", red["X-Internal"], "response rule does not touch request headers");
                    Check.Equal("*/*", red["Accept"], "untouched header kept");
                    Check.Equal("ann@example.com", request["X-User-Email"], "input not changed");

                    Dictionary<string, string> response = r.RedactHeaders(new Dictionary<string, string> { ["x-internal"] = "1" }, RedactionTargetEnum.ResponseHeader, null)!;
                    Check.Equal(0, response.Count, "response header deleted");

                    List<HistoryRedactionMark> marks = r.Marks!;
                    Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.RequestHeader, "X-User-Email", RedactionActionEnum.Hash)), "hash mark");
                    Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.RequestHeader, "x-debug-trace", RedactionActionEnum.Delete)), "delete mark");
                    Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.ResponseHeader, "x-internal", RedactionActionEnum.Delete)), "response mark");
                    Check.False(marks.Any(m => String.Equals(m.Name, "Accept", StringComparison.OrdinalIgnoreCase)), "no mark for an untouched header");

                    HistoryRedactor again = HistoryRedactor.Create(settings, null, null);
                    Check.Equal(expectedHash, again.RedactHeaders(new Dictionary<string, string> { ["x-user-email"] = "ann@example.com" }, RedactionTargetEnum.RequestHeader, null)!["x-user-email"], "stable hash");
                    Check.False(String.Equals(expectedHash, HistoryRedactor.Hash("ann@example.com", Encoding.UTF8.GetBytes("another-key-of-16+")), StringComparison.Ordinal), "keyed: another key, another hash");
                }),

                PolicyTestKit.Case(s, "QueryActions", "Query rules match decoded names, hash decoded values, replace raw values, and remove deleted pairs", () =>
                {
                    RequestHistoryRedactionSettings settings = new RequestHistoryRedactionSettings
                    {
                        HashKey = "0123456789abcdef-test-key",
                        Rules = new List<RedactionRule>
                        {
                            new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "email", Action = RedactionActionEnum.Hash },
                            new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "session id", Action = RedactionActionEnum.Delete },
                            new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "ip", Action = RedactionActionEnum.Mask },
                            new RedactionRule { Target = RedactionTargetEnum.QueryParameter, NamePattern = "^tok", Action = RedactionActionEnum.Replace, Pattern = "[0-9]+", Replacement = "#" }
                        }
                    };
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e" };
                    ep.Authentication.ApiKey.QueryParameter = "api_key";
                    HistoryRedactor r = HistoryRedactor.Create(settings, null, null);
                    string? q = r.RedactQuery("?page=2&EMAIL=ann%40example.com&session+id=abc&ip=203.0.113.77&token=ab12cd345&api_key=k1", ep);
                    Check.Equal("?page=2&EMAIL=" + HistoryRedactor.Hash("ann@example.com", _Key) + "&ip=203.0.113.0/24&token=ab#cd#&api_key=" + SecretRedactor.Redacted, q, "query redacted");
                    Check.True(r.Marks!.Any(m => m.Matches(RedactionTargetEnum.QueryParameter, "session id", RedactionActionEnum.Delete)), "decoded name in the mark");

                    HistoryRedactor all = HistoryRedactor.Create(new RequestHistoryRedactionSettings
                    {
                        Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.QueryParameter, NamePattern = ".", Action = RedactionActionEnum.Delete } }
                    }, null, null);
                    Check.Equal("", all.RedactQuery("a=1&b=2", null), "every pair deleted");
                    Check.Equal("/p", all.RedactUrl("/p?a=1", null), "url without the deleted query");
                    Check.True(all.RedactQuery(null, null) == null, "null stays null");
                }),

                PolicyTestKit.Case(s, "ClientIpPathAndBodies", "Client address mask, hash, and delete; path replace and hash; body replace and delete", () =>
                {
                    Check.Equal("203.0.113.0/24", HistoryRedactor.MaskAddress("203.0.113.77", 24, 64), "v4");
                    Check.Equal("203.0.113.64/26", HistoryRedactor.MaskAddress("203.0.113.77", 26, 64), "v4 /26");
                    Check.Equal("0.0.0.0/0", HistoryRedactor.MaskAddress("203.0.113.77", 0, 64), "v4 /0");
                    Check.Equal("203.0.113.77/32", HistoryRedactor.MaskAddress("203.0.113.77", 32, 64), "v4 /32");
                    Check.Equal("2001:db8:aa:bb::/64", HistoryRedactor.MaskAddress("2001:db8:aa:bb:1:2:3:4", 24, 64), "v6");
                    Check.Equal("2001:db8::/32", HistoryRedactor.MaskAddress("2001:db8:aa:bb:1:2:3:4", 24, 32), "v6 /32");
                    Check.Equal("192.0.2.0/24", HistoryRedactor.MaskAddress("::ffff:192.0.2.55", 24, 64), "mapped treated as v4");
                    Check.Equal("192.0.2.0/24", HistoryRedactor.MaskAddress("192.0.2.55:8443", 24, 64), "port dropped");
                    Check.Equal("2001:db8::/48", HistoryRedactor.MaskAddress("[2001:db8::1]:443", 24, 48), "bracketed with port");
                    Check.True(HistoryRedactor.MaskAddress("not-an-ip", 24, 64) == null, "not an address");

                    HistoryRedactor mask = Redactor(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask });
                    Check.Equal("198.51.100.0/24", mask.RedactClientIp("198.51.100.200"), "client masked");
                    Check.Equal(SecretRedactor.Redacted, mask.RedactClientIp("unknown"), "unparseable client");
                    Check.True(mask.RedactClientIp(null) == null, "null client");
                    Check.True(mask.Marks!.Single().Matches(RedactionTargetEnum.ClientIp, null, RedactionActionEnum.Mask), "one mark");
                    Check.True(Redactor(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Delete }).RedactClientIp("198.51.100.200") == null, "client deleted");
                    Check.True(Redactor(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Hash }).RedactClientIp("198.51.100.200")!.StartsWith("hmac:", StringComparison.Ordinal), "client hashed");

                    HistoryRedactor path = Redactor(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "/users/[^/]+", Replacement = "/users/{id}" });
                    Check.Equal("/api/users/{id}/orders", path.RedactPath("/api/users/ann@example.com/orders"), "path replaced");
                    Check.Equal("/health", path.RedactPath("/health"), "no match, unchanged");
                    Check.Equal(1, path.Marks!.Count, "only the changed path is marked");
                    Check.Equal("/api/users/{id}?x=1", path.RedactUrl("/api/users/7?x=1", null), "url keeps the query");
                    Check.Equal(SecretRedactor.Redacted, Redactor(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Delete }).RedactPath("/p"), "a path is never removed");

                    HistoryRedactor body = Redactor(
                        new RedactionRule { Target = RedactionTargetEnum.RequestBody, Action = RedactionActionEnum.Replace, Pattern = "\"password\"\\s*:\\s*\"[^\"]*\"", Replacement = "\"password\":\"[redacted]\"" },
                        new RedactionRule { Target = RedactionTargetEnum.ResponseBody, Action = RedactionActionEnum.Delete });
                    Check.Equal("{\"user\":\"ann\",\"password\":\"[redacted]\"}", body.RedactBody("{\"user\":\"ann\",\"password\": \"hunter2\"}", RedactionTargetEnum.RequestBody), "request body replaced");
                    Check.True(body.RedactBody("{\"ok\":true}", RedactionTargetEnum.ResponseBody) == null, "response body deleted");
                }),

                PolicyTestKit.Case(s, "Inheritance", "Global rules run first, then the policy's; ReplaceGlobalRules skips the global rules; the built-in redaction always applies", () =>
                {
                    RequestHistoryRedactionSettings global = new RequestHistoryRedactionSettings
                    {
                        Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-A", Action = RedactionActionEnum.Replace, Replacement = "global" } }
                    };
                    HistoryPolicy adds = new HistoryPolicy
                    {
                        Redaction = new HistoryRedactionPolicy
                        {
                            Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-A", Action = RedactionActionEnum.Replace, Pattern = "global", Replacement = "global+endpoint" } }
                        }
                    };
                    Dictionary<string, string> headers = new Dictionary<string, string> { ["X-A"] = "raw", ["Cookie"] = "sid=1" };
                    Check.Equal("global+endpoint", HistoryRedactor.Create(global, adds, null).RedactHeaders(headers, RedactionTargetEnum.RequestHeader, null)!["X-A"], "global first, then the policy");
                    Check.Equal(2, HistoryRedactor.Create(global, adds, null).Rules.Count, "two rules");

                    HistoryPolicy replaces = new HistoryPolicy { Redaction = new HistoryRedactionPolicy { ReplaceGlobalRules = true } };
                    Check.False(HistoryRedactor.AnyRules(global, replaces), "replace with no rules: nothing runs");
                    Dictionary<string, string> raw = HistoryRedactor.Create(global, replaces, null).RedactHeaders(headers, RedactionTargetEnum.RequestHeader, null)!;
                    Check.Equal("raw", raw["X-A"], "global rule skipped");
                    Check.Equal(SecretRedactor.Redacted, raw["Cookie"], "built-in credential redaction kept");

                    Check.True(HistoryRedactor.AnyRules(global, null), "global only");
                    Check.True(HistoryRedactor.AnyRules(null, adds), "policy only");
                    Check.False(HistoryRedactor.AnyRules(new RequestHistoryRedactionSettings(), new HistoryPolicy()), "none");

                    HistoryPolicy listener = new HistoryPolicy { Redaction = new HistoryRedactionPolicy { Rules = adds.Redaction.Rules } };
                    Check.True(ReferenceEquals(listener, HistoryPolicyResolver.Resolve(null, listener)), "the listener default applies to an endpoint without History");
                    HistoryPolicy endpointOwn = new HistoryPolicy { SampleRate = 0.5 };
                    Check.False(HistoryRedactor.AnyRules(null, HistoryPolicyResolver.Resolve(endpointOwn, listener)), "an endpoint History replaces the listener's whole, rules included");
                }),

                PolicyTestKit.Case(s, "Validation", "Rules are checked for names, allowed actions, regular expressions (NonBacktracking), lengths, and counts", () =>
                {
                    Check.Equal(0, HistoryRedactor.Validate(new List<RedactionRule>
                    {
                        new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-Email", Action = RedactionActionEnum.Hash },
                        new RedactionRule { Target = RedactionTargetEnum.QueryParameter, NamePattern = "^(token|key)$", Action = RedactionActionEnum.Delete },
                        new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask },
                        new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "/\\d+", Replacement = "/{n}" },
                        new RedactionRule { Target = RedactionTargetEnum.RequestBody, Action = RedactionActionEnum.Replace, Pattern = "(?i)ssn=\\d+" }
                    }, "R").Count, "valid rules");

                    Expect(new RedactionRule { Target = RedactionTargetEnum.RequestHeader }, "needs Name or NamePattern");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Name = "x", Action = RedactionActionEnum.Mask }, "does not take Name");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Delete }, "cannot delete the path");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.ResponseBody, Action = RedactionActionEnum.Mask }, "cannot Mask");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Hash, Pattern = "x" }, "only a Replace rule");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "bad name", Action = RedactionActionEnum.Delete }, "not a valid header name");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.RequestHeader, NamePattern = "(", Action = RedactionActionEnum.Delete }, "NamePattern is not a valid regular expression");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "(a)\\1" }, "Pattern is not a valid regular expression");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "a(?=b)" }, "Pattern is not a valid regular expression");
                    Expect(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Replacement = new string('x', HistoryRedactor.MaxPatternLength + 1) }, "longer than");
                    Check.Equal(0, HistoryRedactor.Validate(new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "session id" } }, "R").Count, "a query name may hold any character");

                    List<RedactionRule> many = Enumerable.Range(0, HistoryRedactor.MaxRules + 1).Select(i => new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask }).ToList();
                    Check.True(HistoryRedactor.Validate(many, "R").Any(e => e.Contains("at most " + HistoryRedactor.MaxRules)), "too many rules");
                    Check.True(HistoryRedactor.Validate(new RequestHistoryRedactionSettings { HashKey = "short" }).Any(e => e.Contains("HashKey")), "short key");
                    Check.Equal(0, HistoryRedactor.Validate(new RequestHistoryRedactionSettings { HashKey = "********" }).Count, "the mask is accepted (keeps the stored key)");

                    ApiEndpointConfig config = new ApiEndpointConfig("e");
                    config.History = new HistoryPolicy { Redaction = new HistoryRedactionPolicy { Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.RequestHeader } } } };
                    Check.True(PolicyValidator.ValidateEndpoint(config).Any(e => e.StartsWith("History.Redaction.Rules[0]", StringComparison.Ordinal)), "endpoint validation includes the rules");

                    ListenersSettings listeners = new ListenersSettings();
                    listeners.Http.Add(new HttpListenerSettings { Id = "web", Port = 8000, History = new HistoryPolicy { Redaction = new HistoryRedactionPolicy { Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Delete } } } } });
                    RequestHistorySettings rh = new RequestHistorySettings();
                    rh.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.QueryParameter });
                    List<ListenerValidationIssue> issues = ListenerValidator.ValidateHistoryRedaction(listeners, rh);
                    Check.True(issues.Any(i => i.Code == ListenerValidator.CodeHistoryRedactionInvalid && i.ListenerId == "web"), "listener code");
                    Check.True(issues.Any(i => i.Code == ListenerValidator.CodeRequestHistoryRedactionInvalid), "global code");
                    Check.Equal(0, ListenerValidator.Validate(listeners, null).Count, "never a startup error");
                }),

                PolicyTestKit.Case(s, "HashKey", "The hash key is the configured key, else derived from the management secret encryption key, else per process", () =>
                {
                    string secret = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
                    byte[] derived = HistoryRedactor.ResolveHashKey(null, secret);
                    Check.Equal(32, derived.Length, "derived key length");
                    Check.True(derived.SequenceEqual(HistoryRedactor.ResolveHashKey(null, secret)), "derived deterministically");
                    Check.False(derived.SequenceEqual(Convert.FromBase64String(secret)), "not the secret itself");
                    Check.True(HistoryRedactor.ResolveHashKey("0123456789abcdef-test-key", secret).SequenceEqual(_Key), "configured key wins");
                    Check.False(HistoryRedactor.UsesProcessKey(null, secret), "derived is stable");
                    Check.True(HistoryRedactor.UsesProcessKey(null, null), "no key, per process");
                    Check.False(HistoryRedactor.UsesProcessKey("0123456789abcdef", null), "configured key");

                    HistoryRedactor r = HistoryRedactor.Create(new RequestHistoryRedactionSettings
                    {
                        Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Hash } }
                    }, null, secret);
                    Check.Equal(HistoryRedactor.Hash("192.0.2.1", derived), r.RedactClientIp("192.0.2.1"), "Create uses the derived key");
                    Check.True(HistoryRedactor.AnyHashRule(r.Rules), "hash rule found");
                }),

                PolicyTestKit.Case(s, "JsonCloneAndMasking", "Rules survive the policy JSON and the clone, enums serialize by name, and management history masks HashKey", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e", Name = "e" };
                    ep.History = new HistoryPolicy
                    {
                        SampleRate = 0.25,
                        Redaction = new HistoryRedactionPolicy
                        {
                            ReplaceGlobalRules = true,
                            Rules = new List<RedactionRule> { new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask, IPv4PrefixLength = 16 } }
                        }
                    };
                    ApiEndpointConfig config = new ApiEndpointConfig("e");
                    PolicyCloner.CopyEndpointPolicies(ep, config);
                    Check.True(config.History!.Redaction!.ReplaceGlobalRules, "flag cloned");
                    Check.Equal(16, config.History.Redaction.Rules[0].IPv4PrefixLength, "rule cloned");
                    Check.False(ReferenceEquals(ep.History.Redaction, config.History.Redaction), "deep copy");

                    string json = PolicyCloner.Serialize(ep.History)!;
                    Check.Contains(json, "\"Target\":\"ClientIp\"", "target by name");
                    Check.Contains(json, "\"Action\":\"Mask\"", "action by name");
                    HistoryPolicy back = PolicyCloner.Deserialize<HistoryPolicy>(json)!;
                    Check.Equal(RedactionActionEnum.Mask, back.Redaction!.Rules[0].Action, "read back");
                    Check.False(PolicyCloner.Serialize(new HistoryPolicy())!.Contains("Redaction"), "an unset Redaction is not stored");

                    Check.True(ManagementBodyMasker.IsSecretName("HashKey"), "HashKey is a secret name");
                    Check.True(PolicySchemaBuilder.PolicyTypes.Contains(typeof(RedactionRule)), "OpenAPI schema for the rule");
                }),

                PolicyTestKit.Case(s, "WebServerSpans", "The span processor applies the global rules to the web server's client address, path, and query", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.RequestHistory.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask });
                    settings.RequestHistory.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "\\d+", Replacement = "{n}" });
                    settings.RequestHistory.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "email", Action = RedactionActionEnum.Delete });
                    string sourceName = "v74-test-web-" + Guid.NewGuid().ToString("N");
                    using (ActivitySource source = new ActivitySource(sourceName))
                    using (ActivityListener listener = new ActivityListener { ShouldListenTo = a => a.Name == sourceName, Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData })
                    {
                        ActivitySource.AddActivityListener(listener);
                        RedactingActivityProcessor processor = new RedactingActivityProcessor(settings, sourceName);
                        using (Activity activity = source.StartActivity("GET")!)
                        {
                            activity.SetTag("client.address", "198.51.100.7");
                            activity.SetTag("url.path", "/orders/123");
                            activity.SetTag("url.query", "email=a%40b.c&x=1");
                            activity.SetTag("http.request.method", "GET");
                            processor.OnEnd(activity);
                            Check.Equal("198.51.100.0/24", activity.GetTagItem("client.address") as string, "client masked");
                            Check.Equal("/orders/{n}", activity.GetTagItem("url.path") as string, "path replaced");
                            Check.Equal("x=1", activity.GetTagItem("url.query") as string, "query parameter deleted");
                            Check.Equal("GET", activity.GetTagItem("http.request.method") as string, "other tags kept");
                        }
                    }
                }),

                CaptureCase("CaptureStoresRedacted", "The capture service stores redacted values and the marks, which read back from the database", async db =>
                {
                    RequestHistorySettings settings = new RequestHistorySettings { Enable = true, CaptureRequestHeaders = true, CaptureResponseHeaders = true, CaptureRequestBody = true };
                    settings.Redaction.HashKey = "0123456789abcdef-test-key";
                    settings.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask });
                    settings.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-User-Email", Action = RedactionActionEnum.Hash });
                    ApiEndpoint endpoint = new ApiEndpoint { Identifier = "redact-ep" };
                    endpoint.History = new HistoryPolicy
                    {
                        Redaction = new HistoryRedactionPolicy
                        {
                            Rules = new List<RedactionRule>
                            {
                                new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "email", Action = RedactionActionEnum.Delete },
                                new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "\\d+", Replacement = "{n}" },
                                new RedactionRule { Target = RedactionTargetEnum.RequestBody, Action = RedactionActionEnum.Replace, Pattern = "4111\\d+", Replacement = "[card]" },
                                new RedactionRule { Target = RedactionTargetEnum.ResponseHeader, Name = "X-Session", Action = RedactionActionEnum.Delete }
                            }
                        }
                    };
                    using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, _Logging))
                    {
                        RequestCaptureContext context = svc.BeginCapture(Guid.NewGuid());
                        context.HttpMethod = "POST";
                        context.RequestPath = "/orders/12345";
                        context.QueryString = "email=ann%40example.com&page=1";
                        context.ClientIp = "203.0.113.200";
                        context.Endpoint = endpoint;
                        context.EndpointIdentifier = endpoint.Identifier;
                        context.StatusCode = 201;
                        context.RequestHeaders = new Dictionary<string, string> { ["X-User-Email"] = "ann@example.com", ["Authorization"] = "Bearer t" };
                        context.ResponseHeaders = new Dictionary<string, string> { ["X-Session"] = "s-1", ["Content-Type"] = "application/json" };
                        context.RequestBody = "{\"card\":\"4111111111111111\"}";
                        context.RequestBodySize = context.RequestBody.Length;

                        RequestHistory? row = await svc.EndCaptureAsync(context).ConfigureAwait(false);
                        Check.True(row != null, "stored");
                        RequestHistory? read = await db.Client.RequestHistory.GetByGuidAsync(context.RequestId).ConfigureAwait(false);
                        Check.True(read != null, "read back");
                        Check.Equal("/orders/{n}", read!.RequestPath, "path");
                        Check.Equal("page=1", read.QueryString, "query");
                        Check.Equal("203.0.113.0/24", read.ClientIp, "client");
                        Check.Contains(read.RequestHeaders ?? "", HistoryRedactor.Hash("ann@example.com", _Key), "header hash");
                        Check.False((read.RequestHeaders ?? "").Contains("ann@example.com", StringComparison.Ordinal), "raw header value gone");
                        Check.Contains(read.RequestHeaders ?? "", SecretRedactor.Redacted, "built-in redaction kept");
                        Check.False((read.ResponseHeaders ?? "").Contains("X-Session", StringComparison.OrdinalIgnoreCase), "response header deleted");
                        Check.Equal("{\"card\":\"[card]\"}", read.RequestBody, "body");
                        List<HistoryRedactionMark> marks = read.Redactions!;
                        Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.ClientIp, null, RedactionActionEnum.Mask)), "client mark");
                        Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.RequestHeader, "X-User-Email", RedactionActionEnum.Hash)), "header mark");
                        Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.QueryParameter, "email", RedactionActionEnum.Delete)), "query mark");
                        Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.Path, null, RedactionActionEnum.Replace)), "path mark");
                        Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.RequestBody, null, RedactionActionEnum.Replace)), "body mark");
                        Check.True(marks.Any(m => m.Matches(RedactionTargetEnum.ResponseHeader, "X-Session", RedactionActionEnum.Delete)), "response mark");
                        Check.Equal(6, marks.Count, "one mark per change");
                    }
                }),

                CaptureCase("CaptureWithoutRules", "Without rules the record is stored as in 7.3 (no marks; only the built-in redaction)", async db =>
                {
                    RequestHistorySettings settings = new RequestHistorySettings { Enable = true };
                    using (RequestHistoryCaptureService svc = new RequestHistoryCaptureService(settings, db.Client, _Logging))
                    {
                        RequestCaptureContext context = svc.BeginCapture(Guid.NewGuid());
                        context.HttpMethod = "GET";
                        context.RequestPath = "/orders/12345";
                        context.QueryString = "email=ann%40example.com";
                        context.ClientIp = "203.0.113.200";
                        context.StatusCode = 200;
                        context.RequestHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer t", ["X-User-Email"] = "ann@example.com" };
                        await svc.EndCaptureAsync(context).ConfigureAwait(false);
                        RequestHistory read = (await db.Client.RequestHistory.GetByGuidAsync(context.RequestId).ConfigureAwait(false))!;
                        Check.Equal("/orders/12345", read.RequestPath, "path kept");
                        Check.Equal("email=ann%40example.com", read.QueryString, "query kept");
                        Check.Equal("203.0.113.200", read.ClientIp, "client kept");
                        Check.Contains(read.RequestHeaders ?? "", "ann@example.com", "header kept");
                        Check.Contains(read.RequestHeaders ?? "", SecretRedactor.Redacted, "Authorization redacted as before");
                        Check.True(read.Redactions == null, "no marks");
                    }
                })
            });
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 request history redaction (integration)", new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "GatewayHistoryAndSlowRequests", "Proxied requests are stored redacted with marks, and the slow request list shows the same client address and path", 1, settings =>
                {
                    settings.RequestHistory.Enable = true;
                    settings.RequestHistory.BatchMaxWaitMs = 0;
                    settings.RequestHistory.Redaction.HashKey = "0123456789abcdef-test-key";
                    settings.RequestHistory.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Mask, IPv4PrefixLength = 8 });
                    settings.RequestHistory.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.RequestHeader, Name = "X-User-Email", Action = RedactionActionEnum.Hash });
                    settings.Analytics.SlowRequestThresholdMs = 100;
                    ApiEndpoint ep = settings.Endpoints.Single(e => e.Identifier == "test-endpoint");
                    ep.History = new HistoryPolicy
                    {
                        Redaction = new HistoryRedactionPolicy
                        {
                            Rules = new List<RedactionRule>
                            {
                                new RedactionRule { Target = RedactionTargetEnum.QueryParameter, Name = "email", Action = RedactionActionEnum.Delete },
                                new RedactionRule { Target = RedactionTargetEnum.Path, Action = RedactionActionEnum.Replace, Pattern = "users", Replacement = "people" }
                            }
                        }
                    };
                }, async h =>
                {
                    h.Origins[0].ArtificialDelayMs = 150;
                    V6Response resp = await V6IntKit.GetAsync(h, "/api/users?email=ann%40example.com&page=2", "X-User-Email", "ann@example.com").ConfigureAwait(false);
                    V6IntKit.Status(200, resp, "proxied");
                    h.Origins[0].ArtificialDelayMs = 0;
                    string requestId = resp.Headers["x-sb-request-id"];
                    await WaitWrittenAsync(h, 1).ConfigureAwait(false);

                    V6Response row = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/history/" + requestId), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(200, row, "history row");
                    using (JsonDocument doc = JsonDocument.Parse(row.Body))
                    {
                        JsonElement r = doc.RootElement;
                        Check.Equal("/api/people", r.GetProperty("RequestPath").GetString(), "path redacted");
                        Check.Equal("page=2", r.GetProperty("QueryString").GetString()!.TrimStart('?'), "query parameter deleted");
                        Check.Equal("127.0.0.0/8", r.GetProperty("ClientIp").GetString(), "client masked");
                        string headers = r.GetProperty("RequestHeaders").GetString() ?? "";
                        Check.Contains(headers, HistoryRedactor.Hash("ann@example.com", _Key), "header hashed");
                        Check.False(headers.Contains("ann@example.com", StringComparison.Ordinal), "raw value not stored");
                        Check.Equal(4, r.GetProperty("Redactions").GetArrayLength(), "four marks");
                        Check.True(r.GetProperty("Redactions").EnumerateArray().Any(m => m.GetProperty("Target").GetString() == "ClientIp" && m.GetProperty("Action").GetString() == "Mask"), "marks use names");
                    }

                    Check.True(await h.Daemon!.AnalyticsFlush.FlushAsync().ConfigureAwait(false), "analytics flushed");
                    V6Response slow = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/analytics/slow-requests?endpoint=test-endpoint"), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(200, slow, "slow requests");
                    using (JsonDocument doc = JsonDocument.Parse(slow.Body))
                    {
                        JsonElement first = doc.RootElement.GetProperty("Objects")[0];
                        Check.Equal("/api/people", first.GetProperty("Path").GetString(), "slow request path redacted");
                        Check.Equal("127.0.0.0/8", first.GetProperty("ClientIp").GetString(), "slow request client masked");
                    }
                }, enableManagement: true),

                V6IntKit.Case(s, "DefaultConfigurationUnchanged", "With no rules a proxied request is stored as in 7.3: raw path, query, client, no marks", 1, settings =>
                {
                    settings.RequestHistory.Enable = true;
                    settings.RequestHistory.BatchMaxWaitMs = 0;
                }, async h =>
                {
                    V6Response resp = await V6IntKit.GetAsync(h, "/api/users?email=ann%40example.com", "X-User-Email", "ann@example.com").ConfigureAwait(false);
                    V6IntKit.Status(200, resp, "proxied");
                    await WaitWrittenAsync(h, 1).ConfigureAwait(false);
                    V6Response row = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/history/" + resp.Headers["x-sb-request-id"]), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(200, row, "history row");
                    using (JsonDocument doc = JsonDocument.Parse(row.Body))
                    {
                        JsonElement r = doc.RootElement;
                        Check.Equal("/api/users", r.GetProperty("RequestPath").GetString(), "path");
                        Check.Contains(r.GetProperty("QueryString").GetString() ?? "", "email=ann%40example.com", "query");
                        Check.Equal("127.0.0.1", r.GetProperty("ClientIp").GetString(), "client");
                        Check.Contains(r.GetProperty("RequestHeaders").GetString() ?? "", "ann@example.com", "header");
                        Check.False(r.TryGetProperty("Redactions", out JsonElement marks) && marks.ValueKind != JsonValueKind.Null, "no marks");
                    }
                }, enableManagement: true),

                V6IntKit.Case(s, "SettingsApi", "GET /settings masks HashKey; PUT /settings validates rules, keeps a masked key, keeps rules it does not mention, and applies new rules at once", 1, settings =>
                {
                    settings.RequestHistory.Enable = true;
                    settings.RequestHistory.BatchMaxWaitMs = 0;
                    settings.RequestHistory.Redaction.HashKey = "0123456789abcdef-test-key";
                }, async h =>
                {
                    JsonObject current = await GetSettingsAsync(h).ConfigureAwait(false);
                    Check.Equal("********", current["RequestHistory"]!["Redaction"]!["HashKey"]!.GetValue<string>(), "hash key masked");

                    JsonObject bad = (JsonObject)current.DeepClone();
                    bad["RequestHistory"]!["Redaction"]!["Rules"] = JsonNode.Parse("[{\"Target\":\"Path\",\"Action\":\"Delete\"}]");
                    V6Response badResp = await PutSettingsAsync(h, bad).ConfigureAwait(false);
                    V6IntKit.Status(400, badResp, "invalid rule refused");
                    Check.Contains(badResp.Body, ListenerValidator.CodeRequestHistoryRedactionInvalid, "error code");

                    JsonObject good = (JsonObject)current.DeepClone();
                    good["RequestHistory"]!["Redaction"]!["Rules"] = JsonNode.Parse("[{\"Target\":\"ClientIp\",\"Action\":\"Hash\"}]");
                    V6IntKit.Status(200, await PutSettingsAsync(h, good).ConfigureAwait(false), "valid rules saved");
                    Check.Equal("0123456789abcdef-test-key", h.Settings.RequestHistory.Redaction.HashKey, "masked key kept");
                    Check.Equal(1, h.Settings.RequestHistory.Redaction.Rules.Count, "rules applied live");

                    JsonObject without = (JsonObject)(await GetSettingsAsync(h).ConfigureAwait(false)).DeepClone();
                    ((JsonObject)without["RequestHistory"]!).Remove("Redaction");
                    V6IntKit.Status(200, await PutSettingsAsync(h, without).ConfigureAwait(false), "save without Redaction");
                    Check.Equal(1, h.Settings.RequestHistory.Redaction.Rules.Count, "rules kept when the body omits Redaction");

                    V6Response resp = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    V6IntKit.Status(200, resp, "proxied");
                    await WaitWrittenAsync(h, 1).ConfigureAwait(false);
                    V6Response row = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/history/" + resp.Headers["x-sb-request-id"]), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    using (JsonDocument doc = JsonDocument.Parse(row.Body))
                        Check.Equal(HistoryRedactor.Hash("127.0.0.1", _Key), doc.RootElement.GetProperty("ClientIp").GetString(), "the new rule applies to the next request");
                }, enableManagement: true),

                V6IntKit.Case(s, "EndpointApiAndReplaceGlobal", "The endpoint API refuses invalid History.Redaction with 400 and stores valid rules; ReplaceGlobalRules skips the global rules", 1, settings =>
                {
                    settings.RequestHistory.Enable = true;
                    settings.RequestHistory.BatchMaxWaitMs = 0;
                    settings.RequestHistory.Redaction.Rules.Add(new RedactionRule { Target = RedactionTargetEnum.ClientIp, Action = RedactionActionEnum.Delete });
                    ApiEndpoint replace = V6IntKit.Endpoint("replace-ep", "o1", "/plain");
                    replace.History = new HistoryPolicy { Redaction = new HistoryRedactionPolicy { ReplaceGlobalRules = true } };
                    settings.Endpoints.Add(replace);
                }, async h =>
                {
                    string body = "{\"Identifier\":\"api-ep\",\"Name\":\"api-ep\",\"History\":{\"Enabled\":true,\"SampleRate\":1,\"AlwaysRecordErrors\":true,\"Redaction\":{\"Rules\":[{\"Target\":\"RequestHeader\",\"Action\":\"Delete\"}]}}}";
                    V6Response bad = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/endpoints"), HttpMethod.Post, null, body, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(400, bad, "invalid endpoint rules refused");
                    Check.Contains(bad.Body, "History.Redaction.Rules[0]", "message names the rule");

                    string good = body.Replace("\"Action\":\"Delete\"}]", "\"Name\":\"X-Email\",\"Action\":\"Delete\"}],\"ReplaceGlobalRules\":true");
                    V6Response created = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/endpoints"), HttpMethod.Post, null, good, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
                    Check.True(created.Status == 200 || created.Status == 201, "valid endpoint created: " + created.Status + " " + created.Body);
                    using (JsonDocument doc = JsonDocument.Parse(created.Body))
                        Check.True(doc.RootElement.GetProperty("History").GetProperty("Redaction").GetProperty("ReplaceGlobalRules").GetBoolean(), "stored and returned");

                    V6Response inherits = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    V6Response replaces = await V6IntKit.GetAsync(h, "/plain").ConfigureAwait(false);
                    V6IntKit.Status(200, inherits, "inheriting endpoint");
                    V6IntKit.Status(200, replaces, "replacing endpoint");
                    await WaitWrittenAsync(h, 2).ConfigureAwait(false);
                    Check.Equal(JsonValueKind.Undefined, await HistoryClientIpKindAsync(h, inherits.Headers["x-sb-request-id"]).ConfigureAwait(false), "global rule deleted the client address");
                    Check.Equal(JsonValueKind.String, await HistoryClientIpKindAsync(h, replaces.Headers["x-sb-request-id"]).ConfigureAwait(false), "ReplaceGlobalRules kept it");
                }, enableManagement: true)
            });
        }

        #endregion

        #region Private-Methods

        private static HistoryRedactor Redactor(params RedactionRule[] rules)
        {
            return HistoryRedactor.Create(new RequestHistoryRedactionSettings { HashKey = "0123456789abcdef-test-key", Rules = rules.ToList() }, null, null);
        }

        private static void Expect(RedactionRule rule, string fragment)
        {
            List<string> errors = HistoryRedactor.Validate(new List<RedactionRule> { rule }, "R");
            Check.True(errors.Any(e => e.Contains(fragment, StringComparison.Ordinal)), "expected an error containing '" + fragment + "', got: " + String.Join(" | ", errors));
        }

        private static RequestHistoryCaptureService HistoryService(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(h.Daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        private static async Task WaitWrittenAsync(ProxyHarness h, long count)
        {
            RequestHistoryCaptureService svc = HistoryService(h);
            bool written = await V6IntKit.WaitUntilAsync(() => svc.Written >= count, 10000).ConfigureAwait(false);
            Check.True(written, "history records written (" + svc.Written + " of " + count + ")");
        }

        private static async Task<JsonValueKind> HistoryClientIpKindAsync(ProxyHarness h, string requestId)
        {
            V6Response row = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/history/" + requestId), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
            V6IntKit.Status(200, row, "history row " + requestId);
            using (JsonDocument doc = JsonDocument.Parse(row.Body))
                return doc.RootElement.TryGetProperty("ClientIp", out JsonElement ip) && ip.ValueKind != JsonValueKind.Null ? ip.ValueKind : JsonValueKind.Undefined;
        }

        private static async Task<JsonObject> GetSettingsAsync(ProxyHarness h)
        {
            V6Response resp = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/settings"), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken).ConfigureAwait(false);
            V6IntKit.Status(200, resp, "GET /settings");
            return (JsonObject)JsonNode.Parse(resp.Body)!;
        }

        private static Task<V6Response> PutSettingsAsync(ProxyHarness h, JsonObject settings)
        {
            settings.Remove("restartRequiredSettings");
            settings.Remove("runtimeEditableSettings");
            return V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/settings"), HttpMethod.Put, null, settings.ToJsonString(), "Authorization", "Bearer " + AdminToken);
        }

        private static TestCaseDescriptor CaptureCase(string caseId, string displayName, Func<TempDatabase, Task> body)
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
                    }
                });
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        #endregion
    }
}
