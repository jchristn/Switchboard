#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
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
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Automatic TLS with ACME (V6_PLAN item 23): the protocol pieces and storage without a network, then issuing,
    /// serving, renewing, and failing against Pebble (Let's Encrypt's test server) in Docker.
    /// </summary>
    public static class V6AcmeSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites (Pebble; skipped without Docker).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { ListenerSuite(), PebbleSuite() };

        #endregion

        #region Private-Members

        private const string HostA = "a.sbtest.example";
        private const string HostB = "b.sbtest.example";
        private const string HostC = "c.sbtest.example";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            const string s = "V6Unit_Acme";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Base64Url", "Base64url encodes without padding or +/ and decodes with or without padding", () =>
                {
                    byte[] data = new byte[] { 0xfb, 0xff, 0xfe, 0x01 };
                    string encoded = AcmeJws.Encode(data);
                    Check.Equal("-__-AQ", encoded, "url-safe alphabet, no padding");
                    Check.Equal(Convert.ToHexString(data), Convert.ToHexString(AcmeJws.Decode(encoded)), "round trip");
                    Check.Equal(Convert.ToHexString(data), Convert.ToHexString(AcmeJws.Decode(encoded + "==")), "padding tolerated");
                }),
                PolicyTestKit.Case(s, "JwkThumbprint", "The JWK has the RFC 7638 members in order, and the thumbprint is the SHA-256 of it", () =>
                {
                    using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    ECParameters p = key.ExportParameters(false);
                    string expectedJwk = "{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"" + AcmeJws.Encode(p.Q.X!) + "\",\"y\":\"" + AcmeJws.Encode(p.Q.Y!) + "\"}";
                    Check.Equal(expectedJwk, AcmeJws.Jwk(key).ToJsonString(), "canonical JWK");
                    string thumb = AcmeJws.Thumbprint(key);
                    Check.Equal(AcmeJws.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(expectedJwk))), thumb, "thumbprint");
                    Check.Equal(43, thumb.Length, "32 bytes base64url");
                    Check.Equal("tok123." + thumb, AcmeJws.KeyAuthorization("tok123", key), "key authorization");
                    using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
                    Check.Throws<ArgumentException>(() => AcmeJws.Jwk(p384), "only P-256 account keys");
                }),
                PolicyTestKit.Case(s, "SignedRequest", "A signed request carries alg, nonce, url, and jwk or kid, and its ES256 signature verifies", () =>
                {
                    using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    JsonObject first = AcmeJws.Sign(key, "https://acme.test/new-acct", "n1", null, new JsonObject { ["termsOfServiceAgreed"] = true });
                    JsonObject header = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(AcmeJws.Decode(first["protected"]!.GetValue<string>())))!;
                    Check.Equal("ES256", header["alg"]!.GetValue<string>(), "alg");
                    Check.Equal("n1", header["nonce"]!.GetValue<string>(), "nonce");
                    Check.Equal("https://acme.test/new-acct", header["url"]!.GetValue<string>(), "url");
                    Check.True(header["jwk"] != null && header["kid"] == null, "new account sends the JWK");
                    Check.True(Verifies(key, first), "signature verifies");

                    JsonObject later = AcmeJws.Sign(key, "https://acme.test/order/1", "n2", "https://acme.test/acct/7", null);
                    JsonObject header2 = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(AcmeJws.Decode(later["protected"]!.GetValue<string>())))!;
                    Check.Equal("https://acme.test/acct/7", header2["kid"]!.GetValue<string>(), "kid");
                    Check.True(header2["jwk"] == null, "no JWK with kid");
                    Check.Equal("", later["payload"]!.GetValue<string>(), "POST-as-GET has an empty payload");
                    Check.True(Verifies(key, later), "POST-as-GET signature verifies");

                    JsonObject tampered = (JsonObject)later.DeepClone();
                    tampered["payload"] = AcmeJws.Encode("{}");
                    Check.False(Verifies(key, tampered), "a changed payload does not verify");
                }),
                PolicyTestKit.Case(s, "ExternalAccountBinding", "External account binding is the account JWK signed HS256 with the decoded HMAC key", () =>
                {
                    using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    JsonObject eab = AcmeJws.ExternalAccountBinding(key, PebbleFixture.EabKeyId, PebbleFixture.EabHmacKey, "https://acme.test/new-acct");
                    JsonObject header = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(AcmeJws.Decode(eab["protected"]!.GetValue<string>())))!;
                    Check.Equal("HS256", header["alg"]!.GetValue<string>(), "alg");
                    Check.Equal(PebbleFixture.EabKeyId, header["kid"]!.GetValue<string>(), "kid");
                    Check.Equal("https://acme.test/new-acct", header["url"]!.GetValue<string>(), "url");
                    Check.Equal(AcmeJws.Jwk(key).ToJsonString(), Encoding.UTF8.GetString(AcmeJws.Decode(eab["payload"]!.GetValue<string>())), "payload is the JWK");
                    byte[] mac = HMACSHA256.HashData(AcmeJws.Decode(PebbleFixture.EabHmacKey), Encoding.ASCII.GetBytes(eab["protected"]!.GetValue<string>() + "." + eab["payload"]!.GetValue<string>()));
                    Check.Equal(AcmeJws.Encode(mac), eab["signature"]!.GetValue<string>(), "HMAC");
                }),
                PolicyTestKit.Case(s, "SigningRequest", "The signing request names the first host as CN and every host as a SAN, for EC and RSA keys", () =>
                {
                    foreach (AcmeKeyTypeEnum type in new[] { AcmeKeyTypeEnum.EcdsaP256, AcmeKeyTypeEnum.Rsa2048 })
                    {
                        using AsymmetricAlgorithm key = AcmeCertificates.CreateKey(type);
                        byte[] der = AcmeCertificates.CreateSigningRequest(key, new List<string> { HostA, HostB });
                        CertificateRequest csr = CertificateRequest.LoadSigningRequest(der, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
                        Check.Equal("CN=" + HostA, csr.SubjectName.Name, type + " subject");
                        X509SubjectAlternativeNameExtension san = csr.CertificateExtensions.OfType<X509SubjectAlternativeNameExtension>().Single();
                        Check.Equal(HostA + "," + HostB, String.Join(",", san.EnumerateDnsNames()), type + " SANs");
                    }
                    using AsymmetricAlgorithm k = AcmeCertificates.CreateKey(AcmeKeyTypeEnum.EcdsaP256);
                    Check.Throws<ArgumentException>(() => AcmeCertificates.CreateSigningRequest(k, new List<string>()), "no names");
                }),
                PolicyTestKit.Case(s, "SigningRequestLongNames", "A name over 64 characters is never the CN: the first that fits is, or the subject is empty; every name stays a SAN", () =>
                {
                    string longName = new string('a', 60) + ".sbtest.example";
                    using AsymmetricAlgorithm key = AcmeCertificates.CreateKey(AcmeKeyTypeEnum.EcdsaP256);
                    CertificateRequest both = CertificateRequest.LoadSigningRequest(AcmeCertificates.CreateSigningRequest(key, new List<string> { longName, HostA }), HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
                    Check.Equal("CN=" + HostA, both.SubjectName.Name, "first name that fits");
                    Check.Equal(longName + "," + HostA, String.Join(",", both.CertificateExtensions.OfType<X509SubjectAlternativeNameExtension>().Single().EnumerateDnsNames()), "SANs");
                    CertificateRequest only = CertificateRequest.LoadSigningRequest(AcmeCertificates.CreateSigningRequest(key, new List<string> { longName }), HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
                    Check.Equal("", only.SubjectName.Name, "empty subject");
                    Check.Equal(longName, only.CertificateExtensions.OfType<X509SubjectAlternativeNameExtension>().Single().EnumerateDnsNames().Single(), "SAN");
                    using X509Certificate2 placeholder = AcmeCertificates.Load(AcmeCertificates.CreatePlaceholder(new List<string> { longName }));
                    Check.True(AcmeCertificates.IsPlaceholder(placeholder), "placeholder still marked");
                    Check.Equal(longName, AcmeCertificates.DnsNames(placeholder).Single(), "placeholder SAN");
                }),
                PolicyTestKit.Case(s, "AssembleChain", "The PEM chain and key become a PKCS#12 with the leaf's key and the intermediates; a wrong key or bad PEM is an AcmeException", () =>
                {
                    using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    string chain = IssueChain(key, new List<string> { HostA, HostB }, out string caSubject);
                    byte[] pfx = AcmeCertificates.Assemble(chain, key);
                    using X509Certificate2 leaf = AcmeCertificates.Load(pfx);
                    Check.True(leaf.HasPrivateKey, "leaf has its key");
                    Check.Equal(caSubject, leaf.Issuer, "issuer");
                    Check.True(AcmeCertificates.Covers(leaf, new[] { HostA, HostB }), "covers both");
                    Check.False(AcmeCertificates.Covers(leaf, new[] { HostC }), "not another name");
                    Check.False(AcmeCertificates.IsPlaceholder(leaf), "not a placeholder");
                    List<X509Certificate2> intermediates = AcmeCertificates.Intermediates(pfx);
                    Check.Equal(1, intermediates.Count, "intermediate kept");
                    Check.Equal(caSubject, intermediates[0].Subject, "the issuing CA");
                    foreach (X509Certificate2 c in intermediates) c.Dispose();

                    using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    Check.Throws<AcmeException>(() => AcmeCertificates.Assemble(chain, other), "key mismatch");
                    Check.Throws<AcmeException>(() => AcmeCertificates.Assemble("", key), "empty chain");
                }),
                PolicyTestKit.Case(s, "Placeholder", "The placeholder is self-signed for the host names, has its key, and lasts seven days", () =>
                {
                    using X509Certificate2 cert = AcmeCertificates.Load(AcmeCertificates.CreatePlaceholder(new List<string> { HostA, HostB }));
                    Check.True(AcmeCertificates.IsPlaceholder(cert), "marked");
                    Check.True(cert.HasPrivateKey, "has key");
                    Check.Equal(cert.Subject, cert.Issuer, "self-signed");
                    Check.True(AcmeCertificates.Covers(cert, new[] { HostA, HostB }), "names");
                    double days = (cert.NotAfter - cert.NotBefore).TotalDays;
                    Check.True(days > 6.9 && days < 7.1, "seven days, was " + days);
                    using X509Certificate2 none = AcmeCertificates.Load(AcmeCertificates.CreatePlaceholder(new List<string>()));
                    Check.Equal("localhost", AcmeCertificates.DnsNames(none).Single(), "localhost when there are no names");
                }),
                PolicyTestKit.Case(s, "RenewalDue", "Renewal is due RenewBeforeDays before expiry, or with a third of the lifetime left when sooner", () =>
                {
                    DateTime start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                    Check.Equal(start.AddDays(60), AcmeCertificateService.RenewalDue(start, start.AddDays(90), 30), "90-day certificate, 30 days");
                    Check.Equal(start.AddDays(80), AcmeCertificateService.RenewalDue(start, start.AddDays(90), 10), "RenewBeforeDays 10");
                    Check.Equal(start.AddDays(4), AcmeCertificateService.RenewalDue(start, start.AddDays(6), 30), "6-day certificate renews with 2 days left");
                }),
                PolicyTestKit.Case(s, "SettingsJsonWithCertificates", "Settings holding a loaded certificate and chain serialize (as null) and read back without them", () =>
                {
                    using X509Certificate2 cert = AcmeCertificates.Load(AcmeCertificates.CreatePlaceholder(new List<string> { HostA }));
                    using X509Certificate2 extra = AcmeCertificates.Load(AcmeCertificates.CreatePlaceholder(new List<string> { HostB }));
                    WatsonWebserver.Core.Settings.SslSettings ssl = new WatsonWebserver.Core.Settings.SslSettings { Enable = true };
                    ssl.SslCertificate = cert;
                    ssl.SslCertificateChain = new X509Certificate2Collection(extra);
                    JsonSerializerOptions options = new JsonSerializerOptions
                    {
                        Converters = { new CertificateJsonConverter(), new CertificateCollectionJsonConverter() }
                    };
                    string json = JsonSerializer.Serialize(ssl, options);
                    Check.Contains(json, "\"SslCertificate\":null", "certificate written as null");
                    Check.Contains(json, "\"SslCertificateChain\":null", "chain written as null");
                    WatsonWebserver.Core.Settings.SslSettings back = JsonSerializer.Deserialize<WatsonWebserver.Core.Settings.SslSettings>(
                        "{\"Enable\":true,\"SslCertificate\":{\"x\":1},\"SslCertificateChain\":[{\"y\":2}]}", options)!;
                    Check.True(back.Enable, "other fields read");
                    Check.True(back.SslCertificate == null, "certificate ignored on read");
                    Check.True(back.SslCertificateChain == null, "chain ignored on read");
                }),
                PolicyTestKit.Case(s, "SettingsDefaults", "Settings default to Let's Encrypt and port 80, blank directory falls back, and numbers are clamped", () =>
                {
                    AcmeSettings a = new AcmeSettings();
                    Check.False(a.Enable, "off by default");
                    Check.Equal(AcmeSettings.LetsEncryptProduction, a.DirectoryUrl, "Let's Encrypt");
                    Check.False(a.AcceptTermsOfService, "terms not accepted by default");
                    Check.Equal(80, a.HttpChallengePort, "port 80");
                    Check.Equal("*", a.HttpChallengeHostname, "every interface");
                    Check.True(a.RedirectHttpToHttps, "redirect on");
                    Check.Equal(0, a.HttpsRedirectPort, "redirect port follows the listener");
                    Check.True(a.IncludeEndpointHosts, "endpoint hosts on");
                    Check.Equal(30, a.RenewBeforeDays, "30 days");
                    Check.Equal(AcmeKeyTypeEnum.EcdsaP256, a.KeyType, "P-256");
                    a.DirectoryUrl = " ";
                    Check.Equal(AcmeSettings.LetsEncryptProduction, a.DirectoryUrl, "blank falls back");
                    a.RenewBeforeDays = 500; Check.Equal(89, a.RenewBeforeDays, "renew clamp high");
                    a.RenewBeforeDays = 0; Check.Equal(1, a.RenewBeforeDays, "renew clamp low");
                    a.HttpChallengePort = 0; Check.Equal(1, a.HttpChallengePort, "port clamp");
                    a.HttpsRedirectPort = -1; Check.Equal(0, a.HttpsRedirectPort, "redirect port clamp low");
                    a.HttpsRedirectPort = 70000; Check.Equal(65535, a.HttpsRedirectPort, "redirect port clamp high");
                    a.CheckIntervalSeconds = 1; Check.Equal(10, a.CheckIntervalSeconds, "check clamp");
                    a.RequestTimeoutMs = 5; Check.Equal(1000, a.RequestTimeoutMs, "timeout clamp");
                    a.HostNames = null!; Check.Equal(0, a.HostNames.Count, "null host list becomes empty");
                    SwitchboardSettings root = new SwitchboardSettings { Acme = null! };
                    Check.True(root.Acme != null, "null section becomes defaults");
                    string json = JsonSerializer.Serialize(new AcmeSettings { KeyType = AcmeKeyTypeEnum.Rsa2048 });
                    Check.Contains(json, "\"KeyType\":\"Rsa2048\"", "key type serializes as text");
                }),
                PolicyTestKit.AsyncCase(s, "HostNames", "Host names come from Acme.HostNames and endpoints' exact Hosts; wildcards, IPs, single labels, and bad names are skipped", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Acme.HostNames = new List<string> { "B.sbtest.example.", HostA, "*.wild.example", "192.0.2.4", "bad_name.example", " ", "localhost", "Intranet." };
                        settings.Endpoints.Add(new ApiEndpoint { Identifier = "e1", Hosts = new List<string> { HostC, "*.other.example", HostA } });
                        using AcmeCertificateService svc = new AcmeCertificateService(settings, new AcmeStore(db.Client.AcmeRecords, Cipher()), null);
                        Check.Equal(HostA + "," + HostB + "," + HostC, String.Join(",", svc.DesiredHostNames()), "lowercased, deduplicated, sorted, endpoint hosts included");
                        Check.Equal("*.other.example,*.wild.example,192.0.2.4,bad_name.example,intranet,localhost", String.Join(",", svc.SkippedHostNames()), "skipped");
                        settings.Acme.IncludeEndpointHosts = false;
                        Check.Equal(HostA + "," + HostB, String.Join(",", svc.DesiredHostNames()), "endpoint hosts off");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
                PolicyTestKit.AsyncCase(s, "StoreEncrypted", "The account key and certificate round-trip through the database encrypted; a different key cannot read them", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        AcmeStore store = new AcmeStore(db.Client.AcmeRecords, Cipher());
                        using ECDsa accountKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                        await store.WriteAccountAsync("https://acme.test/dir", new AcmeAccount("https://acme.test/acct/1", ImportCopy(accountKey)));
                        using AcmeAccount? account = await store.ReadAccountAsync("https://acme.test/dir");
                        Check.True(account != null, "account read back");
                        Check.Equal("https://acme.test/acct/1", account!.Url, "account URL");
                        Check.Equal(AcmeJws.Thumbprint(accountKey), AcmeJws.Thumbprint(account.Key), "same key");
                        Check.True(await store.ReadAccountAsync("https://other.test/dir") == null, "accounts are per directory");

                        byte[] pfx = AcmeCertificates.CreatePlaceholder(new List<string> { HostA });
                        await store.WriteCertificateAsync(new AcmeStoredCertificate("https://acme.test/dir", new List<string> { HostA }, pfx, new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc)));
                        AcmeStoredCertificate? cert = await store.ReadCertificateAsync();
                        Check.True(cert != null, "certificate read back");
                        Check.Equal(Convert.ToBase64String(pfx), Convert.ToBase64String(cert!.Pfx), "same bytes");
                        Check.Equal(HostA, cert.HostNames.Single(), "names");

                        AcmeRecord raw = (await db.Client.AcmeRecords.GetAsync(AcmeStore.CertificateId))!;
                        Check.False(raw.Value.Contains(Convert.ToBase64String(pfx).Substring(0, 40), StringComparison.Ordinal), "PKCS#12 not stored in the clear");
                        AcmeRecord rawAccount = (await db.Client.AcmeRecords.GetAsync(AcmeStore.AccountId("https://acme.test/dir")))!;
                        Check.False(rawAccount.Value.Contains(Convert.ToBase64String(accountKey.ExportPkcs8PrivateKey()).Substring(0, 40), StringComparison.Ordinal), "account key not stored in the clear");

                        AcmeStore wrongKey = new AcmeStore(db.Client.AcmeRecords, Cipher(0x22));
                        await Check.ThrowsAsync<CryptographicException>(() => wrongKey.ReadCertificateAsync(), "different key cannot decrypt");
                        AcmeStore noKey = new AcmeStore(db.Client.AcmeRecords, null);
                        await Check.ThrowsAsync<AcmeException>(() => noKey.ReadCertificateAsync(), "no key: a clear error");
                        await Check.ThrowsAsync<AcmeException>(() => noKey.WriteCertificateAsync(cert), "no key: cannot store");

                        await store.WriteChallengeAsync("tok", "tok.thumb");
                        Check.Equal("tok.thumb", await store.ReadChallengeAsync("tok"), "challenge stored");
                        await store.DeleteChallengeAsync("tok");
                        Check.True(await store.ReadChallengeAsync("tok") == null, "challenge deleted");
                        await store.DeleteChallengeAsync("tok");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
                PolicyTestKit.AsyncCase(s, "ClientProtocol", "The client retries badNonce, reports problem details, and refuses without accepted terms or a required account binding", async () =>
                {
                    ScriptedAcme acme = new ScriptedAcme { RejectNonces = 2 };
                    AcmeSettings settings = new AcmeSettings { DirectoryUrl = ScriptedAcme.Directory, AcceptTermsOfService = true, Email = "ops@sbtest.example" };
                    using (AcmeClient client = new AcmeClient(settings, null, acme))
                    {
                        using AcmeAccount account = await client.CreateAccountAsync();
                        Check.Equal("https://acme.test/acct/1", account.Url, "account URL from Location");
                        Check.Equal(3, acme.NewAccountCalls, "two badNonce rejections retried");
                        Check.Contains(acme.LastNewAccountPayload ?? "", "mailto:ops@sbtest.example", "contact sent");
                        Check.Contains(acme.LastNewAccountPayload ?? "", "\"termsOfServiceAgreed\":true", "terms agreed");
                        Check.True(acme.NoncesUsedTwice == 0, "no nonce reused");

                        acme.OrderProblem = "{\"type\":\"urn:ietf:params:acme:error:rateLimited\",\"detail\":\"too many certificates\",\"subproblems\":[{\"type\":\"urn:ietf:params:acme:error:rejectedIdentifier\",\"detail\":\"forbidden\",\"identifier\":{\"type\":\"dns\",\"value\":\"x.sbtest.example\"}}]}";
                        using AsymmetricAlgorithm key = AcmeCertificates.CreateKey(AcmeKeyTypeEnum.EcdsaP256);
                        AcmeException? e = null;
                        try { await client.OrderCertificateAsync(account, new List<string> { "x.sbtest.example" }, key, new HttpChallengeProvider()); }
                        catch (AcmeException ex) { e = ex; }
                        Check.True(e != null, "order failed");
                        Check.Equal("urn:ietf:params:acme:error:rateLimited", e!.ProblemType, "problem type");
                        Check.Equal(429, e.StatusCode, "status");
                        Check.Contains(e.Message, "too many certificates", "detail");
                        Check.Contains(e.Message, "x.sbtest.example: forbidden", "subproblem");
                    }

                    using (AcmeClient noTerms = new AcmeClient(new AcmeSettings { DirectoryUrl = ScriptedAcme.Directory }, null, new ScriptedAcme()))
                    {
                        AcmeException? e = null;
                        try { await noTerms.CreateAccountAsync(); } catch (AcmeException ex) { e = ex; }
                        Check.Contains(e?.Message ?? "", "AcceptTermsOfService", "terms required");
                        Check.Contains(e?.Message ?? "", "https://acme.test/terms", "terms URL shown");
                    }

                    using (AcmeClient noEab = new AcmeClient(new AcmeSettings { DirectoryUrl = ScriptedAcme.Directory, AcceptTermsOfService = true }, null, new ScriptedAcme { RequireEab = true }))
                    {
                        AcmeException? e = null;
                        try { await noEab.CreateAccountAsync(); } catch (AcmeException ex) { e = ex; }
                        Check.Contains(e?.Message ?? "", "ExternalAccountKeyId", "binding required");
                    }

                    using (AcmeClient broken = new AcmeClient(new AcmeSettings { DirectoryUrl = ScriptedAcme.Directory, AcceptTermsOfService = true }, null, new ScriptedAcme { OmitNewOrder = true }))
                    {
                        AcmeException? e = null;
                        try { await broken.GetDirectoryAsync(); } catch (AcmeException ex) { e = ex; }
                        Check.Contains(e?.Message ?? "", "newOrder", "incomplete directory");
                    }

                    using (AcmeClient unreachable = new AcmeClient(new AcmeSettings { DirectoryUrl = "https://127.0.0.1:" + TestPorts.Next() + "/dir", RequestTimeoutMs = 2000 }))
                    {
                        AcmeException? e = null;
                        try { await unreachable.GetDirectoryAsync(); } catch (AcmeException ex) { e = ex; }
                        Check.Contains(e?.Message ?? "", "Could not reach", "unreachable service");
                    }
                }),
                PolicyTestKit.AsyncCase(s, "ServiceFallsBack", "With no certificate stored the service serves a placeholder, turns TLS on, and records the failure when issuing fails", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Listeners.Http.Add(new HttpListenerSettings("tls", "127.0.0.1", TestPorts.Next(), true));
                        settings.Listeners.Http.Add(new HttpListenerSettings("plain", "127.0.0.1", TestPorts.Next(), false));
                        settings.Acme.Enable = true;
                        settings.Acme.HostNames = new List<string> { HostA };
                        settings.Acme.DirectoryUrl = "https://127.0.0.1:" + TestPorts.Next() + "/dir";
                        settings.Acme.RequestTimeoutMs = 2000;
                        using AcmeCertificateService svc = new AcmeCertificateService(settings, new AcmeStore(db.Client.AcmeRecords, Cipher()), null);
                        await svc.InitializeAsync();
                        Check.Equal(1, svc.TargetCount, "served on the one TLS listener");
                        Check.True(settings.Listeners.Http[0].Ssl.Enable, "TLS on");
                        Check.True(settings.Listeners.Http[0].Ssl.SslCertificate != null && AcmeCertificates.IsPlaceholder(settings.Listeners.Http[0].Ssl.SslCertificate), "placeholder on the listener");
                        Check.True(settings.Listeners.Http[1].Ssl.SslCertificate == null, "the listener without TLS is left alone");
                        AcmeStatus before = svc.Status();
                        Check.True(before.Certificate!.Placeholder, "status: placeholder");
                        Check.True(before.RenewalDueUtc == null, "no renewal time for a placeholder");

                        AcmeStatus after = await svc.RenewNowAsync();
                        Check.True(after.LastError != null && after.LastError.Contains("Could not reach", StringComparison.Ordinal), "error recorded: " + after.LastError);
                        Check.Equal(1L, after.Failures, "one failure");
                        Check.True(after.LastAttemptUtc != null && after.LastSuccessUtc == null, "attempted, not succeeded");
                        Check.True(after.Certificate!.Placeholder, "still the placeholder");

                        settings.Acme.HostNames.Clear();
                        await svc.CheckAsync(false);
                        Check.Contains(svc.Status().LastError ?? "", "No host names", "no names reported");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Automatic TLS / ACME (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor ListenerSuite()
        {
            const string s = "V6Int_AcmeListener";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "ChallengeListener", "The HTTP-01 listener answers pending tokens (also another instance's, via the database), 404s the rest, and redirects to HTTPS", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    int port = TestPorts.Next();
                    int port2 = TestPorts.Next();
                    int port3 = TestPorts.Next();
                    HttpChallengeProvider presenter = new HttpChallengeProvider(new AcmeStore(db.Client.AcmeRecords, Cipher()));
                    HttpChallengeProvider otherInstance = new HttpChallengeProvider(new AcmeStore(db.Client.AcmeRecords, Cipher()));
                    AcmeChallengeListener listener = new AcmeChallengeListener(new AcmeSettings { HttpChallengePort = port, HttpChallengeHostname = "127.0.0.1" }, otherInstance, 8443, null);
                    AcmeChallengeListener noRedirect = new AcmeChallengeListener(new AcmeSettings { HttpChallengePort = port2, HttpChallengeHostname = "127.0.0.1", RedirectHttpToHttps = false }, presenter, 443, null);
                    AcmeChallengeListener forwarded = new AcmeChallengeListener(new AcmeSettings { HttpChallengePort = port3, HttpChallengeHostname = "127.0.0.1", HttpsRedirectPort = 443 }, presenter, 18443, null);
                    try
                    {
                        using HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
                        await presenter.PresentAsync(HostA, "Tok_en-1", "Tok_en-1.thumb");

                        HttpResponseMessage ok = await http.GetAsync("http://127.0.0.1:" + port + "/.well-known/acme-challenge/Tok_en-1");
                        Check.Equal(200, (int)ok.StatusCode, "answered by the other instance from the database");
                        Check.Equal("Tok_en-1.thumb", await ok.Content.ReadAsStringAsync(), "key authorization");

                        Check.Equal(404, (int)(await http.GetAsync("http://127.0.0.1:" + port + "/.well-known/acme-challenge/unknown")).StatusCode, "unknown token");
                        Check.Equal(404, (int)(await http.GetAsync("http://127.0.0.1:" + port + "/.well-known/acme-challenge/a%2Fb")).StatusCode, "malformed token");
                        Check.Equal(404, (int)(await http.PostAsync("http://127.0.0.1:" + port + "/.well-known/acme-challenge/Tok_en-1", new StringContent(""))).StatusCode, "POST is not an answer");

                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/app/page?x=1");
                        req.Headers.Host = HostA + ":" + port;
                        HttpResponseMessage redirect = await http.SendAsync(req);
                        Check.Equal(301, (int)redirect.StatusCode, "redirect");
                        Check.Equal("https://" + HostA + ":8443/app/page?x=1", redirect.Headers.Location?.ToString(), "to the TLS port, path and query kept, request port dropped");

                        using HttpRequestMessage reqForwarded = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port3 + "/a?b=c");
                        reqForwarded.Headers.Host = HostA;
                        HttpResponseMessage forwardedRedirect = await http.SendAsync(reqForwarded);
                        Check.Equal("https://" + HostA + "/a?b=c", forwardedRedirect.Headers.Location?.ToString(), "behind a port forward: the public port (443, so none), not the listener's 18443");

                        using HttpRequestMessage req443 = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port2 + "/x");
                        req443.Headers.Host = HostA;
                        Check.Equal(404, (int)(await http.SendAsync(req443)).StatusCode, "redirect off: 404");
                        Check.Equal(200, (int)(await http.GetAsync("http://127.0.0.1:" + port2 + "/.well-known/acme-challenge/Tok_en-1")).StatusCode, "answered from memory");

                        await presenter.CleanupAsync(HostA, "Tok_en-1");
                        Check.Equal(404, (int)(await http.GetAsync("http://127.0.0.1:" + port + "/.well-known/acme-challenge/Tok_en-1")).StatusCode, "gone after cleanup");
                    }
                    finally
                    {
                        listener.Dispose();
                        noRedirect.Dispose();
                        forwarded.Dispose();
                        await db.DisposeAsync();
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 ACME HTTP-01 listener (integration)", cases: cases);
        }

        private static TestSuiteDescriptor PebbleSuite()
        {
            const string s = "V6Int_Acme";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                DockerCase(s, "IssueAndServe", "A certificate for both host names is issued by Pebble, served over TLS with its chain, and proxied traffic works", async ct =>
                {
                    using AcmeMetrics metrics = new AcmeMetrics();
                    using AcmeRig rig = await AcmeRig.StartAsync();
                    AcmeStatus status = await rig.WaitForCertificateAsync();
                    Check.Equal(HostA + "," + HostB, String.Join(",", status.Certificate!.DnsNames.OrderBy(n => n)), "status names");
                    Check.True(status.RenewalDueUtc != null && status.RenewalDueUtc > DateTime.UtcNow.AddDays(50), "renewal due in about 60 days");
                    Check.True(status.LastError == null, "no error");

                    using X509Certificate2 root = rig.Pebble.IssuingRoot();
                    Probe probe = await Probe.ConnectAsync(rig.HttpsPort, HostB, root);
                    Check.Equal(status.Certificate.Thumbprint, probe.Certificate.Thumbprint, "the issued certificate is served");
                    Check.True(probe.ChainValid, "chain verifies to Pebble's root: " + probe.ChainStatus);
                    Check.Equal(1, probe.SentAfterLeaf.Count, "exactly one certificate sent after the leaf: " + probe.ChainStatus);
                    Check.Contains(probe.SentAfterLeaf[0].Subject, "Pebble Intermediate CA", "the one sent is Pebble's intermediate");
                    Check.Equal(probe.Certificate.Issuer, probe.SentAfterLeaf[0].Subject, "and it issued the leaf");
                    Check.True(probe.Certificate.Issuer.Contains("Pebble", StringComparison.OrdinalIgnoreCase), "issued by Pebble: " + probe.Certificate.Issuer);

                    using HttpClient https = rig.HttpsClient(root);
                    HttpResponseMessage resp = await https.GetAsync("https://" + HostA + ":" + rig.HttpsPort + "/hello");
                    Check.Equal(200, (int)resp.StatusCode, "proxied over the issued certificate");
                    Check.Contains(await resp.Content.ReadAsStringAsync(), "n=", "origin answered");

                    Check.True(metrics.Sum("switchboard_acme_renewals_total", "success") >= 1, "success counted");
                    Check.True(metrics.Gauge("switchboard_acme_certificate_expiry_seconds") > 80 * 86400, "expiry gauge about 90 days");
                }),
                DockerCase(s, "RenewNowAndRestart", "Renew now swaps the certificate for new connections without a restart; after a restart the stored one is served with no new order", async ct =>
                {
                    using AcmeRig rig = await AcmeRig.StartAsync();
                    AcmeStatus first = await rig.WaitForCertificateAsync();
                    using X509Certificate2 root = rig.Pebble.IssuingRoot();

                    TlsConnection held = await TlsConnection.OpenAsync(rig.HttpsPort, HostA);
                    Mgmt renewed = await rig.MgmtAsync("POST", "/acme/renew", root);
                    Check.Equal(200, renewed.Status, "renew: " + renewed.Body);
                    string newThumb = JsonNode.Parse(renewed.Body)!["Certificate"]!["Thumbprint"]!.GetValue<string>();
                    Check.True(!String.Equals(first.Certificate!.Thumbprint, newThumb, StringComparison.Ordinal), "a different certificate");
                    Check.Equal(newThumb, (await Probe.ConnectAsync(rig.HttpsPort, HostA, root)).Certificate.Thumbprint, "new connections get it");
                    Check.Equal(first.Certificate.Thumbprint, held.Certificate.Thumbprint, "the earlier connection kept its handshake");
                    Check.True(await held.RoundTripAsync(HostA), "the earlier connection still works");
                    held.Dispose();

                    rig.Restart();
                    Check.Equal(newThumb, (await Probe.ConnectAsync(rig.HttpsPort, HostA, root)).Certificate.Thumbprint, "after a restart the stored certificate is served at once");
                    await Task.Delay(1500);
                    AcmeStatus after = rig.Daemon.AcmeService.Status();
                    Check.Equal(0L, after.Renewals, "no new order after the restart");
                    Check.True(after.LastCheckUtc != null && after.LastError == null, "checked and fine");
                }),
                DockerCase(s, "AdoptsAndFollowsHosts", "A certificate renewed by another instance is adopted, and adding an endpoint host reissues for it", async ct =>
                {
                    using AcmeRig rig = await AcmeRig.StartAsync(configure: st => st.Acme.HostNames = new List<string> { HostA });
                    await rig.WaitForCertificateAsync();
                    using X509Certificate2 root = rig.Pebble.IssuingRoot();

                    // Another instance sharing the database renews: simulate with a second service on the same store.
                    SwitchboardSettings otherSettings = rig.BuildSettings();
                    AcmeStore otherStore = new AcmeStore(rig.Client.AcmeRecords, rig.Client.TokenCipher);
                    long ownRenewals = rig.Daemon.AcmeService.Status().Renewals;
                    using (AcmeCertificateService other = new AcmeCertificateService(otherSettings, otherStore, null))
                    {
                        await other.InitializeAsync();
                        AcmeStatus otherStatus = await other.RenewNowAsync();
                        Check.True(otherStatus.LastError == null, "other instance renewed: " + otherStatus.LastError);
                        Check.True(await rig.Daemon.AcmeService.CheckAsync(false), "check passes");
                        Check.Equal(otherStatus.Certificate!.Thumbprint, rig.Daemon.AcmeService.Status().Certificate!.Thumbprint, "adopted from the database");
                        Check.Equal(ownRenewals, rig.Daemon.AcmeService.Status().Renewals, "without ordering one itself");
                    }

                    rig.Daemon.AcmeService.WakeInterval = TimeSpan.FromMilliseconds(500);
                    ApiEndpointConfig e = new ApiEndpointConfig { Identifier = "acme-hosted", Name = "acme-hosted", LoadBalancingMode = "RoundRobin", Hosts = new List<string> { HostC } };
                    Mgmt created = await rig.MgmtAsync("POST", "/endpoints", root, e);
                    Check.Equal(201, created.Status, "create endpoint: " + created.Body);
                    await WaitUntilAsync(() => rig.Daemon.AcmeService.Status().Certificate?.DnsNames.Contains(HostC) == true, TimeSpan.FromSeconds(60), "reissued with " + HostC);
                    Probe probe = await Probe.ConnectAsync(rig.HttpsPort, HostC, root);
                    Check.True(AcmeCertificates.Covers(probe.Certificate, new[] { HostA, HostC }), "served certificate covers the new host");
                    Check.True(probe.ChainValid, "valid chain");
                }),
                DockerCase(s, "FailureKeepsServing", "A name Pebble refuses: the failure is reported and counted, renew answers 502, and the placeholder stays up", async ct =>
                {
                    using AcmeMetrics metrics = new AcmeMetrics();
                    using AcmeRig rig = await AcmeRig.StartAsync(configure: st => st.Acme.HostNames = new List<string> { PebbleFixture.BlockedDomain });
                    await WaitUntilAsync(() => rig.Daemon.AcmeService.Status().LastError != null, TimeSpan.FromSeconds(60), "failure recorded");
                    AcmeStatus status = rig.Daemon.AcmeService.Status();
                    Check.True(status.Certificate!.Placeholder, "placeholder still served");
                    Check.Contains(status.LastError!, "rejectedIdentifier", "the service's reason: " + status.LastError);
                    Probe probe = await Probe.ConnectAsync(rig.HttpsPort, PebbleFixture.BlockedDomain, null);
                    Check.True(AcmeCertificates.IsPlaceholder(probe.Certificate), "TLS still answers with the placeholder");

                    Mgmt renew = await rig.MgmtAsync("POST", "/acme/renew", null);
                    Check.Equal(502, renew.Status, "renew reports the failure");
                    Check.Contains(renew.Body, "not renewed", "description");
                    Check.True(metrics.Sum("switchboard_acme_renewals_total", "failure") >= 2, "failures counted");
                    Check.Equal(0.0, metrics.Gauge("switchboard_acme_certificate_expiry_seconds"), "no expiry gauge without an issued certificate");
                }),
                DockerCase(s, "ExternalAccountBinding", "A service that requires external account binding refuses without it and issues with it", async ct =>
                {
                    int challengePort = TestPorts.Next();
                    using PebbleFixture pebble = new PebbleFixture(challengePort, eab: true);
                    using (AcmeRig without = await AcmeRig.StartAsync(pebble: pebble))
                    {
                        await WaitUntilAsync(() => without.Daemon.AcmeService.Status().LastError != null, TimeSpan.FromSeconds(60), "failure recorded");
                        Check.Contains(without.Daemon.AcmeService.Status().LastError!, "external account binding", "asks for the binding");
                    }
                    using AcmeRig with = await AcmeRig.StartAsync(pebble: pebble, configure: st =>
                    {
                        st.Acme.ExternalAccountKeyId = PebbleFixture.EabKeyId;
                        st.Acme.ExternalAccountHmacKey = PebbleFixture.EabHmacKey;
                    });
                    AcmeStatus status = await with.WaitForCertificateAsync();
                    Check.True(status.LastError == null, "issued with the binding");
                }),
                DockerCase(s, "ManagementApi", "Status, renew, and settings over the management API: masked HMAC key, restart-required, read-only refused, disabled reported", async ct =>
                {
                    // Only the HMAC key (no key ID), so no binding is sent to this Pebble, which does not use one.
                    using AcmeRig rig = await AcmeRig.StartAsync(configure: st => st.Acme.ExternalAccountHmacKey = "c2VjcmV0LWhtYWMta2V5LXZhbHVl");
                    await rig.WaitForCertificateAsync();
                    using X509Certificate2 root = rig.Pebble.IssuingRoot();

                    Mgmt status = await rig.MgmtAsync("GET", "/acme", root);
                    Check.Equal(200, status.Status, "status");
                    JsonNode s1 = JsonNode.Parse(status.Body)!;
                    Check.True(s1["Enabled"]!.GetValue<bool>(), "enabled");
                    Check.Equal(rig.Pebble.DirectoryUrl, s1["DirectoryUrl"]!.GetValue<string>(), "directory");
                    Check.False(s1["Certificate"]!["Placeholder"]!.GetValue<bool>(), "real certificate");

                    Mgmt settings = await rig.MgmtAsync("GET", "/settings", root);
                    Check.Equal(200, settings.Status, "settings");
                    Check.False(settings.Body.Contains("c2VjcmV0LWhtYWMta2V5LXZhbHVl", StringComparison.Ordinal), "HMAC key masked");
                    JsonNode tree = JsonNode.Parse(settings.Body)!;
                    Check.Equal("********", tree["Acme"]!["ExternalAccountHmacKey"]!.GetValue<string>(), "mask shown");
                    Check.True(tree["restartRequiredSettings"]!.AsArray().Any(n => n!.GetValue<string>() == "Acme"), "Acme is restart-required");

                    tree["Acme"]!["Email"] = "ops@sbtest.example";
                    Mgmt put = await rig.MgmtAsync("PUT", "/settings", root, tree);
                    Check.Equal(200, put.Status, "save settings: " + put.Body);
                    Check.Equal("c2VjcmV0LWhtYWMta2V5LXZhbHVl", rig.Settings.Acme.ExternalAccountHmacKey, "masked key kept");
                    Check.Equal("ops@sbtest.example", rig.Settings.Acme.Email, "other changes saved");

                    string readOnly = await rig.CreateReadOnlyTokenAsync(root);
                    Mgmt refused = await rig.MgmtAsync("POST", "/acme/renew", root, null, readOnly);
                    Check.Equal(403, refused.Status, "read-only cannot renew");
                    Check.Equal(200, (await rig.MgmtAsync("GET", "/acme", root, null, readOnly)).Status, "read-only can read status");
                    Check.Equal(401, (await rig.MgmtAsync("GET", "/acme", root, null, "")).Status, "unauthenticated refused");

                    Mgmt doc = await rig.MgmtAsync("GET", "/openapi.json", root);
                    Check.Contains(doc.Body, "/acme/renew", "documented in OpenAPI");

                    ProxyHarness disabled = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                    try
                    {
                        await disabled.StartAsync();
                        using HttpClient http = new HttpClient();
                        using HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, disabled.ManagementUrl("/_sb/v1.0/acme"));
                        get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sbadmin");
                        HttpResponseMessage r = await http.SendAsync(get);
                        Check.Equal(200, (int)r.StatusCode, "status when disabled");
                        Check.False(JsonNode.Parse(await r.Content.ReadAsStringAsync())!["Enabled"]!.GetValue<bool>(), "reported disabled");
                        using HttpRequestMessage post = new HttpRequestMessage(HttpMethod.Post, disabled.ManagementUrl("/_sb/v1.0/acme/renew"));
                        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sbadmin");
                        Check.Equal(409, (int)(await http.SendAsync(post)).StatusCode, "renew when disabled");
                    }
                    finally
                    {
                        disabled.Dispose();
                    }
                }),
                DockerCase(s, "PostgresStore", "The ACME store works on PostgreSQL (table created, records written, updated, read, and deleted)", async ct =>
                {
                    using PostgresContainer pg = PostgresContainer.Start();
                    IDatabaseDriver driver = DatabaseDriverFactory.Create(DatabaseTypeEnum.Postgres, pg.ConnectionString);
                    await driver.OpenAsync();
                    try
                    {
                        await driver.InitializeSchemaAsync();
                        SwitchboardClient client = new SwitchboardClient(driver);
                        AcmeStore store = new AcmeStore(client.AcmeRecords, Cipher());
                        byte[] pfx = AcmeCertificates.CreatePlaceholder(new List<string> { HostA });
                        await store.WriteCertificateAsync(new AcmeStoredCertificate("https://acme.test/dir", new List<string> { HostA }, pfx, DateTime.UtcNow));
                        byte[] pfx2 = AcmeCertificates.CreatePlaceholder(new List<string> { HostB });
                        await store.WriteCertificateAsync(new AcmeStoredCertificate("https://acme.test/dir", new List<string> { HostB }, pfx2, DateTime.UtcNow));
                        AcmeStoredCertificate? cert = await store.ReadCertificateAsync();
                        Check.Equal(HostB, cert!.HostNames.Single(), "updated in place");
                        Check.Equal(Convert.ToBase64String(pfx2), Convert.ToBase64String(cert.Pfx), "bytes");
                        AcmeRecord raw = (await client.AcmeRecords.GetAsync(AcmeStore.CertificateId))!;
                        Check.True(Math.Abs((raw.UpdatedUtc - DateTime.UtcNow).TotalMinutes) < 5, "timestamp round-trips as UTC: " + raw.UpdatedUtc.ToString("o"));
                        await store.WriteChallengeAsync("pgtok", "pgtok.thumb");
                        Check.Equal("pgtok.thumb", await store.ReadChallengeAsync("pgtok"), "challenge");
                        await store.DeleteChallengeAsync("pgtok");
                        Check.True(await store.ReadChallengeAsync("pgtok") == null, "deleted");
                    }
                    finally
                    {
                        await driver.CloseAsync();
                        driver.Dispose();
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Automatic TLS / ACME with Pebble (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor DockerCase(string suiteId, string caseId, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: body, tags: null, skipReason: PebbleFixture.SkipReason);
        }

        private static TokenCipher Cipher(byte fill = 0x11)
        {
            byte[] key = new byte[32];
            Array.Fill(key, fill);
            return new TokenCipher(key);
        }

        private static ECDsa ImportCopy(ECDsa key)
        {
            ECDsa copy = ECDsa.Create();
            copy.ImportPkcs8PrivateKey(key.ExportPkcs8PrivateKey(), out _);
            return copy;
        }

        private static bool Verifies(ECDsa key, JsonObject jws)
        {
            byte[] input = Encoding.ASCII.GetBytes(jws["protected"]!.GetValue<string>() + "." + jws["payload"]!.GetValue<string>());
            return key.VerifyData(input, AcmeJws.Decode(jws["signature"]!.GetValue<string>()), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        // A one-level CA issuing a leaf from a signing request: the PEM chain an ACME service would return.
        private static string IssueChain(ECDsa leafKey, List<string> names, out string caSubject)
        {
            using ECDsa caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest caRequest = new CertificateRequest("CN=Test Intermediate", caKey, HashAlgorithmName.SHA256);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            using X509Certificate2 ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            caSubject = ca.Subject;
            CertificateRequest csr = CertificateRequest.LoadSigningRequest(AcmeCertificates.CreateSigningRequest(leafKey, names), HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
            using X509Certificate2 leaf = csr.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(90), new byte[] { 1, 2, 3, 4 });
            return leaf.ExportCertificatePem() + "\n" + ca.ExportCertificatePem() + "\n";
        }

        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string label)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for: " + label);
                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A Switchboard instance with ACME on, pointed at Pebble, in front of one origin.
        /// </summary>
        private sealed class AcmeRig : IDisposable
        {
            public PebbleFixture Pebble { get; }
            public int HttpsPort { get; }
            public int ManagementPort { get; }
            public SwitchboardDaemon Daemon { get; private set; } = null!;
            public SwitchboardSettings Settings { get; private set; } = null!;
            public Switchboard.Core.Client.SwitchboardClient Client => (Switchboard.Core.Client.SwitchboardClient)typeof(SwitchboardDaemon)
                .GetField("_Client", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Daemon)!;

            private readonly bool _OwnsPebble;
            private readonly CacheTestOrigin _Origin;
            private readonly string _DbPath;
            private TestDatabaseLease? _Database;
            private readonly Action<SwitchboardSettings>? _Configure;

            private AcmeRig(PebbleFixture pebble, bool ownsPebble, Action<SwitchboardSettings>? configure)
            {
                Pebble = pebble;
                _OwnsPebble = ownsPebble;
                _Configure = configure;
                HttpsPort = TestPorts.Next();
                ManagementPort = TestPorts.Next();
                _Origin = new CacheTestOrigin("o1");
                _DbPath = Path.Combine(Path.GetTempPath(), "switchboard_acme_" + Guid.NewGuid().ToString("N") + ".db");
            }

            public static async Task<AcmeRig> StartAsync(Action<SwitchboardSettings>? configure = null, PebbleFixture? pebble = null)
            {
                PebbleFixture fixture = pebble ?? new PebbleFixture(TestPorts.Next());
                AcmeRig rig = new AcmeRig(fixture, pebble == null, configure);
                try
                {
                    rig._Database = await TestDatabaseLease.CreateAsync(rig._DbPath).ConfigureAwait(false);
                    rig.Settings = rig.BuildSettings();
                    rig.Daemon = new SwitchboardDaemon(rig.Settings);
                }
                catch
                {
                    rig.Dispose();
                    throw;
                }
                return rig;
            }

            public SwitchboardSettings BuildSettings()
            {
                SwitchboardSettings st = new SwitchboardSettings();
                st.Listeners.Http.Add(new HttpListenerSettings("https", "127.0.0.1", HttpsPort, true));
                st.Management.Hostname = "127.0.0.1";
                st.Management.Port = ManagementPort;
                st.Logging.ConsoleLogging = false;
                st.Logging.MinimumSeverity = 7;
                _Database!.ApplyTo(st.Database);
                st.Management.Enable = true;
                st.Management.SecretEncryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)0x5a, 32).ToArray());
                st.RequestHistory.Enable = false;
                st.Acme.Enable = true;
                st.Acme.DirectoryUrl = Pebble.DirectoryUrl;
                st.Acme.TrustedCaCertificateFile = Pebble.CaFile;
                st.Acme.AcceptTermsOfService = true;
                st.Acme.HostNames = new List<string> { HostA, HostB };
                st.Acme.HttpChallengePort = Pebble.ChallengePort;
                st.Acme.HttpChallengeHostname = PebbleFixture.ChallengeBindAddress;
                st.Acme.RetryAfterFailureSeconds = 3600;
                st.Acme.OrderTimeoutSeconds = 60;

                ApiEndpoint ep = V6IntKit.Endpoint("acme-ep", "o1", "/{*rest}");
                st.Endpoints.Clear();
                st.Endpoints.Add(ep);
                st.Origins.Add(new OriginServer
                {
                    Identifier = "o1",
                    Name = "o1",
                    Hostname = "127.0.0.1",
                    Port = _Origin.Port,
                    Ssl = false,
                    HealthCheckIntervalMs = 1000,
                    HealthyThreshold = 1,
                    MaxParallelRequests = 100,
                    RateLimitRequestsThreshold = 1000
                });
                _Configure?.Invoke(st);
                return st;
            }

            public void Restart()
            {
                Daemon.Dispose();
                Settings = BuildSettings();
                Daemon = new SwitchboardDaemon(Settings);
            }

            public async Task<AcmeStatus> WaitForCertificateAsync()
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(90);
                while (true)
                {
                    AcmeStatus status = Daemon.AcmeService.Status();
                    if (status.Certificate != null && !status.Certificate.Placeholder && !status.Renewing) return status;
                    if (DateTime.UtcNow > deadline || (status.LastError != null && !status.Renewing))
                        throw new TimeoutException("No certificate was issued. Last error: " + status.LastError + Environment.NewLine + Pebble.Logs());
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }

            public HttpClient HttpsClient(X509Certificate2 root)
            {
                SocketsHttpHandler handler = new SocketsHttpHandler
                {
                    ConnectCallback = async (ctx, ct) =>
                    {
                        Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        await socket.ConnectAsync(IPAddress.Loopback, ctx.DnsEndPoint.Port, ct).ConfigureAwait(false);
                        return new NetworkStream(socket, true);
                    }
                };
                handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                    cert != null && Probe.Validate((X509Certificate2)cert, chain, root, out string _) && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0;
                return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            }

            public async Task<Mgmt> MgmtAsync(string method, string path, X509Certificate2? root, object? body = null, string? bearer = "sbadmin")
            {
                SocketsHttpHandler handler = new SocketsHttpHandler();
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                using HttpClient http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
                using HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), "http://127.0.0.1:" + ManagementPort + "/_sb/v1.0" + path);
                if (!String.IsNullOrEmpty(bearer)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                if (body != null)
                {
                    string json = body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, body.GetType());
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }
                using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
                return new Mgmt((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            }

            public async Task<string> CreateReadOnlyTokenAsync(X509Certificate2? root)
            {
                UserMaster user = (await Client.Users.EnumerateAsync()).Objects.First();
                Credential cred = new Credential { UserGUID = user.GUID, Name = "acme-ro", IsReadOnly = true };
                cred = await Client.Credentials.CreateAsync(cred).ConfigureAwait(false);
                return cred.BearerToken;
            }

            public void Dispose()
            {
                Daemon?.Dispose();
                _Origin.Dispose();
                if (_OwnsPebble) Pebble.Dispose();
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

        private sealed class Mgmt
        {
            public int Status { get; }
            public string Body { get; }

            public Mgmt(int status, string body)
            {
                Status = status;
                Body = body;
            }
        }

        /// <summary>
        /// One TLS handshake with SNI: the certificate the server sent, and whether the chain it sent verifies to a root.
        /// </summary>
        private sealed class Probe
        {
            public X509Certificate2 Certificate { get; private set; } = null!;
            public bool ChainValid { get; private set; }
            public string ChainStatus { get; private set; } = "";
            public List<X509Certificate2> SentAfterLeaf { get; } = new List<X509Certificate2>();

            public static async Task<Probe> ConnectAsync(int port, string sni, X509Certificate2? root)
            {
                Probe probe = new Probe();
                using TcpClient tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                using SslStream ssl = new SslStream(tcp.GetStream(), false, (_, cert, chain, _) =>
                {
                    X509Certificate2 c = X509CertificateLoader.LoadCertificate(cert!.GetRawCertData());
                    probe.Certificate = c;
                    // What the server sent besides the leaf, in order.
                    if (chain != null)
                    {
                        foreach (X509Certificate2 extra in chain.ChainPolicy.ExtraStore)
                        {
                            if (!String.Equals(extra.Thumbprint, c.Thumbprint, StringComparison.OrdinalIgnoreCase))
                                probe.SentAfterLeaf.Add(X509CertificateLoader.LoadCertificate(extra.RawData));
                        }
                    }
                    if (root != null)
                    {
                        probe.ChainValid = Validate(c, chain, root, out string status);
                        probe.ChainStatus = status;
                    }
                    return true;
                });
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = sni }).ConfigureAwait(false);
                return probe;
            }

            // Verify with only the given root and the certificates the server sent (no downloads, no system roots).
            public static bool Validate(X509Certificate2 leaf, X509Chain? sent, X509Certificate2 root, out string status)
            {
                using X509Chain chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(root);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.DisableCertificateDownloads = true;
                if (sent != null) chain.ChainPolicy.ExtraStore.AddRange(sent.ChainPolicy.ExtraStore);
                bool ok = chain.Build(leaf);
                status = String.Join("; ", chain.ChainStatus.Select(s => s.Status + " " + s.StatusInformation))
                    + " [sent extra: " + String.Join(" | ", sent?.ChainPolicy.ExtraStore.Select(c => c.Subject) ?? Enumerable.Empty<string>())
                    + "; sent elements: " + String.Join(" | ", sent?.ChainElements.Select(e => e.Certificate.Subject) ?? Enumerable.Empty<string>()) + "]";
                return ok;
            }
        }

        /// <summary>
        /// A TLS connection kept open across a certificate swap.
        /// </summary>
        private sealed class TlsConnection : IDisposable
        {
            private readonly TcpClient _Tcp;
            private readonly SslStream _Ssl;

            public X509Certificate2 Certificate { get; }

            private TlsConnection(TcpClient tcp, SslStream ssl, X509Certificate2 cert)
            {
                _Tcp = tcp;
                _Ssl = ssl;
                Certificate = cert;
            }

            public static async Task<TlsConnection> OpenAsync(int port, string sni)
            {
                TcpClient tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                SslStream ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = sni,
                    ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 }
                }).ConfigureAwait(false);
                X509Certificate2 cert = X509CertificateLoader.LoadCertificate(ssl.RemoteCertificate!.GetRawCertData());
                return new TlsConnection(tcp, ssl, cert);
            }

            public async Task<bool> RoundTripAsync(string host)
            {
                byte[] request = Encoding.ASCII.GetBytes("GET /hello HTTP/1.1\r\nHost: " + host + "\r\nConnection: keep-alive\r\n\r\n");
                await _Ssl.WriteAsync(request).ConfigureAwait(false);
                byte[] buffer = new byte[4096];
                using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                int n = await _Ssl.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                return n > 0 && Encoding.ASCII.GetString(buffer, 0, n).StartsWith("HTTP/1.1 200", StringComparison.Ordinal);
            }

            public void Dispose()
            {
                _Ssl.Dispose();
                _Tcp.Dispose();
            }
        }

        /// <summary>
        /// Collects the ACME instruments while alive.
        /// </summary>
        private sealed class AcmeMetrics : IDisposable
        {
            private readonly MeterListener _Listener = new MeterListener();
            private readonly ConcurrentQueue<(string Name, double Value, string? Result)> _Samples = new ConcurrentQueue<(string, double, string?)>();

            public AcmeMetrics()
            {
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Name.StartsWith("switchboard_acme_", StringComparison.Ordinal)) l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument.Name, value, tags));
                _Listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument.Name, value, tags));
                _Listener.Start();
            }

            public double Sum(string name, string result)
            {
                return _Samples.Where(s => s.Name == name && s.Result == result).Sum(s => s.Value);
            }

            // The latest observation of an observable gauge, or 0 when it reports nothing.
            public double Gauge(string name)
            {
                while (_Samples.Any(s => s.Name == name)) _Samples.TryDequeue(out _);
                _Listener.RecordObservableInstruments();
                (string Name, double Value, string? Result)[] found = _Samples.Where(s => s.Name == name).ToArray();
                return found.Length == 0 ? 0 : found[^1].Value;
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }

            private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                string? result = null;
                foreach (KeyValuePair<string, object?> t in tags)
                {
                    if (t.Key == "result") result = t.Value?.ToString();
                }
                _Samples.Enqueue((name, value, result));
            }
        }

        /// <summary>
        /// A temporary PostgreSQL in Docker.
        /// </summary>
        private sealed class PostgresContainer : IDisposable
        {
            private readonly string _Name;

            public string ConnectionString { get; }

            private PostgresContainer(string name, int port)
            {
                _Name = name;
                ConnectionString = "Host=127.0.0.1;Port=" + port + ";Database=sb;Username=sb;Password=sb-test-only;SSL Mode=Disable";
            }

            public static PostgresContainer Start()
            {
                int port = TestPorts.Next();
                string name = "sbacme-pg-" + Guid.NewGuid().ToString("N").Substring(0, 10);
                Run("docker", "run -d --rm --name " + name + " -e POSTGRES_USER=sb -e POSTGRES_PASSWORD=sb-test-only -e POSTGRES_DB=sb -p 127.0.0.1:" + port + ":5432 postgres:17-alpine", 180000);
                PostgresContainer c = new PostgresContainer(name, port);
                DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                while (true)
                {
                    try
                    {
                        using Npgsql.NpgsqlConnection conn = new Npgsql.NpgsqlConnection(c.ConnectionString);
                        conn.Open();
                        using Npgsql.NpgsqlCommand cmd = new Npgsql.NpgsqlCommand("SELECT 1", conn);
                        cmd.ExecuteScalar();
                        return c;
                    }
                    catch (Exception) when (DateTime.UtcNow < deadline)
                    {
                        Thread.Sleep(500);
                    }
                }
            }

            public void Dispose()
            {
                Run("docker", "rm -f " + _Name, 60000);
            }

            private static void Run(string file, string args, int timeoutMs)
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                using System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)!;
                string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) throw new TimeoutException(file + " " + args);
                if (p.ExitCode != 0 && args.StartsWith("run", StringComparison.Ordinal)) throw new InvalidOperationException(file + " " + args + " failed: " + output);
            }
        }

        /// <summary>
        /// A scripted ACME service for protocol tests: directory, nonces (optionally rejecting the first few), new
        /// account, and a new-order endpoint that answers with a configured problem.
        /// </summary>
        private sealed class ScriptedAcme : HttpMessageHandler
        {
            public const string Directory = "https://acme.test/dir";

            public int RejectNonces { get; set; }
            public bool RequireEab { get; set; }
            public bool OmitNewOrder { get; set; }
            public string? OrderProblem { get; set; }
            public int NewAccountCalls { get; private set; }
            public string? LastNewAccountPayload { get; private set; }
            public int NoncesUsedTwice { get; private set; }

            private readonly HashSet<string> _Used = new HashSet<string>(StringComparer.Ordinal);
            private int _NonceCounter;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string url = request.RequestUri!.ToString();
                if (url == Directory)
                {
                    JsonObject dir = new JsonObject
                    {
                        ["newNonce"] = "https://acme.test/nonce",
                        ["newAccount"] = "https://acme.test/new-acct",
                        ["meta"] = new JsonObject { ["termsOfService"] = "https://acme.test/terms", ["externalAccountRequired"] = RequireEab }
                    };
                    if (!OmitNewOrder) dir["newOrder"] = "https://acme.test/new-order";
                    return Json(200, dir.ToJsonString());
                }
                if (url == "https://acme.test/nonce") return Json(200, "");

                string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                JsonObject jws = (JsonObject)JsonNode.Parse(body)!;
                JsonObject header = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(AcmeJws.Decode(jws["protected"]!.GetValue<string>())))!;
                string nonce = header["nonce"]!.GetValue<string>();
                if (!_Used.Add(nonce)) NoncesUsedTwice++;
                if (request.Content!.Headers.ContentType?.ToString() != "application/jose+json") return Json(415, "{\"type\":\"urn:ietf:params:acme:error:malformed\",\"detail\":\"content type\"}");

                if (url == "https://acme.test/new-acct")
                {
                    NewAccountCalls++;
                    if (RejectNonces > 0)
                    {
                        RejectNonces--;
                        return Json(400, "{\"type\":\"urn:ietf:params:acme:error:badNonce\",\"detail\":\"stale nonce\"}");
                    }
                    LastNewAccountPayload = Encoding.UTF8.GetString(AcmeJws.Decode(jws["payload"]!.GetValue<string>()));
                    HttpResponseMessage created = Json(201, "{\"status\":\"valid\"}");
                    created.Headers.Location = new Uri("https://acme.test/acct/1");
                    return created;
                }
                if (url == "https://acme.test/new-order" && OrderProblem != null) return Json(429, OrderProblem);
                return Json(404, "{\"type\":\"urn:ietf:params:acme:error:malformed\",\"detail\":\"unknown\"}");
            }

            private HttpResponseMessage Json(int status, string body)
            {
                HttpResponseMessage r = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, status >= 400 ? "application/problem+json" : "application/json") };
                r.Headers.TryAddWithoutValidation("Replay-Nonce", "nonce-" + Interlocked.Increment(ref _NonceCounter));
                return r;
            }
        }

        #endregion
    }
}
