#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Database.Sqlite;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Fixes from the independent review of 7.1.0: the response cache and decision rewrites (<see cref="GatewayDecision.CacheVaryKey"/>),
    /// the TCP relay's handling of unexpected stream exceptions, a client that leaves during the decision hook, concurrent
    /// handler dials, handler sessions at shutdown, health checks after shutdown, a failed reload after a committed apply,
    /// the in-memory database check, HEAD with a buffered transform, the event stream parser, the legacy authentication
    /// callback snapshot, stale default credentials, and the one hook key grammar (<see cref="HookKeyRules"/>).
    /// </summary>
    public static partial class V71ReviewFixesSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_ReviewFixes";
        private const string IntSuiteId = "V71Int_ReviewFixes";

        #endregion

        #region Unit-Suites

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.1 review fixes: unit", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "CacheVaryKeyValidation", "CacheVaryKey is 1 to 256 characters without control characters; a decision that rewrites the request is recognized", () =>
                {
                    Check.Equal(0, new GatewayDecision().Validate().Count, "no key is valid");
                    Check.Equal(0, new GatewayDecision { CacheVaryKey = "tenant:acme" }.Validate().Count, "a key");
                    Check.Equal(0, new GatewayDecision { CacheVaryKey = new string('k', GatewayDecision.MaxCacheVaryKeyLength) }.Validate().Count, "256 characters");
                    Check.True(new GatewayDecision { CacheVaryKey = "" }.Validate().Count > 0, "empty");
                    Check.True(new GatewayDecision { CacheVaryKey = new string('k', 257) }.Validate().Count > 0, "257 characters");
                    Check.True(new GatewayDecision { CacheVaryKey = "a\nb" }.Validate().Count > 0, "control character");
                    Check.False(new GatewayDecision { CacheVaryKey = "secret-tenant" }.Validate().Any(p => p.Contains("secret-tenant", StringComparison.Ordinal)), "the message never carries the value");

                    Check.False(GatewayDecision.Continue().RewritesRequest, "a plain Continue rewrites nothing");
                    Check.True(new GatewayDecision { RewritePath = "/x" }.RewritesRequest, "RewritePath");
                    Check.True(new GatewayDecision { RewriteQuery = "" }.RewritesRequest, "RewriteQuery, even empty");
                    Check.True(GatewayDecision.Continue().SetHeader("x-t", "a").RewritesRequest, "SetHeaders");
                    Check.True(GatewayDecision.Continue().RemoveHeader("x-t").RewritesRequest, "RemoveHeaders");
                    Check.True(GatewayDecision.Continue().ReplaceBody(new byte[1]).RewritesRequest, "ReplaceBody");
                    Check.False(new GatewayDecision { Identity = "u", CacheVaryKey = "k" }.RewritesRequest, "identity and a vary key are not rewrites");
                }),

                PolicyTestKit.Case(s, "CacheVaryKeyBaseKey", "A vary key extends the URL's cache key: purging the URL still covers it, and it never matches the shared entry", () =>
                {
                    string shared = HttpCacheRules.BaseKey("ep", "/v1/p?x=1", "http", "h");
                    string acme = HttpCacheRules.BaseKey("ep", "/v1/p?x=1", "http", "h", "acme");
                    string globex = HttpCacheRules.BaseKey("ep", "/v1/p?x=1", "http", "h", "globex");
                    Check.Equal(shared, HttpCacheRules.BaseKey("ep", "/v1/p?x=1", "http", "h", null), "no key is the shared key");
                    Check.True(acme != shared && acme != globex, "each key is its own partition");
                    Check.True(acme.StartsWith(shared, StringComparison.Ordinal), "starts with the URL's key");
                    Check.True(acme.StartsWith(HttpCacheRules.UrlPrefix("ep", "/v1/p?x=1"), StringComparison.Ordinal), "URL purge prefix covers it");
                    Check.False((shared + "#").StartsWith(acme, StringComparison.Ordinal) || (shared + "~").StartsWith(acme, StringComparison.Ordinal), "shared entries never fall under a partition");
                    Check.True(HttpCacheRules.BaseKey("ep", "/p", "http", "h", "a|b") != HttpCacheRules.BaseKey("ep", "/p", "http", "h", "a") , "a separator in the key is escaped");
                }),

                PolicyTestKit.AsyncCase(s, "RelayUnexpectedException", "A stream that throws InvalidOperationException ends the relay: the other side is reset and stopped, and PumpAsync rethrows the original type", async () =>
                {
                    ThrowingReadStream client = new ThrowingReadStream();
                    BlockingReadStream origin = new BlockingReadStream();
                    Exception? caught = null;
                    try
                    {
                        await TcpRelay.PumpAsync(client, origin).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        caught = e;
                    }
                    Check.True(caught is InvalidOperationException, "the original type, not AggregateException or a timeout: " + caught?.GetType().Name);
                    Check.True(origin.Disposed, "the other stream was reset (disposed)");
                    Check.True(origin.ReadsEnded >= 1, "the other direction stopped");
                    Check.True(client.Disposed, "the failing stream was reset too");

                    // The other way round: the origin's stream throws.
                    BlockingReadStream client2 = new BlockingReadStream();
                    ThrowingReadStream origin2 = new ThrowingReadStream();
                    caught = null;
                    try
                    {
                        await TcpRelay.PumpAsync(client2, origin2).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        caught = e;
                    }
                    Check.True(caught is InvalidOperationException, "origin side: original type: " + caught?.GetType().Name);
                    Check.True(client2.Disposed && client2.ReadsEnded >= 1, "origin side: the client direction stopped");
                }),

                PolicyTestKit.Case(s, "RelayUnexpectedExceptionClassified", "The internal relay maps an unexpected stream exception to a reset of that side and returns", () =>
                {
                    TcpPumpState state = new TcpPumpState();
                    Task<TcpCloseReasonEnum?> run = TcpRelay.RunAsync(new ThrowingReadStream(), new BlockingReadStream(), state, CancellationToken.None);
                    Check.True(run.Wait(TimeSpan.FromSeconds(20)), "returned");
                    Check.Equal((TcpCloseReasonEnum?)TcpCloseReasonEnum.ClientRst, run.Result, "the client's stream failed");
                    Check.True(state.Fault is InvalidOperationException, "the fault is kept");
                }),

                PolicyTestKit.Case(s, "EventParserManyEventsOneRead", "Thousands of events in one read come out in order, and events split across reads are joined", () =>
                {
                    StringBuilder all = new StringBuilder();
                    for (int i = 0; i < 20000; i++) all.Append("data: event ").Append(i).Append("\n\n");
                    byte[] bytes = Encoding.UTF8.GetBytes(all.ToString());

                    ServerSentEventParser parser = new ServerSentEventParser(1024);
                    parser.Append(bytes);
                    int n = 0;
                    while (parser.TryRead(out byte[]? block, out bool isBom))
                    {
                        Check.False(isBom, "no BOM");
                        Check.Equal("data: event " + n + "\n\n", Encoding.UTF8.GetString(block!), "event " + n);
                        n++;
                    }
                    Check.Equal(20000, n, "every event");
                    Check.Equal(0, parser.PendingBytes, "nothing held");

                    // Split at every few bytes, with CR LF endings and a BOM, so blocks straddle reads and compaction.
                    byte[] crlf = Encoding.UTF8.GetBytes("﻿id: 1\r\ndata: a\r\n\r\nid: 2\r\ndata: b\r\n\r\ndata: tail");
                    ServerSentEventParser split = new ServerSentEventParser(1024);
                    List<string> got = new List<string>();
                    for (int i = 0; i < crlf.Length; i += 3)
                    {
                        split.Append(new ReadOnlySpan<byte>(crlf, i, Math.Min(3, crlf.Length - i)));
                        while (split.TryRead(out byte[]? block, out bool isBom)) got.Add(isBom ? "BOM" : Encoding.UTF8.GetString(block!));
                    }
                    split.Complete();
                    while (split.TryRead(out byte[]? block, out bool isBom)) got.Add(isBom ? "BOM" : Encoding.UTF8.GetString(block!));
                    Check.Equal("BOM|id: 1\r\ndata: a\r\n\r\n|id: 2\r\ndata: b\r\n\r\n", String.Join("|", got), "blocks across reads; the unfinished event is dropped");

                    ServerSentEventParser small = new ServerSentEventParser(16);
                    small.Append(Encoding.UTF8.GetBytes("data: ok\n\ndata: this event is far too long\n\n"));
                    Check.True(small.TryRead(out byte[]? first, out _) && Encoding.UTF8.GetString(first!) == "data: ok\n\n", "the small event");
                    Check.False(small.TryRead(out _, out _), "the large one is refused");
                    Check.True(small.TooLarge, "TooLarge");
                }),

                PolicyTestKit.Case(s, "InMemoryWhitespace", "The settings check and the SQLite driver agree on ':memory:' with surrounding white space", () =>
                {
                    foreach (string name in new[] { ":memory:", " :memory: ", ":MEMORY:\t" })
                    {
                        DatabaseSettings settings = new DatabaseSettings { Type = Switchboard.Core.Database.DatabaseTypeEnum.Sqlite, Filename = name };
                        Check.True(settings.IsInMemory(), "settings: '" + name + "'");
                        Check.True(DatabaseSettings.IsInMemoryDataSource(name), "helper: '" + name + "'");
                        using (SqliteDatabaseDriver plain = new SqliteDatabaseDriver(name))
                            Check.True(plain.IsInMemory, "driver, plain path: '" + name + "'");
                        using (SqliteDatabaseDriver built = new SqliteDatabaseDriver(settings.BuildConnectionString()))
                            Check.True(built.IsInMemory, "driver, built connection string: '" + name + "'");
                        using (SqliteDatabaseDriver cs = new SqliteDatabaseDriver("Data Source=" + name + ";Cache=Shared"))
                            Check.True(cs.IsInMemory, "driver, connection string: '" + name + "'");
                    }
                    Check.False(DatabaseSettings.IsInMemoryDataSource(null), "null");
                    Check.False(DatabaseSettings.IsInMemoryDataSource("memory.db"), "a file");
                    using (SqliteDatabaseDriver file = new SqliteDatabaseDriver("review-fixes-not-memory.db"))
                        Check.False(file.IsInMemory, "a file path is not in memory");
                }),

                PolicyTestKit.Case(s, "HookKeyGrammar", "HTTP hook keys and TCP handler keys follow one rule: 1 to 64 letters, digits, '_', '-', '.', or ':'", () =>
                {
                    Check.Equal(64, HookKeyRules.MaxLength, "max length");
                    Check.Equal(HookKeyRules.MaxLength, TcpEndpoint.MaxHandlerLength, "TCP uses the same length");
                    string[] valid = { "a", "tenant-gate", "tenant-gate.v1:a_b", "A9", new string('k', 64) };
                    string?[] invalid = { null, "", new string('k', 65), "two words", "tab\tkey", "slash/key", "at@key", "café", "a+b" };
                    foreach (string key in valid)
                    {
                        Check.True(HookKeyRules.IsValid(key), "valid: " + key);
                        Check.True(EndpointHooksPolicy.IsValidKey(key), "HTTP valid: " + key);
                        Check.True(TcpEndpointValidator.IsValidHandlerKey(key), "TCP valid: " + key);
                    }
                    foreach (string? key in invalid)
                    {
                        Check.False(HookKeyRules.IsValid(key), "invalid: " + key);
                        Check.False(EndpointHooksPolicy.IsValidKey(key), "HTTP invalid: " + key);
                        Check.False(TcpEndpointValidator.IsValidHandlerKey(key), "TCP invalid: " + key);
                    }

                    List<string> http = PolicyValidator.ValidateHooks(new EndpointHooksPolicy { DecisionHandler = "slash/key", WebSocketInterceptor = new string('k', 65) });
                    Check.Equal(2, http.Count, "both HTTP keys refused");
                    Check.True(http.All(m => m.Contains(HookKeyRules.Description, StringComparison.Ordinal)), "HTTP messages state the rule");

                    ListenersSettings listeners = new ListenersSettings();
                    listeners.Http.Clear();
                    listeners.Tcp.Add(new TcpListenerSettings { Id = "l", Port = 7000 });
                    TcpEndpoint tcp = new TcpEndpoint { Identifier = "t", Listener = "l", OriginServers = new List<string> { "o" }, Handler = "slash/key" };
                    ListenerValidationIssue issue = TcpEndpointValidator.Validate(tcp, listeners, null, null, false).Single();
                    Check.Equal(TcpEndpointValidator.CodeHandlerInvalid, issue.Code, "TCP code");
                    Check.Contains(issue.Message, HookKeyRules.Description, "TCP message states the rule");
                }),

                PolicyTestKit.Case(s, "DecisionCancelledOutcome", "The decision hook's client-disconnect outcome is its own label, not an error", () =>
                {
                    Check.Equal("cancelled", Switchboard.Core.Telemetry.HookTelemetry.Outcome.Cancelled, "outcome label");
                    Check.True(Switchboard.Core.Telemetry.HookTelemetry.Outcome.Cancelled != Switchboard.Core.Telemetry.HookTelemetry.Outcome.Error, "not error");
                })
            });
        }

        #endregion
    }
}
