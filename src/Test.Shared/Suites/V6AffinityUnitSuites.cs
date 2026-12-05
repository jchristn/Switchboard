namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for v6 affinity and origin selection: <see cref="RendezvousHasher"/>,
    /// <see cref="AffinityCookieCodec"/>, <see cref="AffinityCookieSettings"/>, and the pinning, cookie, and
    /// sticky layers of <see cref="OriginSelector.SelectOrigin"/> (plus <see cref="OriginSelector.ResolveStickyKey"/>
    /// and <see cref="OriginSelector.FindPinningRule"/>).
    /// </summary>
    public static class V6AffinityUnitSuites
    {
        #region Public-Members

        /// <summary>
        /// All affinity unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    HasherSuite(),
                    CookieSuite(),
                    SelectorSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string HashSuiteId = "V6Unit_Rendezvous";
        private const string CookieSuiteId = "V6Unit_AffinityCookie";
        private const string SelectSuiteId = "V6Unit_OriginSelection";
        private static readonly DateTime Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        #endregion

        #region Suites

        private static TestSuiteDescriptor HasherSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                H("EmptyList", "An empty candidate list returns -1", () =>
                {
                    Check.Equal(-1, RendezvousHasher.Pick("k", new List<string>()), "empty");
                    Check.Equal(-1, RendezvousHasher.Pick("k", new List<string>(), new List<double>()), "empty with empty weights");
                }),

                H("NullIdentifiersThrows", "Null identifiers throws ArgumentNullException", () =>
                {
                    Check.Throws<ArgumentNullException>(() => RendezvousHasher.Pick("k", null!), "null identifiers");
                }),

                H("WeightLengthMismatchThrows", "Weights with a different length throw ArgumentException", () =>
                {
                    Check.Throws<ArgumentException>(() => RendezvousHasher.Pick("k", Ids("a", "b"), new List<double> { 1 }), "short weights");
                    Check.Throws<ArgumentException>(() => RendezvousHasher.Pick("k", Ids("a"), new List<double> { 1, 2 }), "long weights");
                }),

                H("SingleCandidate", "A single candidate is always chosen", () =>
                {
                    for (int i = 0; i < 50; i++) Check.Equal(0, RendezvousHasher.Pick("key-" + i, Ids("only")), "single");
                }),

                H("Deterministic", "The same key and candidates always pick the same index", () =>
                {
                    List<string> ids = Ids("a", "b", "c", "d");
                    for (int i = 0; i < 200; i++)
                    {
                        string key = "user-" + i;
                        int first = RendezvousHasher.Pick(key, ids);
                        Check.Equal(first, RendezvousHasher.Pick(key, new List<string>(ids)), "stable for " + key);
                    }
                }),

                H("NullKeyEqualsEmpty", "A null key behaves like an empty key", () =>
                {
                    List<string> ids = Ids("a", "b", "c", "d", "e");
                    Check.Equal(RendezvousHasher.Pick("", ids), RendezvousHasher.Pick(null, ids), "null == empty");
                }),

                H("OrderIndependent", "The chosen identifier does not depend on candidate order", () =>
                {
                    List<string> ids = Ids("a", "b", "c", "d", "e");
                    List<string> reversed = Enumerable.Reverse(ids).ToList();
                    for (int i = 0; i < 300; i++)
                    {
                        string key = "k" + i;
                        Check.Equal(ids[RendezvousHasher.Pick(key, ids)], reversed[RendezvousHasher.Pick(key, reversed)], "same owner for " + key);
                    }
                }),

                H("NullWeightsEqualToAllOnes", "Null weights and equal weights pick identically", () =>
                {
                    List<string> ids = Ids("a", "b", "c");
                    List<double> w = new List<double> { 5, 5, 5 };
                    for (int i = 0; i < 300; i++)
                        Check.Equal(RendezvousHasher.Pick("k" + i, ids), RendezvousHasher.Pick("k" + i, ids, w), "k" + i);
                }),

                H("EqualDistribution", "Equal weights spread keys evenly (within 15%)", () =>
                {
                    List<string> ids = Ids("a", "b", "c", "d");
                    int[] counts = new int[4];
                    for (int i = 0; i < 20000; i++) counts[RendezvousHasher.Pick("session-" + i, ids)]++;
                    foreach (int c in counts) Check.True(c > 4250 && c < 5750, "share near 5000 (got " + c + ")");
                }),

                H("WeightedProportional", "Keys are distributed in proportion to weight (1:3)", () =>
                {
                    List<string> ids = Ids("light", "heavy");
                    List<double> w = new List<double> { 1, 3 };
                    int[] counts = new int[2];
                    for (int i = 0; i < 20000; i++) counts[RendezvousHasher.Pick("s" + i, ids, w)]++;
                    double ratio = counts[1] / (double)counts[0];
                    Check.True(ratio > 2.6 && ratio < 3.4, "ratio near 3 (got " + ratio.ToString("F2") + ")");
                }),

                H("WeightedThreeWay", "Weights 1:2:5 give shares near 12.5%, 25%, 62.5%", () =>
                {
                    List<string> ids = Ids("a", "b", "c");
                    List<double> w = new List<double> { 1, 2, 5 };
                    int[] counts = new int[3];
                    const int n = 24000;
                    for (int i = 0; i < n; i++) counts[RendezvousHasher.Pick("x" + i, ids, w)]++;
                    double[] expected = new double[] { 0.125, 0.25, 0.625 };
                    for (int i = 0; i < 3; i++)
                    {
                        double share = counts[i] / (double)n;
                        Check.True(Math.Abs(share - expected[i]) < 0.03, ids[i] + " share " + share.ToString("F3"));
                    }
                }),

                H("AddMovesOnlyToNew", "Adding a candidate only moves keys to the new candidate (about 1/N of them)", () =>
                {
                    List<string> before = Ids("a", "b", "c", "d");
                    List<string> after = Ids("a", "b", "c", "d", "e");
                    int moved = 0;
                    const int n = 10000;
                    for (int i = 0; i < n; i++)
                    {
                        string key = "user-" + i;
                        string o1 = before[RendezvousHasher.Pick(key, before)];
                        string o2 = after[RendezvousHasher.Pick(key, after)];
                        if (o1 != o2)
                        {
                            Check.Equal("e", o2, "a moved key goes to the new candidate");
                            moved++;
                        }
                    }
                    double frac = moved / (double)n;
                    Check.True(frac > 0.15 && frac < 0.25, "about 1/5 of keys moved (got " + frac.ToString("F3") + ")");
                }),

                H("RemoveMovesOnlyOwned", "Removing a candidate only remaps the keys it owned", () =>
                {
                    List<string> before = Ids("a", "b", "c", "d", "e");
                    List<string> after = Ids("a", "b", "d", "e");
                    int reassigned = 0;
                    for (int i = 0; i < 10000; i++)
                    {
                        string key = "user-" + i;
                        string o1 = before[RendezvousHasher.Pick(key, before)];
                        string o2 = after[RendezvousHasher.Pick(key, after)];
                        if (o1 == "c") reassigned++;
                        else Check.Equal(o1, o2, "key " + key + " not owned by c keeps its owner");
                    }
                    Check.True(reassigned > 1500 && reassigned < 2500, "c owned about 1/5 (got " + reassigned + ")");
                }),

                H("WeightIncreaseOnlyAttracts", "Raising one candidate's weight only moves keys to it", () =>
                {
                    List<string> ids = Ids("a", "b", "c");
                    List<double> w1 = new List<double> { 1, 1, 1 };
                    List<double> w2 = new List<double> { 3, 1, 1 };
                    int moved = 0;
                    for (int i = 0; i < 5000; i++)
                    {
                        string key = "k" + i;
                        int p1 = RendezvousHasher.Pick(key, ids, w1);
                        int p2 = RendezvousHasher.Pick(key, ids, w2);
                        if (p1 != p2)
                        {
                            Check.Equal(0, p2, "moved keys go to the heavier candidate");
                            moved++;
                        }
                    }
                    Check.True(moved > 0, "some keys moved");
                }),

                H("WeightDecreaseOnlyReleases", "Lowering (ramping) one candidate's weight only moves keys away from it", () =>
                {
                    List<string> ids = Ids("a", "b", "c");
                    List<double> w1 = new List<double> { 1, 1, 1 };
                    List<double> w2 = new List<double> { 0.2, 1, 1 };
                    for (int i = 0; i < 5000; i++)
                    {
                        string key = "k" + i;
                        int p1 = RendezvousHasher.Pick(key, ids, w1);
                        int p2 = RendezvousHasher.Pick(key, ids, w2);
                        if (p1 != p2) Check.Equal(0, p1, "only keys owned by the ramped candidate move");
                    }
                }),

                H("ZeroWeightNeverChosen", "Zero and negative weights are never chosen while any weight is positive", () =>
                {
                    List<string> ids = Ids("zero", "neg", "pos");
                    List<double> w = new List<double> { 0, -5, 1 };
                    for (int i = 0; i < 500; i++) Check.Equal(2, RendezvousHasher.Pick("k" + i, ids, w), "positive candidate");
                }),

                H("AllZeroWeightsEqual", "When every weight is non-positive all candidates weigh equally", () =>
                {
                    List<string> ids = Ids("a", "b", "c");
                    List<double> w = new List<double> { 0, 0, -1 };
                    HashSet<int> seen = new HashSet<int>();
                    for (int i = 0; i < 500; i++)
                    {
                        int p = RendezvousHasher.Pick("k" + i, ids, w);
                        Check.Equal(RendezvousHasher.Pick("k" + i, ids), p, "same as unweighted");
                        seen.Add(p);
                    }
                    Check.Equal(3, seen.Count, "all candidates used");
                }),

                H("ScoreLinearInWeight", "Score is positive and scales linearly with weight", () =>
                {
                    double s1 = RendezvousHasher.Score("key", "origin", 1);
                    double s2 = RendezvousHasher.Score("key", "origin", 2);
                    Check.True(s1 > 0, "positive");
                    Check.Equal(s1 * 2, s2, "doubling weight doubles the score");
                    Check.True(RendezvousHasher.Score("key", "origin", 1) == s1, "deterministic");
                    Check.True(RendezvousHasher.Score("key", "other", 1) != s1, "differs per identifier");
                }),

                H("Fnv1a64Vectors", "Fnv1a64 matches published FNV-1a 64-bit test vectors", () =>
                {
                    Check.Equal(0xcbf29ce484222325UL, RendezvousHasher.Fnv1a64(""), "empty");
                    Check.Equal(0xcbf29ce484222325UL, RendezvousHasher.Fnv1a64(null), "null hashes as empty");
                    Check.Equal(0xaf63dc4c8601ec8cUL, RendezvousHasher.Fnv1a64("a"), "a");
                    Check.Equal(0x85944171f73967e8UL, RendezvousHasher.Fnv1a64("foobar"), "foobar");
                }),

                H("Fnv1a64Utf8", "Fnv1a64 hashes UTF-8 bytes (non-ASCII differs from its ASCII look-alike)", () =>
                {
                    ulong accent = RendezvousHasher.Fnv1a64("é");
                    Check.True(accent != RendezvousHasher.Fnv1a64("e"), "differs from e");
                    ulong manual = 0xcbf29ce484222325UL;
                    foreach (byte b in new byte[] { 0xC3, 0xA9 })
                    {
                        manual ^= b;
                        manual *= 1099511628211UL;
                    }
                    Check.Equal(manual, accent, "hash of the two UTF-8 bytes");
                })
            };

            return new TestSuiteDescriptor(HashSuiteId, "v6 Rendezvous Hashing (unit)", cases);
        }

        private static TestSuiteDescriptor CookieSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C("RoundTrip", "Encode then decode returns the origin", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("s3cret");
                    string v = codec.Encode("ep-1", "origin-a");
                    Check.True(codec.TryDecode(v, "ep-1", out string? origin), "decoded");
                    Check.Equal("origin-a", origin, "origin");
                }),

                C("RoundTripUnicode", "Origins with Unicode and punctuation round-trip", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    string[] origins = new string[] { "über-origin", "a.b:c/d?e=f", "x y", "日本" };
                    foreach (string o in origins)
                    {
                        Check.True(codec.TryDecode(codec.Encode("ep", o), "ep", out string? got), "decoded " + o);
                        Check.Equal(o, got, "origin");
                    }
                }),

                C("CookieSafeFormat", "Values are base64url payload '.' base64url MAC with no padding or + /", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    for (int i = 0; i < 50; i++)
                    {
                        string v = codec.Encode("endpoint-" + i, "origin-" + new string('x', i));
                        Check.Equal(1, v.Count(c => c == '.'), "exactly one dot");
                        Check.False(v.Contains('=') || v.Contains('+') || v.Contains('/') || v.Contains(';') || v.Contains(' '), "cookie-safe characters: " + v);
                        Check.Equal(43, v.Substring(v.IndexOf('.') + 1).Length, "32-byte MAC is 43 base64url chars");
                    }
                }),

                C("Deterministic", "Same secret produces identical values; separate codecs interoperate", () =>
                {
                    AffinityCookieCodec a = new AffinityCookieCodec("shared");
                    AffinityCookieCodec b = new AffinityCookieCodec("shared");
                    string v = a.Encode("ep", "o1");
                    Check.Equal(v, b.Encode("ep", "o1"), "identical");
                    Check.True(b.TryDecode(v, "ep", out string? o), "other instance decodes");
                    Check.Equal("o1", o, "origin");
                }),

                C("DifferentSecretRejected", "A cookie signed with a different secret is rejected", () =>
                {
                    string v = new AffinityCookieCodec("one").Encode("ep", "o1");
                    Check.False(new AffinityCookieCodec("two").TryDecode(v, "ep", out string? o), "rejected");
                    Check.True(o == null, "origin null");
                }),

                C("SecretCaseSensitive", "Secrets are case-sensitive", () =>
                {
                    string v = new AffinityCookieCodec("Secret").Encode("ep", "o1");
                    Check.False(new AffinityCookieCodec("secret").TryDecode(v, "ep", out _), "rejected");
                }),

                C("NullSecretRandomKey", "Null or empty secrets generate a random per-instance key", () =>
                {
                    AffinityCookieCodec n1 = new AffinityCookieCodec(null);
                    AffinityCookieCodec n2 = new AffinityCookieCodec(null);
                    AffinityCookieCodec e1 = new AffinityCookieCodec("");
                    string v = n1.Encode("ep", "o1");
                    Check.True(n1.TryDecode(v, "ep", out string? o), "same instance decodes");
                    Check.Equal("o1", o, "origin");
                    Check.False(n2.TryDecode(v, "ep", out _), "another random-key instance rejects");
                    Check.False(e1.TryDecode(v, "ep", out _), "empty-secret instance rejects");
                    Check.True(e1.TryDecode(e1.Encode("ep", "o2"), "ep", out _), "empty-secret instance round-trips its own");
                    Check.True(n1.Encode("ep", "o1") != n2.Encode("ep", "o1"), "different random keys sign differently");
                }),

                C("EndpointBinding", "A cookie issued for one endpoint is rejected by another (case-sensitive)", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    string v = codec.Encode("ep-1", "o1");
                    Check.False(codec.TryDecode(v, "ep-2", out _), "other endpoint");
                    Check.False(codec.TryDecode(v, "EP-1", out _), "case differs");
                    Check.False(codec.TryDecode(v, "ep-1 ", out _), "trailing space");
                    Check.False(codec.TryDecode(v, "", out _), "empty endpoint");
                    Check.False(codec.TryDecode(v, null!, out _), "null endpoint");
                }),

                C("TamperedPayload", "Swapping the payload while keeping the MAC is rejected", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    string v = codec.Encode("ep", "o1");
                    string mac = v.Substring(v.IndexOf('.') + 1);
                    string forgedPayload = B64Url(Encoding.UTF8.GetBytes("ep\no2"));
                    Check.False(codec.TryDecode(forgedPayload + "." + mac, "ep", out string? o), "forged origin rejected");
                    Check.True(o == null, "origin null");
                }),

                C("TamperedMac", "Altering any MAC character is rejected", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    string v = codec.Encode("ep", "o1");
                    int dot = v.IndexOf('.');
                    for (int i = dot + 1; i < v.Length - 1; i += 5)
                    {
                        char[] chars = v.ToCharArray();
                        chars[i] = chars[i] == 'A' ? 'B' : 'A';
                        Check.False(codec.TryDecode(new string(chars), "ep", out _), "MAC char " + i + " altered");
                    }
                }),

                C("TamperedPayloadByte", "Altering a payload character is rejected", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    string v = codec.Encode("endpoint", "origin-1");
                    char[] chars = v.ToCharArray();
                    chars[2] = chars[2] == 'A' ? 'B' : 'A';
                    Check.False(codec.TryDecode(new string(chars), "endpoint", out _), "payload altered");
                }),

                C("TruncatedMac", "A truncated or extended MAC is rejected", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    string v = codec.Encode("ep", "o1");
                    Check.False(codec.TryDecode(v.Substring(0, v.Length - 4), "ep", out _), "truncated");
                    Check.False(codec.TryDecode(v + "AAAA", "ep", out _), "extended");
                }),

                C("ForgedWithKnownSecretAccepted", "A value built from the documented format with the same secret is accepted", () =>
                {
                    string v = Forge("k", Encoding.UTF8.GetBytes("ep\norigin-z"));
                    Check.True(new AffinityCookieCodec("k").TryDecode(v, "ep", out string? o), "accepted");
                    Check.Equal("origin-z", o, "origin");
                }),

                C("NewlineInOrigin", "An origin containing a newline round-trips (split on the first newline)", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    Check.True(codec.TryDecode(codec.Encode("ep", "a\nb"), "ep", out string? o), "decoded");
                    Check.Equal("a\nb", o, "origin");
                }),

                C("EncodeArgumentsRequired", "Encode throws for null or empty endpoint or origin", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    Check.Throws<ArgumentNullException>(() => codec.Encode(null!, "o"), "null endpoint");
                    Check.Throws<ArgumentNullException>(() => codec.Encode("", "o"), "empty endpoint");
                    Check.Throws<ArgumentNullException>(() => codec.Encode("ep", null!), "null origin");
                    Check.Throws<ArgumentNullException>(() => codec.Encode("ep", ""), "empty origin");
                }),

                C("SetCookieDefaults", "Default settings build 'sb-affinity=v; Path=/; HttpOnly; SameSite=Lax'", () =>
                {
                    Check.Equal("sb-affinity=abc; Path=/; HttpOnly; SameSite=Lax", AffinityCookieCodec.BuildSetCookie(new AffinityCookieSettings(), "abc", false), "header");
                }),

                C("SetCookieAllAttributes", "Name, Path, Max-Age, HttpOnly, Secure, and SameSite appear in order", () =>
                {
                    AffinityCookieSettings s = new AffinityCookieSettings { Name = "aff", Path = "/api", TtlSeconds = 3600, Secure = true, HttpOnly = true, SameSite = "Strict" };
                    Check.Equal("aff=v; Path=/api; Max-Age=3600; HttpOnly; Secure; SameSite=Strict", AffinityCookieCodec.BuildSetCookie(s, "v", true), "header");
                }),

                C("SetCookieNoHttpOnly", "HttpOnly=false omits the attribute", () =>
                {
                    string h = AffinityCookieCodec.BuildSetCookie(new AffinityCookieSettings { HttpOnly = false }, "v", false);
                    Check.False(h.Contains("HttpOnly"), "no HttpOnly");
                    Check.False(h.Contains("Secure"), "no Secure");
                    Check.False(h.Contains("Max-Age"), "session cookie");
                }),

                C("SetCookieSameSiteNoneForcesSecure", "SameSite=None forces Secure even over plain HTTP", () =>
                {
                    AffinityCookieSettings s = new AffinityCookieSettings { SameSite = "None", Secure = false };
                    Check.Equal("sb-affinity=v; Path=/; HttpOnly; Secure; SameSite=None", AffinityCookieCodec.BuildSetCookie(s, "v", false), "http");
                    Check.Contains(AffinityCookieCodec.BuildSetCookie(s, "v", true), "; Secure", "https");
                }),

                C("SetCookieSecureAutomaticOverHttps", "An HTTPS request adds Secure even when Secure=false; plain HTTP does not", () =>
                {
                    AffinityCookieSettings s = new AffinityCookieSettings { Secure = false, SameSite = "Lax" };
                    Check.Equal("sb-affinity=v; Path=/; HttpOnly; Secure; SameSite=Lax", AffinityCookieCodec.BuildSetCookie(s, "v", true), "https");
                    Check.False(AffinityCookieCodec.BuildSetCookie(s, "v", false).Contains("Secure"), "http");
                }),

                C("SetCookieSecureOverHttp", "Secure=true is emitted regardless of the request scheme", () =>
                {
                    Check.Contains(AffinityCookieCodec.BuildSetCookie(new AffinityCookieSettings { Secure = true }, "v", false), "; Secure", "http");
                }),

                C("SetCookieNullValue", "A null value yields an empty cookie value", () =>
                {
                    Check.True(AffinityCookieCodec.BuildSetCookie(new AffinityCookieSettings(), null!, false).StartsWith("sb-affinity=; Path=/", StringComparison.Ordinal), "empty value");
                }),

                C("SetCookieNullSettingsThrows", "BuildSetCookie with null settings throws", () =>
                {
                    Check.Throws<ArgumentNullException>(() => AffinityCookieCodec.BuildSetCookie(null!, "v", false), "null settings");
                }),

                C("SetCookieMaxTtl", "Max-Age uses the clamped TTL", () =>
                {
                    Check.Contains(AffinityCookieCodec.BuildSetCookie(new AffinityCookieSettings { TtlSeconds = Int32.MaxValue }, "v", false), "; Max-Age=31536000", "clamped");
                }),

                C("SettingsDefaults", "AffinityCookieSettings defaults", () =>
                {
                    AffinityCookieSettings s = new AffinityCookieSettings();
                    Check.False(s.Enabled, "Enabled");
                    Check.Equal("sb-affinity", s.Name, "Name");
                    Check.Equal(0, s.TtlSeconds, "TtlSeconds");
                    Check.Equal("/", s.Path, "Path");
                    Check.False(s.Secure, "Secure");
                    Check.True(s.HttpOnly, "HttpOnly");
                    Check.Equal("Lax", s.SameSite, "SameSite");
                }),

                C("SettingsNameValidation", "Name rejects null/whitespace and is trimmed", () =>
                {
                    AffinityCookieSettings s = new AffinityCookieSettings();
                    Check.Throws<ArgumentNullException>(() => s.Name = null!, "null");
                    Check.Throws<ArgumentNullException>(() => s.Name = "", "empty");
                    Check.Throws<ArgumentNullException>(() => s.Name = "   ", "whitespace");
                    Check.Equal("sb-affinity", s.Name, "unchanged after rejected sets");
                    s.Name = "  my-cookie ";
                    Check.Equal("my-cookie", s.Name, "trimmed");
                }),

                C("SettingsPathNormalization", "Path null/empty/whitespace becomes '/', otherwise trimmed", () =>
                {
                    AffinityCookieSettings s = new AffinityCookieSettings { Path = null! };
                    Check.Equal("/", s.Path, "null");
                    s.Path = "";
                    Check.Equal("/", s.Path, "empty");
                    s.Path = "   ";
                    Check.Equal("/", s.Path, "whitespace");
                    s.Path = " /app ";
                    Check.Equal("/app", s.Path, "trimmed");
                }),

                C("AffinityPolicyDefaults", "AffinityPolicy defaults: legacy key source, cookie never null", () =>
                {
                    AffinityPolicy p = new AffinityPolicy();
                    Check.False(p.KeySource.HasValue, "KeySource null");
                    Check.True(p.KeyName == null, "KeyName null");
                    Check.True(p.Cookie != null && !p.Cookie.Enabled, "Cookie default");
                    p.Cookie = null!;
                    Check.True(p.Cookie != null, "null cookie replaced");
                })
            };

            // TTL clamping table.
            int[] ttlIn = new int[] { -1, 0, 1, 31536000, 31536001 };
            int[] ttlOut = new int[] { 0, 0, 1, 31536000, 31536000 };
            for (int i = 0; i < ttlIn.Length; i++)
            {
                int input = ttlIn[i];
                int exp = ttlOut[i];
                cases.Add(C("TtlClamp_" + i, "TtlSeconds = " + input + " is stored as " + exp, () =>
                {
                    Check.Equal(exp, new AffinityCookieSettings { TtlSeconds = input }.TtlSeconds, "ttl");
                }));
            }

            // SameSite normalization table.
            string?[] sameIn = new string?[] { "strict", "STRICT", " Strict ", "none", "NONE", " None ", "lax", "Lax", "bogus", "", null };
            string[] sameOut = new string[] { "Strict", "Strict", "Strict", "None", "None", "None", "Lax", "Lax", "Lax", "Lax", "Lax" };
            for (int i = 0; i < sameIn.Length; i++)
            {
                string? input = sameIn[i];
                string exp = sameOut[i];
                cases.Add(C("SameSite_" + i, "SameSite '" + (input ?? "(null)") + "' normalizes to " + exp, () =>
                {
                    Check.Equal(exp, new AffinityCookieSettings { SameSite = input! }.SameSite, "samesite");
                }));
            }

            // Malformed values.
            string?[] malformed = new string?[] { null, "", ".", "abc", ".abc", "abc.", "!!!.???", "a.b", "x.y.z", "ZXA.", "...", "ZXAKbzE.%%%%", "ZXAKbzE.A" };
            for (int i = 0; i < malformed.Length; i++)
            {
                string? input = malformed[i];
                cases.Add(C("Malformed_" + i, "Malformed value '" + (input ?? "(null)") + "' is rejected without throwing", () =>
                {
                    AffinityCookieCodec codec = new AffinityCookieCodec("k");
                    Check.False(codec.TryDecode(input, "ep", out string? o), "rejected");
                    Check.True(o == null, "origin null");
                }));
            }

            // Correctly signed but structurally invalid payloads.
            string[] names = new string[] { "NoNewline", "NewlineAtEnd", "NewlineAtStart", "OnlyNewline" };
            string[] payloads = new string[] { "eporigin", "ep\n", "\norigin", "\n" };
            for (int i = 0; i < payloads.Length; i++)
            {
                byte[] payload = Encoding.UTF8.GetBytes(payloads[i]);
                cases.Add(C("SignedBadPayload_" + names[i], "A validly signed payload with bad structure (" + names[i] + ") is rejected", () =>
                {
                    Check.False(new AffinityCookieCodec("k").TryDecode(Forge("k", payload), "ep", out _), "rejected");
                }));
            }
            cases.Add(C("SignedInvalidUtf8", "A validly signed payload that is not valid UTF-8 is rejected", () =>
            {
                byte[] payload = new byte[] { 0x65, 0x70, 0x0A, 0xC3, 0x28 };
                Check.False(new AffinityCookieCodec("k").TryDecode(Forge("k", payload), "ep", out _), "rejected");
            }));

            return new TestSuiteDescriptor(CookieSuiteId, "v6 Affinity Cookie (unit)", cases);
        }

        private static TestSuiteDescriptor SelectorSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                P("NullArgumentsThrow", "SelectOrigin throws for null endpoint, origins, or rng; helpers throw for null endpoint", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    List<OriginServer> origins = Origins("a");
                    Check.Throws<ArgumentNullException>(() => OriginSelector.SelectOrigin(null!, origins, null, null, null, new Random(1), Now), "endpoint");
                    Check.Throws<ArgumentNullException>(() => OriginSelector.SelectOrigin(ep, null!, null, null, null, new Random(1), Now), "origins");
                    Check.Throws<ArgumentNullException>(() => OriginSelector.SelectOrigin(ep, origins, null, null, null, null!, Now), "rng");
                    Check.Throws<ArgumentNullException>(() => OriginSelector.ResolveStickyKey(null!, null), "ResolveStickyKey");
                    Check.Throws<ArgumentNullException>(() => OriginSelector.FindPinningRule(null!, null), "FindPinningRule");
                }),

                P("NullFactsWorks", "Null facts selects by load balancer without pinning", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-T", "b", "acme") };
                    OriginSelection s = OriginSelector.SelectOrigin(ep, Origins("a", "b"), null, null, null, new Random(1), Now);
                    Check.True(s.Origin != null, "selected");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                    Check.True(s.MatchedRule == null, "no rule");
                }),

                P("NoOriginAvailable", "No available origin: Origin null, Reason None, not rejected", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    OriginSelection s = Sel(ep, Origins("a", "b").Select(o => { o.Healthy = false; return o; }).ToList(), Facts());
                    Check.True(s.Origin == null, "none");
                    Check.Equal(SelectionReasonEnum.None, s.Reason, "reason");
                    Check.False(s.Rejected, "not rejected");
                }),

                P("SingleOriginLoadBalancer", "A single available origin is chosen with Reason LoadBalancer", () =>
                {
                    OriginSelection s = Sel(Ep(Bind("a")), Origins("a"), Facts());
                    Check.Equal("a", s.Origin!.Identifier, "origin");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("LegacySelectMatches", "Legacy Select() returns the same origin as SelectOrigin() for the same inputs", () =>
                {
                    ApiEndpoint ep1 = Ep(Bind("a"), Bind("b"), Bind("c"));
                    ep1.StickySessionEnabled = true;
                    ApiEndpoint ep2 = Ep(Bind("a"), Bind("b"), Bind("c"));
                    ep2.StickySessionEnabled = true;
                    List<OriginServer> origins = Origins("a", "b", "c");
                    for (int i = 0; i < 30; i++)
                    {
                        string ip = "198.51.100." + i;
                        OriginServer? legacy = OriginSelector.Select(ep1, origins, ip, new NameValueCollection(), null, new Random(1), Now);
                        RequestFacts f = new RequestFacts { ClientIp = ip };
                        OriginServer? modern = OriginSelector.SelectOrigin(ep2, origins, f, null, null, new Random(1), Now).Origin;
                        Check.Equal(modern!.Identifier, legacy!.Identifier, ip);
                    }
                }),

                // ---------------- Pinning ----------------

                P("PinByHeader", "A header pinning rule routes the listed value to its origin (Reason Pinned, MatchedRule set)", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-Tenant", "b", "acme");
                    ep.PinningRules = new List<PinningRule> { rule };
                    for (int i = 0; i < 10; i++)
                    {
                        OriginSelection s = Sel(ep, Origins("a", "b", "c"), Facts(headers: PolicyTestKit.Nvc("x-tenant", "acme")), seed: i);
                        Check.Equal("b", s.Origin!.Identifier, "pinned origin");
                        Check.Equal(SelectionReasonEnum.Pinned, s.Reason, "reason");
                        Check.True(ReferenceEquals(rule, s.MatchedRule), "matched rule");
                        Check.False(s.Rejected, "not rejected");
                    }
                }),

                P("PinValueCaseSensitive", "Pinning values are case-sensitive", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-Tenant", "b", "acme") };
                    OriginSelection s = Sel(ep, Origins("a", "b"), Facts(headers: PolicyTestKit.Nvc("X-Tenant", "ACME")));
                    Check.True(s.MatchedRule == null, "no match");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("PinValueNotListed", "An unlisted value or missing key does not match", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-Tenant", "b", "acme", "globex") };
                    Check.True(Sel(ep, Origins("a", "b"), Facts(headers: PolicyTestKit.Nvc("X-Tenant", "initech"))).MatchedRule == null, "unlisted");
                    Check.True(Sel(ep, Origins("a", "b"), Facts()).MatchedRule == null, "missing header");
                    Check.Equal("b", Sel(ep, Origins("a", "b"), Facts(headers: PolicyTestKit.Nvc("X-Tenant", "globex"))).Origin!.Identifier, "second listed value matches");
                }),

                P("PinByCookie", "A cookie pinning rule matches the named cookie", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Cookie, "tenant", "b", "acme") };
                    OriginSelection s = Sel(ep, Origins("a", "b"), Facts(headers: PolicyTestKit.Nvc("Cookie", "session=1; tenant=acme")));
                    Check.Equal("b", s.Origin!.Identifier, "pinned");
                    Check.Equal(SelectionReasonEnum.Pinned, s.Reason, "reason");
                }),

                P("PinByQuery", "A query pinning rule matches the named parameter", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Query, "tenant", "a", "acme") };
                    RequestFacts f = Facts();
                    f.Query = PolicyTestKit.Nvc("tenant", "acme");
                    Check.Equal("a", Sel(ep, Origins("a", "b"), f, seed: 3).Origin!.Identifier, "pinned");
                }),

                P("PinByRouteParameter", "A route-parameter pinning rule matches the captured parameter", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.RouteParameter, "tenant", "b", "acme") };
                    RequestFacts f = Facts();
                    f.RouteParameters = PolicyTestKit.Nvc("tenant", "acme");
                    Check.Equal("b", Sel(ep, Origins("a", "b"), f).Origin!.Identifier, "pinned");
                }),

                P("PinByClientIp", "A ClientIp pinning rule matches the resolved client address", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.ClientIp, null, "b", "192.0.2.10") };
                    Check.Equal("b", Sel(ep, Origins("a", "b"), Facts(clientIp: "192.0.2.10")).Origin!.Identifier, "pinned");
                    Check.True(Sel(ep, Origins("a", "b"), Facts(clientIp: "192.0.2.11")).MatchedRule == null, "other IP not pinned");
                }),

                P("PinByAuthIdentity", "An AuthIdentity pinning rule matches the authenticated identity", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.AuthIdentity, null, "b", "alice") };
                    RequestFacts f = Facts();
                    f.Identity = "alice";
                    Check.Equal("b", Sel(ep, Origins("a", "b"), f).Origin!.Identifier, "pinned");
                    f.Identity = null;
                    Check.True(Sel(ep, Origins("a", "b"), f).MatchedRule == null, "anonymous not pinned");
                }),

                P("PinByGlobal", "A Global-source rule listing '*' pins every request", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Global, null, "b", "*") };
                    Check.Equal("b", Sel(ep, Origins("a", "b"), Facts()).Origin!.Identifier, "pinned");
                }),

                P("PinFirstMatchWins", "When several rules match, the first in list order decides", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    PinningRule r1 = Pin(RequestKeySourceEnum.Header, "X-Tenant", "a", "acme");
                    PinningRule r2 = Pin(RequestKeySourceEnum.AuthIdentity, null, "c", "alice");
                    ep.PinningRules = new List<PinningRule> { r1, r2 };
                    RequestFacts f = Facts(headers: PolicyTestKit.Nvc("X-Tenant", "acme"));
                    f.Identity = "alice";
                    OriginSelection s = Sel(ep, Origins("a", "b", "c"), f);
                    Check.Equal("a", s.Origin!.Identifier, "first rule");
                    Check.True(ReferenceEquals(r1, s.MatchedRule), "r1");
                    f.Headers = PolicyTestKit.Nvc("X-Tenant", "other");
                    s = Sel(ep, Origins("a", "b", "c"), f);
                    Check.Equal("c", s.Origin!.Identifier, "second rule when first does not match");
                    Check.True(ReferenceEquals(r2, s.MatchedRule), "r2");
                }),

                P("PinDisabledSkipped", "Disabled rules and rules with no values are skipped", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    PinningRule disabled = Pin(RequestKeySourceEnum.Header, "X-Tenant", "a", "acme");
                    disabled.Enabled = false;
                    PinningRule empty = Pin(RequestKeySourceEnum.Header, "X-Tenant", "a");
                    PinningRule live = Pin(RequestKeySourceEnum.Header, "X-Tenant", "c", "acme");
                    ep.PinningRules = new List<PinningRule> { disabled, empty, live };
                    OriginSelection s = Sel(ep, Origins("a", "b", "c"), Facts(headers: PolicyTestKit.Nvc("X-Tenant", "acme")));
                    Check.Equal("c", s.Origin!.Identifier, "live rule");
                    Check.True(ReferenceEquals(live, s.MatchedRule), "matched live rule");
                }),

                P("FindPinningRuleEdges", "FindPinningRule returns null for null facts, no rules, null entries, or no match", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    Check.True(OriginSelector.FindPinningRule(ep, Facts()) == null, "no rules");
                    PinningRule r = Pin(RequestKeySourceEnum.Header, "X-T", "a", "v");
                    ep.PinningRules = new List<PinningRule> { null!, r };
                    Check.True(OriginSelector.FindPinningRule(ep, null) == null, "null facts");
                    Check.True(OriginSelector.FindPinningRule(ep, Facts()) == null, "no header");
                    Check.True(ReferenceEquals(r, OriginSelector.FindPinningRule(ep, Facts(headers: PolicyTestKit.Nvc("X-T", "v")))), "null entry skipped then match");
                }),

                P("PinToBackupTier", "Pinning overrides priority tiers (a backup-tier origin can be pinned)", () =>
                {
                    ApiEndpoint ep = Ep(Bind("primary", 100, 0), Bind("backup", 100, 1));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-T", "backup", "v") };
                    Check.Equal("backup", Sel(ep, Origins("primary", "backup"), Facts(headers: PolicyTestKit.Nvc("X-T", "v"))).Origin!.Identifier, "pinned to backup");
                }),

                P("PinUnhealthyPool", "Pool fallback: unhealthy target falls back to the pool; MatchedRule kept", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "b", "v");
                    ep.PinningRules = new List<PinningRule> { rule };
                    List<OriginServer> origins = Origins("a", "b");
                    origins[1].Healthy = false;
                    OriginSelection s = Sel(ep, origins, Facts(headers: PolicyTestKit.Nvc("X-T", "v")));
                    Check.Equal("a", s.Origin!.Identifier, "pool origin");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                    Check.False(s.Rejected, "not rejected");
                    Check.True(ReferenceEquals(rule, s.MatchedRule), "matched rule still reported");
                }),

                P("PinUnhealthyReject", "Reject fallback: unhealthy target rejects (no origin, Reason None)", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "b", "v");
                    rule.Fallback = PinningFallbackEnum.Reject;
                    ep.PinningRules = new List<PinningRule> { rule };
                    List<OriginServer> origins = Origins("a", "b");
                    origins[1].Healthy = false;
                    OriginSelection s = Sel(ep, origins, Facts(headers: PolicyTestKit.Nvc("X-T", "v")));
                    Check.True(s.Rejected, "rejected");
                    Check.True(s.Origin == null, "no origin");
                    Check.Equal(SelectionReasonEnum.None, s.Reason, "reason");
                    Check.True(ReferenceEquals(rule, s.MatchedRule), "matched rule");
                }),

                P("PinExcludedReject", "Reject fallback: target already tried (excluded) rejects; Pool falls back", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "b", "v");
                    rule.Fallback = PinningFallbackEnum.Reject;
                    ep.PinningRules = new List<PinningRule> { rule };
                    HashSet<string> exclude = new HashSet<string> { "b" };
                    RequestFacts f = Facts(headers: PolicyTestKit.Nvc("X-T", "v"));
                    OriginSelection s = OriginSelector.SelectOrigin(ep, Origins("a", "b"), f, null, exclude, new Random(1), Now);
                    Check.True(s.Rejected, "rejected");
                    rule.Fallback = PinningFallbackEnum.Pool;
                    s = OriginSelector.SelectOrigin(ep, Origins("a", "b"), f, null, exclude, new Random(1), Now);
                    Check.Equal("a", s.Origin!.Identifier, "pool fallback");
                }),

                P("PinUnboundReject", "Target not bound to the endpoint (but known globally) is unavailable", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "c", "v");
                    rule.Fallback = PinningFallbackEnum.Reject;
                    ep.PinningRules = new List<PinningRule> { rule };
                    RequestFacts f = Facts(headers: PolicyTestKit.Nvc("X-T", "v"));
                    OriginSelection s = Sel(ep, Origins("a", "b", "c"), f);
                    Check.True(s.Rejected, "rejected");
                    rule.Fallback = PinningFallbackEnum.Pool;
                    s = Sel(ep, Origins("a", "b", "c"), f);
                    Check.True(s.Origin != null && s.Origin.Identifier != "c", "pool fallback never picks the unbound origin");
                }),

                P("PinUnknownOriginReject", "Target that does not exist at all is unavailable", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "ghost", "v");
                    rule.Fallback = PinningFallbackEnum.Reject;
                    ep.PinningRules = new List<PinningRule> { rule };
                    Check.True(Sel(ep, Origins("a"), Facts(headers: PolicyTestKit.Nvc("X-T", "v"))).Rejected, "rejected");
                }),

                P("PinDrainedReject", "Target with weight 0 (drained) is unavailable", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b", 0));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "b", "v");
                    rule.Fallback = PinningFallbackEnum.Reject;
                    ep.PinningRules = new List<PinningRule> { rule };
                    Check.True(Sel(ep, Origins("a", "b"), Facts(headers: PolicyTestKit.Nvc("X-T", "v"))).Rejected, "rejected");
                }),

                P("PinEjectedReject", "Target passively ejected is unavailable until the ejection ends", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    PinningRule rule = Pin(RequestKeySourceEnum.Header, "X-T", "b", "v");
                    rule.Fallback = PinningFallbackEnum.Reject;
                    ep.PinningRules = new List<PinningRule> { rule };
                    List<OriginServer> origins = Origins("a", "b");
                    origins[1].EjectedUntilUtc = Now.AddSeconds(30);
                    RequestFacts f = Facts(headers: PolicyTestKit.Nvc("X-T", "v"));
                    Check.True(OriginSelector.SelectOrigin(ep, origins, f, null, null, new Random(1), Now).Rejected, "rejected while ejected");
                    OriginSelection later = OriginSelector.SelectOrigin(ep, origins, f, null, null, new Random(1), Now.AddSeconds(31));
                    Check.Equal("b", later.Origin!.Identifier, "pinned after ejection ends");
                }),

                P("PinPoolAllDown", "Pool fallback with nothing else available yields no origin and no rejection", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-T", "b", "v") };
                    List<OriginServer> origins = Origins("a", "b");
                    origins[0].Healthy = false;
                    origins[1].Healthy = false;
                    OriginSelection s = Sel(ep, origins, Facts(headers: PolicyTestKit.Nvc("X-T", "v")));
                    Check.True(s.Origin == null, "none");
                    Check.False(s.Rejected, "not rejected");
                }),

                P("PinBeatsCanary", "Pinning wins over a matching canary header", () =>
                {
                    ApiEndpoint ep = Ep(Bind("stable"), Bind("canary", 100, 0, "X-Canary", "on"));
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-T", "stable", "v") };
                    OriginSelection s = Sel(ep, Origins("stable", "canary"), Facts(headers: PolicyTestKit.Nvc("X-T", "v", "X-Canary", "on")));
                    Check.Equal("stable", s.Origin!.Identifier, "pinned");
                    Check.Equal(SelectionReasonEnum.Pinned, s.Reason, "reason");
                }),

                P("PinBeatsCookieAndSticky", "Pinning wins over cookie affinity and sticky sessions", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    ep.StickySessionEnabled = true;
                    ep.PinningRules = new List<PinningRule> { Pin(RequestKeySourceEnum.Header, "X-T", "c", "v") };
                    OriginSelection s = Sel(ep, Origins("a", "b", "c"), Facts(headers: PolicyTestKit.Nvc("X-T", "v")), cookie: "a");
                    Check.Equal("c", s.Origin!.Identifier, "pinned");
                    Check.Equal(SelectionReasonEnum.Pinned, s.Reason, "reason");
                }),

                // ---------------- Canary ----------------

                P("CanaryReason", "A matching canary binding is chosen with Reason Canary", () =>
                {
                    ApiEndpoint ep = Ep(Bind("stable"), Bind("canary", 100, 0, "X-Canary", "on"));
                    OriginSelection s = Sel(ep, Origins("stable", "canary"), Facts(headers: PolicyTestKit.Nvc("X-Canary", "on")));
                    Check.Equal("canary", s.Origin!.Identifier, "canary");
                    Check.Equal(SelectionReasonEnum.Canary, s.Reason, "reason");
                }),

                P("CanaryUnavailableIgnored", "A matching but unhealthy canary is ignored; the normal pool serves", () =>
                {
                    ApiEndpoint ep = Ep(Bind("stable"), Bind("canary", 100, 0, "X-Canary", "on"));
                    List<OriginServer> origins = Origins("stable", "canary");
                    origins[1].Healthy = false;
                    OriginSelection s = Sel(ep, origins, Facts(headers: PolicyTestKit.Nvc("X-Canary", "on")));
                    Check.Equal("stable", s.Origin!.Identifier, "stable");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("CanaryBeatsCookie", "A canary match restricts candidates, so a cookie naming a non-canary origin is ignored", () =>
                {
                    ApiEndpoint ep = Ep(Bind("stable"), Bind("canary", 100, 0, "X-Canary", "on"));
                    OriginSelection s = Sel(ep, Origins("stable", "canary"), Facts(headers: PolicyTestKit.Nvc("X-Canary", "on")), cookie: "stable");
                    Check.Equal("canary", s.Origin!.Identifier, "canary");
                }),

                P("CanaryBeatsSticky", "A canary match wins over sticky hashing", () =>
                {
                    ApiEndpoint ep = Ep(Bind("stable1"), Bind("stable2"), Bind("canary", 100, 0, "X-Canary", "on"));
                    ep.StickySessionEnabled = true;
                    for (int i = 0; i < 20; i++)
                    {
                        OriginSelection s = Sel(ep, Origins("stable1", "stable2", "canary"), Facts(headers: PolicyTestKit.Nvc("X-Canary", "on"), clientIp: "10.0.0." + i));
                        Check.Equal("canary", s.Origin!.Identifier, "canary for client " + i);
                    }
                }),

                // ---------------- Cookie affinity ----------------

                P("CookieSelects", "A cookie naming an origin in the active tier selects it (Reason Cookie)", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    for (int i = 0; i < 10; i++)
                    {
                        OriginSelection s = Sel(ep, Origins("a", "b", "c"), Facts(), cookie: "b", seed: i);
                        Check.Equal("b", s.Origin!.Identifier, "cookie origin");
                        Check.Equal(SelectionReasonEnum.Cookie, s.Reason, "reason");
                    }
                }),

                P("CookieBackupTierIgnored", "A cookie naming a backup-tier origin is ignored while the primary tier is available", () =>
                {
                    ApiEndpoint ep = Ep(Bind("p1", 100, 0), Bind("p2", 100, 0), Bind("backup", 100, 1));
                    OriginSelection s = Sel(ep, Origins("p1", "p2", "backup"), Facts(), cookie: "backup");
                    Check.True(s.Origin!.Identifier.StartsWith("p", StringComparison.Ordinal), "primary tier");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("CookieBackupTierHonoredOnFailover", "A cookie naming a backup origin is honored once the backup tier is active", () =>
                {
                    ApiEndpoint ep = Ep(Bind("p1", 100, 0), Bind("b1", 100, 1), Bind("b2", 100, 1));
                    List<OriginServer> origins = Origins("p1", "b1", "b2");
                    origins[0].Healthy = false;
                    OriginSelection s = Sel(ep, origins, Facts(), cookie: "b2");
                    Check.Equal("b2", s.Origin!.Identifier, "cookie origin in active backup tier");
                    Check.Equal(SelectionReasonEnum.Cookie, s.Reason, "reason");
                }),

                P("CookieUnhealthyIgnored", "A cookie naming an unhealthy origin is ignored", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    List<OriginServer> origins = Origins("a", "b", "c");
                    origins[1].Healthy = false;
                    OriginSelection s = Sel(ep, origins, Facts(), cookie: "b");
                    Check.True(s.Origin!.Identifier != "b", "not the unhealthy origin");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("CookieExcludedIgnored", "A cookie naming an excluded (already tried) origin is ignored", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    OriginSelection s = OriginSelector.SelectOrigin(ep, Origins("a", "b", "c"), Facts(), "b", new HashSet<string> { "b" }, new Random(1), Now);
                    Check.True(s.Origin!.Identifier != "b", "not the excluded origin");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("CookieUnknownOrCaseIgnored", "A cookie naming an unknown origin, wrong case, or empty is ignored", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    Check.Equal(SelectionReasonEnum.LoadBalancer, Sel(ep, Origins("a", "b"), Facts(), cookie: "zzz").Reason, "unknown");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, Sel(ep, Origins("a", "b"), Facts(), cookie: "B").Reason, "case");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, Sel(ep, Origins("a", "b"), Facts(), cookie: "").Reason, "empty");
                }),

                P("CookieSingleTierOriginShortCircuit", "With a single origin in the tier, the result is LoadBalancer even if the cookie names it", () =>
                {
                    OriginSelection s = Sel(Ep(Bind("a")), Origins("a"), Facts(), cookie: "a");
                    Check.Equal("a", s.Origin!.Identifier, "origin");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("CookieBeatsSticky", "Cookie affinity wins over sticky hashing", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    ep.StickySessionEnabled = true;
                    RequestFacts f = Facts(clientIp: "198.51.100.1");
                    string stickyOwner = Sel(ep, Origins("a", "b", "c"), f).Origin!.Identifier;
                    string other = stickyOwner == "a" ? "b" : "a";
                    OriginSelection s = Sel(ep, Origins("a", "b", "c"), f, cookie: other);
                    Check.Equal(other, s.Origin!.Identifier, "cookie origin");
                    Check.Equal(SelectionReasonEnum.Cookie, s.Reason, "reason");
                }),

                // ---------------- Sticky ----------------

                P("StickyMatchesRendezvous", "Sticky selection equals RendezvousHasher.Pick over the tier with binding weights", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a", 100), Bind("b", 300), Bind("c", 50));
                    ep.StickySessionEnabled = true;
                    List<string> ids = new List<string> { "a", "b", "c" };
                    List<double> w = new List<double> { 100, 300, 50 };
                    for (int i = 0; i < 100; i++)
                    {
                        string ip = "203.0.113." + i;
                        OriginSelection s = Sel(ep, Origins("a", "b", "c"), Facts(clientIp: ip), seed: i);
                        Check.Equal(ids[RendezvousHasher.Pick(ip, ids, w)], s.Origin!.Identifier, ip);
                        Check.Equal(SelectionReasonEnum.Sticky, s.Reason, "reason");
                    }
                }),

                P("StickyDisabledUsesMode", "Without StickySessionEnabled, Affinity.KeySource is ignored and the mode decides", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                    ep.Affinity.KeyName = "X-User";
                    OriginSelection s = Sel(ep, Origins("a", "b"), Facts(headers: PolicyTestKit.Nvc("X-User", "u1")));
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("StickyTierOnly", "Sticky hashing only considers the active priority tier", () =>
                {
                    ApiEndpoint ep = Ep(Bind("p1", 100, 0), Bind("p2", 100, 0), Bind("backup", 100, 1));
                    ep.StickySessionEnabled = true;
                    for (int i = 0; i < 100; i++)
                    {
                        OriginSelection s = Sel(ep, Origins("p1", "p2", "backup"), Facts(clientIp: "10.1.1." + i));
                        Check.True(s.Origin!.Identifier != "backup", "backup never chosen");
                    }
                }),

                P("StickyDrainedExcluded", "A weight-0 (drained) binding never receives sticky traffic", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b", 0), Bind("c"));
                    ep.StickySessionEnabled = true;
                    for (int i = 0; i < 100; i++)
                        Check.True(Sel(ep, Origins("a", "b", "c"), Facts(clientIp: "10.2.2." + i)).Origin!.Identifier != "b", "drained origin skipped");
                }),

                P("StickyMinimalRemapOnFailure", "When one origin becomes unavailable, only its sticky clients move", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"), Bind("d"));
                    ep.StickySessionEnabled = true;
                    List<OriginServer> origins = Origins("a", "b", "c", "d");
                    Dictionary<string, string> before = new Dictionary<string, string>();
                    for (int i = 0; i < 300; i++)
                    {
                        string ip = "172.16.0." + (i % 250) + "-" + i;
                        before[ip] = Sel(ep, origins, Facts(clientIp: ip)).Origin!.Identifier;
                    }
                    origins[2].Healthy = false;
                    int moved = 0;
                    foreach (KeyValuePair<string, string> kvp in before)
                    {
                        string now = Sel(ep, origins, Facts(clientIp: kvp.Key)).Origin!.Identifier;
                        if (kvp.Value == "c")
                        {
                            Check.True(now != "c", "c clients moved");
                            moved++;
                        }
                        else Check.Equal(kvp.Value, now, "client " + kvp.Key + " stays");
                    }
                    Check.True(moved > 0, "c had clients");
                }),

                P("StickyNoKeyFallsToMode", "Sticky enabled but no key available falls through to the mode", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.StickySessionEnabled = true;
                    OriginSelection s = Sel(ep, Origins("a", "b"), Facts(clientIp: null));
                    Check.True(s.Origin != null, "selected");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, s.Reason, "reason");
                }),

                P("StickyLegacyHeaderMissingNoIpFallback", "Legacy StickySessionHeader configured but absent: no sticky (no client IP fallback)", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"));
                    ep.StickySessionEnabled = true;
                    ep.StickySessionHeader = "X-Session";
                    Check.True(OriginSelector.ResolveStickyKey(ep, Facts(clientIp: "1.2.3.4")) == null, "no key");
                    Check.Equal(SelectionReasonEnum.LoadBalancer, Sel(ep, Origins("a", "b"), Facts(clientIp: "1.2.3.4")).Reason, "reason");
                }),

                P("StickyLegacyHeaderPresent", "Legacy StickySessionHeader present: its value is the key (header name case-insensitive)", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"));
                    ep.StickySessionEnabled = true;
                    ep.StickySessionHeader = "X-Session";
                    RequestFacts f = Facts(headers: PolicyTestKit.Nvc("x-session", "sess-9"));
                    Check.Equal("sess-9", OriginSelector.ResolveStickyKey(ep, f), "key");
                    OriginSelection s = Sel(ep, Origins("a", "b", "c"), f);
                    Check.Equal(SelectionReasonEnum.Sticky, s.Reason, "reason");
                    Check.Equal(new List<string> { "a", "b", "c" }[RendezvousHasher.Pick("sess-9", new List<string> { "a", "b", "c" })], s.Origin!.Identifier, "hash of header value");
                }),

                P("StickyLegacyNoHeaderUsesClientIp", "Legacy without StickySessionHeader uses the client IP; null/empty IP gives null", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    ep.StickySessionHeader = "";
                    Check.Equal("192.0.2.5", OriginSelector.ResolveStickyKey(ep, Facts(clientIp: "192.0.2.5")), "client ip");
                    Check.True(OriginSelector.ResolveStickyKey(ep, Facts(clientIp: null)) == null, "null ip");
                    Check.True(OriginSelector.ResolveStickyKey(ep, Facts(clientIp: "")) == null, "empty ip");
                    Check.True(OriginSelector.ResolveStickyKey(ep, null) == null, "null facts");
                }),

                P("StickyKeySourceOverridesLegacyHeader", "Affinity.KeySource takes precedence over StickySessionHeader", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    ep.StickySessionHeader = "X-Session";
                    ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                    ep.Affinity.KeyName = "X-User";
                    RequestFacts f = Facts(headers: PolicyTestKit.Nvc("X-Session", "s1", "X-User", "u1"));
                    Check.Equal("u1", OriginSelector.ResolveStickyKey(ep, f), "affinity key wins");
                }),

                P("StickyKeySourceFallsBackToClientIp", "Affinity.KeySource yielding nothing falls back to the client IP", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    ep.StickySessionHeader = "X-Session";
                    ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                    ep.Affinity.KeyName = "X-User";
                    Check.Equal("198.51.100.9", OriginSelector.ResolveStickyKey(ep, Facts(headers: PolicyTestKit.Nvc("X-Session", "s1"), clientIp: "198.51.100.9")), "client ip fallback");
                    Check.True(OriginSelector.ResolveStickyKey(ep, Facts(clientIp: null)) == null, "nothing at all");
                }),

                P("StickyAffinitySelectsByKey", "Sticky with Affinity.KeySource=Header routes by the header value, independent of client IP", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"), Bind("b"), Bind("c"), Bind("d"));
                    ep.StickySessionEnabled = true;
                    ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                    ep.Affinity.KeyName = "X-User";
                    List<string> ids = new List<string> { "a", "b", "c", "d" };
                    for (int i = 0; i < 40; i++)
                    {
                        string user = "user-" + i;
                        string expected = ids[RendezvousHasher.Pick(user, ids)];
                        for (int ip = 1; ip <= 3; ip++)
                        {
                            OriginSelection s = Sel(ep, Origins("a", "b", "c", "d"), Facts(headers: PolicyTestKit.Nvc("X-User", user), clientIp: "10.9.9." + ip));
                            Check.Equal(expected, s.Origin!.Identifier, user + " from ip " + ip);
                        }
                    }
                })
            };

            // ResolveStickyKey for each Affinity.KeySource.
            string[] srcNames = new string[] { "ClientIp", "Header", "Cookie", "Query", "RouteParameter", "AuthIdentity", "Global" };
            RequestKeySourceEnum[] sources = new RequestKeySourceEnum[]
            {
                RequestKeySourceEnum.ClientIp, RequestKeySourceEnum.Header, RequestKeySourceEnum.Cookie, RequestKeySourceEnum.Query,
                RequestKeySourceEnum.RouteParameter, RequestKeySourceEnum.AuthIdentity, RequestKeySourceEnum.Global
            };
            string[] expectedKeys = new string[] { "203.0.113.50", "hdr-val", "cookie-val", "query-val", "route-val", "bob", "*" };
            for (int i = 0; i < sources.Length; i++)
            {
                RequestKeySourceEnum src = sources[i];
                string expected = expectedKeys[i];
                cases.Add(P("StickyKeySource_" + srcNames[i], "ResolveStickyKey with Affinity.KeySource=" + srcNames[i] + " returns '" + expected + "'", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    ep.Affinity.KeySource = src;
                    ep.Affinity.KeyName = " k ";
                    Check.Equal(expected, OriginSelector.ResolveStickyKey(ep, RichFacts()), "key");
                }));
                cases.Add(P("StickyKeySourceMissing_" + srcNames[i], "ResolveStickyKey with Affinity.KeySource=" + srcNames[i] + " and no value falls back to the client IP", () =>
                {
                    ApiEndpoint ep = Ep(Bind("a"));
                    ep.Affinity.KeySource = src;
                    ep.Affinity.KeyName = "missing";
                    RequestFacts f = new RequestFacts { ClientIp = "192.0.2.77" };
                    string exp = src == RequestKeySourceEnum.Global ? "*" : "192.0.2.77";
                    Check.Equal(exp, OriginSelector.ResolveStickyKey(ep, f), "fallback");
                }));
            }

            return new TestSuiteDescriptor(SelectSuiteId, "v6 Origin Selection: Pinning, Cookie, Sticky (unit)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor H(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(HashSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor C(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(CookieSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor P(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(SelectSuiteId, caseId, displayName, body);
        }

        private static List<string> Ids(params string[] ids)
        {
            return new List<string>(ids);
        }

        private static string B64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Forge(string secret, byte[] payload)
        {
            byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
            byte[] mac = HMACSHA256.HashData(key, payload);
            return B64Url(payload) + "." + B64Url(mac);
        }

        private static List<OriginServer> Origins(params string[] ids)
        {
            List<OriginServer> ret = new List<OriginServer>();
            foreach (string id in ids)
            {
                OriginServer o = new OriginServer
                {
                    Identifier = id,
                    Name = id,
                    Hostname = "127.0.0.1",
                    Port = 8000
                };
                o.Healthy = true;
                ret.Add(o);
            }
            return ret;
        }

        private static OriginBinding Bind(string id, int weight = 100, int priority = 0, string? canaryHeader = null, string? canaryValue = null)
        {
            return new OriginBinding(id)
            {
                Weight = weight,
                Priority = priority,
                CanaryHeader = canaryHeader,
                CanaryValue = canaryValue
            };
        }

        private static ApiEndpoint Ep(params OriginBinding[] bindings)
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = "ep",
                LoadBalancing = LoadBalancingMode.RoundRobin
            };
            ep.OriginBindings = new List<OriginBinding>(bindings);
            ep.OriginServers = bindings.Select(b => b.Identifier).ToList();
            return ep;
        }

        private static PinningRule Pin(RequestKeySourceEnum source, string? keyName, string origin, params string[] values)
        {
            return new PinningRule
            {
                KeySource = source,
                KeyName = keyName,
                Origin = origin,
                Values = new List<string>(values)
            };
        }

        private static RequestFacts Facts(NameValueCollection? headers = null, string? clientIp = "203.0.113.7")
        {
            return new RequestFacts
            {
                Headers = headers ?? PolicyTestKit.Nvc(),
                ClientIp = clientIp,
                PeerIp = clientIp
            };
        }

        private static RequestFacts RichFacts()
        {
            RequestFacts f = new RequestFacts
            {
                ClientIp = "203.0.113.50",
                Headers = PolicyTestKit.Nvc("k", "hdr-val", "Cookie", "k=cookie-val"),
                Query = PolicyTestKit.Nvc("k", "query-val"),
                RouteParameters = PolicyTestKit.Nvc("k", "route-val"),
                Identity = "bob"
            };
            return f;
        }

        private static OriginSelection Sel(ApiEndpoint ep, List<OriginServer> origins, RequestFacts? facts, string? cookie = null, int seed = 1)
        {
            return OriginSelector.SelectOrigin(ep, origins, facts, cookie, null, new Random(seed), Now);
        }

        #endregion
    }
}
