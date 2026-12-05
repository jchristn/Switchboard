namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Integration suites for v6 session affinity (key-source sticky routing with rendezvous hashing and
    /// signed affinity cookies) and explicit pinning rules. Every case boots a real
    /// <see cref="SwitchboardDaemon"/> in front of live <see cref="OriginHost"/> backends and asserts which
    /// origin served each request via the <c>x-sb-origin-id</c> response header.
    /// </summary>
    public static class V6AffinityIntegrationSuites
    {
        #region Public-Members

        /// <summary>
        /// All affinity and pinning integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    StickySuite(),
                    CookieSuite(),
                    PinningSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string _Sticky = "V6Int_AffinitySticky";
        private const string _Cookie = "V6Int_AffinityCookie";
        private const string _Pinning = "V6Int_Pinning";
        private const string _EndpointId = "test-endpoint";
        private const string _Secret = "v6-affinity-shared-secret";
        private const string _A = "v6af-a";
        private const string _B = "v6af-b";
        private const string _C = "v6af-c";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30)
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Suites

        private static TestSuiteDescriptor StickySuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Sticky,
                displayName: "V6 Integration: key-source affinity (rendezvous)",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Sticky, "HeaderKeyStable", "Header key source keeps each key on one origin across many requests (3 origins, RoundRobin base)",
                        s => Sticky(s, RequestKeySourceEnum.Header, "X-User"),
                        async (h, ct) =>
                        {
                            for (int k = 0; k < 8; k++)
                            {
                                string key = "user-" + k;
                                HashSet<string> seen = await OriginsSeenAsync(h, 8, "/api/users", "X-User", key).ConfigureAwait(false);
                                Check.Equal(1, seen.Count, "key " + key + " served by exactly one origin (" + String.Join(",", seen) + ")");
                            }
                        }),

                    IntCase(_Sticky, "HeaderKeysSpread", "Different header keys spread across all three origins",
                        s => Sticky(s, RequestKeySourceEnum.Header, "X-User"),
                        async (h, ct) =>
                        {
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(30), k => SendAsync(h, "GET", "/api/users", "X-User", k)).ConfigureAwait(false);
                            Check.Equal(3, map.Values.Distinct().Count(), "30 keys use all three origins");
                        }),

                    IntCase(_Sticky, "MatchesRendezvousPrediction", "Observed key-to-origin mapping equals RendezvousHasher.Pick over the bound origins",
                        s => Sticky(s, RequestKeySourceEnum.Header, "X-User"),
                        async (h, ct) =>
                        {
                            List<string> ids = h.Settings.Origins.Select(o => o.Identifier).ToList();
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(20), k => SendAsync(h, "GET", "/api/users", "X-User", k)).ConfigureAwait(false);
                            foreach (KeyValuePair<string, string> kvp in map)
                                Check.Equal(ids[RendezvousHasher.Pick(kvp.Key, ids)], kvp.Value, "prediction for " + kvp.Key);
                        }),

                    IntCase(_Sticky, "CookieKeySource", "Cookie key source keeps each cookie value on one origin and spreads values",
                        s => Sticky(s, RequestKeySourceEnum.Cookie, "sid"),
                        async (h, ct) =>
                        {
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(24), k => SendAsync(h, "GET", "/api/users", "Cookie", "a=1; sid=" + k)).ConfigureAwait(false);
                            Check.True(map.Values.Distinct().Count() >= 2, "cookie keys spread");
                            foreach (string key in map.Keys.Take(4))
                            {
                                HashSet<string> seen = await OriginsSeenAsync(h, 6, "/api/users", "Cookie", "sid=" + key).ConfigureAwait(false);
                                Check.True(seen.Count == 1 && seen.Contains(map[key]), "cookie key " + key + " stable");
                            }
                        }),

                    IntCase(_Sticky, "QueryKeySource", "Query key source keeps each parameter value on one origin and spreads values",
                        s => Sticky(s, RequestKeySourceEnum.Query, "user"),
                        async (h, ct) =>
                        {
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(24), k => SendAsync(h, "GET", "/api/users?user=" + k)).ConfigureAwait(false);
                            Check.True(map.Values.Distinct().Count() >= 2, "query keys spread");
                            foreach (string key in map.Keys.Take(4))
                            {
                                HashSet<string> seen = await OriginsSeenAsync(h, 6, "/api/users?x=1&user=" + key).ConfigureAwait(false);
                                Check.True(seen.Count == 1 && seen.Contains(map[key]), "query key " + key + " stable");
                            }
                        }),

                    IntCase(_Sticky, "RouteParameterKeySource", "RouteParameter key source keeps each route value on one origin",
                        s => Sticky(s, RequestKeySourceEnum.RouteParameter, "userId"),
                        async (h, ct) =>
                        {
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(24), k => SendAsync(h, "GET", "/api/v2/users/" + k)).ConfigureAwait(false);
                            Check.True(map.Values.Distinct().Count() >= 2, "route keys spread");
                            foreach (string key in map.Keys.Take(4))
                            {
                                HashSet<string> seen = await OriginsSeenAsync(h, 6, "/api/v2/users/" + key).ConfigureAwait(false);
                                Check.True(seen.Count == 1 && seen.Contains(map[key]), "route key " + key + " stable");
                            }
                        }),

                    IntCase(_Sticky, "MissingKeyFallsBackToClientIp", "Requests without the key header fall back to the client IP and stay on one origin",
                        s => Sticky(s, RequestKeySourceEnum.Header, "X-User"),
                        async (h, ct) =>
                        {
                            HashSet<string> seen = await OriginsSeenAsync(h, 12, "/api/users").ConfigureAwait(false);
                            Check.Equal(1, seen.Count, "keyless requests pinned by client IP");
                            List<string> ids = h.Settings.Origins.Select(o => o.Identifier).ToList();
                            Check.Equal(ids[RendezvousHasher.Pick("127.0.0.1", ids)], seen.First(), "client-IP key prediction");
                        }),

                    IntCase(_Sticky, "HeaderNameCaseInsensitive", "The affinity header name is matched case-insensitively",
                        s => Sticky(s, RequestKeySourceEnum.Header, "x-user"),
                        async (h, ct) =>
                        {
                            Reply a = await SendAsync(h, "GET", "/api/users", "X-USER", "k-17").ConfigureAwait(false);
                            Reply b = await SendAsync(h, "GET", "/api/users", "X-User", "k-17").ConfigureAwait(false);
                            List<string> ids = h.Settings.Origins.Select(o => o.Identifier).ToList();
                            Check.Equal(ids[RendezvousHasher.Pick("k-17", ids)], a.Origin, "upper-case header uses the key");
                            Check.Equal(a.Origin, b.Origin, "same origin");
                        }),

                    IntCase(_Sticky, "KeySourceIgnoredWithoutStickySessions", "Affinity.KeySource has no effect unless StickySessionEnabled is true",
                        s =>
                        {
                            Sticky(s, RequestKeySourceEnum.Header, "X-User");
                            s.Endpoints[0].StickySessionEnabled = false;
                        },
                        async (h, ct) =>
                        {
                            HashSet<string> seen = await OriginsSeenAsync(h, 9, "/api/users", "X-User", "same-key").ConfigureAwait(false);
                            Check.Equal(3, seen.Count, "round robin spreads the same key over all origins");
                        }),

                    IntCase(_Sticky, "LegacyStickyHeader", "Legacy StickySessionHeader still pins when no KeySource is configured",
                        s =>
                        {
                            s.Endpoints[0].StickySessionEnabled = true;
                            s.Endpoints[0].StickySessionHeader = "X-Legacy";
                        },
                        async (h, ct) =>
                        {
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(15), k => SendAsync(h, "GET", "/api/users", "X-Legacy", k)).ConfigureAwait(false);
                            List<string> ids = h.Settings.Origins.Select(o => o.Identifier).ToList();
                            foreach (KeyValuePair<string, string> kvp in map)
                                Check.Equal(ids[RendezvousHasher.Pick(kvp.Key, ids)], kvp.Value, "legacy header mapping for " + kvp.Key);
                        }),

                    IntCase(_Sticky, "KeySourceOverridesLegacyHeader", "When KeySource is set, the legacy StickySessionHeader is ignored",
                        s =>
                        {
                            Sticky(s, RequestKeySourceEnum.Query, "user");
                            s.Endpoints[0].StickySessionHeader = "X-Legacy";
                        },
                        async (h, ct) =>
                        {
                            List<string> ids = h.Settings.Origins.Select(o => o.Identifier).ToList();
                            foreach (string key in Keys(10))
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users?user=" + key, "X-Legacy", "constant").ConfigureAwait(false);
                                Check.Equal(ids[RendezvousHasher.Pick(key, ids)], r.Origin, "query key wins for " + key);
                            }
                        }),

                    IntCase(_Sticky, "UnhealthyOriginRemapsOnlyItsKeys", "Marking one origin unhealthy remaps only its keys; the others stay put; recovery restores the mapping",
                        s => Sticky(s, RequestKeySourceEnum.Header, "X-User"),
                        async (h, ct) =>
                        {
                            List<string> keys = Keys(40);
                            Dictionary<string, string> before = await MapKeysAsync(h, keys, k => SendAsync(h, "GET", "/api/users", "X-User", k)).ConfigureAwait(false);
                            Check.True(before.Values.Count(v => v == _C) > 0, "some keys start on " + _C);

                            h.Origins[2].HealthStatusCode = 500;
                            await WaitUntilAsync(() => !h.Settings.Origins[2].Healthy, 15000, "origin c unhealthy", ct).ConfigureAwait(false);

                            Dictionary<string, string> during = await MapKeysAsync(h, keys, k => SendAsync(h, "GET", "/api/users", "X-User", k)).ConfigureAwait(false);
                            List<string> remaining = new List<string> { _A, _B };
                            foreach (string key in keys)
                            {
                                if (before[key] == _C)
                                {
                                    Check.True(during[key] != _C, "key " + key + " moved off the unhealthy origin");
                                    Check.Equal(remaining[RendezvousHasher.Pick(key, remaining)], during[key], "moved key follows rendezvous over survivors");
                                }
                                else
                                {
                                    Check.Equal(before[key], during[key], "key " + key + " not on the removed origin is unchanged");
                                }
                            }

                            h.Origins[2].HealthStatusCode = 200;
                            await WaitUntilAsync(() => h.Settings.Origins[2].Healthy, 15000, "origin c healthy again", ct).ConfigureAwait(false);
                            Dictionary<string, string> after = await MapKeysAsync(h, keys, k => SendAsync(h, "GET", "/api/users", "X-User", k)).ConfigureAwait(false);
                            foreach (string key in keys) Check.Equal(before[key], after[key], "key " + key + " back to its original origin");
                        }),

                    IntCase(_Sticky, "WeightZeroBindingNeverChosen", "A weight-0 binding never receives sticky traffic",
                        s =>
                        {
                            Sticky(s, RequestKeySourceEnum.Header, "X-User");
                            s.Endpoints[0].OriginBindings = new List<OriginBinding>
                            {
                                new OriginBinding(_A) { Weight = 100 },
                                new OriginBinding(_B) { Weight = 100 },
                                new OriginBinding(_C) { Weight = 0 }
                            };
                        },
                        async (h, ct) =>
                        {
                            Dictionary<string, string> map = await MapKeysAsync(h, Keys(30), k => SendAsync(h, "GET", "/api/users", "X-User", k)).ConfigureAwait(false);
                            Check.False(map.Values.Contains(_C), "weight-0 origin unused");
                            Check.Equal(2, map.Values.Distinct().Count(), "keys spread over the two weighted origins");
                        }),

                    IntCase(_Sticky, "StickyFailoverOnRetry", "When a key's origin returns 503 and retries are enabled, the request fails over and succeeds",
                        s =>
                        {
                            Sticky(s, RequestKeySourceEnum.Header, "X-User");
                            s.Endpoints[0].MaxRetries = 1;
                            foreach (OriginServer o in s.Origins) o.MaxFailures = 0;
                        },
                        async (h, ct) =>
                        {
                            Reply first = await SendAsync(h, "GET", "/api/users", "X-User", "fo-key").ConfigureAwait(false);
                            int index = h.Settings.Origins.FindIndex(o => o.Identifier == first.Origin);
                            h.Origins[index].ForcedStatusCode = 503;
                            Reply second = await SendAsync(h, "GET", "/api/users", "X-User", "fo-key").ConfigureAwait(false);
                            Check.Equal(200, second.Status, "failover succeeded");
                            Check.True(second.Origin != first.Origin, "served by another origin");
                        })
                });
        }

        private static TestSuiteDescriptor CookieSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Cookie,
                displayName: "V6 Integration: affinity cookies",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Cookie, "DefaultSetCookieAttributes", "The first response sets sb-affinity with Path=/, HttpOnly, SameSite=Lax and no Max-Age or Secure",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            string? sc = r.Header("Set-Cookie");
                            Check.True(sc != null, "Set-Cookie present");
                            Check.True(sc!.StartsWith("sb-affinity=", StringComparison.Ordinal), "default cookie name (" + sc + ")");
                            List<string> attrs = Attributes(sc);
                            Check.True(attrs.Contains("Path=/"), "Path=/");
                            Check.True(attrs.Contains("HttpOnly"), "HttpOnly");
                            Check.True(attrs.Contains("SameSite=Lax"), "SameSite=Lax");
                            Check.False(attrs.Any(a => a.StartsWith("Max-Age", StringComparison.OrdinalIgnoreCase)), "no Max-Age with TtlSeconds=0");
                            Check.False(attrs.Contains("Secure"), "no Secure over http");
                        }),

                    IntCase(_Cookie, "CustomCookieAttributes", "Custom Name, Path, TtlSeconds, HttpOnly=false, SameSite=strict, Secure=true are emitted",
                        s =>
                        {
                            CookieOn(s);
                            AffinityCookieSettings c = s.Endpoints[0].Affinity.Cookie;
                            c.Name = "lb";
                            c.Path = "/api";
                            c.TtlSeconds = 120;
                            c.HttpOnly = false;
                            c.SameSite = "strict";
                            c.Secure = true;
                        },
                        async (h, ct) =>
                        {
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            string sc = r.Header("Set-Cookie") ?? "";
                            Check.True(sc.StartsWith("lb=", StringComparison.Ordinal), "custom name (" + sc + ")");
                            List<string> attrs = Attributes(sc);
                            Check.True(attrs.Contains("Path=/api"), "Path=/api");
                            Check.True(attrs.Contains("Max-Age=120"), "Max-Age=120");
                            Check.False(attrs.Contains("HttpOnly"), "no HttpOnly");
                            Check.True(attrs.Contains("SameSite=Strict"), "SameSite normalized to Strict");
                            Check.True(attrs.Contains("Secure"), "Secure");
                        }),

                    IntCase(_Cookie, "SameSiteNoneImpliesSecure", "SameSite=None forces the Secure attribute",
                        s =>
                        {
                            CookieOn(s);
                            s.Endpoints[0].Affinity.Cookie.SameSite = "none";
                        },
                        async (h, ct) =>
                        {
                            Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            List<string> attrs = Attributes(r.Header("Set-Cookie") ?? "");
                            Check.True(attrs.Contains("SameSite=None"), "SameSite=None");
                            Check.True(attrs.Contains("Secure"), "Secure implied");
                        }),

                    IntCase(_Cookie, "CookieValueNamesServingOrigin", "The signed cookie value decodes to this endpoint and the origin that served the request",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                                string value = CookieValue(r, "sb-affinity");
                                Check.True(codec.TryDecode(value, _EndpointId, out string? decoded), "decodes with the shared secret");
                                Check.Equal(r.Origin, decoded, "cookie names the serving origin");
                                Check.False(codec.TryDecode(value, "other-endpoint", out _), "bound to the endpoint");
                            }
                        }),

                    IntCase(_Cookie, "ReplayKeepsOriginInRoundRobin", "Replaying the issued cookie keeps every request on the same origin despite RoundRobin",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            Reply first = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            string cookie = "sb-affinity=" + CookieValue(first, "sb-affinity");
                            for (int i = 0; i < 12; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                Check.Equal(first.Origin, r.Origin, "replay " + i + " stays on the cookie origin");
                            }
                        }),

                    IntCase(_Cookie, "NoSetCookieWhenCookieMatches", "No Set-Cookie is sent when the presented cookie already names the serving origin",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            Reply first = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            string cookie = "other=1; sb-affinity=" + CookieValue(first, "sb-affinity");
                            for (int i = 0; i < 5; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                Check.True(r.Header("Set-Cookie") == null, "no Set-Cookie on replay " + i);
                            }
                        }),

                    IntCase(_Cookie, "EveryOriginReachableByCookie", "A cookie minted for each origin routes to that origin",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            foreach (string id in new[] { _A, _B, _C })
                            {
                                string cookie = "sb-affinity=" + codec.Encode(_EndpointId, id);
                                for (int i = 0; i < 4; i++)
                                {
                                    Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                    Check.Equal(id, r.Origin, "cookie for " + id);
                                }
                            }
                        }),

                    IntCase(_Cookie, "TamperedCookieReissued", "A tampered signature is ignored and a fresh cookie is issued",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            string good = codec.Encode(_EndpointId, _B);
                            char last = good[good.Length - 1];
                            string tampered = good.Substring(0, good.Length - 1) + (last == 'A' ? 'B' : 'A');
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + tampered).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                                Check.True(r.Header("Set-Cookie") != null, "re-issued " + i);
                                Check.True(codec.TryDecode(CookieValue(r, "sb-affinity"), _EndpointId, out string? decoded) && decoded == r.Origin, "re-issued cookie names the serving origin");
                            }
                            Check.True(seen.Count > 1, "tampered cookie does not pin (round robin resumes)");
                        }),

                    IntCase(_Cookie, "TamperedPayloadReissued", "Changing the payload (origin id) without re-signing is rejected",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            string good = codec.Encode(_EndpointId, _A);
                            string forgedPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes(_EndpointId + "\n" + _C)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                            string forged = forgedPayload + good.Substring(good.IndexOf('.'));
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + forged).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                                Check.True(r.Header("Set-Cookie") != null, "re-issued " + i);
                            }
                            Check.True(seen.Count > 1, "forged cookie does not pin");
                        }),

                    IntCase(_Cookie, "GarbageCookieReissued", "Garbage cookie values are ignored and re-issued",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            foreach (string garbage in new[] { "abc", ".", "x.", ".y", "!!!.???", "a.b.c" })
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + garbage).ConfigureAwait(false);
                                Check.Equal(200, r.Status, "garbage '" + garbage + "' served");
                                Check.True(r.Header("Set-Cookie") != null, "garbage '" + garbage + "' re-issued");
                            }
                        }),

                    IntCase(_Cookie, "ForeignEndpointCookieIgnored", "A validly signed cookie for another endpoint is ignored and re-issued",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            string foreign = codec.Encode("some-other-endpoint", _B);
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + foreign).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                                Check.True(codec.TryDecode(CookieValue(r, "sb-affinity"), _EndpointId, out string? decoded) && decoded == r.Origin, "re-issued for this endpoint");
                            }
                            Check.True(seen.Count > 1, "foreign cookie does not pin");
                        }),

                    IntCase(_Cookie, "OtherSecretCookieIgnored", "A cookie signed with a different secret is ignored and re-issued",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            string other = new AffinityCookieCodec("a-different-secret").Encode(_EndpointId, _B);
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + other).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                                Check.True(r.Header("Set-Cookie") != null, "re-issued " + i);
                            }
                            Check.True(seen.Count > 1, "wrong-secret cookie does not pin");
                        }),

                    IntCase(_Cookie, "UnknownOriginCookieReissued", "A signed cookie naming an origin not bound to the endpoint is ignored and re-issued",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            string ghost = codec.Encode(_EndpointId, "ghost-origin");
                            Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + ghost).ConfigureAwait(false);
                            Check.Equal(200, r.Status, "served");
                            Check.True(codec.TryDecode(CookieValue(r, "sb-affinity"), _EndpointId, out string? decoded) && decoded == r.Origin, "re-issued for the real origin");
                        }),

                    IntCase(_Cookie, "UnhealthyOriginCookieReissued", "A cookie for an unhealthy origin is re-issued pointing at a healthy origin",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            string cookie = "sb-affinity=" + codec.Encode(_EndpointId, _B);
                            Check.Equal(_B, (await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false)).Origin, "pinned to b while healthy");

                            h.Origins[1].HealthStatusCode = 500;
                            await WaitUntilAsync(() => !h.Settings.Origins[1].Healthy, 15000, "origin b unhealthy", ct).ConfigureAwait(false);

                            for (int i = 0; i < 4; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                Check.Equal(200, r.Status, "served " + i);
                                Check.True(r.Origin != _B, "not routed to the unhealthy origin");
                                Check.True(codec.TryDecode(CookieValue(r, "sb-affinity"), _EndpointId, out string? decoded) && decoded == r.Origin, "re-issued cookie names the healthy serving origin");
                            }
                        }),

                    IntCase(_Cookie, "CookieDisabledIgnoresValidCookie", "With cookie affinity disabled, a valid cookie is ignored and no Set-Cookie is sent",
                        s => { s.AffinityCookieSecret = _Secret; },
                        async (h, ct) =>
                        {
                            string cookie = "sb-affinity=" + new AffinityCookieCodec(_Secret).Encode(_EndpointId, _A);
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                                Check.True(r.Header("Set-Cookie") == null, "no Set-Cookie when disabled");
                            }
                            Check.Equal(3, seen.Count, "round robin unaffected by the cookie");
                        }),

                    IntCase(_Cookie, "DifferentCookieNameIgnored", "A valid value under a different cookie name is ignored",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            string value = new AffinityCookieCodec(_Secret).Encode(_EndpointId, _A);
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "SB-AFFINITY=" + value).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                            }
                            Check.True(seen.Count > 1, "cookie names are case-sensitive; mismatched name does not pin");
                        }),

                    IntCase(_Cookie, "CookieBeatsStickyKey", "A valid affinity cookie wins over key-source sticky routing",
                        s =>
                        {
                            CookieOn(s);
                            Sticky(s, RequestKeySourceEnum.Header, "X-User");
                        },
                        async (h, ct) =>
                        {
                            List<string> ids = h.Settings.Origins.Select(o => o.Identifier).ToList();
                            string stickyOrigin = ids[RendezvousHasher.Pick("cookie-vs-sticky", ids)];
                            string target = ids.First(i => i != stickyOrigin);
                            string cookie = "sb-affinity=" + new AffinityCookieCodec(_Secret).Encode(_EndpointId, target);
                            Check.Equal(stickyOrigin, (await SendAsync(h, "GET", "/api/users", "X-User", "cookie-vs-sticky").ConfigureAwait(false)).Origin, "sticky without cookie");
                            for (int i = 0; i < 4; i++)
                                Check.Equal(target, (await SendAsync(h, "GET", "/api/users", "X-User", "cookie-vs-sticky", "Cookie", cookie).ConfigureAwait(false)).Origin, "cookie wins " + i);
                        }),

                    IntCase(_Cookie, "RetryReissuesCookieForNewOrigin", "When the cookie origin fails with 503 and the request is retried, Set-Cookie names the new origin",
                        s =>
                        {
                            CookieOn(s);
                            s.Endpoints[0].MaxRetries = 1;
                            foreach (OriginServer o in s.Origins) o.MaxFailures = 0;
                        },
                        async (h, ct) =>
                        {
                            AffinityCookieCodec codec = new AffinityCookieCodec(_Secret);
                            h.Origins[0].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", "sb-affinity=" + codec.Encode(_EndpointId, _A)).ConfigureAwait(false);
                            Check.Equal(200, r.Status, "retried to a healthy origin");
                            Check.True(r.Origin != _A, "not the failing cookie origin");
                            Check.True(codec.TryDecode(CookieValue(r, "sb-affinity"), _EndpointId, out string? decoded) && decoded == r.Origin, "cookie re-issued for the new origin");
                            Check.Equal(1, h.Origins[0].RequestCount, "cookie origin tried once");
                        }),

                    IntCase(_Cookie, "SecretRotationInvalidatesCookies", "Changing AffinityCookieSecret live invalidates previously issued cookies",
                        s => CookieOn(s),
                        async (h, ct) =>
                        {
                            Reply first = await SendAsync(h, "GET", "/api/users").ConfigureAwait(false);
                            string cookie = "sb-affinity=" + CookieValue(first, "sb-affinity");
                            Check.True((await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false)).Header("Set-Cookie") == null, "valid before rotation");
                            h.Settings.AffinityCookieSecret = "rotated-secret";
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 6; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                seen.Add(r.Origin ?? "");
                                Check.True(new AffinityCookieCodec("rotated-secret").TryDecode(CookieValue(r, "sb-affinity"), _EndpointId, out _), "re-issued with the new secret");
                            }
                            Check.True(seen.Count > 1, "old cookie no longer pins");
                        }),

                    new TestCaseDescriptor(_Cookie, "SharedSecretAcrossInstances", "A second daemon with the same AffinityCookieSecret honors a cookie issued by the first; a different secret does not",
                        executeAsync: async ct =>
                        {
                            ProxyHarness first = NewHarness(s => CookieOn(s));
                            ProxyHarness second = NewHarness(s => CookieOn(s));
                            ProxyHarness third = NewHarness(s => { CookieOn(s); s.AffinityCookieSecret = "another-secret"; });
                            try
                            {
                                await first.StartAsync(ct).ConfigureAwait(false);
                                await second.StartAsync(ct).ConfigureAwait(false);
                                await third.StartAsync(ct).ConfigureAwait(false);

                                // Advance the second instance's round robin so its next pick differs from the cookie.
                                Reply issued = await SendAsync(first, "GET", "/api/users").ConfigureAwait(false);
                                string cookie = "sb-affinity=" + CookieValue(issued, "sb-affinity");
                                for (int i = 0; i < 6; i++)
                                {
                                    Reply r = await SendAsync(second, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                    Check.Equal(issued.Origin, r.Origin, "second instance honors the cookie " + i);
                                    Check.True(r.Header("Set-Cookie") == null, "no re-issue on second instance " + i);
                                }

                                HashSet<string> seen = new HashSet<string>();
                                for (int i = 0; i < 6; i++)
                                {
                                    Reply r = await SendAsync(third, "GET", "/api/users", "Cookie", cookie).ConfigureAwait(false);
                                    seen.Add(r.Origin ?? "");
                                    Check.True(r.Header("Set-Cookie") != null, "different-secret instance re-issues " + i);
                                }
                                Check.True(seen.Count > 1, "different secret does not pin");
                            }
                            finally
                            {
                                first.Dispose();
                                second.Dispose();
                                third.Dispose();
                            }
                        }),

                    IntCase(_Cookie, "ErrorResponsesCarryNoCookie", "Switchboard-generated errors (pinning reject 503) carry no affinity cookie",
                        s =>
                        {
                            CookieOn(s);
                            s.Endpoints[0].PinningRules = new List<PinningRule>
                            {
                                new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "X-Tenant", Values = new List<string> { "gold" }, Origin = "ghost-origin", Fallback = PinningFallbackEnum.Reject }
                            };
                        },
                        async (h, ct) =>
                        {
                            Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "rejected");
                            Check.True(r.Header("Set-Cookie") == null, "no Set-Cookie on an error");
                        })
                });
        }

        private static TestSuiteDescriptor PinningSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: _Pinning,
                displayName: "V6 Integration: pinning rules",
                cases: new List<TestCaseDescriptor>
                {
                    IntCase(_Pinning, "HeaderValuePins", "A header value listed in a rule pins every request to that origin",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold")),
                        async (h, ct) =>
                        {
                            HashSet<string> seen = await OriginsSeenAsync(h, 12, "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                            Check.Equal(_C, String.Join(",", seen), "all pinned to c");
                        }),

                    IntCase(_Pinning, "ValuesList", "Every value in the Values list pins; unlisted values are load-balanced",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _B, "gold", "platinum")),
                        async (h, ct) =>
                        {
                            Check.Equal(_B, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)), "gold");
                            Check.Equal(_B, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Tenant", "platinum").ConfigureAwait(false)), "platinum");
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "X-Tenant", "silver").ConfigureAwait(false)).Count, "silver load-balanced");
                        }),

                    IntCase(_Pinning, "MissingKeyLoadBalanced", "Requests without the key are load-balanced across all origins",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold")),
                        async (h, ct) =>
                        {
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users").ConfigureAwait(false)).Count, "all three origins used");
                        }),

                    IntCase(_Pinning, "ValueCaseSensitive", "Pinning values are compared case-sensitively",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold")),
                        async (h, ct) =>
                        {
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "X-Tenant", "GOLD").ConfigureAwait(false)).Count, "GOLD not pinned");
                        }),

                    IntCase(_Pinning, "HeaderNameCaseInsensitive", "The pinning header name is matched case-insensitively",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "x-tenant", _A, "gold")),
                        async (h, ct) =>
                        {
                            Check.Equal(_A, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-TENANT", "gold").ConfigureAwait(false)), "pinned");
                        }),

                    IntCase(_Pinning, "QueryKeySource", "A query-parameter rule pins matching requests",
                        s => Pin(s, Rule(RequestKeySourceEnum.Query, "region", _A, "eu")),
                        async (h, ct) =>
                        {
                            Check.Equal(_A, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users?region=eu").ConfigureAwait(false)), "eu pinned");
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users?region=us").ConfigureAwait(false)).Count, "us load-balanced");
                        }),

                    IntCase(_Pinning, "CookieKeySource", "A cookie rule pins matching requests",
                        s => Pin(s, Rule(RequestKeySourceEnum.Cookie, "beta", _B, "yes")),
                        async (h, ct) =>
                        {
                            Check.Equal(_B, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "Cookie", "x=1; beta=yes").ConfigureAwait(false)), "beta pinned");
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "Cookie", "beta=no").ConfigureAwait(false)).Count, "beta=no load-balanced");
                        }),

                    IntCase(_Pinning, "RouteParameterKeySource", "A route-parameter rule pins matching requests",
                        s => Pin(s, Rule(RequestKeySourceEnum.RouteParameter, "userId", _C, "42")),
                        async (h, ct) =>
                        {
                            Check.Equal(_C, String.Join(",", await OriginsSeenAsync(h, 6, "/api/v2/users/42").ConfigureAwait(false)), "user 42 pinned");
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/v2/users/43").ConfigureAwait(false)).Count, "user 43 load-balanced");
                        }),

                    IntCase(_Pinning, "AuthIdentityKeySource", "An AuthIdentity rule pins requests from a specific API-key identity",
                        s =>
                        {
                            ApiKeyAuthSettings k = s.Endpoints[0].Authentication.ApiKey;
                            k.Enabled = true;
                            k.UseCredentialStore = false;
                            k.Keys = new List<StaticApiKey> { new StaticApiKey("vip", "key-vip"), new StaticApiKey("std", "key-std") };
                            Pin(s, Rule(RequestKeySourceEnum.AuthIdentity, null, _A, "vip"));
                        },
                        async (h, ct) =>
                        {
                            Check.Equal(_A, String.Join(",", await OriginsSeenAsync(h, 6, "/api/secure", "x-api-key", "key-vip").ConfigureAwait(false)), "vip pinned");
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/secure", "x-api-key", "key-std").ConfigureAwait(false)).Count, "std load-balanced");
                        }),

                    IntCase(_Pinning, "UnhealthyPinnedPoolFallback", "Pinned origin unhealthy with Fallback=Pool: requests go to the remaining origins",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold")),
                        async (h, ct) =>
                        {
                            h.Origins[2].HealthStatusCode = 500;
                            await WaitUntilAsync(() => !h.Settings.Origins[2].Healthy, 15000, "origin c unhealthy", ct).ConfigureAwait(false);
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 8; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                                Check.Equal(200, r.Status, "served " + i);
                                seen.Add(r.Origin ?? "");
                            }
                            Check.False(seen.Contains(_C), "never the unhealthy pinned origin");
                            Check.Equal(2, seen.Count, "pool fallback load-balances the survivors");
                        }),

                    IntCase(_Pinning, "UnhealthyPinnedReject", "Pinned origin unhealthy with Fallback=Reject: 503 ServiceUnavailable and no origin is contacted",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold", PinningFallbackEnum.Reject)),
                        async (h, ct) =>
                        {
                            h.Origins[2].HealthStatusCode = 500;
                            await WaitUntilAsync(() => !h.Settings.Origins[2].Healthy, 15000, "origin c unhealthy", ct).ConfigureAwait(false);
                            foreach (OriginHost o in h.Origins) o.ResetCounters();
                            Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "rejected");
                            Check.Contains(r.Body, "ServiceUnavailable", "error name");
                            Check.True(r.Origin == null, "no origin id");
                            Check.Equal(0, h.Origins.Sum(o => o.RequestCount), "no origin contacted");
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Tenant", "silver").ConfigureAwait(false)).Status, "non-matching requests unaffected");
                        }),

                    IntCase(_Pinning, "RejectRecoversWhenHealthy", "Fallback=Reject resumes pinning once the origin is healthy again",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold", PinningFallbackEnum.Reject)),
                        async (h, ct) =>
                        {
                            h.Origins[2].HealthStatusCode = 500;
                            await WaitUntilAsync(() => !h.Settings.Origins[2].Healthy, 15000, "origin c unhealthy", ct).ConfigureAwait(false);
                            Check.Equal(503, (await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Status, "rejected while unhealthy");
                            h.Origins[2].HealthStatusCode = 200;
                            await WaitUntilAsync(() => h.Settings.Origins[2].Healthy, 15000, "origin c healthy", ct).ConfigureAwait(false);
                            Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "served after recovery");
                            Check.Equal(_C, r.Origin, "pinned again");
                        }),

                    IntCase(_Pinning, "RejectUsesErrorTemplate", "A pinning Reject 503 is rendered through the 503 error template",
                        s =>
                        {
                            Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", "ghost-origin", "gold", PinningFallbackEnum.Reject));
                            s.ErrorResponses = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(503, "text/plain", "pinned-unavailable {error} {header:X-Tenant}") };
                        },
                        async (h, ct) =>
                        {
                            Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                            Check.Equal(503, r.Status, "rejected");
                            Check.Equal("pinned-unavailable ServiceUnavailable gold", r.Body, "templated body");
                        }),

                    IntCase(_Pinning, "UnboundOriginPoolFallback", "A rule naming an origin not bound to the endpoint falls back to the pool",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", "ghost-origin", "gold")),
                        async (h, ct) =>
                        {
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Count, "load-balanced");
                        }),

                    IntCase(_Pinning, "UnboundOriginReject", "A rule naming an origin not bound to the endpoint with Reject answers 503",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", "ghost-origin", "gold", PinningFallbackEnum.Reject)),
                        async (h, ct) =>
                        {
                            Check.Equal(503, (await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Status, "rejected");
                        }),

                    IntCase(_Pinning, "DisabledRuleIgnored", "A disabled rule is ignored",
                        s =>
                        {
                            PinningRule r = Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold");
                            r.Enabled = false;
                            Pin(s, r);
                        },
                        async (h, ct) =>
                        {
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Count, "load-balanced");
                        }),

                    IntCase(_Pinning, "DisabledRejectRuleIgnored", "A disabled Reject rule never rejects",
                        s =>
                        {
                            PinningRule r = Rule(RequestKeySourceEnum.Header, "X-Tenant", "ghost-origin", "gold", PinningFallbackEnum.Reject);
                            r.Enabled = false;
                            Pin(s, r);
                        },
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Status, "served");
                        }),

                    IntCase(_Pinning, "EmptyValuesIgnored", "A rule with an empty Values list never matches",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", "ghost-origin", null, PinningFallbackEnum.Reject)),
                        async (h, ct) =>
                        {
                            Check.Equal(200, (await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Status, "served");
                        }),

                    IntCase(_Pinning, "FirstMatchingRuleWins", "With multiple matching rules the first one decides",
                        s => Pin(s,
                            Rule(RequestKeySourceEnum.Header, "X-Tenant", _A, "gold"),
                            Rule(RequestKeySourceEnum.Header, "X-Plan", _B, "pro"),
                            Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold")),
                        async (h, ct) =>
                        {
                            Check.Equal(_A, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Tenant", "gold", "X-Plan", "pro").ConfigureAwait(false)), "first rule wins when both match");
                            Check.Equal(_B, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Plan", "pro").ConfigureAwait(false)), "second rule when only it matches");
                        }),

                    IntCase(_Pinning, "RuleOrderMatters", "Reordering rules changes which origin wins",
                        s => Pin(s,
                            Rule(RequestKeySourceEnum.Header, "X-Plan", _B, "pro"),
                            Rule(RequestKeySourceEnum.Header, "X-Tenant", _A, "gold")),
                        async (h, ct) =>
                        {
                            Check.Equal(_B, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Tenant", "gold", "X-Plan", "pro").ConfigureAwait(false)), "first listed rule wins");
                        }),

                    IntCase(_Pinning, "SkipsDisabledToNextMatch", "A disabled first rule is skipped and the next matching rule decides",
                        s =>
                        {
                            PinningRule first = Rule(RequestKeySourceEnum.Header, "X-Tenant", _A, "gold");
                            first.Enabled = false;
                            Pin(s, first, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold"));
                        },
                        async (h, ct) =>
                        {
                            Check.Equal(_C, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)), "second rule decides");
                        }),

                    IntCase(_Pinning, "PinningBeatsCookieAndSticky", "Pinning wins over both an affinity cookie and key-source sticky routing",
                        s =>
                        {
                            CookieOn(s);
                            Sticky(s, RequestKeySourceEnum.Header, "X-User");
                            Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold"));
                        },
                        async (h, ct) =>
                        {
                            string cookie = "sb-affinity=" + new AffinityCookieCodec(_Secret).Encode(_EndpointId, _A);
                            for (int i = 0; i < 5; i++)
                            {
                                Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold", "X-User", "u" + i, "Cookie", cookie).ConfigureAwait(false);
                                Check.Equal(_C, r.Origin, "pinned " + i);
                            }
                        }),

                    IntCase(_Pinning, "PinningBeatsPriorityTier", "Pinning can target an origin outside the active priority tier",
                        s =>
                        {
                            s.Endpoints[0].OriginBindings = new List<OriginBinding>
                            {
                                new OriginBinding(_A) { Priority = 0 },
                                new OriginBinding(_B) { Priority = 1 },
                                new OriginBinding(_C) { Priority = 2 }
                            };
                            Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold"));
                        },
                        async (h, ct) =>
                        {
                            Check.Equal(_A, String.Join(",", await OriginsSeenAsync(h, 4, "/api/users").ConfigureAwait(false)), "priority tier picks a");
                            Check.Equal(_C, String.Join(",", await OriginsSeenAsync(h, 4, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)), "pin reaches c");
                        }),

                    IntCase(_Pinning, "RuleAddedLive", "A pinning rule added at runtime takes effect immediately; removing it restores balancing",
                        null,
                        async (h, ct) =>
                        {
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Count, "balanced before");
                            h.Settings.Endpoints[0].PinningRules = new List<PinningRule> { Rule(RequestKeySourceEnum.Header, "X-Tenant", _B, "gold") };
                            Check.Equal(_B, String.Join(",", await OriginsSeenAsync(h, 6, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)), "pinned after add");
                            h.Settings.Endpoints[0].PinningRules = new List<PinningRule>();
                            Check.Equal(3, (await OriginsSeenAsync(h, 9, "/api/users", "X-Tenant", "gold").ConfigureAwait(false)).Count, "balanced after removal");
                        }),

                    IntCase(_Pinning, "PinnedFailureRetriesToPool", "A pinned origin answering 503 with MaxRetries=1 (Pool) retries on another origin",
                        s =>
                        {
                            Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _C, "gold"));
                            s.Endpoints[0].MaxRetries = 1;
                            foreach (OriginServer o in s.Origins) o.MaxFailures = 0;
                        },
                        async (h, ct) =>
                        {
                            h.Origins[2].ForcedStatusCode = 503;
                            Reply r = await SendAsync(h, "GET", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "retried successfully");
                            Check.True(r.Origin != _C, "served by the pool");
                            Check.Equal(1, h.Origins[2].RequestCount, "pinned origin tried first");
                        }),

                    IntCase(_Pinning, "PinningAppliesToPost", "Pinning applies to non-idempotent methods too",
                        s => Pin(s, Rule(RequestKeySourceEnum.Header, "X-Tenant", _B, "gold")),
                        async (h, ct) =>
                        {
                            for (int i = 0; i < 4; i++)
                            {
                                Reply r = await SendAsync(h, "POST", "/api/users", "X-Tenant", "gold").ConfigureAwait(false);
                                Check.Equal(201, r.Status, "created");
                                Check.Equal(_B, r.Origin, "pinned POST " + i);
                            }
                        })
                });
        }

        #endregion

        #region Helpers

        private sealed class Reply
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, List<string>> Headers { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            public string? Origin
            {
                get => Header("x-sb-origin-id");
            }

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out List<string>? values) && values.Count > 0 ? values[0] : null;
            }
        }

        private static ProxyHarness NewHarness(Action<SwitchboardSettings>? configure)
        {
            return new ProxyHarness(new List<string> { _A, _B, _C }, configure: s =>
            {
                foreach (OriginServer o in s.Origins)
                {
                    o.HealthyThreshold = 1;
                    o.UnhealthyThreshold = 1;
                }
                configure?.Invoke(s);
            });
        }

        private static TestCaseDescriptor IntCase(
            string suiteId,
            string caseId,
            string displayName,
            Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = NewHarness(configure);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        private static void Sticky(SwitchboardSettings s, RequestKeySourceEnum source, string? keyName)
        {
            ApiEndpoint ep = s.Endpoints[0];
            ep.StickySessionEnabled = true;
            ep.Affinity.KeySource = source;
            ep.Affinity.KeyName = keyName;
        }

        private static void CookieOn(SwitchboardSettings s)
        {
            s.AffinityCookieSecret = _Secret;
            s.Endpoints[0].Affinity.Cookie.Enabled = true;
        }

        private static void Pin(SwitchboardSettings s, params PinningRule[] rules)
        {
            s.Endpoints[0].PinningRules = rules.ToList();
        }

        private static PinningRule Rule(RequestKeySourceEnum source, string? keyName, string origin, string? value, PinningFallbackEnum fallback = PinningFallbackEnum.Pool)
        {
            return new PinningRule
            {
                KeySource = source,
                KeyName = keyName,
                Origin = origin,
                Values = value == null ? new List<string>() : new List<string> { value },
                Fallback = fallback
            };
        }

        private static PinningRule Rule(RequestKeySourceEnum source, string? keyName, string origin, string value1, string value2)
        {
            PinningRule r = Rule(source, keyName, origin, value1);
            r.Values.Add(value2);
            return r;
        }

        private static List<string> Keys(int count)
        {
            List<string> ret = new List<string>();
            for (int i = 0; i < count; i++) ret.Add("key-" + i);
            return ret;
        }

        private static List<string> Attributes(string setCookie)
        {
            return setCookie.Split(';').Skip(1).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        private static string CookieValue(Reply r, string name)
        {
            string? sc = r.Header("Set-Cookie");
            if (sc == null) throw new InvalidOperationException("expected a Set-Cookie header");
            string first = sc.Split(';')[0];
            int eq = first.IndexOf('=');
            if (eq < 0 || first.Substring(0, eq) != name) throw new InvalidOperationException("unexpected Set-Cookie '" + sc + "'");
            return first.Substring(eq + 1);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string label, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + label);
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        private static async Task<HashSet<string>> OriginsSeenAsync(ProxyHarness h, int count, string path, params string[] headerPairs)
        {
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < count; i++)
            {
                Reply r = await SendAsync(h, "GET", path, headerPairs).ConfigureAwait(false);
                if (r.Status < 200 || r.Status > 299) throw new InvalidOperationException("request " + i + " to " + path + " returned " + r.Status);
                seen.Add(r.Origin ?? "(none)");
            }
            return seen;
        }

        private static async Task<Dictionary<string, string>> MapKeysAsync(ProxyHarness h, List<string> keys, Func<string, Task<Reply>> send)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                Reply r = await send(key).ConfigureAwait(false);
                if (r.Status != 200) throw new InvalidOperationException("key " + key + " returned " + r.Status);
                map[key] = r.Origin ?? "(none)";
            }
            return map;
        }

        private static async Task<Reply> SendAsync(ProxyHarness h, string method, string path, params string[] headerPairs)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.Url(path)))
            {
                for (int i = 0; i + 1 < headerPairs.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headerPairs[i], headerPairs[i + 1]);
                if (method == "POST" || method == "PUT") req.Content = new StringContent("{}", Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Reply ret = new Reply();
                    ret.Status = (int)resp.StatusCode;
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers)
                        ret.Headers[kvp.Key] = kvp.Value.ToList();
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Content.Headers)
                        ret.Headers[kvp.Key] = kvp.Value.ToList();
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ret;
                }
            }
        }

        #endregion
    }
}
