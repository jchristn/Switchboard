#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Acme;
    using Switchboard.Core.Acme.Dns;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// DNS-01 challenges, wildcard certificates, and ACME Renewal Information (7.4.0, archive/TLS_IMPROVEMENTS.md items 3 and 9):
    /// wire formats, signatures, and provider request shapes without a network; then RFC 2136 and propagation against an
    /// in-process DNS server, settings masking over the management API, and issuing (wildcards included) and ARI-driven
    /// renewal against Pebble in Docker.
    /// </summary>
    public static class V74AcmeDnsSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites (the Pebble cases are skipped without Docker).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string Zone = "sbtest.example";
        private const string AkidExample = "AKIDEXAMPLE";
        private const string SecretExample = "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY";
        private static readonly DateTime SigV4Time = new DateTime(2015, 8, 30, 12, 36, 0, DateTimeKind.Utc);
        private static readonly byte[] TsigKey = Encoding.ASCII.GetBytes("switchboard-tsig-test-key-32-byt");

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            const string s = "V74Unit_AcmeDns";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "TxtValue", "The TXT value is base64url(SHA-256(key authorization)) at _acme-challenge, wildcard prefix dropped", () =>
                {
                    string keyAuth = "evaGxfADs6pSRb2LAv9IZf17Dt3juxGJ-PCt92wr-oA.nP1qzpXGymHBrUEepNY9HCsQk7K8KhOypzEt62jcerQ";
                    string expected = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(keyAuth))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    Check.Equal(expected, DnsChallengeProvider.TxtValue(keyAuth), "value");
                    Check.Equal(43, DnsChallengeProvider.TxtValue(keyAuth).Length, "43 characters");
                    Check.Equal("_acme-challenge.a.sbtest.example", DnsChallengeProvider.RecordName("A.SBTest.example."), "plain name, lowercased");
                    Check.Equal("_acme-challenge.sbtest.example", DnsChallengeProvider.RecordName("*.sbtest.example"), "wildcard shares the base name's record");
                }),
                PolicyTestKit.Case(s, "SettingsDefaults", "DNS-01 settings: off by default, sections never null, values clamped, enums serialize as text", () =>
                {
                    AcmeSettings a = new AcmeSettings();
                    Check.Equal(AcmeChallengeTypeEnum.Http01, a.ChallengeType, "HTTP-01 by default");
                    Check.False(a.UseRenewalInfo, "ARI off by default");
                    Check.Equal(AcmeDnsProviderEnum.None, a.Dns.Provider, "no provider");
                    Check.Equal(120, a.Dns.PropagationTimeoutSeconds, "propagation timeout");
                    Check.True(a.Dns.FollowCname, "CNAME following on");
                    a.Dns = null!;
                    a.Dns.Cloudflare = null!;
                    a.Dns.Route53 = null!;
                    a.Dns.Rfc2136 = null!;
                    a.Dns.Webhook = null!;
                    Check.True(a.Dns.Cloudflare != null && a.Dns.Route53 != null && a.Dns.Rfc2136 != null && a.Dns.Webhook != null, "never null");
                    a.Dns.PropagationTimeoutSeconds = 99999;
                    a.Dns.PropagationPollSeconds = 0;
                    a.Dns.RecordTtlSeconds = -5;
                    Check.Equal(3600, a.Dns.PropagationTimeoutSeconds, "timeout clamped");
                    Check.Equal(1, a.Dns.PropagationPollSeconds, "poll clamped");
                    Check.Equal(1, a.Dns.RecordTtlSeconds, "TTL clamped");

                    a.ChallengeType = AcmeChallengeTypeEnum.Dns01;
                    a.Dns.Provider = AcmeDnsProviderEnum.Route53;
                    string json = JsonSerializer.Serialize(a);
                    Check.Contains(json, "\"ChallengeType\":\"Dns01\"", "challenge type as text");
                    Check.Contains(json, "\"Provider\":\"Route53\"", "provider as text");
                    AcmeSettings back = JsonSerializer.Deserialize<AcmeSettings>("{\"ChallengeType\":\"Dns01\",\"Dns\":{\"Provider\":\"Cloudflare\",\"Cloudflare\":{\"ApiToken\":\"t\"}}}")!;
                    Check.Equal(AcmeChallengeTypeEnum.Dns01, back.ChallengeType, "read back");
                    Check.Equal("t", back.Dns.Cloudflare.ApiToken, "token read");
                    Check.Equal(AcmeChallengeTypeEnum.Http01, JsonSerializer.Deserialize<AcmeSettings>("{}")!.ChallengeType, "a 7.3 Acme section stays HTTP-01");
                }),
                PolicyTestKit.Case(s, "Validation", "ValidateAcmeDns: provider required for DNS-01 (unless the host supplies one), per-provider settings, formats", () =>
                {
                    AcmeSettings a = new AcmeSettings { Enable = true };
                    Check.Equal(0, PolicyValidator.ValidateAcmeDns(a).Count, "HTTP-01 needs nothing");
                    a.ChallengeType = AcmeChallengeTypeEnum.Dns01;
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "Acme.Dns.Provider is required", "provider required");
                    Check.Equal(0, PolicyValidator.ValidateAcmeDns(a, true).Count, "a host provider satisfies it");
                    a.Enable = false;
                    Check.Equal(0, PolicyValidator.ValidateAcmeDns(a).Count, "nothing required while ACME is off");
                    a.Enable = true;

                    a.Dns.Provider = AcmeDnsProviderEnum.Cloudflare;
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "ApiToken is required", "Cloudflare token");
                    a.Dns.Cloudflare.ApiToken = "tok";
                    Check.Equal(0, PolicyValidator.ValidateAcmeDns(a).Count, "Cloudflare complete");

                    a.Dns.Provider = AcmeDnsProviderEnum.Webhook;
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "Webhook.Url is required", "webhook URL");
                    a.Dns.Webhook.Url = "ftp://x";
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "absolute http or https", "webhook scheme");
                    a.Dns.Webhook.Url = "https://dns-hook.sbtest.example/acme";
                    Check.Equal(0, PolicyValidator.ValidateAcmeDns(a).Count, "webhook complete");

                    a.Dns.Provider = AcmeDnsProviderEnum.Rfc2136;
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "Rfc2136.Server is required", "server");
                    a.Dns.Rfc2136.Server = "ns1.sbtest.example:5353";
                    a.Dns.Rfc2136.TsigKeyName = "acme-key";
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "go together", "key without secret");
                    a.Dns.Rfc2136.TsigSecret = "not base64!";
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "must be base64", "secret format");
                    a.Dns.Rfc2136.TsigSecret = Convert.ToBase64String(TsigKey);
                    a.Dns.Rfc2136.TsigAlgorithm = "hmac-md5";
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "hmac-sha256 or hmac-sha512", "algorithm");
                    a.Dns.Rfc2136.TsigAlgorithm = "hmac-sha512";
                    Check.Equal(0, PolicyValidator.ValidateAcmeDns(a).Count, "RFC 2136 complete: " + String.Join(" ", PolicyValidator.ValidateAcmeDns(a)));

                    a.Dns.Resolvers = new List<string> { "127.0.0.1:53", "[::1]:5353", "bad host:x" };
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "'bad host:x'", "bad resolver named");
                    a.Dns.Resolvers = Enumerable.Range(0, AcmeDnsSettings.MaxResolvers + 1).Select(i => "10.0.0." + i).ToList();
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateAcmeDns(a)), "the maximum is " + AcmeDnsSettings.MaxResolvers, "resolver count");
                }),
                PolicyTestKit.AsyncCase(s, "WildcardNames", "Wildcard host names are certified with DNS-01 and skipped (with the reason) with HTTP-01", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Acme.HostNames = new List<string> { "*.Wild.sbtest.example", "a.sbtest.example", "192.0.2.4", "*.*.bad.example", "*.single" };
                        settings.Endpoints.Add(new ApiEndpoint { Identifier = "e1", Hosts = new List<string> { "*.other.sbtest.example" } });
                        using AcmeCertificateService svc = new AcmeCertificateService(settings, new AcmeStore(db.Client.AcmeRecords, Cipher()), null);
                        Check.Equal("a.sbtest.example", String.Join(",", svc.DesiredHostNames()), "HTTP-01: wildcards skipped");
                        Check.Contains(String.Join(",", svc.SkippedHostNames()), "*.wild.sbtest.example", "and listed as skipped");

                        settings.Acme.ChallengeType = AcmeChallengeTypeEnum.Dns01;
                        Check.Equal("*.other.sbtest.example,*.wild.sbtest.example,a.sbtest.example", String.Join(",", svc.DesiredHostNames().OrderBy(n => n, StringComparer.Ordinal)), "DNS-01: wildcards certified, endpoint wildcards too");
                        Check.Equal("*.*.bad.example,*.single,192.0.2.4", String.Join(",", svc.SkippedHostNames()), "IPs, nested and single-label wildcards still skipped");

                        AcmeStatus status = svc.Status();
                        Check.Equal(AcmeChallengeTypeEnum.Dns01, status.ChallengeType, "status: challenge type");
                        Check.True(status.DnsProvider == null, "status: no provider configured");
                        settings.Acme.Dns.Provider = AcmeDnsProviderEnum.Cloudflare;
                        Check.Equal("Cloudflare", svc.Status().DnsProvider, "status: configured provider");
                        svc.DnsProvider = new RecordingDnsProvider("my-dns");
                        Check.Equal("host:my-dns", svc.Status().DnsProvider, "status: host provider wins");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
                PolicyTestKit.Case(s, "DnsWireFormat", "Queries are encoded per RFC 1035; responses parse with name compression, TXT strings, CNAME and SOA", () =>
                {
                    byte[] q = DnsMessage.BuildQuery(0xBEEF, "_acme-challenge.a.sbtest.example.", DnsRecordTypeEnum.TXT, true);
                    byte[] expected = Concat(new byte[] { 0xBE, 0xEF, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 }, FakeDnsServer.WireName("_acme-challenge.a.sbtest.example"), new byte[] { 0, 16, 0, 1 });
                    Check.Equal(Convert.ToHexString(expected), Convert.ToHexString(q), "query bytes");
                    Check.Equal(Convert.ToHexString(new byte[] { 0, 0 }), Convert.ToHexString(DnsMessage.BuildQuery(0, "x.example", DnsRecordTypeEnum.SOA, false).AsSpan(2, 2).ToArray()), "RD clear when asked");

                    // Response: question at offset 12; answer 1 CNAME pointing at the question name (0xC00C), answer 2 TXT with
                    // two strings at a name compressed into the CNAME target; authority SOA with compressed names.
                    List<byte> r = new List<byte> { 0x12, 0x34, 0x84, 0x00, 0, 1, 0, 2, 0, 1, 0, 0 };
                    r.AddRange(FakeDnsServer.WireName("_acme-challenge.a.sbtest.example"));
                    r.AddRange(new byte[] { 0, 16, 0, 1 });
                    // CNAME: name ptr 12, target "x.dele" + ptr to "sbtest.example" (offset 12 + 16 + 2 = 30)
                    int sbtestOffset = 12 + 1 + "_acme-challenge".Length + 1 + 1;
                    r.AddRange(new byte[] { 0xC0, 12, 0, 5, 0, 1, 0, 0, 0, 60 });
                    byte[] target = Concat(new byte[] { 1, (byte)'x', 4, (byte)'d', (byte)'e', (byte)'l', (byte)'e' }, new byte[] { 0xC0, (byte)sbtestOffset });
                    r.AddRange(new byte[] { 0, (byte)target.Length });
                    int targetOffset = r.Count;
                    r.AddRange(target);
                    byte[] txt = Concat(new byte[] { 3 }, Encoding.ASCII.GetBytes("abc"), new byte[] { 2 }, Encoding.ASCII.GetBytes("de"));
                    r.AddRange(new byte[] { 0xC0, (byte)targetOffset, 0, 16, 0, 1, 0, 0, 0, 30, 0, (byte)txt.Length });
                    r.AddRange(txt);
                    byte[] soa = Concat(new byte[] { 3, (byte)'n', (byte)'s', (byte)'1', 0xC0, (byte)sbtestOffset, 0xC0, (byte)sbtestOffset }, new byte[20]);
                    r.AddRange(new byte[] { 0xC0, (byte)sbtestOffset, 0, 6, 0, 1, 0, 0, 0, 60, 0, (byte)soa.Length });
                    r.AddRange(soa);

                    DnsMessage m = DnsMessage.Parse(r.ToArray());
                    Check.Equal(0x1234, (int)m.Id, "id");
                    Check.True(m.IsResponse && m.Authoritative && !m.Truncated, "flags");
                    Check.Equal(2, m.Answers.Count, "two answers");
                    Check.Equal("x.dele.sbtest.example", (m.Answers[0].Target ?? "").TrimEnd('.'), "CNAME target decompressed");
                    Check.Equal("x.dele.sbtest.example", m.Answers[1].Name.TrimEnd('.'), "TXT owner decompressed");
                    Check.Equal("abc,de", String.Join(",", m.Answers[1].Strings), "TXT strings");
                    Check.Equal("abcde", m.Answers[1].Text, "TXT value joined");
                    Check.Equal("sbtest.example", m.Authorities[0].Name.TrimEnd('.'), "SOA owner");

                    bool threw = false;
                    try
                    {
                        byte[] loop = Concat(new byte[] { 0, 1, 0x80, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, new byte[] { 0xC0, 12, 0, 1, 0, 1 });
                        DnsMessage.Parse(loop);
                    }
                    catch (FormatException)
                    {
                        threw = true;
                    }
                    Check.True(threw, "a compression loop is refused");
                }),
                PolicyTestKit.Case(s, "UpdateWireFormat", "RFC 2136 add and delete messages: opcode 5, zone section, class IN with TTL to add, class NONE with TTL 0 to delete", () =>
                {
                    byte[] add = DnsUpdateMessage.BuildAdd(0x1234, Zone, "_acme-challenge.a." + Zone, "abc", 60);
                    byte[] expectedAdd = Concat(
                        new byte[] { 0x12, 0x34, 0x28, 0x00, 0, 1, 0, 0, 0, 1, 0, 0 },
                        FakeDnsServer.WireName(Zone), new byte[] { 0, 6, 0, 1 },
                        FakeDnsServer.WireName("_acme-challenge.a." + Zone), new byte[] { 0, 16, 0, 1, 0, 0, 0, 60, 0, 4, 3, (byte)'a', (byte)'b', (byte)'c' });
                    Check.Equal(Convert.ToHexString(expectedAdd), Convert.ToHexString(add), "add");
                    byte[] del = DnsUpdateMessage.BuildDelete(0x1234, Zone, "_acme-challenge.a." + Zone, "abc");
                    byte[] expectedDel = Concat(
                        new byte[] { 0x12, 0x34, 0x28, 0x00, 0, 1, 0, 0, 0, 1, 0, 0 },
                        FakeDnsServer.WireName(Zone), new byte[] { 0, 6, 0, 1 },
                        FakeDnsServer.WireName("_acme-challenge.a." + Zone), new byte[] { 0, 16, 0, 254, 0, 0, 0, 0, 0, 4, 3, (byte)'a', (byte)'b', (byte)'c' });
                    Check.Equal(Convert.ToHexString(expectedDel), Convert.ToHexString(del), "delete");
                }),
                PolicyTestKit.Case(s, "TsigSign", "TSIG (RFC 8945): the MAC covers the message and the TSIG variables; the record is appended and ARCOUNT raised", () =>
                {
                    byte[] message = DnsUpdateMessage.BuildAdd(0x4321, Zone, "_acme-challenge." + Zone, "v", 60);
                    long time = 1700000000;
                    foreach (string alg in new[] { "hmac-sha256", "hmac-sha512" })
                    {
                        byte[] signed = DnsTsig.Sign(message, "Acme-Key", alg, TsigKey, time, out byte[] mac);
                        byte[] variables = Concat(
                            FakeDnsServer.WireName("acme-key"), new byte[] { 0, 255, 0, 0, 0, 0 },
                            FakeDnsServer.WireName(alg), new byte[] { 0, 0, (byte)(time >> 24), (byte)(time >> 16), (byte)(time >> 8), (byte)time },
                            new byte[] { 1, 44, 0, 0, 0, 0 });
                        byte[] expectedMac = FakeDnsServer.Hmac(TsigKey, alg, Concat(message, variables));
                        Check.Equal(Convert.ToHexString(expectedMac), Convert.ToHexString(mac), alg + ": MAC");
                        Check.Equal(1, (signed[10] << 8) | signed[11], alg + ": ARCOUNT raised");
                        Check.Equal(Convert.ToHexString(message.AsSpan(12).ToArray()), Convert.ToHexString(signed.AsSpan(12, message.Length - 12).ToArray()), alg + ": message kept");
                        DnsMessage parsed = DnsMessage.Parse(signed);
                        Check.Equal((ushort)DnsRecordTypeEnum.TSIG, parsed.Additionals[0].Type, alg + ": TSIG record last");
                        Check.Equal(255, (int)parsed.Additionals[0].Class, alg + ": class ANY");
                    }
                    Check.True(DnsTsig.IsSupported("HMAC-SHA256.") && !DnsTsig.IsSupported("hmac-md5.sig-alg.reg.int"), "supported algorithms");
                    Check.True(DnsTsig.VerifyResponse(message, new byte[32], "acme-key", "hmac-sha256", TsigKey) != null, "an unsigned answer to a signed request is refused");
                }),
                PolicyTestKit.Case(s, "SigV4Vectors", "AWS Signature Version 4 matches the AWS test suite vectors", () =>
                {
                    List<KeyValuePair<string, string>> baseHeaders = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("Host", "example.amazonaws.com"),
                        new KeyValuePair<string, string>("X-Amz-Date", "20150830T123600Z")
                    };
                    AwsSigV4Signature vanilla = AwsSigV4Signer.Compute("GET", "/", null, baseHeaders, AwsSigV4Signer.EmptyPayloadHash, AkidExample, SecretExample, "us-east-1", "service", SigV4Time);
                    Check.Equal("GET\n/\n\nhost:example.amazonaws.com\nx-amz-date:20150830T123600Z\n\nhost;x-amz-date\n" + AwsSigV4Signer.EmptyPayloadHash, vanilla.CanonicalRequest, "get-vanilla canonical request");
                    Check.Equal("AWS4-HMAC-SHA256\n20150830T123600Z\n20150830/us-east-1/service/aws4_request\nbb579772317eb040ac9ed261061d46c1f17a8133879d6129b6e1c25292927e63", vanilla.StringToSign, "get-vanilla string to sign");
                    Check.Equal("5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", vanilla.Signature, "get-vanilla");
                    Check.Equal("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=host;x-amz-date, Signature=5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", vanilla.Authorization, "authorization header");

                    List<KeyValuePair<string, string>> query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Param2", "value2"), new KeyValuePair<string, string>("Param1", "value1") };
                    AwsSigV4Signature ordered = AwsSigV4Signer.Compute("GET", "/", query, baseHeaders, AwsSigV4Signer.EmptyPayloadHash, AkidExample, SecretExample, "us-east-1", "service", SigV4Time);
                    Check.Contains(ordered.CanonicalRequest, "\nParam1=value1&Param2=value2\n", "query sorted");
                    Check.Equal("b97d918cfa904a5beff61c982a1b6f458b799221646efd99d3219ec94cdf2500", ordered.Signature, "get-vanilla-query-order-key-case");

                    Check.Equal("5da7c1a2acd57cee7505fc6676e4e544621c30862966e37dddb68e92efbe5d6b",
                        AwsSigV4Signer.Compute("POST", "/", null, baseHeaders, AwsSigV4Signer.EmptyPayloadHash, AkidExample, SecretExample, "us-east-1", "service", SigV4Time).Signature, "post-vanilla");

                    List<KeyValuePair<string, string>> withToken = baseHeaders.Concat(new[] { new KeyValuePair<string, string>("X-Amz-Security-Token", "6e86291e8372ff2a2260956d9b8aae1d763fbf315fa00fa31553b73ebf194267") }).ToList();
                    Check.Equal("07ec1639c89043aa0e3e2de82b96708f198cceab042d4a97044c66dd9f74e7f8",
                        AwsSigV4Signer.Compute("GET", "/", null, withToken, AwsSigV4Signer.EmptyPayloadHash, AkidExample, SecretExample, "us-east-1", "service", SigV4Time).Signature, "get-vanilla-with-session-token");

                    string bodyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Param1=value1"))).ToLowerInvariant();
                    Check.Equal("9095672bbd1f56dfc5b65f3e153adc8731a4a654192329106275f4c7b24d0b6e", bodyHash, "body hash");
                    List<KeyValuePair<string, string>> form = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("Content-Length", "13"),
                        new KeyValuePair<string, string>("Content-Type", "application/x-www-form-urlencoded"),
                        new KeyValuePair<string, string>("Host", "example.amazonaws.com"),
                        new KeyValuePair<string, string>("X-Amz-Content-Sha256", bodyHash),
                        new KeyValuePair<string, string>("X-Amz-Date", "20150830T123600Z")
                    };
                    Check.Equal("d3875051da38690788ef43de4db0d8f280229d82040bfac253562e56c3f20e0b",
                        AwsSigV4Signer.Compute("POST", "/", null, form, bodyHash, AkidExample, SecretExample, "us-east-1", "service", SigV4Time).Signature, "post-x-www-form-urlencoded");
                }),
                PolicyTestKit.AsyncCase(s, "Route53Requests", "Route 53: zone discovery skips private zones, UPSERT merges values, waits for INSYNC, DELETE removes the last; every request signed", async () =>
                {
                    ScriptedHttp http = new ScriptedHttp(req =>
                    {
                        string path = req.RequestUri!.AbsolutePath;
                        if (path == "/2013-04-01/hostedzone")
                            return Xml("<ListHostedZonesResponse xmlns=\"https://route53.amazonaws.com/doc/2013-04-01/\"><HostedZones>"
                                + "<HostedZone><Id>/hostedzone/Z0</Id><Name>example.</Name><Config><PrivateZone>false</PrivateZone></Config></HostedZone>"
                                + "<HostedZone><Id>/hostedzone/Z1</Id><Name>sbtest.example.</Name><Config><PrivateZone>false</PrivateZone></Config></HostedZone>"
                                + "<HostedZone><Id>/hostedzone/Z2</Id><Name>a.sbtest.example.</Name><Config><PrivateZone>true</PrivateZone></Config></HostedZone>"
                                + "</HostedZones><IsTruncated>false</IsTruncated><MaxItems>100</MaxItems></ListHostedZonesResponse>");
                        if (path == "/2013-04-01/hostedzone/Z1/rrset" && req.Method == HttpMethod.Get)
                            return Xml("<ListResourceRecordSetsResponse xmlns=\"https://route53.amazonaws.com/doc/2013-04-01/\"><ResourceRecordSets><ResourceRecordSet>"
                                + "<Name>_acme-challenge.a.sbtest.example.</Name><Type>TXT</Type><TTL>120</TTL><ResourceRecords><ResourceRecord><Value>\"existing\"</Value></ResourceRecord></ResourceRecords>"
                                + "</ResourceRecordSet></ResourceRecordSets><IsTruncated>false</IsTruncated><MaxItems>1</MaxItems></ListResourceRecordSetsResponse>");
                        if (path == "/2013-04-01/hostedzone/Z1/rrset/")
                            return Xml("<ChangeResourceRecordSetsResponse xmlns=\"https://route53.amazonaws.com/doc/2013-04-01/\"><ChangeInfo><Id>/change/C1</Id><Status>PENDING</Status><SubmittedAt>2026-01-01T00:00:00Z</SubmittedAt></ChangeInfo></ChangeResourceRecordSetsResponse>");
                        if (path == "/2013-04-01/change/C1")
                            return Xml("<GetChangeResponse xmlns=\"https://route53.amazonaws.com/doc/2013-04-01/\"><ChangeInfo><Id>/change/C1</Id><Status>INSYNC</Status></ChangeInfo></GetChangeResponse>");
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    });
                    AcmeRoute53Settings settings = new AcmeRoute53Settings { AccessKeyId = AkidExample, SecretAccessKey = SecretExample, SessionToken = "session-tok" };
                    using Route53DnsProvider provider = new Route53DnsProvider(settings, 60, 5000, 30, null, http);
                    provider.ChangePollInterval = TimeSpan.FromMilliseconds(10);
                    provider.UtcNow = () => SigV4Time;
                    await provider.CreateTxtRecordAsync("_acme-challenge.a.sbtest.example", "new-value");

                    Check.Contains(String.Join(" ", http.Requests.Select(r => r.Method + " " + r.Path)), "GET /2013-04-01/hostedzone?maxitems=100", "zones listed");
                    ScriptedRequest change = http.Requests.First(r => r.Method == "POST");
                    Check.Equal("/2013-04-01/hostedzone/Z1/rrset/", change.Path, "the public zone with the longest suffix");
                    Check.Contains(change.Body, "<Action>UPSERT</Action>", "upsert");
                    Check.Contains(change.Body, "<Value>\"existing\"</Value>", "existing value kept");
                    Check.Contains(change.Body, "<Value>\"new-value\"</Value>", "new value added");
                    Check.Contains(change.Body, "<Name>_acme-challenge.a.sbtest.example.</Name>", "absolute name");
                    Check.True(http.Requests.Any(r => r.Path == "/2013-04-01/change/C1"), "waited for INSYNC");
                    foreach (ScriptedRequest r in http.Requests)
                    {
                        Check.Contains(r.Headers.GetValueOrDefault("Authorization") ?? "", "AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/route53/aws4_request", "signed: " + r.Path + " " + r.Headers.GetValueOrDefault("Authorization"));
                        Check.Equal("session-tok", r.Headers.GetValueOrDefault("x-amz-security-token"), "session token sent");
                        Check.Equal("20150830T123600Z", r.Headers.GetValueOrDefault("x-amz-date"), "date header");
                    }

                    http.Requests.Clear();
                    await provider.DeleteTxtRecordAsync("_acme-challenge.a.sbtest.example", "existing");
                    ScriptedRequest removal = http.Requests.First(r => r.Method == "POST");
                    Check.Contains(removal.Body, "<Action>DELETE</Action>", "the only value: delete the set as read");
                    Check.Contains(removal.Body, "<TTL>120</TTL>", "with its TTL");
                    Check.False(http.Requests.Any(r => r.Path == "/2013-04-01/hostedzone"), "zone list cached");
                }),
                PolicyTestKit.AsyncCase(s, "Route53Errors", "Route 53 errors carry the AWS code and message, never the secret", async () =>
                {
                    ScriptedHttp http = new ScriptedHttp(req => Xml("<ErrorResponse xmlns=\"https://route53.amazonaws.com/doc/2013-04-01/\"><Error><Type>Sender</Type><Code>AccessDenied</Code><Message>User is not authorized</Message></Error></ErrorResponse>", HttpStatusCode.Forbidden));
                    using Route53DnsProvider provider = new Route53DnsProvider(new AcmeRoute53Settings { AccessKeyId = AkidExample, SecretAccessKey = SecretExample, HostedZoneId = "Z1" }, 60, 5000, 30, null, http);
                    DnsProviderException e = await ThrowsAsync(() => provider.CreateTxtRecordAsync("_acme-challenge.a.sbtest.example", "v"));
                    Check.Equal(403, e.StatusCode, "status");
                    Check.Contains(e.Message, "AccessDenied: User is not authorized", "AWS reason");
                    Check.False(e.Message.Contains(SecretExample, StringComparison.Ordinal), "no secret");
                }),
                PolicyTestKit.AsyncCase(s, "CloudflareRequests", "Cloudflare: zone found by name, record created with bearer token and JSON body, deleted by the id it got; errors carry Cloudflare's reasons", async () =>
                {
                    ScriptedHttp http = new ScriptedHttp(req =>
                    {
                        string pq = req.RequestUri!.PathAndQuery;
                        if (pq.StartsWith("/client/v4/zones?name=a.sbtest.example", StringComparison.Ordinal)) return Json("{\"success\":true,\"result\":[]}");
                        if (pq.StartsWith("/client/v4/zones?name=sbtest.example", StringComparison.Ordinal)) return Json("{\"success\":true,\"result\":[{\"id\":\"zone-1\",\"name\":\"sbtest.example\"}]}");
                        if (pq == "/client/v4/zones/zone-1/dns_records" && req.Method == HttpMethod.Post) return Json("{\"success\":true,\"result\":{\"id\":\"rec-9\"}}");
                        if (pq == "/client/v4/zones/zone-1/dns_records/rec-9" && req.Method == HttpMethod.Delete) return Json("{\"success\":true,\"result\":{\"id\":\"rec-9\"}}");
                        if (pq.StartsWith("/client/v4/zones/zone-1/dns_records?type=TXT", StringComparison.Ordinal)) return Json("{\"success\":true,\"result\":[{\"id\":\"rec-7\",\"content\":\"\\\"other\\\"\"},{\"id\":\"rec-8\",\"content\":\"listed\"}]}");
                        if (pq == "/client/v4/zones/zone-1/dns_records/rec-8") return Json("{\"success\":false}", HttpStatusCode.NotFound);
                        return Json("{\"success\":false,\"errors\":[{\"code\":9109,\"message\":\"Invalid access token\"}]}", HttpStatusCode.Forbidden);
                    });
                    AcmeCloudflareSettings settings = new AcmeCloudflareSettings { ApiToken = "cf-secret-token" };
                    using CloudflareDnsProvider provider = new CloudflareDnsProvider(settings, 30, 5000, null, http);
                    await provider.CreateTxtRecordAsync("_acme-challenge.a.sbtest.example", "the-value");
                    ScriptedRequest create = http.Requests.Single(r => r.Method == "POST");
                    Check.Equal("Bearer cf-secret-token", create.Authorization, "bearer token");
                    Check.Equal("application/json", create.ContentType, "JSON");
                    JsonNode body = JsonNode.Parse(create.Body)!;
                    Check.Equal("TXT", body["type"]!.GetValue<string>(), "type");
                    Check.Equal("_acme-challenge.a.sbtest.example", body["name"]!.GetValue<string>(), "name");
                    Check.Equal("the-value", body["content"]!.GetValue<string>(), "content");
                    Check.Equal(60, body["ttl"]!.GetValue<int>(), "TTL raised to Cloudflare's minimum of 60");

                    await provider.DeleteTxtRecordAsync("_acme-challenge.a.sbtest.example", "the-value");
                    Check.True(http.Requests.Any(r => r.Method == "DELETE" && r.Path.EndsWith("/rec-9", StringComparison.Ordinal)), "deleted by id");
                    await provider.DeleteTxtRecordAsync("_acme-challenge.a.sbtest.example", "listed");
                    Check.True(http.Requests.Any(r => r.Method == "DELETE" && r.Path.EndsWith("/rec-8", StringComparison.Ordinal)), "an unknown id is found by listing; 404 tolerated");
                    Check.False(http.Requests.Any(r => r.Path.EndsWith("/rec-7", StringComparison.Ordinal)), "other values left alone");
                    Check.Equal(1, http.Requests.Count(r => r.Path.StartsWith("/client/v4/zones?name=sbtest.example", StringComparison.Ordinal)), "zone cached");

                    using CloudflareDnsProvider wrong = new CloudflareDnsProvider(new AcmeCloudflareSettings { ApiToken = "cf-secret-token", ZoneId = "zone-x" }, 60, 5000, null, http);
                    DnsProviderException e = await ThrowsAsync(() => wrong.CreateTxtRecordAsync("_acme-challenge.b.sbtest.example", "v"));
                    Check.Contains(e.Message, "9109 Invalid access token", "Cloudflare's reason");
                    Check.False(e.Message.Contains("cf-secret-token", StringComparison.Ordinal), "no token in the message");
                }),
                PolicyTestKit.AsyncCase(s, "WebhookRequests", "Webhook: POST {Url}/present and /cleanup with fqdn and value, optional bearer; a non-2xx answer fails", async () =>
                {
                    ScriptedHttp http = new ScriptedHttp(req => req.RequestUri!.AbsolutePath.EndsWith("/fail/present", StringComparison.Ordinal)
                        ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("upstream down") }
                        : new HttpResponseMessage(HttpStatusCode.NoContent));
                    using WebhookDnsProvider provider = new WebhookDnsProvider(new AcmeWebhookSettings { Url = "https://hook.sbtest.example/acme", BearerToken = "hook-token" }, 5000, null, http);
                    await provider.CreateTxtRecordAsync("_acme-challenge.a.sbtest.example", "v1");
                    await provider.DeleteTxtRecordAsync("_acme-challenge.a.sbtest.example", "v1");
                    Check.Equal("POST /acme/present,POST /acme/cleanup", String.Join(",", http.Requests.Select(r => r.Method + " " + r.Path)), "paths");
                    Check.Equal("{\"fqdn\":\"_acme-challenge.a.sbtest.example.\",\"value\":\"v1\"}", http.Requests[0].Body, "body");
                    Check.Equal("Bearer hook-token", http.Requests[0].Authorization, "bearer");

                    using WebhookDnsProvider noAuth = new WebhookDnsProvider(new AcmeWebhookSettings { Url = "https://hook.sbtest.example/fail" }, 5000, null, http);
                    DnsProviderException e = await ThrowsAsync(() => noAuth.CreateTxtRecordAsync("_acme-challenge.a.sbtest.example", "v1"));
                    Check.Equal(502, e.StatusCode, "status");
                    Check.Contains(e.Message, "upstream down", "body excerpt");
                    Check.True(http.Requests.Last().Authorization == null, "no bearer without a token");
                    Check.True(WebhookDnsProvider.IsValidUrl("http://127.0.0.1:9/x") && !WebhookDnsProvider.IsValidUrl("relative/path"), "URL check");
                }),
                PolicyTestKit.AsyncCase(s, "ChallengeProviderFlow", "The DNS-01 challenge provider publishes, waits (skippable), and removes exactly the values it added", async () =>
                {
                    RecordingDnsProvider dns = new RecordingDnsProvider("rec");
                    DnsChallengeProvider provider = new DnsChallengeProvider(dns, new AcmeDnsSettings { SkipPropagationCheck = true, FollowCname = false });
                    Check.Equal("dns-01", provider.ChallengeType, "type");
                    await provider.PresentAsync("sbtest.example", "tok-1", "ka-1");
                    await provider.PresentAsync("sbtest.example", "tok-2", "ka-2");
                    await provider.WaitUntilReadyAsync();
                    await provider.CleanupAsync("sbtest.example", "tok-1");
                    await provider.CleanupAsync("sbtest.example", "tok-unknown");
                    Check.Equal("add _acme-challenge.sbtest.example " + DnsChallengeProvider.TxtValue("ka-1") + "|add _acme-challenge.sbtest.example " + DnsChallengeProvider.TxtValue("ka-2")
                        + "|delete _acme-challenge.sbtest.example " + DnsChallengeProvider.TxtValue("ka-1"), String.Join("|", dns.Calls), "both values coexist (base and wildcard); only the cleaned one removed");

                    RecordingDnsProvider failing = new RecordingDnsProvider("boom") { Fail = true };
                    DnsChallengeProvider broken = new DnsChallengeProvider(failing, new AcmeDnsSettings { SkipPropagationCheck = true, FollowCname = false });
                    DnsProviderException e = await ThrowsAsync(() => broken.PresentAsync("sbtest.example", "t", "k"));
                    Check.Contains(e.Message, "boom", "a provider's own exception is wrapped with its name");
                }),
                PolicyTestKit.Case(s, "RenewalInfoId", "ARI certificate identifier (RFC 9773 section 4.1 example) and the renewal time chosen inside the window", () =>
                {
                    using X509Certificate2 cert = CertificateWith(Convert.FromHexString("69885B6B87464041E1B37B847BA0AE2CDE01C8D4"), new byte[] { 0x00, 0x87, 0x65, 0x43, 0x21 });
                    Check.Equal("aYhba4dGQEHhs3uEe6CuLN4ByNQ.AIdlQyE", AcmeRenewalInfo.CertificateIdentifier(cert), "identifier");

                    DateTime start = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
                    AcmeRenewalInfo info = new AcmeRenewalInfo("id", start, start.AddDays(2), null, TimeSpan.FromHours(6));
                    for (int i = 0; i < 50; i++)
                    {
                        DateTime at = info.SelectRenewalTime(start.AddDays(-10));
                        Check.True(at >= start && at < start.AddDays(2), "inside the window: " + at.ToString("o"));
                    }
                    DateTime late = start.AddDays(1);
                    Check.True(info.SelectRenewalTime(late) >= late, "never before now");
                    DateTime after = start.AddDays(5);
                    Check.Equal(after, info.SelectRenewalTime(after), "a window in the past: now");

                    using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    using X509Certificate2 noAki = new CertificateRequest("CN=x", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                    bool threw = false;
                    try
                    {
                        AcmeRenewalInfo.CertificateIdentifier(noAki);
                    }
                    catch (ArgumentException)
                    {
                        threw = true;
                    }
                    Check.True(threw, "no authority key identifier: refused");
                }),
                PolicyTestKit.AsyncCase(s, "RenewalInfoClient", "The client reads renewalInfo from the directory, GETs {url}/{id}, parses the window, explanation and Retry-After; none offered: null", async () =>
                {
                    using X509Certificate2 cert = CertificateWith(Convert.FromHexString("69885B6B87464041E1B37B847BA0AE2CDE01C8D4"), new byte[] { 0x00, 0x87, 0x65, 0x43, 0x21 });
                    ScriptedHttp http = new ScriptedHttp(req =>
                    {
                        string path = req.RequestUri!.AbsolutePath;
                        if (path == "/dir") return Json("{\"newNonce\":\"https://acme.test/nonce\",\"newAccount\":\"https://acme.test/acct\",\"newOrder\":\"https://acme.test/order\",\"renewalInfo\":\"https://acme.test/ari/\"}");
                        if (path == "/ari/aYhba4dGQEHhs3uEe6CuLN4ByNQ.AIdlQyE")
                        {
                            HttpResponseMessage r = Json("{\"suggestedWindow\":{\"start\":\"2026-03-01T00:00:00Z\",\"end\":\"2026-03-03T00:00:00Z\"},\"explanationURL\":\"https://acme.test/why\"}");
                            r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(21600));
                            return r;
                        }
                        if (path == "/dir2") return Json("{\"newNonce\":\"https://acme.test/nonce\",\"newAccount\":\"https://acme.test/acct\",\"newOrder\":\"https://acme.test/order\"}");
                        return Json("{\"type\":\"urn:ietf:params:acme:error:malformed\",\"detail\":\"no\"}", HttpStatusCode.NotFound);
                    });
                    using (AcmeClient client = new AcmeClient(new AcmeSettings { DirectoryUrl = "https://acme.test/dir" }, null, http))
                    {
                        AcmeRenewalInfo? info = await client.GetRenewalInfoAsync(cert);
                        Check.True(info != null, "window returned");
                        Check.Equal(new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), info!.WindowStartUtc, "start");
                        Check.Equal(new DateTime(2026, 3, 3, 0, 0, 0, DateTimeKind.Utc), info.WindowEndUtc, "end");
                        Check.Equal(DateTimeKind.Utc, info.WindowStartUtc.Kind, "UTC");
                        Check.Equal("https://acme.test/why", info.ExplanationUrl, "explanation");
                        Check.Equal(TimeSpan.FromHours(6), info.RetryAfter, "Retry-After");
                        Check.Equal("GET", http.Requests.Last().Method, "unauthenticated GET");
                    }
                    using (AcmeClient client = new AcmeClient(new AcmeSettings { DirectoryUrl = "https://acme.test/dir2" }, null, http))
                    {
                        Check.True(await client.GetRenewalInfoAsync(cert) == null, "no renewalInfo in the directory: null");
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.4 ACME DNS-01, wildcards, and renewal information (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            const string s = "V74Int_AcmeDns";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "Rfc2136Tsig", "RFC 2136 against a DNS server: TSIG-signed add and delete applied, signed answers verified, zone found by SOA; a wrong key is refused without leaking it", async () =>
                {
                    using FakeDnsServer server = new FakeDnsServer(Zone, "acme-key", TsigKey);
                    AcmeRfc2136Settings settings = new AcmeRfc2136Settings { Server = "127.0.0.1:" + server.Port, TsigKeyName = "acme-key", TsigSecret = Convert.ToBase64String(TsigKey) };
                    Rfc2136DnsProvider provider = new Rfc2136DnsProvider(settings, 60, 3000, null);
                    await provider.CreateTxtRecordAsync("_acme-challenge.a." + Zone, "value-1");
                    await provider.CreateTxtRecordAsync("_acme-challenge.a." + Zone, "value-2");
                    Check.Equal("value-1,value-2", String.Join(",", server.Txt("_acme-challenge.a." + Zone)), "both values added");
                    await provider.DeleteTxtRecordAsync("_acme-challenge.a." + Zone, "value-1");
                    Check.Equal("value-2", String.Join(",", server.Txt("_acme-challenge.a." + Zone)), "only one deleted");
                    Check.Equal(0, server.Refused.Count, "nothing refused: " + String.Join("; ", server.Refused));

                    AcmeRfc2136Settings wrong = new AcmeRfc2136Settings { Server = "127.0.0.1:" + server.Port, Zone = Zone, TsigKeyName = "acme-key", TsigSecret = Convert.ToBase64String(Encoding.ASCII.GetBytes("a-different-secret-key-value-123")) };
                    DnsProviderException e = await ThrowsAsync(() => new Rfc2136DnsProvider(wrong, 60, 3000, null).CreateTxtRecordAsync("_acme-challenge.b." + Zone, "v"));
                    Check.Contains(e.Message, "NOTAUTH", "refused: " + e.Message);
                    Check.False(e.Message.Contains(wrong.TsigSecret!, StringComparison.Ordinal), "no secret in the message");
                    Check.Equal(0, server.Txt("_acme-challenge.b." + Zone).Count, "not applied");

                    using FakeDnsServer open = new FakeDnsServer(Zone);
                    Rfc2136DnsProvider unsigned = new Rfc2136DnsProvider(new AcmeRfc2136Settings { Server = "127.0.0.1:" + open.Port, Zone = Zone }, 60, 3000, null);
                    await unsigned.CreateTxtRecordAsync("_acme-challenge.c." + Zone, "u");
                    Check.Equal("u", String.Join(",", open.Txt("_acme-challenge.c." + Zone)), "unsigned updates when no key is set");
                    DnsProviderException outside = await ThrowsAsync(() => unsigned.CreateTxtRecordAsync("_acme-challenge.other.example", "u"));
                    Check.Contains(outside.Message, "not inside", "names outside the configured zone refused");
                }),
                PolicyTestKit.AsyncCase(s, "PropagationAndCname", "Propagation waits until the value is visible (falling back to TCP on truncation); an _acme-challenge CNAME is followed to the delegated name", async () =>
                {
                    using FakeDnsServer server = new FakeDnsServer(Zone);
                    server.TruncateUdp = true;
                    server.SetCname("_acme-challenge.alias." + Zone, "alias.acme-delegation." + Zone);
                    DelayedDnsProvider dns = new DelayedDnsProvider(server, TimeSpan.FromMilliseconds(1500));
                    AcmeDnsSettings settings = new AcmeDnsSettings { Resolvers = new List<string> { "127.0.0.1:" + server.Port }, PropagationPollSeconds = 1, PropagationTimeoutSeconds = 30 };
                    DnsChallengeProvider provider = new DnsChallengeProvider(dns, settings);
                    await provider.PresentAsync("alias." + Zone, "t1", "ka-1");
                    await provider.PresentAsync("direct." + Zone, "t2", "ka-2");
                    DateTime started = DateTime.UtcNow;
                    await provider.WaitUntilReadyAsync();
                    Check.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(1000), "waited for the values to appear");
                    Check.Equal(DnsChallengeProvider.TxtValue("ka-1"), String.Join(",", server.Txt("alias.acme-delegation." + Zone)), "published at the CNAME target");
                    Check.Equal(DnsChallengeProvider.TxtValue("ka-2"), String.Join(",", server.Txt("_acme-challenge.direct." + Zone)), "published at the plain name");
                    Check.True(server.TcpQueries > 0, "answered over TCP after truncation");
                    await provider.CleanupAsync("alias." + Zone, "t1");
                    Check.Equal(0, server.Txt("alias.acme-delegation." + Zone).Count, "removed from the CNAME target");

                    // A value that never appears: the wait gives up after the timeout instead of failing the order.
                    AcmeDnsSettings quick = new AcmeDnsSettings { Resolvers = new List<string> { "127.0.0.1:" + server.Port }, PropagationPollSeconds = 1, PropagationTimeoutSeconds = 2 };
                    DnsChallengeProvider never = new DnsChallengeProvider(new RecordingDnsProvider("nowhere"), quick);
                    await never.PresentAsync("never." + Zone, "t3", "ka-3");
                    await never.WaitUntilReadyAsync();
                }),
                PolicyTestKit.AsyncCase(s, "SettingsMasked", "GET /settings masks every DNS provider secret, PUT keeps masked ones, DNS-01 without a provider is refused, GET /acme reports the challenge type", async () =>
                {
                    using ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: st =>
                    {
                        st.Acme.Dns.Cloudflare.ApiToken = "cf-secret";
                        st.Acme.Dns.Route53.SecretAccessKey = "aws-secret";
                        st.Acme.Dns.Route53.SessionToken = "aws-session";
                        st.Acme.Dns.Rfc2136.TsigSecret = Convert.ToBase64String(TsigKey);
                        st.Acme.Dns.Rfc2136.TsigKeyName = "k";
                        st.Acme.Dns.Webhook.BearerToken = "hook-secret";
                    });
                    await h.StartAsync();
                    using HttpClient http = new HttpClient();
                    string body = await SendAsync(http, HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/settings"), null, 200);
                    foreach (string secret in new[] { "cf-secret", "aws-secret", "aws-session", Convert.ToBase64String(TsigKey), "hook-secret" })
                        Check.False(body.Contains(secret, StringComparison.Ordinal), "masked: " + secret.Substring(0, 3));
                    JsonNode tree = JsonNode.Parse(body)!;
                    Check.Equal("********", tree["Acme"]!["Dns"]!["Cloudflare"]!["ApiToken"]!.GetValue<string>(), "mask shown");
                    Check.Equal("Http01", tree["Acme"]!["ChallengeType"]!.GetValue<string>(), "challenge type as text");

                    tree["Acme"]!["Dns"]!["Provider"] = "Webhook";
                    tree["Acme"]!["Dns"]!["Webhook"]!["Url"] = "http://127.0.0.1:9/hook";
                    await SendAsync(http, HttpMethod.Put, h.ManagementUrl("/_sb/v1.0/settings"), tree, 200);
                    AcmeDnsSettings live = h.Settings.Acme.Dns;
                    Check.Equal("cf-secret", live.Cloudflare.ApiToken, "Cloudflare token kept");
                    Check.Equal("aws-secret", live.Route53.SecretAccessKey, "AWS secret kept");
                    Check.Equal("aws-session", live.Route53.SessionToken, "AWS session token kept");
                    Check.Equal(Convert.ToBase64String(TsigKey), live.Rfc2136.TsigSecret, "TSIG secret kept");
                    Check.Equal("hook-secret", live.Webhook.BearerToken, "webhook token kept");
                    Check.Equal(AcmeDnsProviderEnum.Webhook, live.Provider, "other changes saved");

                    JsonNode bad = JsonNode.Parse(await SendAsync(http, HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/settings"), null, 200))!;
                    bad["Acme"]!["Enable"] = true;
                    bad["Acme"]!["ChallengeType"] = "Dns01";
                    bad["Acme"]!["Dns"]!["Provider"] = "None";
                    string refused = await SendAsync(http, HttpMethod.Put, h.ManagementUrl("/_sb/v1.0/settings"), bad, 400);
                    Check.Contains(refused, "Acme.Dns.Provider is required", "reason");

                    JsonNode acme = JsonNode.Parse(await SendAsync(http, HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/acme"), null, 200))!;
                    Check.False(acme["Enabled"]!.GetValue<bool>(), "disabled");
                    Check.Equal("Http01", acme["ChallengeType"]!.GetValue<string>(), "challenge type reported");
                    Check.False(acme["UseRenewalInfo"]!.GetValue<bool>(), "ARI off");
                }),
                DockerCase(s, "PebbleWildcard", "Pebble issues a wildcard plus base certificate through DNS-01 (webhook provider to challtestsrv), served for any subdomain", async ct =>
                {
                    using PebbleFixture pebble = new PebbleFixture(TestPorts.Next());
                    using FakeHttpApi hook = new FakeHttpApi(async (path, json) =>
                    {
                        string fqdn = json["fqdn"]!.GetValue<string>();
                        if (path == "/hook/present") await pebble.SetTxtAsync(fqdn, json["value"]!.GetValue<string>());
                        else if (path == "/hook/cleanup") await pebble.ClearTxtAsync(fqdn);
                        else return 404;
                        return 200;
                    });
                    using DnsRig rig = await DnsRig.StartAsync(pebble, st =>
                    {
                        st.Acme.ChallengeType = AcmeChallengeTypeEnum.Dns01;
                        st.Acme.HostNames = new List<string> { "*.w." + Zone, "w." + Zone };
                        st.Acme.Dns.Provider = AcmeDnsProviderEnum.Webhook;
                        st.Acme.Dns.Webhook.Url = hook.Url + "/hook";
                        st.Acme.Dns.Webhook.BearerToken = "hook-bearer";
                        st.Acme.Dns.Resolvers = new List<string> { "127.0.0.1:" + pebble.DnsPort };
                        st.Acme.Dns.PropagationPollSeconds = 1;
                    });
                    AcmeStatus status = await rig.WaitForCertificateAsync();
                    Check.Equal("*.w." + Zone + ",w." + Zone, String.Join(",", status.Certificate!.DnsNames.OrderBy(n => n, StringComparer.Ordinal)), "wildcard and base in one certificate");
                    Check.Equal(AcmeChallengeTypeEnum.Dns01, status.ChallengeType, "status: DNS-01");
                    Check.Equal("Webhook", status.DnsProvider, "status: provider");
                    Check.True(hook.Requests.Count(r => r == "/hook/present") == 2, "two challenges presented (base and wildcard share a name): " + String.Join(",", hook.Requests));
                    Check.True(hook.Requests.Contains("/hook/cleanup"), "cleaned up");
                    Check.True(hook.Authorizations.All(a => a == "Bearer hook-bearer"), "bearer sent");

                    using X509Certificate2 root = pebble.IssuingRoot();
                    X509Certificate2 served = await HandshakeAsync(rig.HttpsPort, "anything.w." + Zone);
                    Check.Equal(status.Certificate.Thumbprint, served.Thumbprint, "served for a subdomain through the wildcard");
                }),
                DockerCase(s, "PebbleHostProvider", "A DNS provider supplied in code (SwitchboardHostOptions.DnsProvider) is used for DNS-01 and reported as host:<name>", async ct =>
                {
                    using PebbleFixture pebble = new PebbleFixture(TestPorts.Next());
                    ChallTestSrvProvider provider = new ChallTestSrvProvider(pebble);
                    using DnsRig rig = await DnsRig.StartAsync(pebble, st =>
                    {
                        st.Acme.ChallengeType = AcmeChallengeTypeEnum.Dns01;
                        st.Acme.HostNames = new List<string> { "h." + Zone };
                        st.Acme.Dns.SkipPropagationCheck = true;
                    }, new SwitchboardHostOptions { DnsProvider = provider });
                    AcmeStatus status = await rig.WaitForCertificateAsync();
                    Check.Equal("host:challtestsrv", status.DnsProvider, "reported");
                    Check.True(provider.Created >= 1 && provider.Deleted >= 1, "used: " + provider.Created + "/" + provider.Deleted);
                }),
                DockerCase(s, "PebbleRenewalInfo", "With UseRenewalInfo the ARI window is fetched and drives renewal; a window moved into the past (as for a revoked certificate) renews at once, replacing the old one", async ct =>
                {
                    using PebbleFixture pebble = new PebbleFixture(TestPorts.Next());
                    using DnsRig rig = await DnsRig.StartAsync(pebble, st =>
                    {
                        st.Acme.UseRenewalInfo = true;
                        st.Acme.HostNames = new List<string> { "ari." + Zone };
                        st.Acme.HttpChallengePort = pebble.ChallengePort;
                        st.Acme.HttpChallengeHostname = PebbleFixture.ChallengeBindAddress;
                    });
                    AcmeStatus first = await rig.WaitForCertificateAsync();
                    AcmeCertificateService svc = rig.Daemon.AcmeService;
                    await svc.RefreshRenewalInfoAsync(true);
                    AcmeStatus withWindow = svc.Status();
                    Check.True(withWindow.UseRenewalInfo, "on");
                    Check.True(withWindow.RenewalInfo != null && withWindow.RenewalInfo.Supported == true, "Pebble offers ARI: " + withWindow.RenewalInfo?.LastError);
                    AcmeRenewalInfoStatus ri = withWindow.RenewalInfo!;
                    Check.True(ri.WindowStartUtc != null && ri.WindowEndUtc > ri.WindowStartUtc, "window");
                    Check.True(ri.SelectedUtc >= ri.WindowStartUtc && ri.SelectedUtc < ri.WindowEndUtc, "renewal time chosen inside it");
                    Check.Equal(ri.SelectedUtc, withWindow.RenewalDueUtc, "renewal due follows ARI");
                    Check.Equal(AcmeRenewalReasonEnum.RenewalInfo, withWindow.NextRenewalReason, "reason");
                    Check.True(ri.NextCheckUtc > DateTime.UtcNow.AddMinutes(30), "Retry-After honored");

                    string firstThumb = first.Certificate!.Thumbprint;
                    X509Certificate2 leaf = await HandshakeAsync(rig.HttpsPort, "ari." + Zone);
                    DateTime past = DateTime.UtcNow.AddHours(-2);
                    await pebble.SetRenewalInfoAsync(leaf.ExportCertificatePem(),
                        "{\"suggestedWindow\":{\"start\":\"" + past.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",\"end\":\"" + past.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ssZ") + "\"}}");
                    Check.True(await svc.RefreshRenewalInfoAsync(true), "due now");
                    Check.Equal(AcmeRenewalReasonEnum.RenewalInfoImmediate, svc.Status().NextRenewalReason, "reason: immediate");
                    // The background loop does the same on its next wake; check now rather than wait for it.
                    Check.True(await svc.CheckAsync(false), "check renews: " + svc.Status().LastError + Environment.NewLine + pebble.Logs());
                    AcmeStatus renewed = svc.Status();
                    Check.True(renewed.LastError == null, "renewed without error: " + renewed.LastError);
                    Check.True(!String.Equals(renewed.Certificate!.Thumbprint, firstThumb, StringComparison.Ordinal), "a new certificate");
                    Check.False(await svc.CheckAsync(false) && !String.Equals(svc.Status().Certificate!.Thumbprint, renewed.Certificate.Thumbprint, StringComparison.Ordinal), "and only one");
                    await svc.RefreshRenewalInfoAsync(true);
                    Check.Equal(AcmeRenewalReasonEnum.RenewalInfo, svc.Status().NextRenewalReason, "the new certificate gets its own window");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.4 ACME DNS-01, wildcards, and renewal information (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor DockerCase(string suiteId, string caseId, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: body, tags: null, skipReason: PebbleFixture.SkipReason);
        }

        private static TokenCipher Cipher()
        {
            byte[] key = new byte[32];
            Array.Fill(key, (byte)0x33);
            return new TokenCipher(key);
        }

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        private static HttpResponseMessage Xml(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private static async Task<DnsProviderException> ThrowsAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (DnsProviderException e)
            {
                return e;
            }
            throw new InvalidOperationException("Expected a DnsProviderException.");
        }

        private static X509Certificate2 CertificateWith(byte[] authorityKeyId, byte[] serial)
        {
            using ECDsa issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest request = new CertificateRequest("CN=ari.sbtest.example", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(authorityKeyId));
            return request.Create(new X500DistinguishedName("CN=Test Issuer"), X509SignatureGenerator.CreateForECDsa(issuerKey), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60), serial);
        }

        private static async Task<string> SendAsync(HttpClient http, HttpMethod method, string url, JsonNode? body, int expectStatus)
        {
            using HttpRequestMessage req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sbadmin");
            if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            Check.Equal(expectStatus, (int)resp.StatusCode, method + " " + url + ": " + text);
            return text;
        }

        private static async Task<X509Certificate2> HandshakeAsync(int port, string sni)
        {
            using TcpClient tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
            using SslStream ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = sni }).ConfigureAwait(false);
            return new X509Certificate2(ssl.RemoteCertificate!);
        }

        #endregion

        #region Private-Classes

        private sealed class ScriptedRequest
        {
            public string Method { get; set; } = "";
            public string Path { get; set; } = "";
            public string Body { get; set; } = "";
            public string? Authorization { get; set; }
            public string? ContentType { get; set; }
            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class ScriptedHttp : HttpMessageHandler
        {
            public List<ScriptedRequest> Requests { get; } = new List<ScriptedRequest>();

            private readonly Func<HttpRequestMessage, HttpResponseMessage> _Answer;

            public ScriptedHttp(Func<HttpRequestMessage, HttpResponseMessage> answer)
            {
                _Answer = answer;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                ScriptedRequest r = new ScriptedRequest
                {
                    Method = request.Method.Method,
                    Path = request.RequestUri!.PathAndQuery,
                    Body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false) : "",
                    Authorization = request.Headers.Authorization?.ToString(),
                    ContentType = request.Content?.Headers.ContentType?.MediaType
                };
                foreach (KeyValuePair<string, IEnumerable<string>> h in request.Headers) r.Headers[h.Key] = String.Join(",", h.Value);
                lock (Requests) Requests.Add(r);
                return _Answer(request);
            }
        }

        private sealed class RecordingDnsProvider : IDnsProvider
        {
            public string Name { get; }
            public bool Fail { get; set; }
            public List<string> Calls { get; } = new List<string>();

            public RecordingDnsProvider(string name)
            {
                Name = name;
            }

            public Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
            {
                if (Fail) throw new InvalidOperationException("provider exploded");
                lock (Calls) Calls.Add("add " + recordName + " " + value);
                return Task.CompletedTask;
            }

            public Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
            {
                lock (Calls) Calls.Add("delete " + recordName + " " + value);
                return Task.CompletedTask;
            }
        }

        // Adds to the fake DNS server after a delay, as a provider whose changes take time to reach the name servers.
        private sealed class DelayedDnsProvider : IDnsProvider
        {
            public string Name => "delayed";

            private readonly FakeDnsServer _Server;
            private readonly TimeSpan _Delay;

            public DelayedDnsProvider(FakeDnsServer server, TimeSpan delay)
            {
                _Server = server;
                _Delay = delay;
            }

            public Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(_Delay).ConfigureAwait(false);
                    _Server.AddTxt(recordName, value);
                });
                return Task.CompletedTask;
            }

            public Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
            {
                if (_Server.Txt(recordName).Contains(value)) RemoveTxt(recordName, value);
                return Task.CompletedTask;
            }

            private void RemoveTxt(string recordName, string value)
            {
                byte[] del = DnsUpdateMessage.BuildDelete(1, Zone, recordName, value);
                using UdpClient udp = new UdpClient();
                udp.Send(del, del.Length, new IPEndPoint(IPAddress.Loopback, _Server.Port));
                IPEndPoint? from = null;
                udp.Client.ReceiveTimeout = 3000;
                udp.Receive(ref from);
            }
        }

        private sealed class ChallTestSrvProvider : IDnsProvider
        {
            public string Name => "challtestsrv";
            public int Created;
            public int Deleted;

            private readonly PebbleFixture _Pebble;

            public ChallTestSrvProvider(PebbleFixture pebble)
            {
                _Pebble = pebble;
            }

            public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
            {
                await _Pebble.SetTxtAsync(recordName, value).ConfigureAwait(false);
                Interlocked.Increment(ref Created);
            }

            public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
            {
                await _Pebble.ClearTxtAsync(recordName).ConfigureAwait(false);
                Interlocked.Increment(ref Deleted);
            }
        }

        // A JSON-over-HTTP endpoint on 127.0.0.1 (the webhook DNS provider's target).
        private sealed class FakeHttpApi : IDisposable
        {
            public string Url { get; }
            public ConcurrentQueue<string> Requests { get; } = new ConcurrentQueue<string>();
            public ConcurrentQueue<string> Authorizations { get; } = new ConcurrentQueue<string>();

            private readonly HttpListener _Listener = new HttpListener();
            private readonly Func<string, JsonNode, Task<int>> _Handle;

            public FakeHttpApi(Func<string, JsonNode, Task<int>> handle)
            {
                _Handle = handle;
                int port = TestPorts.Next();
                Url = "http://127.0.0.1:" + port;
                _Listener.Prefixes.Add(Url + "/");
                _Listener.Start();
                _ = Task.Run(LoopAsync);
            }

            public void Dispose()
            {
                try
                {
                    _Listener.Stop();
                    _Listener.Close();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            private async Task LoopAsync()
            {
                while (_Listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try
                    {
                        ctx = await _Listener.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    try
                    {
                        string path = ctx.Request.Url!.AbsolutePath;
                        Requests.Enqueue(path);
                        Authorizations.Enqueue(ctx.Request.Headers["Authorization"] ?? "");
                        using StreamReader reader = new StreamReader(ctx.Request.InputStream);
                        JsonNode json = JsonNode.Parse(await reader.ReadToEndAsync().ConfigureAwait(false)) ?? new JsonObject();
                        ctx.Response.StatusCode = await _Handle(path, json).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        ctx.Response.StatusCode = 500;
                    }
                    ctx.Response.Close();
                }
            }
        }

        /// <summary>
        /// A Switchboard instance with ACME on, pointed at Pebble, with a TLS listener and management.
        /// </summary>
        private sealed class DnsRig : IDisposable
        {
            public int HttpsPort { get; }
            public int ManagementPort { get; }
            public SwitchboardDaemon Daemon { get; private set; } = null!;

            private readonly PebbleFixture _Pebble;
            private readonly string _DbPath;
            private TestDatabaseLease? _Database;

            private DnsRig(PebbleFixture pebble)
            {
                _Pebble = pebble;
                HttpsPort = TestPorts.Next();
                ManagementPort = TestPorts.Next();
                _DbPath = Path.Combine(Path.GetTempPath(), "switchboard_acmedns_" + Guid.NewGuid().ToString("N") + ".db");
            }

            public static async Task<DnsRig> StartAsync(PebbleFixture pebble, Action<SwitchboardSettings> configure, SwitchboardHostOptions? options = null)
            {
                DnsRig rig = new DnsRig(pebble);
                try
                {
                    rig._Database = await TestDatabaseLease.CreateAsync(rig._DbPath).ConfigureAwait(false);
                    SwitchboardSettings st = new SwitchboardSettings();
                    st.Listeners.Http.Add(new HttpListenerSettings("https", "127.0.0.1", rig.HttpsPort, true));
                    st.Management.Hostname = "127.0.0.1";
                    st.Management.Port = rig.ManagementPort;
                    st.Management.Enable = true;
                    st.Management.SecretEncryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)0x5a, 32).ToArray());
                    st.Logging.ConsoleLogging = false;
                    st.Logging.MinimumSeverity = 7;
                    rig._Database.ApplyTo(st.Database);
                    st.RequestHistory.Enable = false;
                    st.Acme.Enable = true;
                    st.Acme.DirectoryUrl = pebble.DirectoryUrl;
                    st.Acme.TrustedCaCertificateFile = pebble.CaFile;
                    st.Acme.AcceptTermsOfService = true;
                    st.Acme.RetryAfterFailureSeconds = 3600;
                    st.Acme.OrderTimeoutSeconds = 60;
                    st.Acme.RedirectHttpToHttps = false;
                    st.Acme.HttpChallengePort = TestPorts.Next();
                    st.Acme.HttpChallengeHostname = "127.0.0.1";
                    configure(st);
                    rig.Daemon = options != null ? new SwitchboardDaemon(st, options) : new SwitchboardDaemon(st);
                }
                catch
                {
                    rig.Dispose();
                    throw;
                }
                return rig;
            }

            public async Task<AcmeStatus> WaitForCertificateAsync()
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(120);
                while (true)
                {
                    AcmeStatus status = Daemon.AcmeService.Status();
                    if (status.Certificate != null && !status.Certificate.Placeholder && !status.Renewing) return status;
                    if (DateTime.UtcNow > deadline || (status.LastError != null && !status.Renewing))
                        throw new TimeoutException("No certificate was issued. Last error: " + status.LastError + Environment.NewLine + _Pebble.Logs());
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }

            public void Dispose()
            {
                Daemon?.Dispose();
                _Database?.Dispose();
                foreach (string suffix in new[] { "", "-shm", "-wal" })
                {
                    try
                    {
                        File.Delete(_DbPath + suffix);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        }

        #endregion
    }
}
