namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net;

    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for request keys and client addressing: <see cref="RequestKeyResolver"/>,
    /// <see cref="IpAddressMatcher"/>, and <see cref="ClientAddressResolver"/> (trusted-proxy handling of
    /// <c>X-Forwarded-*</c> and RFC 7239 <c>Forwarded</c> headers).
    /// </summary>
    public static class V6NetworkUnitSuites
    {
        #region Public-Members

        /// <summary>
        /// All network unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    KeyResolverSuite(),
                    IpMatcherSuite(),
                    ClientAddressSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string KeySuiteId = "V6Unit_RequestKeys";
        private const string IpSuiteId = "V6Unit_IpMatcher";
        private const string ClientSuiteId = "V6Unit_ClientAddress";

        #endregion

        #region Suites

        private static TestSuiteDescriptor KeyResolverSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                K("GlobalKey", "GlobalKey is '*' and Global source always yields it", () =>
                {
                    Check.Equal("*", RequestKeyResolver.GlobalKey, "GlobalKey");
                    Check.Equal("*", RequestKeyResolver.Resolve(new RequestFacts(), RequestKeySourceEnum.Global, null), "Global");
                    Check.Equal("*", RequestKeyResolver.Resolve(new RequestFacts(), RequestKeySourceEnum.Global, "ignored"), "name ignored");
                }),

                K("NullFacts", "Null facts yield null for every source (with and without fallback)", () =>
                {
                    foreach (RequestKeySourceEnum s in Enum.GetValues<RequestKeySourceEnum>())
                    {
                        Check.True(RequestKeyResolver.Resolve(null, s, "k") == null, s + " Resolve");
                        Check.True(RequestKeyResolver.ResolveOrClientIp(null, s, "k") == null, s + " ResolveOrClientIp");
                    }
                }),

                K("ClientIp", "ClientIp source returns the resolved client IP; null/empty yields null", () =>
                {
                    Check.Equal("192.0.2.1", RequestKeyResolver.Resolve(new RequestFacts { ClientIp = "192.0.2.1" }, RequestKeySourceEnum.ClientIp, null), "ip");
                    Check.True(RequestKeyResolver.Resolve(new RequestFacts { ClientIp = null }, RequestKeySourceEnum.ClientIp, null) == null, "null");
                    Check.True(RequestKeyResolver.Resolve(new RequestFacts { ClientIp = "" }, RequestKeySourceEnum.ClientIp, null) == null, "empty");
                }),

                K("ClientIpIgnoresName", "ClientIp source ignores the key name", () =>
                {
                    Check.Equal("192.0.2.1", RequestKeyResolver.Resolve(new RequestFacts { ClientIp = "192.0.2.1" }, RequestKeySourceEnum.ClientIp, "X-Whatever"), "ip");
                }),

                K("Header", "Header source reads the named header case-insensitively", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("X-Tenant", "acme") };
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "X-Tenant"), "exact");
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "x-tenant"), "lower");
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "  X-Tenant  "), "name trimmed");
                }),

                K("HeaderMissingOrEmpty", "Header source: missing header, empty value, or blank name yields null", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("X-Empty", "") };
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "X-Missing") == null, "missing");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "X-Empty") == null, "empty value");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, null) == null, "null name");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "") == null, "empty name");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "   ") == null, "whitespace name");
                }),

                K("HeaderMultiValue", "Header source with repeated headers returns the comma-joined values", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("X-K", "a", "X-K", "b") };
                    Check.Equal("a,b", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "X-K"), "joined");
                }),

                K("Cookie", "Cookie source reads the named cookie (case-sensitive name, trimmed, quotes removed)", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "a=1; Tenant=\"acme\"; b=2") };
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "Tenant"), "quoted value");
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, " Tenant "), "name trimmed");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "tenant") == null, "name case-sensitive");
                    Check.Equal("2", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "b"), "last cookie");
                }),

                K("CookieMissingOrEmpty", "Cookie source: no Cookie header, missing name, empty value, or blank name yields null", () =>
                {
                    Check.True(RequestKeyResolver.Resolve(new RequestFacts(), RequestKeySourceEnum.Cookie, "a") == null, "no header");
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "a=; b=2") };
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "a") == null, "empty value");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "zzz") == null, "missing");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, null) == null, "null name");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, " ") == null, "blank name");
                }),

                K("CookieFirstWins", "Cookie source: the first occurrence of a duplicate cookie wins", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("Cookie", "t=first; t=second") };
                    Check.Equal("first", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "t"), "first");
                }),

                K("Query", "Query source reads the named parameter; missing/empty/blank name yields null", () =>
                {
                    RequestFacts f = new RequestFacts { Query = PolicyTestKit.Nvc("tenant", "acme", "empty", "") };
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Query, "tenant"), "value");
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Query, " tenant "), "trimmed");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Query, "empty") == null, "empty");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Query, "nope") == null, "missing");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Query, null) == null, "null name");
                }),

                K("RouteParameter", "RouteParameter source reads the captured parameter; missing yields null", () =>
                {
                    RequestFacts f = new RequestFacts { RouteParameters = PolicyTestKit.Nvc("tenant", "acme") };
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.RouteParameter, "tenant"), "value");
                    Check.Equal("acme", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.RouteParameter, "\ttenant\t"), "trimmed");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.RouteParameter, "id") == null, "missing");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.RouteParameter, "") == null, "empty name");
                }),

                K("SourcesDoNotCross", "Each source reads only its own collection", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("k", "h") };
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Query, "k") == null, "query does not read headers");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.RouteParameter, "k") == null, "route does not read headers");
                    Check.True(RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Cookie, "k") == null, "cookie does not read headers");
                }),

                K("AuthIdentity", "AuthIdentity source returns the identity; null/empty yields null", () =>
                {
                    Check.Equal("alice", RequestKeyResolver.Resolve(new RequestFacts { Identity = "alice" }, RequestKeySourceEnum.AuthIdentity, null), "identity");
                    Check.True(RequestKeyResolver.Resolve(new RequestFacts(), RequestKeySourceEnum.AuthIdentity, null) == null, "anonymous");
                    Check.True(RequestKeyResolver.Resolve(new RequestFacts { Identity = "" }, RequestKeySourceEnum.AuthIdentity, null) == null, "empty");
                }),

                K("ValueNotTrimmed", "Resolved values are returned verbatim (whitespace values are not treated as empty)", () =>
                {
                    RequestFacts f = new RequestFacts { Headers = PolicyTestKit.Nvc("X-K", " v ") };
                    Check.Equal(" v ", RequestKeyResolver.Resolve(f, RequestKeySourceEnum.Header, "X-K"), "verbatim");
                }),

                K("FallbackUsesClientIp", "ResolveOrClientIp falls back to the client IP when the source yields nothing", () =>
                {
                    RequestFacts f = new RequestFacts { ClientIp = "198.51.100.1" };
                    Check.Equal("198.51.100.1", RequestKeyResolver.ResolveOrClientIp(f, RequestKeySourceEnum.Header, "X-Missing"), "header");
                    Check.Equal("198.51.100.1", RequestKeyResolver.ResolveOrClientIp(f, RequestKeySourceEnum.AuthIdentity, null), "identity");
                    Check.Equal("198.51.100.1", RequestKeyResolver.ResolveOrClientIp(f, RequestKeySourceEnum.Cookie, null), "cookie blank name");
                }),

                K("FallbackPrefersKey", "ResolveOrClientIp returns the source value when present", () =>
                {
                    RequestFacts f = new RequestFacts { ClientIp = "198.51.100.1", Identity = "alice" };
                    Check.Equal("alice", RequestKeyResolver.ResolveOrClientIp(f, RequestKeySourceEnum.AuthIdentity, null), "identity");
                    Check.Equal("*", RequestKeyResolver.ResolveOrClientIp(f, RequestKeySourceEnum.Global, null), "global");
                }),

                K("FallbackBothMissing", "ResolveOrClientIp returns null when neither key nor client IP exist", () =>
                {
                    Check.True(RequestKeyResolver.ResolveOrClientIp(new RequestFacts(), RequestKeySourceEnum.Header, "X") == null, "null ip");
                    Check.True(RequestKeyResolver.ResolveOrClientIp(new RequestFacts { ClientIp = "" }, RequestKeySourceEnum.Header, "X") == null, "empty ip");
                })
            };

            return new TestSuiteDescriptor(KeySuiteId, "v6 Request Key Resolver (unit)", cases);
        }

        private static TestSuiteDescriptor IpMatcherSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                I("NullEntries", "Null entries produce an empty matcher that contains nothing", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(null);
                    Check.Equal(0, m.Count, "count");
                    Check.Equal(0, m.InvalidEntries.Count, "invalid");
                    Check.False(m.Contains("10.0.0.1"), "contains nothing");
                }),

                I("EmptyEntries", "An empty list contains nothing", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string>());
                    Check.Equal(0, m.Count, "count");
                    Check.False(m.Contains("::1"), "contains nothing");
                }),

                I("InvalidEntriesReported", "Invalid entries are skipped and reported (null reported as empty)", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "10.0.0.0/8", "bogus", null!, "", "1.2.3.4/33", "2001:db8::1" });
                    Check.Equal(2, m.Count, "valid count");
                    Check.Equal(4, m.InvalidEntries.Count, "invalid count");
                    Check.Equal("bogus", m.InvalidEntries[0], "bogus");
                    Check.Equal("", m.InvalidEntries[1], "null as empty");
                    Check.Equal("", m.InvalidEntries[2], "empty");
                    Check.Equal("1.2.3.4/33", m.InvalidEntries[3], "prefix too long");
                    Check.True(m.Contains("10.9.9.9"), "valid entries still used");
                    Check.True(m.Contains("2001:db8::1"), "valid v6 entry");
                }),

                I("HostBitsCleared", "Host bits in a CIDR base are cleared (10.1.2.3/8 == 10.0.0.0/8)", () =>
                {
                    Check.True(IpAddressMatcher.TryParseEntry("10.1.2.3/8", out IPNetwork n), "parsed");
                    Check.Equal("10.0.0.0", n.BaseAddress.ToString(), "base");
                    Check.Equal(8, n.PrefixLength, "prefix");
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "10.1.2.3/8" });
                    Check.True(m.Contains("10.200.0.1"), "other host in the /8");
                    Check.True(IpAddressMatcher.TryParseEntry("192.168.1.77/26", out IPNetwork n2), "parsed /26");
                    Check.Equal("192.168.1.64", n2.BaseAddress.ToString(), "/26 base");
                }),

                I("HostBitsClearedV6", "Host bits in an IPv6 CIDR base are cleared", () =>
                {
                    Check.True(IpAddressMatcher.TryParseEntry("2001:db8:abcd:1234::1/48", out IPNetwork n), "parsed");
                    Check.Equal("2001:db8:abcd::", n.BaseAddress.ToString(), "base");
                    Check.True(IpAddressMatcher.TryParseEntry("2001:db8::ffff/127", out IPNetwork n2), "parsed /127");
                    Check.Equal("2001:db8::fffe", n2.BaseAddress.ToString(), "/127 base");
                }),

                I("SingleAddressPrefix", "A single address parses as /32 (IPv4) or /128 (IPv6)", () =>
                {
                    Check.True(IpAddressMatcher.TryParseEntry("192.0.2.1", out IPNetwork v4), "v4");
                    Check.Equal(32, v4.PrefixLength, "/32");
                    Check.True(IpAddressMatcher.TryParseEntry("2001:db8::1", out IPNetwork v6), "v6");
                    Check.Equal(128, v6.PrefixLength, "/128");
                }),

                I("EntryTrimmed", "Entries are trimmed before parsing", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "  10.0.0.0/8  ", "\t192.0.2.1 " });
                    Check.Equal(2, m.Count, "both valid");
                    Check.True(m.Contains("10.1.1.1"), "cidr");
                    Check.True(m.Contains("192.0.2.1"), "single");
                }),

                I("MappedEntrySingle", "An IPv4-mapped IPv6 single-address entry is stored as IPv4 /32", () =>
                {
                    Check.True(IpAddressMatcher.TryParseEntry("::ffff:192.0.2.1", out IPNetwork n), "parsed");
                    Check.Equal("192.0.2.1", n.BaseAddress.ToString(), "normalized");
                    Check.Equal(32, n.PrefixLength, "/32");
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "::ffff:192.0.2.1" });
                    Check.True(m.Contains("192.0.2.1"), "plain IPv4 matches");
                    Check.True(m.Contains("::ffff:192.0.2.1"), "mapped matches");
                }),

                I("MappedEntryWithV4Prefix", "An IPv4-mapped CIDR uses an IPv4 prefix length (::ffff:10.0.0.0/8)", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "::ffff:10.0.0.0/8" });
                    Check.Equal(1, m.Count, "valid");
                    Check.True(m.Contains("10.20.30.40"), "contained");
                }),

                I("MappedAddressMatchesV4Range", "An IPv4-mapped IPv6 address is matched against IPv4 ranges", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "10.0.0.0/8" });
                    Check.True(m.Contains("::ffff:10.1.2.3"), "mapped string");
                    Check.True(m.Contains(IPAddress.Parse("10.1.2.3").MapToIPv6()), "mapped IPAddress");
                    Check.True(m.Contains("[::ffff:10.1.2.3]:8080"), "bracketed mapped with port");
                    Check.False(m.Contains("::ffff:11.1.2.3"), "mapped outside range");
                }),

                I("FamilyIsolation", "IPv4 ranges never match IPv6 addresses and vice versa (including /0)", () =>
                {
                    IpAddressMatcher v4All = new IpAddressMatcher(new List<string> { "0.0.0.0/0" });
                    Check.True(v4All.Contains("1.2.3.4"), "v4 in 0/0");
                    Check.True(v4All.Contains("255.255.255.255"), "broadcast in 0/0");
                    Check.False(v4All.Contains("2001:db8::1"), "v6 not in 0.0.0.0/0");
                    IpAddressMatcher v6All = new IpAddressMatcher(new List<string> { "::/0" });
                    Check.True(v6All.Contains("2001:db8::1"), "v6 in ::/0");
                    Check.False(v6All.Contains("1.2.3.4"), "v4 not in ::/0");
                    Check.False(v6All.Contains("::ffff:1.2.3.4"), "mapped is compared as v4, so not in ::/0");
                }),

                I("ContainsInvalidInputs", "Contains returns false for null, empty, and unparseable input", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "0.0.0.0/0", "::/0" });
                    string?[] inputs = new string?[] { null, "", "   ", "not-an-ip", "999.1.1.1", "1.2.3.4.5", "[", "[]", "::g" };
                    foreach (string? s in inputs) Check.False(m.Contains(s), "'" + s + "' not contained");
                    Check.False(m.Contains((IPAddress?)null), "null IPAddress");
                }),

                I("ContainsStripsBracketsAndPorts", "Contains strips brackets, ports, and quotes from address literals", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "10.0.0.0/8", "2001:db8::/32" });
                    Check.True(m.Contains("10.1.1.1:8080"), "v4 with port");
                    Check.True(m.Contains("[2001:db8::5]:443"), "v6 bracketed with port");
                    Check.True(m.Contains("[2001:db8::5]"), "v6 bracketed");
                    Check.True(m.Contains("\"10.1.1.1\""), "quoted");
                    Check.True(m.Contains("  10.1.1.1  "), "whitespace");
                }),

                I("ZoneIdIgnored", "IPv6 zone (scope) ids are ignored when matching and in entries", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "fe80::/10" });
                    Check.True(m.Contains("fe80::1%3"), "scoped address in range");
                    IpAddressMatcher single = new IpAddressMatcher(new List<string> { "fe80::1%3" });
                    Check.Equal(1, single.Count, "scoped entry valid");
                    Check.True(single.Contains("fe80::1"), "unscoped matches scoped entry");
                    Check.True(single.Contains("fe80::1%7"), "different scope matches");
                }),

                I("MultipleRanges", "Any matching range is sufficient", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "::1" });
                    Check.True(m.Contains("172.31.255.255"), "172.16/12 upper");
                    Check.False(m.Contains("172.32.0.0"), "just outside 172.16/12");
                    Check.True(m.Contains("192.168.10.10"), "192.168/16");
                    Check.True(m.Contains("::1"), "loopback v6");
                    Check.False(m.Contains("8.8.8.8"), "public");
                }),

                I("V6Compressed", "Compressed and expanded IPv6 forms are equivalent", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "2001:0db8:0000:0000:0000:0000:0000:0001" });
                    Check.True(m.Contains("2001:db8::1"), "compressed");
                    Check.True(m.Contains("2001:DB8::1"), "upper case");
                }),

                I("NormalizeBehaviour", "Normalize maps IPv4-mapped to IPv4, drops scope ids, keeps others; null throws", () =>
                {
                    Check.Equal("192.0.2.1", IpAddressMatcher.Normalize(IPAddress.Parse("::ffff:192.0.2.1")).ToString(), "mapped");
                    IPAddress scoped = IPAddress.Parse("fe80::1%4");
                    IPAddress n = IpAddressMatcher.Normalize(scoped);
                    Check.Equal(0L, n.ScopeId, "scope dropped");
                    Check.Equal("fe80::1", n.ToString(), "text");
                    IPAddress v4 = IPAddress.Parse("10.0.0.1");
                    Check.True(ReferenceEquals(v4, IpAddressMatcher.Normalize(v4)), "v4 unchanged");
                    Check.Throws<ArgumentNullException>(() => IpAddressMatcher.Normalize(null!), "null");
                })
            };

            // Boundary table: entry, inside addresses, outside addresses.
            string[][] bounds = new string[][]
            {
                new string[] { "V4Slash8", "10.0.0.0/8", "10.0.0.0 10.255.255.255", "9.255.255.255 11.0.0.0" },
                new string[] { "V4Slash24", "192.0.2.0/24", "192.0.2.0 192.0.2.255", "192.0.1.255 192.0.3.0" },
                new string[] { "V4Slash31", "192.0.2.4/31", "192.0.2.4 192.0.2.5", "192.0.2.3 192.0.2.6" },
                new string[] { "V4Slash32", "192.0.2.9/32", "192.0.2.9", "192.0.2.8 192.0.2.10" },
                new string[] { "V4Slash0", "0.0.0.0/0", "0.0.0.0 255.255.255.255 8.8.8.8", "::1" },
                new string[] { "V4Single", "203.0.113.5", "203.0.113.5", "203.0.113.4 203.0.113.6" },
                new string[] { "V6Slash32", "2001:db8::/32", "2001:db8:: 2001:db8:ffff:ffff:ffff:ffff:ffff:ffff", "2001:db7:ffff:ffff:ffff:ffff:ffff:ffff 2001:db9::" },
                new string[] { "V6Slash64", "2001:db8:1:2::/64", "2001:db8:1:2:: 2001:db8:1:2:ffff:ffff:ffff:ffff", "2001:db8:1:3:: 2001:db8:1:1:ffff:ffff:ffff:ffff" },
                new string[] { "V6Slash128", "2001:db8::7/128", "2001:db8::7", "2001:db8::6 2001:db8::8" },
                new string[] { "V6Slash0", "::/0", ":: ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", "10.0.0.1" },
                new string[] { "V6Loopback", "::1", "::1 0:0:0:0:0:0:0:1", "::2 127.0.0.1" }
            };
            foreach (string[] row in bounds)
            {
                string entry = row[1];
                string[] inside = row[2].Split(' ');
                string[] outside = row[3].Split(' ');
                cases.Add(I("Bounds_" + row[0], "'" + entry + "' contains [" + row[2] + "] and excludes [" + row[3] + "]", () =>
                {
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { entry });
                    Check.Equal(1, m.Count, "entry valid");
                    foreach (string a in inside) Check.True(m.Contains(a), a + " inside");
                    foreach (string a in outside) Check.False(m.Contains(a), a + " outside");
                }));
            }

            // Invalid entry table.
            string[] invalid = new string[]
            {
                "bogus", "10.0.0.0/33", "2001:db8::/129", "10.0.0.0/-1", "10.0.0.0/", "/8", "10.0.0.0/abc", "10.0.0.0/ 8",
                "10.0.0.0/+8", "10.0.0.0/8/8", "300.0.0.0/8", "10.0.0.0/8.5", "example.com", "   ", "::ffff:10.0.0.0/104"
            };
            for (int i = 0; i < invalid.Length; i++)
            {
                string entry = invalid[i];
                cases.Add(I("InvalidEntry_" + i, "Entry '" + entry + "' is invalid", () =>
                {
                    Check.False(IpAddressMatcher.TryParseEntry(entry, out _), "TryParseEntry false");
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { entry });
                    Check.Equal(0, m.Count, "no ranges");
                    Check.Equal(1, m.InvalidEntries.Count, "reported");
                }));
            }
            cases.Add(I("InvalidEntryNull", "TryParseEntry(null) is false", () =>
            {
                Check.False(IpAddressMatcher.TryParseEntry(null, out _), "null");
            }));

            // StripZoneAndBrackets table: input, expected.
            string?[] stripIn = new string?[]
            {
                null, "", "   ", "[2001:db8::1]:443", "[2001:db8::1]", "192.0.2.1:80", "192.0.2.1", "2001:db8::1",
                "\"[::1]:80\"", " 10.0.0.1 ", "[::1", "host:8080", "\"192.0.2.1\"", "fe80::1%3"
            };
            string[] stripOut = new string[]
            {
                "", "", "", "2001:db8::1", "2001:db8::1", "192.0.2.1", "192.0.2.1", "2001:db8::1",
                "::1", "10.0.0.1", "::1", "host", "192.0.2.1", "fe80::1%3"
            };
            for (int i = 0; i < stripIn.Length; i++)
            {
                string? input = stripIn[i];
                string exp = stripOut[i];
                cases.Add(I("Strip_" + i, "StripZoneAndBrackets('" + (input ?? "(null)") + "') = '" + exp + "'", () =>
                {
                    Check.Equal(exp, IpAddressMatcher.StripZoneAndBrackets(input), "stripped");
                }));
            }

            return new TestSuiteDescriptor(IpSuiteId, "v6 IP Address Matcher (unit)", cases);
        }

        private static TestSuiteDescriptor ClientAddressSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                A("UntrustedPeerIgnoresHeaders", "An untrusted peer's forwarding headers are ignored entirely", () =>
                {
                    NameValueCollection h = PolicyTestKit.Nvc("Host", "gw.local", "X-Forwarded-For", "1.2.3.4", "X-Forwarded-Proto", "https",
                        "X-Forwarded-Host", "evil.com", "X-Forwarded-Port", "443", "Forwarded", "for=5.6.7.8;proto=https");
                    ResolvedClient r = Resolve("203.0.113.5", h);
                    Check.Equal("203.0.113.5", r.ClientIp, "client is peer");
                    Check.False(r.PeerTrusted, "not trusted");
                    Check.True(r.TrustedForwardedFor == null, "no forwarded-for");
                    Check.Equal("http", r.Scheme, "local scheme");
                    Check.Equal("gw.local", r.Host, "host header");
                    Check.True(r.Port == null, "no port");
                }),

                A("NullInputs", "Null settings, matcher, empty matcher, or headers trust nothing", () =>
                {
                    NameValueCollection h = PolicyTestKit.Nvc("X-Forwarded-For", "1.2.3.4");
                    IpAddressMatcher trusted = Trusted();
                    Check.Equal("10.0.0.1", ClientAddressResolver.Resolve("10.0.0.1", "http", h, null, trusted).ClientIp, "null settings");
                    Check.Equal("10.0.0.1", ClientAddressResolver.Resolve("10.0.0.1", "http", h, new ForwardingSettings(), null).ClientIp, "null matcher");
                    Check.Equal("10.0.0.1", ClientAddressResolver.Resolve("10.0.0.1", "http", h, new ForwardingSettings(), new IpAddressMatcher(null)).ClientIp, "empty matcher");
                    ResolvedClient r = ClientAddressResolver.Resolve("10.0.0.1", "http", null, new ForwardingSettings(), trusted);
                    Check.Equal("10.0.0.1", r.ClientIp, "null headers");
                    Check.False(r.PeerTrusted, "not marked trusted without headers");
                    Check.True(r.Host == null, "no host");
                }),

                A("PeerAndSchemeDefaults", "Peer null/empty gives null client; scheme defaults to http and is lower-cased", () =>
                {
                    Check.True(ClientAddressResolver.Resolve(null, null, null, null, null).ClientIp == null, "null peer");
                    Check.True(ClientAddressResolver.Resolve("", null, null, null, null).ClientIp == null, "empty peer");
                    Check.Equal("http", ClientAddressResolver.Resolve(null, null, null, null, null).Scheme, "null scheme");
                    Check.Equal("http", ClientAddressResolver.Resolve(null, "", null, null, null).Scheme, "empty scheme");
                    Check.Equal("https", ClientAddressResolver.Resolve(null, "HTTPS", null, null, null).Scheme, "lower-cased");
                }),

                A("PeerLiteralStripped", "Peer literals with brackets or ports are stripped", () =>
                {
                    Check.Equal("::1", ClientAddressResolver.Resolve("[::1]:5000", "http", null, null, null).ClientIp, "v6");
                    Check.Equal("192.0.2.3", ClientAddressResolver.Resolve("192.0.2.3:1234", "http", null, null, null).ClientIp, "v4");
                }),

                A("TrustedNoHeaders", "A trusted peer without forwarding headers is the client (PeerTrusted true)", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Host", "api.example.com"));
                    Check.Equal("10.0.0.1", r.ClientIp, "peer");
                    Check.True(r.PeerTrusted, "trusted");
                    Check.True(r.TrustedForwardedFor == null, "no xff");
                    Check.Equal("api.example.com", r.Host, "host header");
                }),

                A("XffSingle", "Trusted peer: single X-Forwarded-For hop is the client", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7"));
                    Check.Equal("198.51.100.7", r.ClientIp, "client");
                    Check.True(r.PeerTrusted, "trusted");
                    Check.Equal("198.51.100.7", r.TrustedForwardedFor, "chain preserved");
                }),

                A("XffSkipsTrustedHops", "The chain is walked from the right, skipping trusted hops", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7, 10.0.0.9, 10.0.0.2"));
                    Check.Equal("198.51.100.7", r.ClientIp, "first untrusted from right");
                    Check.Equal("198.51.100.7, 10.0.0.9, 10.0.0.2", r.TrustedForwardedFor, "chain preserved verbatim");
                }),

                A("XffSpoofIgnored", "Client-supplied hops left of the first untrusted hop are ignored", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "6.6.6.6, 198.51.100.7"));
                    Check.Equal("198.51.100.7", r.ClientIp, "rightmost untrusted");
                }),

                A("XffAllTrusted", "When every hop is trusted, the leftmost hop is the client", () =>
                {
                    Check.Equal("10.0.0.5", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "10.0.0.5, 10.0.0.6")).ClientIp, "leftmost");
                }),

                A("XffUnparseableStopsAtLastTrusted", "An unparseable hop ends the walk at the last trusted hop", () =>
                {
                    Check.Equal("10.0.0.2", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7, garbage, 10.0.0.2")).ClientIp, "stops at garbage");
                }),

                A("XffUnparseableRightmost", "An unparseable rightmost hop leaves the peer as the client", () =>
                {
                    Check.Equal("10.0.0.1", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7, unknown")).ClientIp, "peer");
                }),

                A("XffMultipleHeaders", "Repeated X-Forwarded-For headers are joined in order", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7", "X-Forwarded-For", "10.0.0.3"));
                    Check.Equal("198.51.100.7", r.ClientIp, "client");
                    Check.Equal("198.51.100.7,10.0.0.3", r.TrustedForwardedFor, "joined");
                }),

                A("XffPortsAndBrackets", "Hops with ports, brackets, and IPv4-mapped forms are normalized", () =>
                {
                    Check.Equal("198.51.100.7", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7:5555")).ClientIp, "v4 port");
                    Check.Equal("2001:db8::7", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "[2001:db8::7]:443")).ClientIp, "v6 bracket port");
                    Check.Equal("2001:db8::7", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "2001:db8::7")).ClientIp, "v6 bare");
                    Check.Equal("198.51.100.7", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "::ffff:198.51.100.7")).ClientIp, "mapped");
                }),

                A("XffEmptyEntriesSkipped", "Empty X-Forwarded-For entries are skipped", () =>
                {
                    Check.Equal("198.51.100.7", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", ", ,198.51.100.7, ,")).ClientIp, "client");
                }),

                A("TrustedV6Peer", "A trusted IPv6 peer is honored", () =>
                {
                    ForwardingSettings s = new ForwardingSettings();
                    IpAddressMatcher m = new IpAddressMatcher(new List<string> { "::1", "fd00::/8" });
                    ResolvedClient r = ClientAddressResolver.Resolve("[::1]:9000", "http", PolicyTestKit.Nvc("X-Forwarded-For", "2001:db8::9, fd00::1"), s, m);
                    Check.True(r.PeerTrusted, "trusted");
                    Check.Equal("2001:db8::9", r.ClientIp, "client");
                }),

                A("TrustedMappedPeer", "A peer given as IPv4-mapped IPv6 matches an IPv4 trusted range", () =>
                {
                    ResolvedClient r = Resolve("::ffff:10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-For", "198.51.100.7"));
                    Check.True(r.PeerTrusted, "trusted");
                    Check.Equal("198.51.100.7", r.ClientIp, "client");
                }),

                A("XffDisabled", "TrustXForwardedHeaders=false ignores all X-Forwarded-* headers", () =>
                {
                    ForwardingSettings s = new ForwardingSettings { TrustedProxies = new List<string> { "10.0.0.0/8" }, TrustXForwardedHeaders = false };
                    NameValueCollection h = PolicyTestKit.Nvc("Host", "gw", "X-Forwarded-For", "198.51.100.7", "X-Forwarded-Proto", "https", "X-Forwarded-Host", "pub", "X-Forwarded-Port", "8443");
                    ResolvedClient r = ClientAddressResolver.Resolve("10.0.0.1", "http", h, s, Trusted());
                    Check.Equal("10.0.0.1", r.ClientIp, "peer");
                    Check.True(r.PeerTrusted, "still trusted");
                    Check.True(r.TrustedForwardedFor == null, "no chain");
                    Check.Equal("http", r.Scheme, "scheme");
                    Check.Equal("gw", r.Host, "host");
                    Check.True(r.Port == null, "port");
                }),

                A("ForwardedBasic", "Forwarded: for/proto/host from a trusted peer are honored", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Host", "gw", "Forwarded", "for=198.51.100.7;proto=https;host=example.com"));
                    Check.Equal("198.51.100.7", r.ClientIp, "client");
                    Check.Equal("https", r.Scheme, "scheme");
                    Check.Equal("example.com", r.Host, "host");
                }),

                A("ForwardedQuotedV6", "Forwarded: quoted bracketed IPv6 with port is parsed", () =>
                {
                    Check.Equal("2001:db8:cafe::17", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=\"[2001:db8:cafe::17]:4711\"")).ClientIp, "client");
                }),

                A("ForwardedMultipleElements", "Forwarded: multiple elements are walked from the right", () =>
                {
                    Check.Equal("198.51.100.7", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=6.6.6.6, for=198.51.100.7, for=10.0.0.2")).ClientIp, "client");
                }),

                A("ForwardedMultipleHeaders", "Forwarded: repeated headers are combined", () =>
                {
                    Check.Equal("198.51.100.7", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=198.51.100.7", "Forwarded", "for=10.0.0.2")).ClientIp, "client");
                }),

                A("ForwardedBeatsXff", "Forwarded takes precedence over X-Forwarded-For; the XFF chain is still preserved", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=198.51.100.7", "X-Forwarded-For", "203.0.113.99"));
                    Check.Equal("198.51.100.7", r.ClientIp, "Forwarded wins");
                    Check.Equal("203.0.113.99", r.TrustedForwardedFor, "XFF chain preserved");
                }),

                A("ForwardedProtoHostLeftmost", "Forwarded: proto and host come from the leftmost element", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=198.51.100.7;proto=https;host=a.example, for=10.0.0.2;proto=http;host=b.internal"));
                    Check.Equal("https", r.Scheme, "leftmost proto");
                    Check.Equal("a.example", r.Host, "leftmost host");
                }),

                A("ForwardedProtoBeatsXfp", "Forwarded proto/host win over X-Forwarded-Proto/Host", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=198.51.100.7;proto=http;host=f.example", "X-Forwarded-Proto", "https", "X-Forwarded-Host", "x.example"));
                    Check.Equal("http", r.Scheme, "Forwarded proto");
                    Check.Equal("f.example", r.Host, "Forwarded host");
                }),

                A("ForwardedWithoutProtoUsesXfp", "When Forwarded lacks proto/host, X-Forwarded-Proto/Host fill them in", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=198.51.100.7", "X-Forwarded-Proto", "https", "X-Forwarded-Host", "x.example"));
                    Check.Equal("https", r.Scheme, "XFP");
                    Check.Equal("x.example", r.Host, "XFH");
                }),

                A("ForwardedDisabled", "TrustForwardedHeader=false ignores Forwarded and uses X-Forwarded-For", () =>
                {
                    ForwardingSettings s = new ForwardingSettings { TrustForwardedHeader = false };
                    ResolvedClient r = ClientAddressResolver.Resolve("10.0.0.1", "http", PolicyTestKit.Nvc("Forwarded", "for=198.51.100.7;proto=https", "X-Forwarded-For", "203.0.113.99"), s, Trusted());
                    Check.Equal("203.0.113.99", r.ClientIp, "XFF used");
                    Check.Equal("http", r.Scheme, "Forwarded proto ignored");
                }),

                A("ForwardedUnusableFallsBackToXff", "A Forwarded header with no recognized parameters falls back to X-Forwarded-For", () =>
                {
                    Check.Equal("203.0.113.99", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "foo=bar", "X-Forwarded-For", "203.0.113.99")).ClientIp, "XFF used");
                }),

                A("ForwardedUnknownFor", "Forwarded for=unknown (or obfuscated) stops the walk; the peer remains the client", () =>
                {
                    Check.Equal("10.0.0.1", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=unknown")).ClientIp, "unknown");
                    Check.Equal("10.0.0.1", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=_hidden")).ClientIp, "obfuscated");
                }),

                A("ForwardedCaseInsensitiveKeys", "Forwarded parameter names are case-insensitive; proto is lower-cased", () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "For=198.51.100.7;Proto=HTTPS;HOST=Example.com"));
                    Check.Equal("198.51.100.7", r.ClientIp, "client");
                    Check.Equal("https", r.Scheme, "scheme");
                    Check.Equal("Example.com", r.Host, "host verbatim");
                }),

                A("BothDisabled", "Both toggles off: peer is client and nothing is forwarded, though the peer is trusted", () =>
                {
                    ForwardingSettings s = new ForwardingSettings { TrustForwardedHeader = false, TrustXForwardedHeaders = false };
                    ResolvedClient r = ClientAddressResolver.Resolve("10.0.0.1", "https", PolicyTestKit.Nvc("Forwarded", "for=1.1.1.1", "X-Forwarded-For", "2.2.2.2", "X-Forwarded-Proto", "http"), s, Trusted());
                    Check.Equal("10.0.0.1", r.ClientIp, "peer");
                    Check.True(r.PeerTrusted, "trusted");
                    Check.Equal("https", r.Scheme, "local scheme");
                    Check.True(r.TrustedForwardedFor == null, "no chain");
                }),

                A("XfpFirstValue", "X-Forwarded-Proto uses the first list value, lower-cased", () =>
                {
                    Check.Equal("https", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-Proto", "HTTPS, http")).Scheme, "first");
                    Check.Equal("https", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-Proto", " https ")).Scheme, "trimmed");
                }),

                A("XfpWebSocketSchemes", "ws and wss schemes are accepted", () =>
                {
                    Check.Equal("wss", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-Proto", "wss")).Scheme, "wss");
                    Check.Equal("ws", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-Proto", "ws")).Scheme, "ws");
                }),

                A("InvalidSchemeBecomesHttp", "Unrecognized schemes (from any source) become http", () =>
                {
                    Check.Equal("http", Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-Proto", "ftp")).Scheme, "xfp ftp");
                    Check.Equal("http", Resolve("10.0.0.1", PolicyTestKit.Nvc("Forwarded", "for=1.1.1.1;proto=gopher")).Scheme, "forwarded gopher");
                    Check.Equal("http", ClientAddressResolver.Resolve("10.0.0.1", "spdy", PolicyTestKit.Nvc("X-Forwarded-For", "1.1.1.1"), new ForwardingSettings(), Trusted()).Scheme, "local scheme invalid");
                }),

                A("XfpEmptyKeepsLocal", "Empty X-Forwarded-Proto keeps the local scheme", () =>
                {
                    Check.Equal("https", ClientAddressResolver.Resolve("10.0.0.1", "https", PolicyTestKit.Nvc("X-Forwarded-Proto", " , http"), new ForwardingSettings(), Trusted()).Scheme, "empty first value");
                }),

                A("XfhFirstValue", "X-Forwarded-Host uses the first list value", () =>
                {
                    Check.Equal("public.example.com", Resolve("10.0.0.1", PolicyTestKit.Nvc("Host", "gw", "X-Forwarded-Host", "public.example.com, internal")).Host, "first");
                })
            };

            // X-Forwarded-Port table: header value, expected port (empty = null).
            string[] portIn = new string[] { "8443", "1", "65535", "443, 80", " 443 ", "0", "65536", "70000", "abc", "-1", "+80", "" };
            string[] portOut = new string[] { "8443", "1", "65535", "443", "443", "", "", "", "", "", "", "" };
            for (int i = 0; i < portIn.Length; i++)
            {
                string input = portIn[i];
                string exp = portOut[i];
                cases.Add(A("XfPort_" + i, "X-Forwarded-Port '" + input + "' gives " + (exp.Length == 0 ? "no port" : "port " + exp), () =>
                {
                    ResolvedClient r = Resolve("10.0.0.1", PolicyTestKit.Nvc("X-Forwarded-Port", input));
                    if (exp.Length == 0) Check.True(r.Port == null, "no port");
                    else Check.Equal(Int32.Parse(exp), r.Port!.Value, "port");
                }));
            }

            cases.AddRange(new List<TestCaseDescriptor>
            {
                A("ParseForwardedEmpty", "ParseForwarded of null/empty/whitespace returns an empty list", () =>
                {
                    Check.Equal(0, ClientAddressResolver.ParseForwarded(null).Count, "null");
                    Check.Equal(0, ClientAddressResolver.ParseForwarded("").Count, "empty");
                    Check.Equal(0, ClientAddressResolver.ParseForwarded("  ").Count, "whitespace");
                }),

                A("ParseForwardedAllParams", "ParseForwarded reads for, proto, host, and by", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded("for=192.0.2.60;proto=http;by=203.0.113.43;host=example.com");
                    Check.Equal(1, list.Count, "one element");
                    Check.Equal("192.0.2.60", list[0].For, "for");
                    Check.Equal("http", list[0].Proto, "proto");
                    Check.Equal("203.0.113.43", list[0].By, "by");
                    Check.Equal("example.com", list[0].Host, "host");
                }),

                A("ParseForwardedMultiple", "ParseForwarded splits elements on commas and trims whitespace", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded(" for=192.0.2.43 ,  for=198.51.100.17 ; proto=https ");
                    Check.Equal(2, list.Count, "two elements");
                    Check.Equal("192.0.2.43", list[0].For, "first");
                    Check.Equal("198.51.100.17", list[1].For, "second");
                    Check.Equal("https", list[1].Proto, "second proto");
                    Check.True(list[0].Proto == null, "first proto absent");
                }),

                A("ParseForwardedQuotes", "ParseForwarded honors quoted strings containing separators", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded("for=\"[2001:db8::1]:80\";host=\"a.example;b,c\", for=1.2.3.4");
                    Check.Equal(2, list.Count, "two elements");
                    Check.Equal("[2001:db8::1]:80", list[0].For, "quotes removed");
                    Check.Equal("a.example;b,c", list[0].Host, "separators inside quotes kept");
                    Check.Equal("1.2.3.4", list[1].For, "second");
                }),

                A("ParseForwardedIgnoresUnknown", "Unknown parameters, missing '=', and empty names are ignored; empty elements dropped", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded("foo=bar;baz, =x;novalue, , for=1.2.3.4;ext=1");
                    Check.Equal(1, list.Count, "only the element with a known parameter");
                    Check.Equal("1.2.3.4", list[0].For, "for");
                }),

                A("ParseForwardedCaseInsensitive", "ParseForwarded parameter names are case-insensitive", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded("FOR=1.2.3.4;PROTO=https;Host=h;BY=b");
                    Check.Equal("1.2.3.4", list[0].For, "for");
                    Check.Equal("https", list[0].Proto, "proto");
                    Check.Equal("h", list[0].Host, "host");
                    Check.Equal("b", list[0].By, "by");
                }),

                A("ParseForwardedLastDuplicateWins", "A repeated parameter in one element keeps the last value", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded("for=1.1.1.1;for=2.2.2.2");
                    Check.Equal("2.2.2.2", list[0].For, "last");
                }),

                A("ParseForwardedEmptyQuoted", "An empty quoted value parses as empty", () =>
                {
                    List<ForwardedElement> list = ClientAddressResolver.ParseForwarded("for=\"\"");
                    Check.Equal(1, list.Count, "element");
                    Check.Equal("", list[0].For, "empty");
                }),

                A("ForwardingSettingsDefaults", "ForwardingSettings defaults: no trusted proxies, both forms trusted, all X-Forwarded-* sent", () =>
                {
                    ForwardingSettings s = new ForwardingSettings();
                    Check.Equal(0, s.TrustedProxies.Count, "no proxies");
                    Check.True(s.TrustXForwardedHeaders, "TrustXForwardedHeaders");
                    Check.True(s.TrustForwardedHeader, "TrustForwardedHeader");
                    Check.True(s.SendXForwardedFor && s.SendXForwardedProto && s.SendXForwardedHost && s.SendXForwardedPort, "send all");
                    s.TrustedProxies = null!;
                    Check.True(s.TrustedProxies != null && s.TrustedProxies.Count == 0, "null list replaced");
                })
            });

            return new TestSuiteDescriptor(ClientSuiteId, "v6 Client Address Resolver (unit)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor K(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(KeySuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor I(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(IpSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor A(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(ClientSuiteId, caseId, displayName, body);
        }

        private static IpAddressMatcher Trusted()
        {
            return new IpAddressMatcher(new List<string> { "10.0.0.0/8" });
        }

        private static ResolvedClient Resolve(string peer, NameValueCollection headers)
        {
            return ClientAddressResolver.Resolve(peer, "http", headers, new ForwardingSettings(), Trusted());
        }

        #endregion
    }
}
