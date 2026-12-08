namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Coverage for management API passwords, sign-in sessions, and credential token reveal: password hashing and
    /// policy, the temporary password generator, token encryption, the session store and sign-in throttle (unit,
    /// network-free), and the management routes end to end (integration, each case boots its own harness).
    /// </summary>
    public static class V6AuthFixSuites
    {
        #region Private-Members

        private const string UnitPasswordsId = "V6Unit_Passwords";
        private const string IntPasswordsId = "V6Int_Passwords";
        private const string IntRevealId = "V6Int_CredentialReveal";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";
        private const string InvalidSignIn = "The username or password is incorrect.";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitPasswordsSuite() }; }
        }

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { PasswordsSuite(), RevealSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Unit suite: hashing, policy, generator, cipher, sessions, throttle, model serialization, key loader.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitPasswordsSuite()
        {
            string s = UnitPasswordsId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "HashRoundTrip", "a hash verifies its password and rejects others", () =>
                {
                    string hash = PasswordHasher.Hash("correct horse battery");
                    Check.True(PasswordHasher.Verify("correct horse battery", hash), "right password verifies");
                    Check.False(PasswordHasher.Verify("correct horse batterY", hash), "wrong password fails");
                    Check.False(PasswordHasher.Verify("", hash), "empty password fails");
                    Check.False(PasswordHasher.Verify(null, hash), "null password fails");
                }),

                PolicyTestKit.Case(s, "HashFormat", "hashes use pbkdf2-sha256$210000$salt$hash with a fresh 16-byte salt", () =>
                {
                    string a = PasswordHasher.Hash("same password");
                    string b = PasswordHasher.Hash("same password");
                    string[] parts = a.Split('$');
                    Check.Equal(4, parts.Length, "parts");
                    Check.Equal("pbkdf2-sha256", parts[0], "scheme");
                    Check.True(Int32.Parse(parts[1]) >= 210000, "at least 210,000 iterations");
                    Check.Equal(16, Convert.FromBase64String(parts[2]).Length, "salt bytes");
                    Check.Equal(32, Convert.FromBase64String(parts[3]).Length, "hash bytes");
                    Check.True(a != b, "a new salt per hash");
                    Check.True(PasswordHasher.Verify("same password", b), "second hash verifies");
                }),

                PolicyTestKit.Case(s, "MalformedHashes", "malformed or missing hashes never verify", () =>
                {
                    Check.False(PasswordHasher.Verify("x", null), "null hash");
                    Check.False(PasswordHasher.Verify("x", ""), "empty hash");
                    Check.False(PasswordHasher.Verify("x", "plain"), "no prefix");
                    Check.False(PasswordHasher.Verify("x", "pbkdf2-sha256$abc$AAAA$AAAA"), "bad iterations");
                    Check.False(PasswordHasher.Verify("x", "pbkdf2-sha256$1000$!!!$AAAA"), "bad base64");
                    Check.False(PasswordHasher.Verify("x", "pbkdf2-sha256$1000$AAAA"), "missing part");
                    Check.False(PasswordHasher.VerifyDummy("anything"), "dummy is always false");
                }),

                PolicyTestKit.Case(s, "Policy", "passwords must be 8 to 256 characters", () =>
                {
                    Check.True(PasswordHasher.ValidatePolicy(null) != null, "null");
                    Check.Contains(PasswordHasher.ValidatePolicy("1234567") ?? "", "at least 8", "7 characters");
                    Check.True(PasswordHasher.ValidatePolicy("12345678") == null, "8 characters");
                    Check.True(PasswordHasher.ValidatePolicy(new string('a', 256)) == null, "256 characters");
                    Check.Contains(PasswordHasher.ValidatePolicy(new string('a', 257)) ?? "", "at most 256", "257 characters");
                }),

                PolicyTestKit.Case(s, "FixedTimeEquals", "constant-time string comparison", () =>
                {
                    Check.True(PasswordHasher.FixedTimeEquals("sbadmin", "sbadmin"), "equal");
                    Check.False(PasswordHasher.FixedTimeEquals("sbadmin", "sbadmiN"), "different");
                    Check.False(PasswordHasher.FixedTimeEquals("sbadmin", "sbadmin2"), "different length");
                    Check.False(PasswordHasher.FixedTimeEquals(null, "x"), "null");
                }),

                PolicyTestKit.Case(s, "Generator", "temporary passwords are 16 unambiguous characters with every class", () =>
                {
                    HashSet<string> seen = new HashSet<string>();
                    for (int i = 0; i < 200; i++)
                    {
                        string p = PasswordGenerator.Generate();
                        Check.Equal(16, p.Length, "length");
                        Check.True(p.Any(c => PasswordGenerator.Upper.IndexOf(c) >= 0), "upper: " + p);
                        Check.True(p.Any(c => PasswordGenerator.Lower.IndexOf(c) >= 0), "lower: " + p);
                        Check.True(p.Any(c => PasswordGenerator.Digits.IndexOf(c) >= 0), "digit: " + p);
                        Check.True(p.Any(c => PasswordGenerator.Symbols.IndexOf(c) >= 0), "symbol: " + p);
                        Check.False(p.IndexOfAny("0O1lI".ToCharArray()) >= 0, "no look-alike characters: " + p);
                        Check.True(PasswordHasher.ValidatePolicy(p) == null, "meets the policy");
                        seen.Add(p);
                    }

                    Check.Equal(200, seen.Count, "all distinct");
                }),

                PolicyTestKit.Case(s, "CipherRoundTrip", "tokens encrypt with a random nonce and decrypt for the same credential", () =>
                {
                    TokenCipher.TryCreate(TokenCipher.GenerateKey(), out TokenCipher? cipher);
                    Check.True(cipher != null, "cipher from a generated key");
                    Guid id = Guid.NewGuid();
                    string a = cipher!.Encrypt("token-value", id);
                    string b = cipher.Encrypt("token-value", id);
                    Check.True(a != b, "random nonce per value");
                    Check.False(a.Contains("token-value"), "ciphertext hides the token");
                    Check.Equal("token-value", cipher.Decrypt(a, id), "round trip");
                    Check.Throws<CryptographicException>(() => cipher.Decrypt(a, Guid.NewGuid()), "bound to the credential GUID");
                    TokenCipher.TryCreate(TokenCipher.GenerateKey(), out TokenCipher? other);
                    Check.Throws<CryptographicException>(() => other!.Decrypt(a, id), "a different key fails");
                    Check.Throws<CryptographicException>(() => cipher.Decrypt("AAAA", id), "truncated frame");
                }),

                PolicyTestKit.Case(s, "CipherKeyValidation", "keys must be base64 of at least 32 bytes", () =>
                {
                    Check.False(TokenCipher.TryCreate(null, out _), "null");
                    Check.False(TokenCipher.TryCreate("not base64!", out _), "not base64");
                    Check.False(TokenCipher.TryCreate(Convert.ToBase64String(new byte[16]), out _), "16 bytes");
                    Check.True(TokenCipher.TryCreate(Convert.ToBase64String(new byte[32]), out _), "32 bytes");
                    Check.Equal(32, Convert.FromBase64String(TokenCipher.GenerateKey()).Length, "generated key length");
                }),

                PolicyTestKit.Case(s, "SessionStore", "sessions are opaque, hashed, expire, and are revoked per user", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    ManagementSessionStore store = new ManagementSessionStore();
                    store.Clock = clock.Func();
                    Guid alice = Guid.NewGuid();
                    Guid bob = Guid.NewGuid();

                    string t1 = store.Create(alice, TimeSpan.FromMinutes(10), "127.0.0.1", out ManagementSession s1);
                    string t2 = store.Create(alice, TimeSpan.FromMinutes(10), null, out ManagementSession s2);
                    string t3 = store.Create(bob, TimeSpan.FromMinutes(10), null, out _);
                    Check.True(t1.StartsWith("sbs_"), "prefix");
                    Check.True(t1.Length >= 40, "long random token");
                    Check.True(s1.TokenHash != t1 && s1.TokenHash == ManagementSessionStore.HashToken(t1), "keyed by hash");
                    Check.Equal(clock.Now.AddMinutes(10), s1.ExpiresUtc, "expiry");
                    Check.True(store.Get(t1) != null, "found");
                    Check.True(store.Get("sbs_unknown") == null, "unknown");

                    Check.Equal(1, store.RevokeUser(alice, s2.TokenHash), "revoke alice except one");
                    Check.True(store.Get(t1) == null && store.Get(t2) != null, "kept the excepted session");
                    Check.True(store.Revoke(t2), "logout");
                    Check.True(store.Get(t2) == null, "logged out");

                    clock.Advance(601);
                    Check.True(store.Get(t3) == null, "expired");
                    Check.Equal(0, store.Count, "expired session removed");
                }),

                PolicyTestKit.Case(s, "Throttle", "ten failures in five minutes block a key until the oldest ages out", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    LoginThrottle throttle = new LoginThrottle();
                    throttle.Clock = clock.Func();
                    for (int i = 0; i < 9; i++) { throttle.RecordFailure("user:alice"); clock.Advance(1); }
                    Check.False(throttle.IsBlocked("user:alice", out _), "nine failures");
                    throttle.RecordFailure("user:alice");
                    Check.True(throttle.IsBlocked("user:alice", out int retry), "ten failures");
                    Check.True(retry > 0 && retry <= 300, "retry-after within the window: " + retry);
                    Check.False(throttle.IsBlocked("user:bob", out _), "other keys unaffected");
                    clock.Advance(retry);
                    Check.False(throttle.IsBlocked("user:alice", out _), "unblocked once the oldest failure ages out");
                    throttle.RecordFailure("user:alice");
                    Check.True(throttle.IsBlocked("user:alice", out _), "blocked again at ten in the window");
                    throttle.Reset("user:alice");
                    Check.False(throttle.IsBlocked("user:alice", out _), "reset");
                }),

                PolicyTestKit.Case(s, "UserSerialization", "the password hash is never serialized nor accepted from JSON", () =>
                {
                    UserMaster user = new UserMaster("alice") { PasswordHash = PasswordHasher.Hash("password-123"), MustChangePassword = true };
                    string json = JsonSerializer.Serialize(user);
                    Check.False(json.Contains("PasswordHash"), "no PasswordHash property");
                    Check.False(json.Contains("pbkdf2"), "no hash value");
                    Check.Contains(json, "\"HasPassword\":true", "HasPassword");
                    Check.Contains(json, "\"MustChangePassword\":true", "MustChangePassword");

                    UserMaster? parsed = JsonSerializer.Deserialize<UserMaster>("{\"Username\":\"eve\",\"PasswordHash\":\"pbkdf2-sha256$1$AAAA$AAAA\",\"HasPassword\":true}");
                    Check.True(parsed != null && parsed.PasswordHash == null && !parsed.HasPassword, "hash ignored in input");

                    Credential credential = new Credential(Guid.NewGuid()) { BearerTokenEncrypted = "secret-frame" };
                    Check.False(JsonSerializer.Serialize(credential).Contains("secret-frame"), "encrypted token never serialized");
                }),

                PolicyTestKit.Case(s, "SessionLifetimeSetting", "SessionLifetimeMinutes defaults to 480 and clamps to 5..10080", () =>
                {
                    ManagementSettings settings = new ManagementSettings();
                    Check.Equal(480, settings.SessionLifetimeMinutes, "default");
                    settings.SessionLifetimeMinutes = 1;
                    Check.Equal(5, settings.SessionLifetimeMinutes, "minimum");
                    settings.SessionLifetimeMinutes = 100000;
                    Check.Equal(10080, settings.SessionLifetimeMinutes, "maximum");
                    Check.True(settings.SecretEncryptionKey == null, "no key by default");
                }),

                PolicyTestKit.Case(s, "KeyLoader", "a missing key is generated and saved to the settings file; a configured key is used", () =>
                {
                    string dir = Path.Combine(Path.GetTempPath(), "sb_keyloader_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    try
                    {
                        string path = Path.Combine(dir, "sb.json");
                        File.WriteAllText(path, "{\n  \"Logging\": { \"ConsoleLogging\": false },\n  \"Management\": { \"Enable\": true, \"AdminToken\": \"keep-me\" }\n}");
                        using (LoggingModule logging = QuietLogging())
                        {
                            ManagementSettings settings = new ManagementSettings();
                            TokenCipher? cipher = SecretEncryptionKeyLoader.Resolve(settings, path, logging);
                            Check.True(cipher != null, "cipher");
                            Check.True(!String.IsNullOrEmpty(settings.SecretEncryptionKey), "key set on settings");

                            JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
                            Check.Equal(settings.SecretEncryptionKey, (string?)root["Management"]!["SecretEncryptionKey"], "key saved");
                            Check.Equal("keep-me", (string?)root["Management"]!["AdminToken"], "other settings kept");
                            Check.Equal(false, (bool?)root["Logging"]!["ConsoleLogging"], "other sections kept");

                            ManagementSettings reloaded = new ManagementSettings { SecretEncryptionKey = settings.SecretEncryptionKey };
                            TokenCipher? again = SecretEncryptionKeyLoader.Resolve(reloaded, path, logging);
                            Guid id = Guid.NewGuid();
                            Check.Equal("t", again!.Decrypt(cipher!.Encrypt("t", id), id), "same key after reload");

                            ManagementSettings invalid = new ManagementSettings { SecretEncryptionKey = "short" };
                            Check.True(SecretEncryptionKeyLoader.Resolve(invalid, path, logging) == null, "invalid key gives no cipher");
                            Check.Equal("short", invalid.SecretEncryptionKey, "invalid key left as configured");

                            ManagementSettings noFile = new ManagementSettings();
                            Check.True(SecretEncryptionKeyLoader.Resolve(noFile, Path.Combine(dir, "missing.json"), logging) != null, "generated without a file");
                            Check.True(SecretEncryptionKeyLoader.Resolve(new ManagementSettings(), path, logging, generateIfMissing: false) == null, "not generated when disabled");
                        }
                    }
                    finally
                    {
                        try { Directory.Delete(dir, true); } catch (IOException) { }
                    }
                }),

                PolicyTestKit.Case(s, "SecretRedactor", "credential headers, API-key query values, and rate-limit keys are kept out of logs", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "r" };
                    ep.Authentication.ApiKey.HeaderName = "X-Partner-Key";
                    ep.Authentication.ApiKey.QueryParameter = "key";
                    foreach (string h in new[] { "Authorization", "proxy-authorization", "COOKIE", "Set-Cookie", "x-api-key", "X-Partner-Key" })
                        Check.True(SecretRedactor.IsSensitiveHeader(h, ep), h + " sensitive");
                    Check.False(SecretRedactor.IsSensitiveHeader("Accept", ep), "Accept not sensitive");
                    Check.False(SecretRedactor.IsSensitiveHeader("X-Partner-Key", null), "custom header needs the endpoint");

                    Dictionary<string, string> red = SecretRedactor.RedactHeaders(new Dictionary<string, string> { ["authorization"] = "Bearer x", ["Accept"] = "*/*" }, ep)!;
                    Check.Equal(SecretRedactor.Redacted, red["Authorization"], "authorization redacted");
                    Check.Equal("*/*", red["Accept"], "accept kept");
                    Check.True(SecretRedactor.RedactHeaders(null, ep) == null, "null headers");

                    Check.Equal("?a=1&key=" + SecretRedactor.Redacted + "&b=2", SecretRedactor.RedactQuery("?a=1&key=s3cret&b=2", ep), "query with mark");
                    Check.Equal("KEY=" + SecretRedactor.Redacted, SecretRedactor.RedactQuery("KEY=s3cret", ep), "name case-insensitive");
                    Check.Equal("a=1", SecretRedactor.RedactQuery("a=1", ep), "nothing to redact");
                    Check.Equal("key=s3cret", SecretRedactor.RedactQuery("key=s3cret", null), "no endpoint, no parameter");
                    Check.Equal("/p?key=" + SecretRedactor.Redacted, SecretRedactor.RedactUrl("/p?key=s3cret", ep), "url");
                    Check.Equal("/p", SecretRedactor.RedactUrl("/p", ep), "url without query");

                    string fp = SecretRedactor.Fingerprint("sk-live-123");
                    Check.True(fp.StartsWith("sha256:", StringComparison.Ordinal) && fp.Length == 19, "fingerprint shape " + fp);
                    Check.False(fp.Contains("sk-live", StringComparison.Ordinal), "fingerprint hides the value");
                    Check.Equal(fp, SecretRedactor.Fingerprint("sk-live-123"), "stable");
                    Check.Equal(SecretRedactor.Redacted, SecretRedactor.Fingerprint(""), "empty");
                }),

                PolicyTestKit.Case(s, "DemoKey", "the all-zero demo key in the sample settings is recognized, and still works", () =>
                {
                    string zero = Convert.ToBase64String(new byte[32]);
                    Check.True(SecretEncryptionKeyLoader.IsDemoKey(zero), "32 zero bytes");
                    Check.True(SecretEncryptionKeyLoader.IsDemoKey(" " + zero + " "), "surrounding whitespace");
                    Check.False(SecretEncryptionKeyLoader.IsDemoKey(TokenCipher.GenerateKey()), "generated key");
                    Check.False(SecretEncryptionKeyLoader.IsDemoKey(null), "null");
                    Check.False(SecretEncryptionKeyLoader.IsDemoKey("not base64!"), "not base64");
                    using (LoggingModule logging = QuietLogging())
                    {
                        ManagementSettings demo = new ManagementSettings { SecretEncryptionKey = zero };
                        Check.True(SecretEncryptionKeyLoader.Resolve(demo, null, logging) != null, "demo key still gives a cipher");
                        Check.Equal(zero, demo.SecretEncryptionKey, "demo key not replaced");
                    }
                })
            };

            return new TestSuiteDescriptor(
                suiteId: UnitPasswordsId,
                displayName: "v6 unit: passwords, sessions, sign-in throttle, and token encryption",
                cases: cases);
        }

        /// <summary>
        /// Integration suite: passwords, sign-in, sessions, and gating through the management API.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor PasswordsSuite()
        {
            string s = IntPasswordsId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                HarnessCase(s, "SetLoginLogout", "set a password, sign in by username and email, use the session, sign out", async h =>
                {
                    Guid user = await CreateUser(h, "alice", isAdmin: false, email: "alice@example.com").ConfigureAwait(false);
                    Response set = await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "alice-password-1", MustChangePassword = false }).ConfigureAwait(false);
                    Check.Equal(204, set.Status, "set password: " + set.Body);

                    Response login = await Login(h, "alice", "alice-password-1").ConfigureAwait(false);
                    Check.Equal(200, login.Status, "login: " + login.Body);
                    JsonNode body = login.Json();
                    string token = (string)body["Token"]!;
                    Check.True(token.StartsWith("sbs_"), "session token");
                    DateTime expires = DateTime.Parse((string)body["ExpiresUtc"]!).ToUniversalTime();
                    Check.True(expires > DateTime.UtcNow.AddMinutes(470) && expires < DateTime.UtcNow.AddMinutes(490), "expires after 480 minutes: " + expires);
                    Check.Equal(false, (bool)body["MustChangePassword"]!, "no change required");
                    Check.Equal("alice", (string)body["User"]!["Username"]!, "user");
                    Check.Equal(true, (bool)body["User"]!["HasPassword"]!, "HasPassword");
                    Check.True(body["User"]!["LastLoginUtc"] != null, "last login recorded");
                    Check.Equal("no-store", login.Header("Cache-Control"), "not cached");

                    Response origins = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(200, origins.Status, "session can call the API");
                    Response create = await Bearer(h, "POST", "/headers", new { HeaderName = "x-session-made" }, token).ConfigureAwait(false);
                    Check.Equal(201, create.Status, "session has write access: " + create.Body);

                    Response me = await Bearer(h, "GET", "/me", null, token).ConfigureAwait(false);
                    Check.Equal(200, me.Status, "me");
                    Check.Equal("Session", (string)me.Json()["authMethod"]!, "auth method");
                    Check.Equal(false, (bool)me.Json()["isAdmin"]!, "not admin");
                    Check.True(me.Json()["sessionExpiresUtc"] != null, "session expiry");

                    Response byEmail = await Login(h, "ALICE@example.com", "alice-password-1").ConfigureAwait(false);
                    Check.Equal(200, byEmail.Status, "login by email");

                    Response logout = await Bearer(h, "POST", "/logout", null, token).ConfigureAwait(false);
                    Check.Equal(204, logout.Status, "logout");
                    Response after = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(401, after.Status, "token revoked");
                    Check.Contains(after.Body, "expired or was ended", "describes the ended session");

                    Response adminLogout = await Mgmt(h, "POST", "/logout", null).ConfigureAwait(false);
                    Check.Equal(204, adminLogout.Status, "admin token logout is a no-op");
                    Response anonLogout = await Send(h, "POST", Base + "/logout", null).ConfigureAwait(false);
                    Check.Equal(401, anonLogout.Status, "anonymous logout");
                }),

                HarnessCase(s, "AdminMe", "/me reports the auth method for the admin token and credentials", async h =>
                {
                    Response admin = await Mgmt(h, "GET", "/me", null).ConfigureAwait(false);
                    Check.Equal("AdminToken", (string)admin.Json()["authMethod"]!, "admin token");
                    Check.Equal(false, (bool)admin.Json()["mustChangePassword"]!, "admin must not change");
                    Check.True(admin.Json()["sessionExpiresUtc"] == null, "no session expiry");

                    Guid user = await CreateUser(h, "carol", isAdmin: true).ConfigureAwait(false);
                    string token = await CreateCredential(h, user, false).ConfigureAwait(false);
                    Response me = await Bearer(h, "GET", "/me", null, token).ConfigureAwait(false);
                    Check.Equal("Credential", (string)me.Json()["authMethod"]!, "credential");
                    Check.Equal(false, (bool)me.Json()["hasPassword"]!, "no password yet");
                }),

                HarnessCase(s, "ResetAndMustChange", "reset returns a temporary password; the session is gated until the password changes", async h =>
                {
                    Guid user = await CreateUser(h, "dave", isAdmin: true).ConfigureAwait(false);
                    Response reset = await Mgmt(h, "POST", "/users/" + user + "/password/reset", null).ConfigureAwait(false);
                    Check.Equal(200, reset.Status, "reset: " + reset.Body);
                    Check.Equal(user.ToString(), (string)reset.Json()["UserGUID"]!, "user guid");
                    Check.Equal(true, (bool)reset.Json()["MustChangePassword"]!, "must change");
                    string temporary = (string)reset.Json()["TemporaryPassword"]!;
                    Check.Equal(16, temporary.Length, "16 characters");

                    Response login = await Login(h, "dave", temporary).ConfigureAwait(false);
                    Check.Equal(200, login.Status, "login with the temporary password");
                    Check.Equal(true, (bool)login.Json()["MustChangePassword"]!, "login says change required");
                    string token = (string)login.Json()["Token"]!;

                    Response blocked = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(403, blocked.Status, "other routes blocked");
                    Check.Equal("PasswordChangeRequired", (string)blocked.Json()["Error"]!, "error code");
                    Response blockedWrite = await Bearer(h, "POST", "/headers", new { HeaderName = "x-blocked" }, token).ConfigureAwait(false);
                    Check.Equal(403, blockedWrite.Status, "writes blocked");
                    Response blockedReveal = await Bearer(h, "POST", "/users/" + user + "/password/reset", null, token).ConfigureAwait(false);
                    Check.Equal("PasswordChangeRequired", (string)blockedReveal.Json()["Error"]!, "admin routes blocked");

                    Response me = await Bearer(h, "GET", "/me", null, token).ConfigureAwait(false);
                    Check.Equal(200, me.Status, "me allowed");
                    Check.Equal(true, (bool)me.Json()["mustChangePassword"]!, "me reports the requirement");

                    Response wrongCurrent = await Bearer(h, "PUT", "/me/password", new { CurrentPassword = "wrong-password", NewPassword = "dave-new-password" }, token).ConfigureAwait(false);
                    Check.Equal(400, wrongCurrent.Status, "wrong current password");
                    Response tooShort = await Bearer(h, "PUT", "/me/password", new { CurrentPassword = temporary, NewPassword = "short" }, token).ConfigureAwait(false);
                    Check.Equal(400, tooShort.Status, "policy");
                    Check.Contains(tooShort.Body, "at least 8", "policy message");
                    Response same = await Bearer(h, "PUT", "/me/password", new { CurrentPassword = temporary, NewPassword = temporary }, token).ConfigureAwait(false);
                    Check.Equal(400, same.Status, "must differ");

                    Response other = await Login(h, "dave", temporary).ConfigureAwait(false);
                    string otherToken = (string)other.Json()["Token"]!;

                    Response change = await Bearer(h, "PUT", "/me/password", new { CurrentPassword = temporary, NewPassword = "dave-new-password" }, token).ConfigureAwait(false);
                    Check.Equal(204, change.Status, "change: " + change.Body);
                    Response allowed = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(200, allowed.Status, "ungated after the change");
                    Response otherAfter = await Bearer(h, "GET", "/me", null, otherToken).ConfigureAwait(false);
                    Check.Equal(401, otherAfter.Status, "other sessions ended");

                    Response oldPassword = await Login(h, "dave", temporary).ConfigureAwait(false);
                    Check.Equal(401, oldPassword.Status, "old password rejected");
                    Response newPassword = await Login(h, "dave", "dave-new-password").ConfigureAwait(false);
                    Check.Equal(200, newPassword.Status, "new password accepted");
                    Check.Equal(false, (bool)newPassword.Json()["MustChangePassword"]!, "requirement cleared");

                    Response viaAdmin = await Mgmt(h, "PUT", "/me/password", new { CurrentPassword = "x", NewPassword = "yyyyyyyy" }).ConfigureAwait(false);
                    Check.Equal(403, viaAdmin.Status, "admin token cannot use /me/password");
                }),

                HarnessCase(s, "SetWithMustChange", "an administrator can require a change when setting a password", async h =>
                {
                    Guid user = await CreateUser(h, "erin", isAdmin: false).ConfigureAwait(false);
                    Response set = await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "erin-password-1", MustChangePassword = true }).ConfigureAwait(false);
                    Check.Equal(204, set.Status, "set");
                    Response get = await Mgmt(h, "GET", "/users/" + user, null).ConfigureAwait(false);
                    Check.Equal(true, (bool)get.Json()["MustChangePassword"]!, "flag stored");
                    Check.True(get.Json()["PasswordChangedUtc"] != null, "change time stored");
                    Response login = await Login(h, "erin", "erin-password-1").ConfigureAwait(false);
                    Check.Equal(true, (bool)login.Json()["MustChangePassword"]!, "login reports it");
                }),

                HarnessCase(s, "UniformFailures", "unknown user, wrong password, and no password give the same 401", async h =>
                {
                    Guid withPassword = await CreateUser(h, "frank", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + withPassword + "/password", new { Password = "frank-password-1" }).ConfigureAwait(false);
                    await CreateUser(h, "grace", isAdmin: false).ConfigureAwait(false);

                    Response unknown = await Login(h, "nobody", "whatever-password").ConfigureAwait(false);
                    Response wrong = await Login(h, "frank", "not-franks-password").ConfigureAwait(false);
                    Response none = await Login(h, "grace", "whatever-password").ConfigureAwait(false);
                    foreach (Response r in new[] { unknown, wrong, none })
                    {
                        Check.Equal(401, r.Status, "status");
                        Check.Equal("AuthenticationFailed", (string)r.Json()["Error"]!, "error");
                        Check.Equal(InvalidSignIn, (string)r.Json()["Description"]!, "uniform description");
                    }

                    Check.Equal(unknown.Body, wrong.Body, "identical bodies (unknown vs wrong)");
                    Check.Equal(unknown.Body, none.Body, "identical bodies (unknown vs no password)");

                    Response missing = await Send(h, "POST", Base + "/login", "{\"Username\":\"frank\"}").ConfigureAwait(false);
                    Check.Equal(400, missing.Status, "missing password");
                    Response empty = await Send(h, "POST", Base + "/login", null).ConfigureAwait(false);
                    Check.Equal(400, empty.Status, "no body");
                }),

                HarnessCase(s, "DefaultAdminPassword", "the first-startup administrator signs in with the documented email and password", async h =>
                {
                    Response byEmail = await Login(h, Constants.DefaultAdminEmail, Constants.DefaultAdminPassword).ConfigureAwait(false);
                    Check.Equal(200, byEmail.Status, "email sign-in");
                    Check.Equal(false, (bool)byEmail.Json()["MustChangePassword"]!, "no forced change");
                    Check.Equal(Constants.DefaultAdminUsername, (string)byEmail.Json()["User"]!["Username"]!, "admin user");
                    Response byName = await Login(h, Constants.DefaultAdminUsername, Constants.DefaultAdminPassword).ConfigureAwait(false);
                    Check.Equal(200, byName.Status, "username sign-in");
                    Check.Equal("password", Constants.DefaultAdminPassword, "documented default");
                    Check.Equal("admin@switchboard", Constants.DefaultAdminEmail, "documented email");

                    // The default password is flagged so clients can suggest a change, but nothing is blocked.
                    Check.Equal(true, (bool)byEmail.Json()["UsingDefaultPassword"]!, "default password flagged");
                    string token = (string)byEmail.Json()["Token"]!;
                    Response list = await Bearer(h, "GET", "/endpoints", null, token).ConfigureAwait(false);
                    Check.Equal(200, list.Status, "default-password session is not blocked");

                    Response change = await Bearer(h, "PUT", "/me/password", new { CurrentPassword = Constants.DefaultAdminPassword, NewPassword = "admin-new-password-1" }, token).ConfigureAwait(false);
                    Check.Equal(204, change.Status, "change: " + change.Body);
                    Response after = await Login(h, Constants.DefaultAdminEmail, "admin-new-password-1").ConfigureAwait(false);
                    Check.Equal(false, (bool)after.Json()["UsingDefaultPassword"]!, "not flagged after a change");
                }),

                HarnessCase(s, "InactiveUser", "an inactive user with the right password gets 403; deactivation ends sessions", async h =>
                {
                    Guid user = await CreateUser(h, "heidi", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "heidi-password-1" }).ConfigureAwait(false);
                    string token = (string)(await Login(h, "heidi", "heidi-password-1").ConfigureAwait(false)).Json()["Token"]!;

                    Response update = await Mgmt(h, "PUT", "/users/" + user, new { Username = "heidi", Active = false }).ConfigureAwait(false);
                    Check.Equal(200, update.Status, "deactivate: " + update.Body);
                    Check.Equal(true, (bool)update.Json()["HasPassword"]!, "update keeps the password");

                    Response session = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(401, session.Status, "session ended");
                    Check.Equal(0, h.Daemon!.ManagementService.Sessions.CountForUser(user), "no sessions held");

                    Response inactive = await Login(h, "heidi", "heidi-password-1").ConfigureAwait(false);
                    Check.Equal(403, inactive.Status, "inactive");
                    Check.Contains(inactive.Body, "inactive", "description");
                    Response wrong = await Login(h, "heidi", "wrong-password-x").ConfigureAwait(false);
                    Check.Equal(401, wrong.Status, "wrong password for an inactive user is still 401");
                }),

                HarnessCase(s, "Throttle", "ten failed sign-ins lead to 429 with Retry-After", async h =>
                {
                    Guid user = await CreateUser(h, "ivan", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "ivan-password-1" }).ConfigureAwait(false);

                    for (int i = 0; i < 10; i++)
                    {
                        Response r = await Login(h, "ivan", "wrong-password-" + i).ConfigureAwait(false);
                        Check.Equal(401, r.Status, "attempt " + i);
                    }

                    Response throttled = await Login(h, "ivan", "ivan-password-1").ConfigureAwait(false);
                    Check.Equal(429, throttled.Status, "throttled even with the right password");
                    Check.Equal("SlowDown", (string)throttled.Json()["Error"]!, "error");
                    string? retryAfter = throttled.Header("Retry-After");
                    Check.True(retryAfter != null && Int32.Parse(retryAfter) > 0 && Int32.Parse(retryAfter) <= 300, "Retry-After: " + retryAfter);

                    Response otherUser = await Login(h, "someone-else", "x-password-1").ConfigureAwait(false);
                    Check.Equal(429, otherUser.Status, "the client address is throttled too");
                }),

                HarnessCase(s, "SessionExpiry", "sessions expire after the configured lifetime", async h =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock { Now = DateTime.UtcNow };
                    h.Daemon!.ManagementService.Sessions.Clock = clock.Func();
                    Guid user = await CreateUser(h, "judy", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "judy-password-1" }).ConfigureAwait(false);
                    Response login = await Login(h, "judy", "judy-password-1").ConfigureAwait(false);
                    string token = (string)login.Json()["Token"]!;
                    DateTime expires = DateTime.Parse((string)login.Json()["ExpiresUtc"]!).ToUniversalTime();
                    Check.True(Math.Abs((expires - clock.Now.AddMinutes(10)).TotalSeconds) < 2, "configured 10-minute lifetime: " + expires);

                    clock.Advance(9 * 60);
                    Check.Equal(200, (await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false)).Status, "still valid");
                    clock.Advance(61);
                    Response expired = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(401, expired.Status, "expired");
                    Check.Contains(expired.Body, "expired", "describes expiry");
                }, settings => settings.Management.SessionLifetimeMinutes = 10),

                HarnessCase(s, "RevokedOnResetAndDelete", "setting or resetting a password and deleting the user end sessions", async h =>
                {
                    Guid user = await CreateUser(h, "mallory", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "mallory-pass-1" }).ConfigureAwait(false);

                    string t1 = (string)(await Login(h, "mallory", "mallory-pass-1").ConfigureAwait(false)).Json()["Token"]!;
                    await Mgmt(h, "POST", "/users/" + user + "/password/reset", null).ConfigureAwait(false);
                    Check.Equal(401, (await Bearer(h, "GET", "/me", null, t1).ConfigureAwait(false)).Status, "reset ends sessions");

                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "mallory-pass-2" }).ConfigureAwait(false);
                    string t2 = (string)(await Login(h, "mallory", "mallory-pass-2").ConfigureAwait(false)).Json()["Token"]!;
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "mallory-pass-3" }).ConfigureAwait(false);
                    Check.Equal(401, (await Bearer(h, "GET", "/me", null, t2).ConfigureAwait(false)).Status, "set ends sessions");

                    string t3 = (string)(await Login(h, "mallory", "mallory-pass-3").ConfigureAwait(false)).Json()["Token"]!;
                    Check.Equal(200, (await Bearer(h, "GET", "/me", null, t3).ConfigureAwait(false)).Status, "new session works");
                    Response delete = await Mgmt(h, "DELETE", "/users/" + user, null).ConfigureAwait(false);
                    Check.Equal(204, delete.Status, "delete user");
                    Check.Equal(401, (await Bearer(h, "GET", "/me", null, t3).ConfigureAwait(false)).Status, "delete ends sessions");
                    Check.Equal(0, h.Daemon!.ManagementService.Sessions.CountForUser(user), "no sessions held");
                }),

                HarnessCase(s, "AdminOnlyPasswordRoutes", "only administrators can set or reset passwords", async h =>
                {
                    Guid admin = await CreateUser(h, "root2", isAdmin: true).ConfigureAwait(false);
                    Guid plain = await CreateUser(h, "plain", isAdmin: false).ConfigureAwait(false);
                    string plainToken = await CreateCredential(h, plain, false).ConfigureAwait(false);
                    string readOnlyAdmin = await CreateCredential(h, admin, true).ConfigureAwait(false);
                    string adminCred = await CreateCredential(h, admin, false).ConfigureAwait(false);

                    Response p1 = await Bearer(h, "PUT", "/users/" + plain + "/password", new { Password = "plain-password-1" }, plainToken).ConfigureAwait(false);
                    Check.Equal(403, p1.Status, "non-admin set");
                    Response p2 = await Bearer(h, "POST", "/users/" + plain + "/password/reset", null, plainToken).ConfigureAwait(false);
                    Check.Equal(403, p2.Status, "non-admin reset");
                    Response p3 = await Bearer(h, "PUT", "/users/" + plain + "/password", new { Password = "plain-password-1" }, readOnlyAdmin).ConfigureAwait(false);
                    Check.Equal(403, p3.Status, "read-only admin credential");
                    Response p4 = await Bearer(h, "PUT", "/users/" + plain + "/password", new { Password = "plain-password-1" }, adminCred).ConfigureAwait(false);
                    Check.Equal(204, p4.Status, "admin user credential: " + p4.Body);

                    Response unknown = await Mgmt(h, "PUT", "/users/" + Guid.NewGuid() + "/password", new { Password = "plain-password-1" }).ConfigureAwait(false);
                    Check.Equal(404, unknown.Status, "unknown user");
                    Response unknownReset = await Mgmt(h, "POST", "/users/" + Guid.NewGuid() + "/password/reset", null).ConfigureAwait(false);
                    Check.Equal(404, unknownReset.Status, "unknown user reset");
                    Response shortPw = await Mgmt(h, "PUT", "/users/" + plain + "/password", new { Password = "short" }).ConfigureAwait(false);
                    Check.Equal(400, shortPw.Status, "policy");
                    Response longPw = await Mgmt(h, "PUT", "/users/" + plain + "/password", new { Password = new string('p', 257) }).ConfigureAwait(false);
                    Check.Equal(400, longPw.Status, "policy maximum");
                    Response noAuth = await Send(h, "PUT", Base + "/users/" + plain + "/password", "{\"Password\":\"plain-password-1\"}").ConfigureAwait(false);
                    Check.Equal(401, noAuth.Status, "unauthenticated");
                }),

                HarnessCase(s, "HashNeverReturned", "no user response carries the password hash; create and update ignore it", async h =>
                {
                    Response create = await Mgmt(h, "POST", "/users", new { Username = "oscar", PasswordHash = "pbkdf2-sha256$1$AAAA$AAAA", MustChangePassword = true, PasswordChangedUtc = "2020-01-01T00:00:00Z" }).ConfigureAwait(false);
                    Check.Equal(201, create.Status, "create");
                    Check.Equal(false, (bool)create.Json()["HasPassword"]!, "hash in the body ignored");
                    Check.Equal(false, (bool)create.Json()["MustChangePassword"]!, "flag in the body ignored on create");
                    Guid user = Guid.Parse((string)create.Json()["GUID"]!);

                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "oscar-password-1" }).ConfigureAwait(false);
                    Response update = await Mgmt(h, "PUT", "/users/" + user, new { Username = "oscar", FirstName = "Oscar", PasswordHash = "pbkdf2-sha256$1$AAAA$AAAA", MustChangePassword = true }).ConfigureAwait(false);
                    Check.Equal(200, update.Status, "update");
                    Check.Equal(false, (bool)update.Json()["MustChangePassword"]!, "flag in the body ignored on update");
                    Response login = await Login(h, "oscar", "oscar-password-1").ConfigureAwait(false);
                    Check.Equal(200, login.Status, "password unchanged by the update");

                    List<Response> responses = new List<Response>
                    {
                        create,
                        update,
                        login,
                        await Mgmt(h, "GET", "/users", null).ConfigureAwait(false),
                        await Mgmt(h, "GET", "/users/" + user, null).ConfigureAwait(false),
                        await Bearer(h, "GET", "/me", null, (string)login.Json()["Token"]!).ConfigureAwait(false)
                    };

                    foreach (Response r in responses)
                    {
                        Check.False(r.Body.Contains("PasswordHash", StringComparison.OrdinalIgnoreCase), "no PasswordHash property: " + r.Body);
                        Check.False(r.Body.Contains("pbkdf2", StringComparison.OrdinalIgnoreCase), "no hash value: " + r.Body);
                    }
                }),

                HarnessCase(s, "SettingsAndOpenApi", "settings expose the session lifetime and mask the key; OpenAPI documents the routes", async h =>
                {
                    Response settings = await Mgmt(h, "GET", "/settings", null).ConfigureAwait(false);
                    JsonNode node = settings.Json();
                    Check.Equal(480, (int)node["Management"]!["SessionLifetimeMinutes"]!, "lifetime");
                    Check.Equal("********", (string)node["Management"]!["SecretEncryptionKey"]!, "key masked");
                    Check.True(node["restartRequiredSettings"]!.AsArray().Any(x => (string?)x == "Management.SecretEncryptionKey"), "key restart required");
                    Check.True(node["runtimeEditableSettings"]!.AsArray().Any(x => (string?)x == "Management.SessionLifetimeMinutes"), "lifetime runtime editable");

                    string key = h.Settings.Management.SecretEncryptionKey!;
                    node["Management"]!["SessionLifetimeMinutes"] = 60;
                    Response put = await Mgmt(h, "PUT", "/settings", node.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    Check.Equal(60, h.Settings.Management.SessionLifetimeMinutes, "lifetime applied");
                    Check.Equal(key, h.Settings.Management.SecretEncryptionKey, "masked key kept");

                    node["Management"]!.AsObject().Remove("SecretEncryptionKey");
                    await Mgmt(h, "PUT", "/settings", node.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(key, h.Settings.Management.SecretEncryptionKey, "omitted key kept");

                    Guid user = await CreateUser(h, "peggy", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "peggy-password-1" }).ConfigureAwait(false);
                    Response login = await Login(h, "peggy", "peggy-password-1").ConfigureAwait(false);
                    DateTime expires = DateTime.Parse((string)login.Json()["ExpiresUtc"]!).ToUniversalTime();
                    Check.True(expires < DateTime.UtcNow.AddMinutes(61), "new lifetime used for new sessions");

                    Response doc = await Send(h, "GET", Base + "/openapi.json", null).ConfigureAwait(false);
                    JsonNode paths = doc.Json()["paths"]!;
                    foreach (string p in new[] { "/login", "/logout", "/me/password", "/users/{guid}/password", "/users/{guid}/password/reset", "/credentials/{guid}/reveal" })
                        Check.True(paths[Base + p] != null, "OpenAPI path " + p);
                    Check.True(paths[Base + "/login"]!["post"]!["requestBody"] != null, "login body documented");
                    JsonNode schemas = doc.Json()["components"]!["schemas"]!;
                    foreach (string schema in new[] { "LoginRequest", "LoginResponse", "SetPasswordRequest", "PasswordResetResponse", "ChangePasswordRequest", "CredentialRevealResponse" })
                        Check.True(schemas[schema] != null, "schema " + schema);
                    Check.True(schemas["UserMaster"]!["properties"]!["HasPassword"] != null, "UserMaster.HasPassword");
                    Check.True(schemas["UserMaster"]!["properties"]!["PasswordHash"] == null, "no PasswordHash in the schema");
                }),

                HarnessCase(s, "LoginPreflightAndTelemetry", "login gets the management CORS treatment and counts results", async h =>
                {
                    Response preflight = await Send(h, "OPTIONS", Base + "/login", null, "Origin", "https://dash.example.com", "Access-Control-Request-Method", "POST").ConfigureAwait(false);
                    Check.True(preflight.Status == 200 || preflight.Status == 204, "preflight status " + preflight.Status);
                    Check.True(preflight.Header("Access-Control-Allow-Origin") != null, "preflight allows the origin");

                    Guid user = await CreateUser(h, "trent", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + user + "/password", new { Password = "trent-password-1" }).ConfigureAwait(false);

                    ConcurrentDictionary<string, long> counts = new ConcurrentDictionary<string, long>();
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == "switchboard_management_logins_total")
                                l.EnableMeasurementEvents(instrument);
                        };
                        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                        {
                            foreach (KeyValuePair<string, object?> tag in tags)
                                if (tag.Key == "result") counts.AddOrUpdate((string)tag.Value!, value, (_, v) => v + value);
                        });
                        listener.Start();

                        Response ok = await Login(h, "trent", "trent-password-1").ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "login");
                        Check.True(ok.Header("Access-Control-Allow-Origin") != null, "login response has CORS headers");
                        await Login(h, "trent", "wrong-password-1").ConfigureAwait(false);
                        await Send(h, "POST", Base + "/login", "{}").ConfigureAwait(false);
                    }

                    Check.True(counts.TryGetValue("success", out long success) && success >= 1, "success counted");
                    Check.True(counts.TryGetValue("failure", out long failure) && failure >= 1, "failure counted");
                    Check.True(counts.TryGetValue("bad_request", out long bad) && bad >= 1, "bad request counted");
                })
            };

            return new TestSuiteDescriptor(
                suiteId: IntPasswordsId,
                displayName: "v6 integration: user passwords, sign-in sessions, and password-change gating",
                cases: cases);
        }

        /// <summary>
        /// Integration suite: credential token reveal.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RevealSuite()
        {
            string s = IntRevealId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                HarnessCase(s, "HappyPath", "an administrator reveals a credential's token", async h =>
                {
                    Guid user = await CreateUser(h, "rita", isAdmin: false).ConfigureAwait(false);
                    Response created = await Mgmt(h, "POST", "/credentials", new { UserGUID = user, Name = "ci" }).ConfigureAwait(false);
                    Check.Equal(201, created.Status, "create");
                    string guid = (string)created.Json()["GUID"]!;
                    string token = (string)created.Json()["BearerToken"]!;

                    Response get = await Mgmt(h, "GET", "/credentials/" + guid, null).ConfigureAwait(false);
                    Check.False(get.Body.Contains(token), "GET does not return the token");
                    Check.False(get.Body.Contains("BearerTokenEncrypted"), "encrypted copy never returned");

                    Response reveal = await Mgmt(h, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false);
                    Check.Equal(200, reveal.Status, "reveal: " + reveal.Body);
                    Check.Equal(guid, (string)reveal.Json()["CredentialGUID"]!, "credential guid");
                    Check.Equal(token, (string)reveal.Json()["BearerToken"]!, "token");
                    DateTime revealed = DateTime.Parse((string)reveal.Json()["RevealedUtc"]!).ToUniversalTime();
                    Check.True(Math.Abs((revealed - DateTime.UtcNow).TotalMinutes) < 5, "revealed time");
                    Check.Equal("no-store", reveal.Header("Cache-Control"), "not cached");

                    Response update = await Mgmt(h, "PUT", "/credentials/" + guid, new { UserGUID = user, Name = "renamed", Active = true }).ConfigureAwait(false);
                    Check.Equal(200, update.Status, "update without the token: " + update.Body);
                    Response again = await Mgmt(h, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false);
                    Check.Equal(token, (string)again.Json()["BearerToken"]!, "reveal survives an update");
                    Response stillWorks = await Bearer(h, "GET", "/origins", null, token).ConfigureAwait(false);
                    Check.Equal(200, stillWorks.Status, "the token still authenticates after an update");
                }),

                HarnessCase(s, "AdminSessionAndCredential", "admin sessions and admin users' credentials can reveal", async h =>
                {
                    Guid admin = await CreateUser(h, "sam", isAdmin: true).ConfigureAwait(false);
                    string adminCredential = await CreateCredential(h, admin, false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + admin + "/password", new { Password = "sam-password-1" }).ConfigureAwait(false);
                    string session = (string)(await Login(h, "sam", "sam-password-1").ConfigureAwait(false)).Json()["Token"]!;

                    Guid user = await CreateUser(h, "tina", isAdmin: false).ConfigureAwait(false);
                    Response created = await Mgmt(h, "POST", "/credentials", new { UserGUID = user }).ConfigureAwait(false);
                    string guid = (string)created.Json()["GUID"]!;

                    Check.Equal(200, (await Bearer(h, "POST", "/credentials/" + guid + "/reveal", null, session).ConfigureAwait(false)).Status, "admin session");
                    Check.Equal(200, (await Bearer(h, "POST", "/credentials/" + guid + "/reveal", null, adminCredential).ConfigureAwait(false)).Status, "admin credential");
                }),

                HarnessCase(s, "Forbidden", "non-administrators and read-only credentials get 403; unknown 404; anonymous 401", async h =>
                {
                    Guid admin = await CreateUser(h, "uma", isAdmin: true).ConfigureAwait(false);
                    Guid plain = await CreateUser(h, "victor", isAdmin: false).ConfigureAwait(false);
                    string plainToken = await CreateCredential(h, plain, false).ConfigureAwait(false);
                    string readOnlyAdmin = await CreateCredential(h, admin, true).ConfigureAwait(false);
                    Response created = await Mgmt(h, "POST", "/credentials", new { UserGUID = plain }).ConfigureAwait(false);
                    string guid = (string)created.Json()["GUID"]!;

                    Response nonAdmin = await Bearer(h, "POST", "/credentials/" + guid + "/reveal", null, plainToken).ConfigureAwait(false);
                    Check.Equal(403, nonAdmin.Status, "non-admin");
                    Check.Contains(nonAdmin.Body, "administrators", "non-admin message");
                    Response readOnly = await Bearer(h, "POST", "/credentials/" + guid + "/reveal", null, readOnlyAdmin).ConfigureAwait(false);
                    Check.Equal(403, readOnly.Status, "read-only");
                    Check.Contains(readOnly.Body, "Read-only", "read-only message");

                    Guid sessionUser = await CreateUser(h, "wendy", isAdmin: false).ConfigureAwait(false);
                    await Mgmt(h, "PUT", "/users/" + sessionUser + "/password", new { Password = "wendy-password-1" }).ConfigureAwait(false);
                    string session = (string)(await Login(h, "wendy", "wendy-password-1").ConfigureAwait(false)).Json()["Token"]!;
                    Check.Equal(403, (await Bearer(h, "POST", "/credentials/" + guid + "/reveal", null, session).ConfigureAwait(false)).Status, "non-admin session");

                    Check.Equal(404, (await Mgmt(h, "POST", "/credentials/" + Guid.NewGuid() + "/reveal", null).ConfigureAwait(false)).Status, "unknown credential");
                    Check.Equal(400, (await Mgmt(h, "POST", "/credentials/not-a-guid/reveal", null).ConfigureAwait(false)).Status, "bad guid");
                    Check.Equal(401, (await Send(h, "POST", Base + "/credentials/" + guid + "/reveal", null).ConfigureAwait(false)).Status, "anonymous");
                }),

                HarnessCase(s, "LegacyThenRegenerate", "a credential stored without an encrypted token gives 409 until regenerated", async h =>
                {
                    Guid user = await CreateUser(h, "xavier", isAdmin: false).ConfigureAwait(false);
                    TokenCipher? cipher = h.Daemon!.Client.TokenCipher;
                    h.Daemon.Client.TokenCipher = null;
                    Response created;
                    try
                    {
                        created = await Mgmt(h, "POST", "/credentials", new { UserGUID = user }).ConfigureAwait(false);
                    }
                    finally
                    {
                        h.Daemon.Client.TokenCipher = cipher;
                    }

                    string guid = (string)created.Json()["GUID"]!;
                    Response legacy = await Mgmt(h, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false);
                    Check.Equal(409, legacy.Status, "legacy");
                    Check.Equal("Conflict", (string)legacy.Json()["Error"]!, "error code");
                    Check.Contains(legacy.Body, "Regenerate the credential", "says to regenerate");

                    Response regenerated = await Mgmt(h, "POST", "/credentials/" + guid + "/regenerate", null).ConfigureAwait(false);
                    Check.Equal(200, regenerated.Status, "regenerate");
                    string token = (string)regenerated.Json()["BearerToken"]!;
                    Response reveal = await Mgmt(h, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false);
                    Check.Equal(200, reveal.Status, "reveal after regenerate: " + reveal.Body);
                    Check.Equal(token, (string)reveal.Json()["BearerToken"]!, "regenerated token");

                    Response second = await Mgmt(h, "POST", "/credentials/" + guid + "/regenerate", null).ConfigureAwait(false);
                    string token2 = (string)second.Json()["BearerToken"]!;
                    Check.True(token2 != token, "new token");
                    Check.Equal(token2, (string)(await Mgmt(h, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false)).Json()["BearerToken"]!, "reveal tracks regeneration");
                }),

                HarnessCase(s, "KeyChanged", "a different key gives 409 saying the key changed", async h =>
                {
                    Guid user = await CreateUser(h, "yolanda", isAdmin: false).ConfigureAwait(false);
                    Response created = await Mgmt(h, "POST", "/credentials", new { UserGUID = user }).ConfigureAwait(false);
                    string guid = (string)created.Json()["GUID"]!;
                    TokenCipher? original = h.Daemon!.Client.TokenCipher;
                    TokenCipher.TryCreate(TokenCipher.GenerateKey(), out TokenCipher? other);
                    h.Daemon.Client.TokenCipher = other;
                    try
                    {
                        Response r = await Mgmt(h, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false);
                        Check.Equal(409, r.Status, "wrong key");
                        Check.Contains(r.Body, "changed", "says the key changed");
                    }
                    finally
                    {
                        h.Daemon.Client.TokenCipher = original;
                    }
                }),

                AsyncHarnessless(s, "KeyPersistedAcrossRestart", "a generated key is saved to the settings file and reveals after a restart", async () =>
                {
                    string dir = Path.Combine(Path.GetTempPath(), "sb_reveal_restart_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    string settingsPath = Path.Combine(dir, "sb.json");
                    TestDatabaseLease database = await TestDatabaseLease.CreateAsync(Path.Combine(dir, "sb.db")).ConfigureAwait(false);
                    File.WriteAllText(settingsPath, "{\n  \"Management\": {\n    \"Enable\": true\n  }\n}");
                    string originalSettingsFile = Constants.SettingsFile;
                    try
                    {
                        Constants.SettingsFile = settingsPath;
                        string guid;
                        string token;

                        ProxyHarness first = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, database: database);
                        try
                        {
                            await first.StartAsync().ConfigureAwait(false);
                            Guid user = await CreateUser(first, "zed", isAdmin: false).ConfigureAwait(false);
                            Response created = await Mgmt(first, "POST", "/credentials", new { UserGUID = user }).ConfigureAwait(false);
                            guid = (string)created.Json()["GUID"]!;
                            token = (string)created.Json()["BearerToken"]!;
                        }
                        finally
                        {
                            first.Dispose();
                        }

                        string? key = (string?)JsonNode.Parse(File.ReadAllText(settingsPath))!["Management"]!["SecretEncryptionKey"];
                        Check.True(!String.IsNullOrEmpty(key), "key written to the settings file");

                        ProxyHarness second = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: x =>
                        {
                            x.Management.SecretEncryptionKey = key;
                        }, database: database);
                        try
                        {
                            await second.StartAsync().ConfigureAwait(false);
                            Response reveal = await Mgmt(second, "POST", "/credentials/" + guid + "/reveal", null).ConfigureAwait(false);
                            Check.Equal(200, reveal.Status, "reveal after restart: " + reveal.Body);
                            Check.Equal(token, (string)reveal.Json()["BearerToken"]!, "same token");
                            Check.Equal(key, (string?)JsonNode.Parse(File.ReadAllText(settingsPath))!["Management"]!["SecretEncryptionKey"], "configured key not replaced");
                        }
                        finally
                        {
                            second.Dispose();
                        }
                    }
                    finally
                    {
                        Constants.SettingsFile = originalSettingsFile;
                        database.Dispose();
                        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                })
            };

            return new TestSuiteDescriptor(
                suiteId: IntRevealId,
                displayName: "v6 integration: credential token reveal",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor HarnessCase(string suiteId, string caseId, string displayName, Func<ProxyHarness, Task> body, Action<SwitchboardSettings>? configure = null)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: configure);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                    }
                });
        }

        private static TestCaseDescriptor AsyncHarnessless(string suiteId, string caseId, string displayName, Func<Task> body)
        {
            return PolicyTestKit.AsyncCase(suiteId, caseId, displayName, body);
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static async Task<Guid> CreateUser(ProxyHarness h, string username, bool isAdmin, string? email = null)
        {
            Response r = await Mgmt(h, "POST", "/users", new { Username = username, IsAdmin = isAdmin, Email = email, Active = true }).ConfigureAwait(false);
            Check.Equal(201, r.Status, "create user " + username + ": " + r.Body);
            return Guid.Parse((string)r.Json()["GUID"]!);
        }

        private static async Task<string> CreateCredential(ProxyHarness h, Guid user, bool readOnly)
        {
            Response r = await Mgmt(h, "POST", "/credentials", new { UserGUID = user, IsReadOnly = readOnly, Name = "test" }).ConfigureAwait(false);
            Check.Equal(201, r.Status, "create credential: " + r.Body);
            return (string)r.Json()["BearerToken"]!;
        }

        private static Task<Response> Login(ProxyHarness h, string username, string password)
        {
            return Send(h, "POST", Base + "/login", JsonSerializer.Serialize(new { Username = username, Password = password }));
        }

        private static Task<Response> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            return Bearer(h, method, path, body, AdminToken);
        }

        private static Task<Response> Bearer(ProxyHarness h, string method, string path, object? body, string token)
        {
            string? payload = body == null ? null : (body is string text ? text : JsonSerializer.Serialize(body, body.GetType()));
            return Send(h, method, Base + path, payload, "Authorization", "Bearer " + token);
        }

        private static async Task<Response> Send(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Response ret = new Response();
                    ret.Status = (int)resp.StatusCode;
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Headers.NonValidated)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Content.Headers.NonValidated)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    return ret;
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Response
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? v) ? v : null;
            }

            public JsonNode Json()
            {
                JsonNode? node = String.IsNullOrEmpty(Body) ? null : JsonNode.Parse(Body);
                if (node == null) throw new InvalidOperationException("expected a JSON body (status " + Status + ")");
                return node;
            }
        }

        #endregion
    }
}
