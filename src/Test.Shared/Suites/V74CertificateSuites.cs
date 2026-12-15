#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Acme;
    using Switchboard.Core.Certificates;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// 7.4.0: per-name certificates (<c>Certificates</c>). The unit suite covers the settings and their validation, name
    /// normalization and the pattern syntax, issuer rules, the internal CA (root, intermediate, and leaf extensions,
    /// validity, chains, name constraints), the on-demand gate (allow-list, ask URL, host hook, fail-closed, rate limit,
    /// negative cache), and the certificate manager against a real database (selection order, wildcard matching,
    /// coalescing, the certificate limit, sharing between instances, renewal, deletion, and intermediate rotation).
    /// The integration suites are in <c>V74CertificateSuites.Integration.cs</c>.
    /// </summary>
    public static partial class V74CertificateSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V74Unit_Certificates";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 per-name certificates, on-demand TLS, internal CA (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Everything is off by default; sections are never null; values are clamped; JSON round-trips", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    CertificatesSettings c = settings.Certificates;
                    Check.False(c.IsActive, "inactive by default");
                    Check.False(c.OnDemand.Enable, "on-demand off");
                    Check.False(c.InternalCa.Enable, "internal CA off");
                    Check.Equal(CertificateIssuerEnum.Acme, c.Issuer, "default issuer");
                    Check.Equal(0, c.HostNames.Count, "no names");
                    Check.Equal(300, c.CheckIntervalSeconds, "check interval");
                    Check.Equal(10000, c.OnDemand.HandshakeTimeoutMs, "handshake timeout");
                    Check.Equal(30, c.InternalCa.LeafValidityDays, "leaf validity");
                    settings.Certificates = null!;
                    Check.True(settings.Certificates != null, "null section is the defaults");
                    c.OnDemand.HandshakeTimeoutMs = 60000;
                    Check.Equal(25000, c.OnDemand.HandshakeTimeoutMs, "handshake timeout clamped below Watson's 30 s");
                    c.InternalCa.LeafValidityDays = 1000;
                    Check.Equal(397, c.InternalCa.LeafValidityDays, "leaf validity clamped to 397");
                    c.MaxCertificates = -5;
                    Check.Equal(0, c.MaxCertificates, "limit clamped to 0");
                    c.HostNames = new List<string> { " " };
                    Check.False(c.IsActive, "blank names do not activate");
                    c.HostNames = new List<string> { "a.example.com" };
                    Check.True(c.IsActive, "a name activates");

                    string json = "{\"Certificates\":{\"HostNames\":[\"shop.example.com\"],\"Issuer\":\"Internal\",\"IssuerRules\":[{\"Pattern\":\"*.internal\",\"Issuer\":\"Internal\"}],"
                        + "\"OnDemand\":{\"Enable\":true,\"AskUrl\":\"http://ask/check\",\"AllowedNames\":[\"*.localtest.me\"]},\"InternalCa\":{\"Enable\":true,\"PermittedNames\":[\"localtest.me\"]}}}";
                    SwitchboardSettings parsed = JsonSerializer.Deserialize<SwitchboardSettings>(json)!;
                    Check.Equal(CertificateIssuerEnum.Internal, parsed.Certificates.Issuer, "issuer from JSON");
                    Check.Equal("*.internal", parsed.Certificates.IssuerRules[0].Pattern, "rule");
                    Check.True(parsed.Certificates.OnDemand.Enable, "on-demand from JSON");
                    Check.Equal("http://ask/check", parsed.Certificates.OnDemand.AskUrl, "ask URL");
                    Check.True(parsed.Certificates.InternalCa.Enable, "CA from JSON");
                    string written = JsonSerializer.Serialize(parsed.Certificates);
                    Check.Contains(written, "\"Issuer\":\"Internal\"", "issuer written as text");
                    Check.False(written.Contains("IsActive", StringComparison.Ordinal), "IsActive is not serialized");
                }),

                PolicyTestKit.Case(s, "Names", "Names are normalized (case, trailing dot, brackets, IPv4-mapped IPv6); host names, wildcards, and IPs are told apart", () =>
                {
                    Check.Equal("shop.example.com", CertificateNames.Normalize(" Shop.Example.COM. "), "lowercase, no trailing dot");
                    Check.Equal("::1", CertificateNames.Normalize("[::1]"), "brackets dropped");
                    Check.Equal("127.0.0.1", CertificateNames.Normalize("::ffff:127.0.0.1"), "IPv4-mapped is IPv4");
                    Check.Equal("", CertificateNames.Normalize(null), "null is empty");
                    Check.True(CertificateNames.IsValidHostName("localhost"), "single label");
                    Check.True(CertificateNames.IsValidHostName("a-b.example.com"), "hyphen");
                    Check.False(CertificateNames.IsValidHostName("-a.example.com"), "leading hyphen");
                    Check.False(CertificateNames.IsValidHostName("a..b"), "empty label");
                    Check.False(CertificateNames.IsValidHostName("a b.com"), "space");
                    Check.False(CertificateNames.IsValidHostName("10.0.0.1"), "an IP is not a host name");
                    Check.True(CertificateNames.IsWildcard("*.example.com"), "wildcard");
                    Check.False(CertificateNames.IsWildcard("*.*.example.com"), "double wildcard");
                    Check.False(CertificateNames.IsWildcard("a.*.example.com"), "inner wildcard");
                    Check.True(CertificateNames.IsIpAddress("10.0.0.1"), "IPv4");
                    Check.True(CertificateNames.IsIpAddress("::1"), "IPv6");
                    Check.False(CertificateNames.IsIpAddress("1"), "inet_aton short forms are not IPs");
                    Check.Equal("*.example.com", CertificateNames.WildcardFor("shop.example.com"), "wildcard for a name");
                    Check.Equal("*.b.example.com", CertificateNames.WildcardFor("a.b.example.com"), "one label only");
                    Check.True(CertificateNames.WildcardFor("localhost") == null, "none for a single label");
                    Check.True(CertificateNames.WildcardFor("10.0.0.1") == null, "none for an IP");
                }),

                PolicyTestKit.Case(s, "Patterns", "Patterns match exact names, *.suffix at any depth (not the suffix), IP, single IPs, and CIDR blocks; invalid patterns are reported", () =>
                {
                    Check.True(CertificateNames.Matches("shop.example.com", "Shop.Example.com"), "exact, any case");
                    Check.False(CertificateNames.Matches("x.shop.example.com", "shop.example.com"), "exact does not cover subdomains");
                    Check.True(CertificateNames.Matches("a.internal", "*.internal"), "one level");
                    Check.True(CertificateNames.Matches("a.b.internal", "*.internal"), "any depth");
                    Check.False(CertificateNames.Matches("internal", "*.internal"), "not the suffix itself");
                    Check.False(CertificateNames.Matches("xinternal", "*.internal"), "label boundary");
                    Check.True(CertificateNames.Matches("*.a.internal", "*.internal"), "a wildcard name under the suffix");
                    Check.True(CertificateNames.Matches("192.0.2.4", "IP"), "IP matches any address");
                    Check.True(CertificateNames.Matches("::1", "ip"), "IP is case-insensitive");
                    Check.False(CertificateNames.Matches("example.com", "IP"), "IP does not match names");
                    Check.True(CertificateNames.Matches("10.1.2.3", "10.0.0.0/8"), "CIDR");
                    Check.False(CertificateNames.Matches("11.1.2.3", "10.0.0.0/8"), "outside the block");
                    Check.True(CertificateNames.Matches("127.0.0.1", "127.0.0.1"), "single IP");
                    Check.True(CertificateNames.TryValidatePattern("*.localtest.me", out _), "valid wildcard");
                    Check.True(CertificateNames.TryValidatePattern("fd00::/8", out _), "valid IPv6 CIDR");
                    Check.False(CertificateNames.TryValidatePattern("10.0.0.0/33", out string? cidrError), "invalid CIDR");
                    Check.Contains(cidrError!, "CIDR", "CIDR error");
                    Check.False(CertificateNames.TryValidatePattern("a b", out _), "invalid name");
                    Check.False(CertificateNames.TryValidatePattern(" ", out _), "blank");
                }),

                PolicyTestKit.Case(s, "IssuerRules", "The first matching rule decides the issuer; otherwise Certificates.Issuer", () =>
                {
                    CertificatesSettings c = new CertificatesSettings();
                    c.IssuerRules.Add(new CertificateIssuerRule("*.internal", CertificateIssuerEnum.Internal));
                    c.IssuerRules.Add(new CertificateIssuerRule("IP", CertificateIssuerEnum.Internal));
                    c.IssuerRules.Add(new CertificateIssuerRule("special.internal", CertificateIssuerEnum.Acme));
                    Check.Equal(CertificateIssuerEnum.Internal, CertificateNames.IssuerFor("a.internal", c), "wildcard rule");
                    Check.Equal(CertificateIssuerEnum.Internal, CertificateNames.IssuerFor("special.internal", c), "first match wins");
                    Check.Equal(CertificateIssuerEnum.Internal, CertificateNames.IssuerFor("10.0.0.5", c), "IP rule");
                    Check.Equal(CertificateIssuerEnum.Acme, CertificateNames.IssuerFor("shop.example.com", c), "default");
                    c.Issuer = CertificateIssuerEnum.Internal;
                    Check.Equal(CertificateIssuerEnum.Internal, CertificateNames.IssuerFor("shop.example.com", c), "changed default");
                    Check.True(new CertificateIssuerRule().Issuer == CertificateIssuerEnum.Internal, "a rule defaults to Internal");
                }),

                PolicyTestKit.Case(s, "Validation", "The validator reports invalid names, patterns, URLs, and CA names as errors, and unusable issuers and ungated on-demand as warnings", () =>
                {
                    Check.Equal(0, CertificatesSettingsValidator.Validate(new CertificatesSettings(), new AcmeSettings()).Count, "defaults are clean");
                    Check.Equal(0, CertificatesSettingsValidator.Validate(null, null).Count, "null is clean");

                    CertificatesSettings c = new CertificatesSettings();
                    c.HostNames = new List<string> { "bad name", "shop.example.com", "*.example.com", "10.0.0.1", "app.internal" };
                    c.IssuerRules.Add(new CertificateIssuerRule("a b", CertificateIssuerEnum.Internal));
                    c.IssuerRules.Add(new CertificateIssuerRule("*.internal", CertificateIssuerEnum.Internal));
                    c.OnDemand.Enable = true;
                    c.OnDemand.AskUrl = "ftp://ask";
                    c.OnDemand.AllowedNames = new List<string> { "10.0.0.0/99" };
                    c.InternalCa.PermittedNames = new List<string> { "bad name" };
                    c.InternalCa.Name = new string('x', 61);
                    List<ListenerValidationIssue> issues = CertificatesSettingsValidator.Validate(c, new AcmeSettings());
                    string all = String.Join("\n", issues.Select(i => (i.IsWarning ? "W " : "E ") + i.Code + " " + i.Message));
                    Check.Contains(all, "E InvalidCertificateSettings Certificates.HostNames: 'bad name'", "bad host name");
                    Check.Contains(all, "E InvalidCertificateSettings Certificates.IssuerRules[0].Pattern", "bad rule pattern");
                    Check.Contains(all, "E InvalidCertificateSettings Certificates.OnDemand.AskUrl", "bad ask URL");
                    Check.Contains(all, "E InvalidCertificateSettings Certificates.OnDemand.AllowedNames", "bad allowed name");
                    Check.Contains(all, "E InvalidCertificateSettings Certificates.InternalCa.PermittedNames", "bad permitted name");
                    Check.Contains(all, "E InvalidCertificateSettings Certificates.InternalCa.Name", "long CA name");
                    Check.Contains(all, "E CertificateInternalCaDisabled Certificates.HostNames: 'app.internal'", "internal name without the CA");
                    Check.Contains(all, "W CertificateNameNotCertifiable Certificates.HostNames: ACME services do not issue for '10.0.0.1'", "IP to ACME");
                    Check.Contains(all, "W CertificateNameNotCertifiable Certificates.HostNames: the wildcard '*.example.com' needs Acme.ChallengeType Dns01", "wildcard with HTTP-01");
                    Check.Contains(all, "W CertificateAcmeDisabled", "ACME names without ACME");

                    CertificatesSettings ungated = new CertificatesSettings();
                    ungated.OnDemand.Enable = true;
                    List<ListenerValidationIssue> u = CertificatesSettingsValidator.Validate(ungated, new AcmeSettings());
                    Check.True(u.Any(i => i.Code == CertificatesSettingsValidator.CodeOnDemandUngated && i.IsWarning && i.Message.Contains("nothing is issued", StringComparison.Ordinal)), "ungated on-demand warns");
                    Check.False(CertificatesSettingsValidator.Validate(ungated, new AcmeSettings(), hostGate: true).Any(i => i.Code == CertificatesSettingsValidator.CodeOnDemandUngated), "the host hook is a gate");
                    Check.True(u.All(i => i.IsWarning), "only warnings");

                    CertificatesSettings outside = new CertificatesSettings();
                    outside.InternalCa.Enable = true;
                    outside.Issuer = CertificateIssuerEnum.Internal;
                    outside.InternalCa.PermittedNames = new List<string> { "internal" };
                    outside.HostNames = new List<string> { "shop.example.com" };
                    Check.True(CertificatesSettingsValidator.Validate(outside, new AcmeSettings()).Any(i => !i.IsWarning && i.Message.Contains("outside Certificates.InternalCa.PermittedNames", StringComparison.Ordinal)), "outside the name constraints");
                }),

                PolicyTestKit.Case(s, "CaChain", "Root, intermediate, and leaf have the right constraints, key usages, identifiers, SANs, and validity, and the leaf chains to the root", () =>
                {
                    DateTime now = DateTime.UtcNow;
                    using X509Certificate2 root = InternalCertificateAuthority.CreateRoot("Test Root", 3650, now);
                    using X509Certificate2 intermediate = InternalCertificateAuthority.CreateIntermediate(root, "Test Intermediate", 365, null, now);
                    byte[] pfx = InternalCertificateAuthority.IssueServerCertificate(intermediate, new List<string> { "shop.localtest.me", "*.apps.localtest.me", "127.0.0.1", "::1" }, 30, now);
                    using X509Certificate2 leaf = AcmeCertificates.Load(pfx);
                    List<X509Certificate2> sent = AcmeCertificates.Intermediates(pfx);

                    X509BasicConstraintsExtension rootBc = root.Extensions.OfType<X509BasicConstraintsExtension>().Single();
                    Check.True(rootBc.CertificateAuthority && rootBc.HasPathLengthConstraint && rootBc.PathLengthConstraint == 1 && rootBc.Critical, "root: CA, path length 1, critical");
                    X509KeyUsageExtension rootKu = root.Extensions.OfType<X509KeyUsageExtension>().Single();
                    Check.True(rootKu.Critical && rootKu.KeyUsages == (X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign), "root key usage");
                    Check.Equal("ECDsa", root.GetECDsaPublicKey()!.SignatureAlgorithm, "root key type");
                    Check.Equal(384, root.GetECDsaPublicKey()!.KeySize, "root P-384");
                    Check.True(root.NotAfter.ToUniversalTime() > now.AddDays(3600), "root lifetime");

                    X509BasicConstraintsExtension interBc = intermediate.Extensions.OfType<X509BasicConstraintsExtension>().Single();
                    Check.True(interBc.CertificateAuthority && interBc.HasPathLengthConstraint && interBc.PathLengthConstraint == 0 && interBc.Critical, "intermediate: CA, path length 0, critical");
                    Check.True(intermediate.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages == (X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign), "intermediate key usage");
                    Check.True(intermediate.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().Any(), "intermediate AKI");
                    Check.True(intermediate.Extensions[InternalCertificateAuthority.NameConstraintsOid] == null, "no name constraints without PermittedNames");
                    Check.Equal(root.Subject, intermediate.Issuer, "intermediate issued by the root");

                    X509BasicConstraintsExtension leafBc = leaf.Extensions.OfType<X509BasicConstraintsExtension>().Single();
                    Check.True(!leafBc.CertificateAuthority && leafBc.Critical, "leaf: not a CA, critical");
                    X509KeyUsageExtension leafKu = leaf.Extensions.OfType<X509KeyUsageExtension>().Single();
                    Check.True(leafKu.Critical && leafKu.KeyUsages == X509KeyUsageFlags.DigitalSignature, "leaf key usage");
                    X509EnhancedKeyUsageExtension eku = leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single();
                    Check.True(eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == InternalCertificateAuthority.ServerAuthOid), "server authentication");
                    X509SubjectAlternativeNameExtension san = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
                    Check.Equal("shop.localtest.me,*.apps.localtest.me", String.Join(",", san.EnumerateDnsNames()), "DNS SANs");
                    Check.Equal("127.0.0.1,::1", String.Join(",", san.EnumerateIPAddresses().Select(a => a.ToString())), "IP SANs");
                    Check.Equal("CN=shop.localtest.me", leaf.Subject, "common name");
                    Check.True(leaf.HasPrivateKey, "leaf carries its key");
                    Check.Equal(intermediate.Subject, leaf.Issuer, "leaf issued by the intermediate");
                    Check.True(leaf.NotBefore.ToUniversalTime() <= now && leaf.NotBefore.ToUniversalTime() >= now.AddMinutes(-6), "backdated five minutes");
                    Check.True(Math.Abs((leaf.NotAfter - leaf.NotBefore).TotalDays - 30) < 0.01, "30 days");
                    Check.Equal(16, leaf.GetSerialNumber().Length, "128-bit serial");
                    Check.Equal(1, sent.Count, "the PKCS#12 carries the intermediate");
                    Check.Equal(intermediate.Thumbprint, sent[0].Thumbprint, "the intermediate itself");

                    Check.True(ChainsTo(leaf, root, sent, out string status), "chain validates: " + status);
                    using X509Certificate2 otherRoot = InternalCertificateAuthority.CreateRoot("Other Root", 3650, now);
                    Check.False(ChainsTo(leaf, otherRoot, sent, out _), "not to another root");

                    byte[] capped = InternalCertificateAuthority.IssueServerCertificate(intermediate, new List<string> { "a.localtest.me" }, 397, now.AddDays(300));
                    using X509Certificate2 cappedLeaf = AcmeCertificates.Load(capped);
                    Check.True(cappedLeaf.NotAfter <= intermediate.NotAfter, "never past the intermediate");
                    Check.Throws<ArgumentException>(() => InternalCertificateAuthority.IssueServerCertificate(intermediate, new List<string> { "bad name" }, 30, now), "invalid name refused");
                    foreach (X509Certificate2 c in sent) c.Dispose();
                }),

                PolicyTestKit.Case(s, "NameConstraints", "PermittedNames become critical name constraints on the intermediate; Permits follows RFC 5280 per name type", () =>
                {
                    DateTime now = DateTime.UtcNow;
                    using X509Certificate2 root = InternalCertificateAuthority.CreateRoot("Test Root", 3650, now);
                    List<string> permitted = new List<string> { "*.localtest.me", ".internal", "localhost", "127.0.0.0/8", "::1" };
                    using X509Certificate2 intermediate = InternalCertificateAuthority.CreateIntermediate(root, "Constrained", 365, permitted, now);
                    X509Extension? nc = intermediate.Extensions[InternalCertificateAuthority.NameConstraintsOid];
                    Check.True(nc != null && nc.Critical, "critical name constraints");

                    Check.True(InternalCertificateAuthority.Permits(new[] { "shop.localtest.me", "localtest.me", "a.b.internal", "localhost", "127.0.0.9", "::1" }, permitted, out _), "inside");
                    Check.False(InternalCertificateAuthority.Permits(new[] { "example.com" }, permitted, out string? refused), "outside DNS");
                    Check.Equal("example.com", refused, "names the refused name");
                    Check.False(InternalCertificateAuthority.Permits(new[] { "10.0.0.1" }, permitted, out _), "outside IP");
                    Check.True(InternalCertificateAuthority.Permits(new[] { "10.0.0.1" }, new List<string> { "internal" }, out _), "IPs are unconstrained when only DNS suffixes are listed");
                    Check.True(InternalCertificateAuthority.Permits(new[] { "anything.example" }, new List<string>(), out _), "an empty list permits everything");

                    byte[] pfx = InternalCertificateAuthority.IssueServerCertificate(intermediate, new List<string> { "shop.localtest.me", "127.0.0.1" }, 30, now);
                    using X509Certificate2 leaf = AcmeCertificates.Load(pfx);
                    List<X509Certificate2> sent = AcmeCertificates.Intermediates(pfx);
                    Check.True(ChainsTo(leaf, root, sent, out string status), "a permitted leaf validates: " + status);
                    foreach (X509Certificate2 c in sent) c.Dispose();

                    Check.True(InternalCertificateAuthority.TryNormalizePermittedName("*.Example.com", out string n1) && n1 == "example.com", "wildcard form normalized");
                    Check.True(InternalCertificateAuthority.TryNormalizePermittedName("10.1.2.3/8", out string n2) && n2 == "10.0.0.0/8", "CIDR normalized");
                    Check.False(InternalCertificateAuthority.TryNormalizePermittedName("a b", out _), "invalid");
                }),

                PolicyTestKit.AsyncCase(s, "GateUngated", "Without a gate only names an issuer rule sends to the internal CA pass; refusals are cached", async () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    CertificatesSettings c = new CertificatesSettings();
                    c.OnDemand.Enable = true;
                    c.OnDemand.RefusedCacheSeconds = 60;
                    using (OnDemandTlsGate gate = new OnDemandTlsGate(c, null, clock.Func()))
                    {
                        Check.False(gate.HasGate, "no gate");
                        Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("a.localtest.me", CancellationToken.None)).Result, "refused without a rule");
                        Check.Equal(OnDemandGateResultEnum.NegativeCached, (await gate.CheckAsync("a.localtest.me", CancellationToken.None)).Result, "cached refusal");
                        clock.Advance(61);
                        Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("a.localtest.me", CancellationToken.None)).Result, "asked again after the cache entry expires");
                    }
                    c.IssuerRules.Add(new CertificateIssuerRule("*.localtest.me", CertificateIssuerEnum.Internal));
                    using (OnDemandTlsGate gate = new OnDemandTlsGate(c, null, clock.Func()))
                    {
                        Check.Equal(OnDemandGateResultEnum.Allowed, (await gate.CheckAsync("b.localtest.me", CancellationToken.None)).Result, "internal rule allows");
                        Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("shop.example.com", CancellationToken.None)).Result, "others refused");
                    }
                    c.IssuerRules[0].Issuer = CertificateIssuerEnum.Acme;
                    using (OnDemandTlsGate gate = new OnDemandTlsGate(c, null, clock.Func()))
                    {
                        Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("c.localtest.me", CancellationToken.None)).Result, "an ACME rule is no gate");
                    }
                }),

                PolicyTestKit.AsyncCase(s, "GateAsk", "Every configured gate must allow: allow-list, ask URL (only 200 allows; errors and timeouts refuse), and the host hook (exceptions refuse)", async () =>
                {
                    List<string> asked = new List<string>();
                    StubHandler handler = new StubHandler(req =>
                    {
                        asked.Add(req.RequestUri!.ToString());
                        string domain = req.RequestUri!.Query;
                        if (domain.Contains("ok.", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.OK);
                        if (domain.Contains("boom.", StringComparison.Ordinal)) throw new HttpRequestException("down");
                        if (domain.Contains("slow.", StringComparison.Ordinal)) { Thread.Sleep(600); return new HttpResponseMessage(HttpStatusCode.OK); }
                        return new HttpResponseMessage(HttpStatusCode.Forbidden);
                    });
                    using HttpClient http = new HttpClient(handler);
                    CertificatesSettings c = new CertificatesSettings();
                    c.OnDemand.Enable = true;
                    c.OnDemand.AskUrl = "http://ask.test/check?token=1";
                    c.OnDemand.AskTimeoutMs = 300;
                    c.OnDemand.AllowedNames = new List<string> { "*.localtest.me" };
                    bool hookAnswer = true;
                    Func<string, CancellationToken, Task<bool>> hook = (name, ct) =>
                    {
                        if (name.StartsWith("throw.", StringComparison.Ordinal)) throw new InvalidOperationException("hook");
                        return Task.FromResult(hookAnswer);
                    };
                    using OnDemandTlsGate gate = new OnDemandTlsGate(c, hook, null, http);
                    Check.True(gate.HasGate, "gated");
                    Check.Equal(OnDemandGateResultEnum.Allowed, (await gate.CheckAsync("ok.localtest.me", CancellationToken.None)).Result, "all allow");
                    Check.Equal("http://ask.test/check?token=1&domain=ok.localtest.me", asked.Last(), "ask URL appends domain with &");
                    OnDemandGateDecision outside = await gate.CheckAsync("ok.example.com", CancellationToken.None);
                    Check.Equal(OnDemandGateResultEnum.Refused, outside.Result, "allow-list refuses first");
                    Check.Contains(outside.Reason!, "AllowedNames", "reason names the allow-list");
                    Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("no.localtest.me", CancellationToken.None)).Result, "ask 403 refuses");
                    Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("boom.localtest.me", CancellationToken.None)).Result, "ask error refuses");
                    OnDemandGateDecision slow = await gate.CheckAsync("slow.localtest.me", CancellationToken.None);
                    Check.Equal(OnDemandGateResultEnum.Refused, slow.Result, "ask timeout refuses");
                    Check.Contains(slow.Reason!, "AskTimeoutMs", "timeout reason");
                    hookAnswer = false;
                    Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("ok2.ok.localtest.me", CancellationToken.None)).Result, "hook false refuses");
                    hookAnswer = true;
                    Check.Equal(OnDemandGateResultEnum.Refused, (await gate.CheckAsync("throw.ok.localtest.me", CancellationToken.None)).Result, "hook exception refuses");
                    gate.Forget("no.localtest.me");
                    Check.False(gate.IsNegativeCached("no.localtest.me"), "forgotten");
                    Check.True(gate.IsNegativeCached("boom.localtest.me"), "refusal cached");
                }),

                PolicyTestKit.Case(s, "GateRate", "The per-minute allowance resets each minute; failures are cached for FailureCacheSeconds; the negative cache is bounded", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    CertificatesSettings c = new CertificatesSettings();
                    c.OnDemand.MaxIssuancesPerMinute = 3;
                    c.OnDemand.FailureCacheSeconds = 10;
                    clock.Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
                    using OnDemandTlsGate gate = new OnDemandTlsGate(c, null, clock.Func());
                    Check.True(gate.TryTakeRateSlot() && gate.TryTakeRateSlot() && gate.TryTakeRateSlot(), "three allowed");
                    Check.False(gate.TryTakeRateSlot(), "fourth refused");
                    clock.Advance(60);
                    Check.True(gate.TryTakeRateSlot(), "next minute");
                    gate.RememberFailure("f.localtest.me");
                    Check.True(gate.IsNegativeCached("f.localtest.me"), "failure cached");
                    clock.Advance(11);
                    Check.False(gate.IsNegativeCached("f.localtest.me"), "failure expired");
                    for (int i = 0; i < OnDemandTlsGate.MaxNegativeEntries + 50; i++) gate.RememberFailure("n" + i + ".localtest.me");
                    Check.True(gate.NegativeCount <= OnDemandTlsGate.MaxNegativeEntries, "bounded");
                }),

                PolicyTestKit.AsyncCase(s, "ManagerSelection", "Selection order: exact name, then a wildcard (one label), then the listener's own certificate; expired certificates are skipped", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "shop.localtest.me", "*.localtest.me", "127.0.0.2" };
                    });
                    await rig.Manager.InitializeAsync();
                    Check.Equal(3, (await rig.Db.Client.TlsCertificates.ReadAllAsync()).Count, "configured names issued at start");
                    Check.Equal("CN=shop.localtest.me", await rig.SubjectAsync("SHOP.localtest.me."), "exact");
                    Check.Equal("CN=*.localtest.me", await rig.SubjectAsync("other.localtest.me"), "wildcard");
                    Check.Equal("(default)", await rig.SubjectAsync("a.b.localtest.me"), "a wildcard covers one label");
                    Check.Equal("(default)", await rig.SubjectAsync("example.com"), "unknown name");
                    Check.Equal("CN=127.0.0.2", await rig.SubjectAsync("", IPAddress.Parse("127.0.0.2")), "no SNI: the local IP");
                    Check.Equal("CN=127.0.0.2", await rig.SubjectAsync("", IPAddress.Parse("::ffff:127.0.0.2")), "IPv4-mapped local IP");
                    TlsStatus status = rig.Manager.Status();
                    Check.True(status.ExactSelections >= 1, "exact counted");
                    Check.True(status.WildcardSelections >= 1 && status.DefaultSelections >= 2, "wildcard and default counted");
                    Check.Equal(0, status.PendingHostNames.Count, "nothing pending");
                    Check.True(status.InternalCa.RootSha256 != null && status.InternalCa.IntermediateSubject != null, "CA status");

                    rig.Clock.Advance(TimeSpan.FromDays(31));
                    Check.Equal("(default)", await rig.SubjectAsync("shop.localtest.me"), "expired certificates are not served");
                }),

                PolicyTestKit.AsyncCase(s, "ManagerStorage", "Keys are stored encrypted; the root is shared by instances on one database; one instance serves what another stored", async () =>
                {
                    await using ManagerRig a = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "shop.localtest.me" };
                    });
                    await a.Manager.InitializeAsync();
                    TlsCertificateRecord stored = (await a.Db.Client.TlsCertificates.GetAsync("shop.localtest.me"))!;
                    Check.False(stored.EncryptedPfx.Contains("MII", StringComparison.Ordinal), "the PKCS#12 is not stored in the clear");
                    Check.False(JsonSerializer.Serialize(stored).Contains(stored.EncryptedPfx, StringComparison.Ordinal), "the key material is never serialized");
                    AcmeRecord rootRecord = (await a.Db.Client.AcmeRecords.GetAsync(CertificateManager.RootRecordId))!;
                    Check.False(rootRecord.Value.Contains("MII", StringComparison.Ordinal), "the root key is encrypted");

                    using CertificateManager b = a.Second(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                    });
                    await b.InitializeAsync();
                    Check.Equal(a.Manager.Root!.Thumbprint, b.Root!.Thumbprint, "one root for both instances");
                    SslStreamCertificateContext? ctx = await b.SelectAsync("shop.localtest.me", null, CancellationToken.None);
                    Check.True(ctx != null && ctx.TargetCertificate.Subject == "CN=shop.localtest.me", "the second instance serves the stored certificate");

                    using CertificateManager wrongKey = a.Second(c =>
                    {
                        c.InternalCa.Enable = false;
                        c.HostNames = new List<string> { "x.example.com" };
                    }, cipherFill: 0x22);
                    await wrongKey.InitializeAsync();
                    Check.True(await wrongKey.SelectAsync("shop.localtest.me", null, CancellationToken.None) == null, "another key cannot read it (served nothing, no exception)");
                }),

                PolicyTestKit.AsyncCase(s, "OnDemandCoalescing", "Concurrent handshakes for one new name share one issuance; the next handshake is a cache hit", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.OnDemand.Enable = true;
                        c.IssuerRules.Add(new CertificateIssuerRule("*.localtest.me", CertificateIssuerEnum.Internal));
                    });
                    await rig.Manager.InitializeAsync();
                    Task<SslStreamCertificateContext?>[] handshakes = Enumerable.Range(0, 20)
                        .Select(_ => rig.Manager.SelectAsync("new.localtest.me", null, CancellationToken.None).AsTask())
                        .ToArray();
                    SslStreamCertificateContext?[] results = await Task.WhenAll(handshakes);
                    Check.True(results.All(r => r != null), "every handshake got the certificate");
                    Check.Equal(1, results.Select(r => r!.TargetCertificate.Thumbprint).Distinct().Count(), "one certificate");
                    TlsStatus status = rig.Manager.Status();
                    Check.Equal(1L, status.OnDemand.Issued, "issued once");
                    Check.Equal(20L, status.OnDemandSelections, "every handshake counted as on-demand");
                    await rig.Manager.SelectAsync("new.localtest.me", null, CancellationToken.None);
                    Check.Equal(1L, rig.Manager.Status().ExactSelections, "then a cache hit");
                    TlsCertificateRecord record = (await rig.Db.Client.TlsCertificates.GetAsync("new.localtest.me"))!;
                    Check.Equal(CertificateSourceEnum.OnDemand, record.Source, "stored as on-demand");
                    Check.Equal(CertificateIssuerEnum.Internal, record.Issuer, "from the internal CA");

                    Check.True(await rig.Manager.SelectAsync("shop.example.com", null, CancellationToken.None) == null, "a name no rule allows gets the default");
                    Check.True(await rig.Manager.SelectAsync("shop.example.com", null, CancellationToken.None) == null, "again");
                    TlsStatus after = rig.Manager.Status();
                    Check.Equal(1L, after.OnDemand.Refused, "refused once");
                    Check.Equal(1L, after.OnDemand.NegativeCacheHits, "then served from the negative cache");
                }),

                PolicyTestKit.AsyncCase(s, "OnDemandSkipsListenerNames", "On-demand TLS does not issue for a name the listener's own certificate already covers (exact or wildcard); other names are issued", async () =>
                {
                    DateTime now = DateTime.UtcNow;
                    using X509Certificate2 root = InternalCertificateAuthority.CreateRoot("Listener Root", 3650, now);
                    using X509Certificate2 inter = InternalCertificateAuthority.CreateIntermediate(root, "Listener Intermediate", 365, null, now);
                    X509Certificate2 own = AcmeCertificates.Load(InternalCertificateAuthority.IssueServerCertificate(inter, new List<string> { "www.localtest.me", "*.static.localtest.me" }, 30, now));
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.OnDemand.Enable = true;
                        c.IssuerRules.Add(new CertificateIssuerRule("*.localtest.me", CertificateIssuerEnum.Internal));
                    }, settings =>
                    {
                        HttpListenerSettings tls = new HttpListenerSettings("tls", "*", 18443, true);
                        tls.Ssl.PfxCertificateFile = "./own.pfx";
                        tls.Ssl.SslCertificate = own;
                        settings.Listeners.Http.Add(tls);
                    });
                    await rig.Manager.InitializeAsync();
                    Check.True(await rig.Manager.SelectAsync("WWW.localtest.me", null, CancellationToken.None) == null, "exact name on the listener certificate: served by it");
                    Check.True(await rig.Manager.SelectAsync("a.static.localtest.me", null, CancellationToken.None) == null, "wildcard on the listener certificate: served by it");
                    Check.Equal(0L, rig.Manager.Status().OnDemand.Issued, "nothing issued for them");
                    Check.True(await rig.Manager.SelectAsync("other.localtest.me", null, CancellationToken.None) != null, "another name is issued");
                    Check.Equal(1L, rig.Manager.Status().OnDemand.Issued, "one issued");
                }),

                PolicyTestKit.AsyncCase(s, "OnDemandLimits", "MaxIssuancesPerMinute defers issuance; MaxCertificates evicts the least recently used on-demand certificate and never a configured one", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.OnDemand.Enable = true;
                        c.OnDemand.MaxIssuancesPerMinute = 2;
                        c.MaxCertificates = 3;
                        c.HostNames = new List<string> { "fixed.localtest.me" };
                        c.IssuerRules.Add(new CertificateIssuerRule("*.localtest.me", CertificateIssuerEnum.Internal));
                    });
                    await rig.Manager.InitializeAsync();
                    rig.Clock.AlignToMinute();
                    Check.True(await rig.Manager.SelectAsync("a.localtest.me", null, CancellationToken.None) != null, "first");
                    rig.Clock.Advance(TimeSpan.FromSeconds(1));
                    Check.True(await rig.Manager.SelectAsync("b.localtest.me", null, CancellationToken.None) != null, "second");
                    rig.Clock.Advance(TimeSpan.FromSeconds(1));
                    Check.True(await rig.Manager.SelectAsync("c.localtest.me", null, CancellationToken.None) == null, "third deferred by the rate limit");
                    Check.Equal(1L, rig.Manager.Status().OnDemand.RateLimited, "rate limited counted");
                    rig.Clock.Advance(TimeSpan.FromSeconds(61));
                    await rig.Manager.SelectAsync("b.localtest.me", null, CancellationToken.None);
                    rig.Clock.Advance(TimeSpan.FromSeconds(1));
                    Check.True(await rig.Manager.SelectAsync("c.localtest.me", null, CancellationToken.None) != null, "issued next minute");
                    List<string> names = (await rig.Db.Client.TlsCertificates.ReadAllAsync()).Select(r => r.Name).OrderBy(n => n).ToList();
                    Check.Equal("b.localtest.me,c.localtest.me,fixed.localtest.me", String.Join(",", names), "a (used least recently) was evicted; the configured name stays");
                }),

                PolicyTestKit.AsyncCase(s, "RenewDelete", "Renew replaces the certificate and serves it at once; delete stops serving it; the check reissues configured names and renews due ones", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "shop.localtest.me" };
                    });
                    await rig.Manager.InitializeAsync();
                    string first = (await rig.Manager.SelectAsync("shop.localtest.me", null, CancellationToken.None))!.TargetCertificate.Thumbprint;
                    TlsCertificateRecord renewed = (await rig.Manager.RenewAsync("Shop.localtest.me"))!;
                    Check.False(String.Equals(first, renewed.Thumbprint, StringComparison.Ordinal), "a new certificate");
                    Check.Equal(renewed.Thumbprint, (await rig.Manager.SelectAsync("shop.localtest.me", null, CancellationToken.None))!.TargetCertificate.Thumbprint, "served at once");
                    Check.True(await rig.Manager.RenewAsync("nothing.localtest.me") == null, "renewing an unknown name is null");

                    Check.True(await rig.Manager.DeleteAsync("shop.localtest.me"), "deleted");
                    Check.True(await rig.Manager.SelectAsync("shop.localtest.me", null, CancellationToken.None) == null, "no longer served");
                    Check.False(await rig.Manager.DeleteAsync("shop.localtest.me"), "already gone");
                    Check.True(await rig.Manager.CheckAsync(), "check ran cleanly");
                    Check.True(await rig.Manager.SelectAsync("shop.localtest.me", null, CancellationToken.None) != null, "configured name reissued by the check");

                    string before = (await rig.Db.Client.TlsCertificates.GetAsync("shop.localtest.me"))!.Thumbprint;
                    rig.Clock.Advance(TimeSpan.FromDays(21));
                    await rig.Manager.CheckAsync();
                    string after = (await rig.Db.Client.TlsCertificates.GetAsync("shop.localtest.me"))!.Thumbprint;
                    Check.False(String.Equals(before, after, StringComparison.Ordinal), "renewed when a third of the lifetime is left");
                }),

                PolicyTestKit.AsyncCase(s, "IntermediateRotation", "The intermediate is replaced when a third of its lifetime is left; the root stays; leaves keep chaining to the root", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.InternalCa.IntermediateValidityDays = 30;
                        c.InternalCa.LeafValidityDays = 7;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = new List<string> { "shop.localtest.me" };
                    });
                    await rig.Manager.InitializeAsync();
                    string root = rig.Manager.Root!.Thumbprint;
                    string firstIntermediate = rig.Manager.Intermediate!.Thumbprint;
                    rig.Clock.Advance(TimeSpan.FromDays(21));
                    await rig.Manager.CheckAsync();
                    Check.Equal(root, rig.Manager.Root!.Thumbprint, "same root");
                    Check.False(String.Equals(firstIntermediate, rig.Manager.Intermediate!.Thumbprint, StringComparison.Ordinal), "new intermediate");
                    SslStreamCertificateContext ctx = (await rig.Manager.SelectAsync("shop.localtest.me", null, CancellationToken.None))!;
                    Check.Equal(rig.Manager.Intermediate!.Subject, ctx.TargetCertificate.Issuer, "the renewed leaf comes from the new intermediate");
                }),

                PolicyTestKit.AsyncCase(s, "DefaultCertificates", "TLS listeners without a certificate get an internal default for localhost, loopback, and their host name; the selector is installed only on TLS listeners", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c => c.InternalCa.Enable = true, settings =>
                    {
                        settings.Listeners.Http.Add(new HttpListenerSettings("tls", "app.localtest.me", 18443, true));
                        settings.Listeners.Http.Add(new HttpListenerSettings("plain", "127.0.0.1", 18080, false));
                    });
                    await rig.Manager.InitializeAsync();
                    HttpListenerSettings tls = rig.Settings.Listeners.Http.First(l => l.Id == "tls");
                    HttpListenerSettings plain = rig.Settings.Listeners.Http.First(l => l.Id == "plain");
                    Check.True(tls.Ssl.CertificateSelector != null, "selector on the TLS listener");
                    Check.True(plain.Ssl.CertificateSelector == null, "none on the plain listener");
                    Check.True(tls.Ssl.SslCertificate != null && tls.Ssl.SslCertificateChain != null && tls.Ssl.SslCertificateChain.Count == 1, "default certificate and chain");
                    X509SubjectAlternativeNameExtension san = tls.Ssl.SslCertificate!.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
                    Check.Equal("localhost,app.localtest.me", String.Join(",", san.EnumerateDnsNames()), "DNS names");
                    Check.Equal("127.0.0.1,::1", String.Join(",", san.EnumerateIPAddresses().Select(a => a.ToString())), "loopback IPs");
                    Check.Equal(1, rig.Manager.Status().Listeners, "one TLS listener");
                    rig.Manager.Dispose();
                    Check.True(tls.Ssl.CertificateSelector == null, "dispose removes the selector");
                }),

                PolicyTestKit.AsyncCase(s, "Enumeration", "The table pages in SQL with search and the issuer and source filters; the query string parser refuses bad values", async () =>
                {
                    await using ManagerRig rig = await ManagerRig.CreateAsync(c =>
                    {
                        c.InternalCa.Enable = true;
                        c.Issuer = CertificateIssuerEnum.Internal;
                        c.HostNames = Enumerable.Range(0, 25).Select(i => "h" + i.ToString("D2") + ".localtest.me").ToList();
                    });
                    await rig.Manager.InitializeAsync();
                    EnumerationResult<TlsCertificateRecord> page = await rig.Db.Client.TlsCertificates.EnumerateAsync(new TlsCertificateEnumerationQuery { MaxResults = 10, Ordering = EnumerationOrderEnum.NameAscending });
                    Check.Equal(10, page.Objects.Count, "page size");
                    Check.Equal(25L, page.TotalRecords, "total");
                    Check.Equal("h00.localtest.me", page.Objects[0].Name, "name order");
                    EnumerationResult<TlsCertificateRecord> next = await rig.Db.Client.TlsCertificates.EnumerateAsync(new TlsCertificateEnumerationQuery { MaxResults = 10, Ordering = EnumerationOrderEnum.NameAscending, ContinuationToken = page.ContinuationToken });
                    Check.Equal("h10.localtest.me", next.Objects[0].Name, "continuation");
                    EnumerationResult<TlsCertificateRecord> search = await rig.Db.Client.TlsCertificates.EnumerateAsync(new TlsCertificateEnumerationQuery { Search = "H1" });
                    Check.Equal(10L, search.TotalRecords, "search is case-insensitive over names");
                    Check.Equal(0L, (await rig.Db.Client.TlsCertificates.EnumerateAsync(new TlsCertificateEnumerationQuery { Issuer = CertificateIssuerEnum.Acme })).TotalRecords, "issuer filter");
                    Check.Equal(25L, (await rig.Db.Client.TlsCertificates.EnumerateAsync(new TlsCertificateEnumerationQuery { Source = CertificateSourceEnum.Configured })).TotalRecords, "source filter");

                    System.Collections.Specialized.NameValueCollection q = new System.Collections.Specialized.NameValueCollection { { "issuer", "internal" }, { "source", "OnDemand" } };
                    Check.True(EnumerationQueryParser.TryParse(q, out TlsCertificateEnumerationQuery parsed, out _), "parsed");
                    Check.True(parsed.Issuer == CertificateIssuerEnum.Internal && parsed.Source == CertificateSourceEnum.OnDemand, "filters");
                    Check.False(EnumerationQueryParser.TryParse(new System.Collections.Specialized.NameValueCollection { { "issuer", "letsencrypt" } }, out TlsCertificateEnumerationQuery _, out string? error), "bad issuer");
                    Check.Contains(error!, "issuer", "names the parameter");
                    Check.False(EnumerationQueryParser.TryParse(new System.Collections.Specialized.NameValueCollection { { "source", "1" } }, out TlsCertificateEnumerationQuery _, out _), "numbers are not enum names");
                }),

                PolicyTestKit.AsyncCase(s, "AcmeRecordWriteRace", "Concurrent writes of one new ACME record (the account on a fresh database, written by the listener certificate and per-name orders at once) all succeed", async () =>
                {
                    await using TempDatabase db = await TempDatabase.CreateAsync();
                    Task[] writes = Enumerable.Range(0, 16)
                        .Select(i => Task.Run(() => db.Client.AcmeRecords.WriteAsync(new AcmeRecord("account:race", "{\"n\":" + i + "}"))))
                        .ToArray();
                    await Task.WhenAll(writes);
                    AcmeRecord stored = (await db.Client.AcmeRecords.GetAsync("account:race"))!;
                    Check.Contains(stored.Value, "\"n\":", "one record stored");
                }),

                PolicyTestKit.Case(s, "SelectorJson", "Settings JSON writes the installed selector as null and ignores it when read", () =>
                {
                    SslSettings ssl = new SslSettings { Enable = true };
                    ssl.CertificateSelector = (_, _) => ValueTask.FromResult<SslStreamCertificateContext>(null!);
                    JsonSerializerOptions options = new JsonSerializerOptions { Converters = { new CertificateJsonConverter(), new CertificateCollectionJsonConverter(), new CertificateSelectorJsonConverter() } };
                    string json = JsonSerializer.Serialize(ssl, options);
                    Check.Contains(json, "\"CertificateSelector\":null", "written as null");
                    SslSettings back = JsonSerializer.Deserialize<SslSettings>(json, options)!;
                    Check.True(back.CertificateSelector == null && back.Enable, "read back without a selector");
                })
            });
        }

        #endregion

        #region Helpers

        private static bool ChainsTo(X509Certificate2 leaf, X509Certificate2 root, List<X509Certificate2> extra, out string status)
        {
            using X509Chain chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid(InternalCertificateAuthority.ServerAuthOid));
            chain.ChainPolicy.ExtraStore.AddRange(extra.ToArray());
            bool ok = chain.Build(leaf);
            status = String.Join("; ", chain.ChainStatus.Select(st => st.Status + " " + st.StatusInformation));
            return ok;
        }

        private static TokenCipher Cipher(byte fill)
        {
            byte[] key = new byte[32];
            Array.Fill(key, fill);
            return new TokenCipher(key);
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A certificate manager over a temporary database, with a movable clock that starts at the real time.
        /// </summary>
        private sealed class ManagerRig : IAsyncDisposable
        {
            public TempDatabase Db { get; }
            public SwitchboardSettings Settings { get; }
            public CertificateManager Manager { get; }
            public MovableClock Clock { get; }
            private readonly List<CertificateManager> _Others = new List<CertificateManager>();

            private ManagerRig(TempDatabase db, SwitchboardSettings settings, MovableClock clock)
            {
                Db = db;
                Settings = settings;
                Clock = clock;
                Manager = new CertificateManager(settings, db.Client.TlsCertificates, db.Client.AcmeRecords, Cipher(0x11), null, null, null, clock.Now);
            }

            public static async Task<ManagerRig> CreateAsync(Action<CertificatesSettings> configure, Action<SwitchboardSettings>? configureSettings = null)
            {
                TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                SwitchboardSettings settings = new SwitchboardSettings();
                configure(settings.Certificates);
                configureSettings?.Invoke(settings);
                return new ManagerRig(db, settings, new MovableClock());
            }

            public CertificateManager Second(Action<CertificatesSettings> configure, byte cipherFill = 0x11)
            {
                SwitchboardSettings settings = new SwitchboardSettings();
                configure(settings.Certificates);
                CertificateManager other = new CertificateManager(settings, Db.Client.TlsCertificates, Db.Client.AcmeRecords, Cipher(cipherFill), null, null, null, Clock.Now);
                _Others.Add(other);
                return other;
            }

            public async Task<string> SubjectAsync(string sni, IPAddress? local = null)
            {
                SslStreamCertificateContext? ctx = await Manager.SelectAsync(sni, local, CancellationToken.None).ConfigureAwait(false);
                return ctx == null ? "(default)" : ctx.TargetCertificate.Subject;
            }

            public async ValueTask DisposeAsync()
            {
                Manager.Dispose();
                foreach (CertificateManager other in _Others) other.Dispose();
                await Db.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// A clock that starts at the real time and moves only forward when told.
        /// </summary>
        private sealed class MovableClock
        {
            private long _OffsetTicks;

            public DateTime Now()
            {
                return DateTime.UtcNow.AddTicks(Interlocked.Read(ref _OffsetTicks));
            }

            public void Advance(TimeSpan by)
            {
                Interlocked.Add(ref _OffsetTicks, by.Ticks);
            }

            // Move to one second past the start of the next minute, so per-minute windows are predictable.
            public void AlignToMinute()
            {
                DateTime now = Now();
                DateTime next = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc).AddMinutes(1).AddSeconds(1);
                Advance(next - now);
            }
        }

        /// <summary>
        /// An HTTP handler answering from a function (the ask URL without a network).
        /// </summary>
        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _Answer;

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer)
            {
                _Answer = answer;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Task<HttpResponseMessage> work = Task.Run(() => _Answer(request), CancellationToken.None);
                return await work.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
