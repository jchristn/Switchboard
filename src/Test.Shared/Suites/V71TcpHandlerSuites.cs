#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.1 E8: TCP session handlers. Unit cases cover <c>TcpEndpoint.Handler</c> (trimming, copies, signature), its
    /// validation codes and the <c>HookHandlerNotRegistered</c> warning, the registry on <see cref="SwitchboardCallbacks"/>,
    /// the <c>HandlerClosed</c> and <c>HandlerError</c> close reasons, the telemetry instruments and their labels, the
    /// OpenAPI document, argument checks of <see cref="TcpRelay.PumpAsync"/>, and storage, migration, settings import,
    /// and settings file composition of the new column on the active database provider. Integration cases are in
    /// <c>V71TcpHandlerSuites.Integration.cs</c>.
    /// </summary>
    public static partial class V71TcpHandlerSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_TcpHandlers";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "HandlerProperty", "Handler is trimmed, blank is null, and Clone, FromEndpoint, and Signature carry it", () =>
                {
                    TcpEndpoint e = new TcpEndpoint { Identifier = "t", Listener = "l", Handler = "  resp-auth  " };
                    Check.Equal("resp-auth", e.Handler, "trimmed");
                    Check.Equal("resp-auth", e.Clone().Handler, "clone");
                    Check.Equal("resp-auth", TcpEndpointConfig.FromEndpoint(e).Handler, "stored form");
                    string before = e.Signature();
                    e.Handler = "other";
                    Check.True(before != e.Signature(), "signature changes with the key");
                    e.Handler = "   ";
                    Check.True(e.Handler == null, "white space is null");
                    Check.True(new TcpEndpoint().Handler == null, "default null");
                    Check.Equal(64, TcpEndpoint.MaxHandlerLength, "max length");
                }),

                PolicyTestKit.Case(s, "Validation", "A key over 64 characters or with white space is TcpEndpointHandlerInvalid; HookHandlerValidator reports an unregistered key", () =>
                {
                    ListenersSettings listeners = new ListenersSettings();
                    listeners.Http.Clear();
                    listeners.Tcp.Add(new TcpListenerSettings { Id = "l", Port = 7000 });
                    TcpEndpoint ok = new TcpEndpoint { Identifier = "t", Listener = "l", OriginServers = new List<string> { "o" }, Handler = "resp-auth" };
                    Check.False(TcpEndpointValidator.Validate(ok, listeners, null, null, false).Any(), "valid key");
                    TcpEndpoint longKey = new TcpEndpoint { Identifier = "t", Listener = "l", OriginServers = new List<string> { "o" }, Handler = new string('k', 65) };
                    ListenerValidationIssue tooLong = TcpEndpointValidator.Validate(longKey, listeners, null, null, false).Single();
                    Check.Equal("TcpEndpointHandlerInvalid", tooLong.Code, "too long");
                    Check.Equal("Handler", tooLong.Field, "field");
                    Check.False(tooLong.IsWarning, "an error");
                    TcpEndpoint spaced = new TcpEndpoint { Identifier = "t", Listener = "l", OriginServers = new List<string> { "o" }, Handler = "two words" };
                    Check.Equal("TcpEndpointHandlerInvalid", TcpEndpointValidator.Validate(spaced, listeners, null, null, false).Single().Code, "white space");
                    Check.True(TcpEndpointValidator.IsValidHandlerKey(new string('k', 64)), "64 is fine");
                    Check.False(TcpEndpointValidator.IsValidHandlerKey("tab\tkey"), "control character");

                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.Equal("resp-auth", HookHandlerValidator.UnresolvedTcpSessionHandler(callbacks, ok), "unregistered key");
                    Check.Equal("HookHandlerNotRegistered", HookHandlerValidator.WarningCode, "code");
                    Check.Equal("TcpSession", HookHandlerValidator.TcpSessionHook, "hook");
                    Check.Contains(HookHandlerValidator.TcpSessionMessage("t", "resp-auth"), "TCP endpoint 't'", "message names the endpoint");
                    callbacks.TcpSessionHandlers["resp-auth"] = new FailingTcpSessionHandlerFactory(true);
                    Check.True(HookHandlerValidator.UnresolvedTcpSessionHandler(callbacks, ok) == null, "registered");
                    Check.True(HookHandlerValidator.UnresolvedTcpSessionHandler(callbacks, new TcpEndpoint { Identifier = "x" }) == null, "no key, no warning");
                    Check.Equal("resp-auth", HookHandlerValidator.UnresolvedTcpSessionHandler(null, ok), "no callbacks means unregistered");
                }),

                PolicyTestKit.Case(s, "Registry", "TcpSessionHandlers is a thread-safe ordinal dictionary, empty by default, on every Callbacks instance", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.Equal(0, callbacks.TcpSessionHandlers.Count, "empty");
                    Check.True(callbacks.TcpSessionHandlers is ConcurrentDictionary<string, ITcpSessionHandlerFactory>, "concurrent");
                    callbacks.TcpSessionHandlers["Key"] = new FailingTcpSessionHandlerFactory(true);
                    Check.False(callbacks.TcpSessionHandlers.ContainsKey("key"), "case-sensitive");
                    Parallel.For(0, 200, i => callbacks.TcpSessionHandlers["k" + (i % 20)] = new FailingTcpSessionHandlerFactory(false));
                    Check.Equal(21, callbacks.TcpSessionHandlers.Count, "concurrent writes");
                }),

                PolicyTestKit.Case(s, "CloseReasons", "HandlerClosed is Clean and Success; HandlerError is ResetOrTimeout and ServerError; labels, parsing, and JSON names", () =>
                {
                    Check.Equal(TcpOutcomeEnum.Clean, TcpCloseReasons.ToOutcome(TcpCloseReasonEnum.HandlerClosed), "closed outcome");
                    Check.Equal(StatusClassEnum.Success, TcpCloseReasons.ToStatusClass(TcpCloseReasonEnum.HandlerClosed), "closed status class");
                    Check.False(TcpCloseReasons.IsError(TcpCloseReasonEnum.HandlerClosed), "not an error");
                    Check.Equal("handler_closed", TcpCloseReasons.LabelOf(TcpCloseReasonEnum.HandlerClosed), "closed label");
                    Check.Equal(TcpOutcomeEnum.ResetOrTimeout, TcpCloseReasons.ToOutcome(TcpCloseReasonEnum.HandlerError), "error outcome");
                    Check.Equal(StatusClassEnum.ServerError, TcpCloseReasons.ToStatusClass(TcpCloseReasonEnum.HandlerError), "error status class");
                    Check.True(TcpCloseReasons.IsError(TcpCloseReasonEnum.HandlerError), "an error for AlwaysRecordErrors");
                    Check.Equal("handler_error", TcpCloseReasons.LabelOf(TcpCloseReasonEnum.HandlerError), "error label");
                    Check.True(TcpCloseReasons.TryParse("handler_error", out TcpCloseReasonEnum parsed) && parsed == TcpCloseReasonEnum.HandlerError, "parse label");
                    Check.True(TcpCloseReasons.TryParse("HandlerClosed", out TcpCloseReasonEnum byName) && byName == TcpCloseReasonEnum.HandlerClosed, "parse name");
                    Check.Equal("\"HandlerClosed\"", JsonSerializer.Serialize(TcpCloseReasonEnum.HandlerClosed), "JSON name");
                    Check.Equal(TcpCloseReasonEnum.HandlerError, Enum.GetValues<TcpCloseReasonEnum>().Last(), "appended after ProxyProtocolRejected");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.HandlerClosed), TcpTelemetry.CloseReason.HandlerClosed, "duration label constant");
                    Check.Equal(TcpCloseReasons.LabelOf(TcpCloseReasonEnum.HandlerError), TcpTelemetry.CloseReason.HandlerError, "duration label constant");
                }),

                PolicyTestKit.Case(s, "Metrics", "switchboard_tcp_handler_sessions_total carries outcome only; hook metrics carry hook and outcome or reason", () =>
                {
                    List<KeyValuePair<string, Dictionary<string, string>>> seen = new List<KeyValuePair<string, Dictionary<string, string>>>();
                    object gate = new object();
                    HashSet<string> names = new HashSet<string> { "switchboard_tcp_handler_sessions_total", "switchboard_hook_invocations_total", "switchboard_hook_errors_total", "switchboard_hook_duration_seconds" };
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && names.Contains(instrument.Name)) l.EnableMeasurementEvents(instrument);
                        };
                        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => Add(seen, gate, instrument.Name, tags));
                        listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => Add(seen, gate, instrument.Name, tags));
                        listener.Start();
                        TcpTelemetry.RecordHandlerSession(TcpTelemetry.HandlerOutcome.NotRegistered);
                        HookTelemetry.End(null, HookTelemetry.HookName.TcpSession, HookTelemetry.Outcome.Error, 0.01, HookTelemetry.Reason.Exception);
                    }

                    List<KeyValuePair<string, Dictionary<string, string>>> mine;
                    lock (gate) mine = seen.ToList();
                    Dictionary<string, string> sessions = mine.First(p => p.Key == "switchboard_tcp_handler_sessions_total" && p.Value["outcome"] == "not_registered").Value;
                    Check.Equal(1, sessions.Count, "outcome only");
                    Dictionary<string, string> invocation = mine.First(p => p.Key == "switchboard_hook_invocations_total" && p.Value["hook"] == "tcp_session").Value;
                    Check.Equal(2, invocation.Count, "hook and outcome");
                    Check.Equal("error", invocation["outcome"], "outcome");
                    Dictionary<string, string> error = mine.First(p => p.Key == "switchboard_hook_errors_total" && p.Value["hook"] == "tcp_session").Value;
                    Check.Equal("exception", error["reason"], "reason");
                    Check.True(mine.Any(p => p.Key == "switchboard_hook_duration_seconds" && p.Value.Count == 1), "duration by hook only");
                    Check.True(SwitchboardTelemetry.DurationHistogramNames.Contains("switchboard_hook_duration_seconds"), "duration buckets");
                    Check.Equal("handled", TcpTelemetry.Outcome.Handled, "connections outcome");
                    Check.Equal("handler_not_registered", TcpTelemetry.Outcome.HandlerNotRegistered, "connections outcome");
                }),

                PolicyTestKit.Case(s, "OpenApi", "The OpenAPI document describes Handler and both new close reasons", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        JsonElement handler = schemas.GetProperty("TcpEndpointConfig").GetProperty("properties").GetProperty("Handler");
                        Check.True(handler.GetProperty("nullable").GetBoolean(), "nullable");
                        Check.True(handler.GetProperty("description").GetString()!.Contains("HookHandlerNotRegistered", StringComparison.Ordinal), "description names the warning");
                        JsonElement reasons = schemas.GetProperty("TcpSessionRecord").GetProperty("properties").GetProperty("CloseReason").GetProperty("enum");
                        Check.True(reasons.EnumerateArray().Any(r => r.GetString() == "HandlerClosed") && reasons.EnumerateArray().Any(r => r.GetString() == "HandlerError"), "close reasons");
                        Check.Equal(Enum.GetValues<TcpCloseReasonEnum>().Length, reasons.GetArrayLength(), "every close reason listed");
                    }
                }),

                PolicyTestKit.AsyncCase(s, "PumpArguments", "TcpRelay.PumpAsync rejects null streams and a cancelled token", async () =>
                {
                    using (MemoryStream a = new MemoryStream())
                    using (MemoryStream b = new MemoryStream())
                    {
                        await ThrowsAsync<ArgumentNullException>(() => TcpRelay.PumpAsync(null!, b), "null client");
                        await ThrowsAsync<ArgumentNullException>(() => TcpRelay.PumpAsync(a, null!), "null origin");
                        using (System.Threading.CancellationTokenSource cts = new System.Threading.CancellationTokenSource())
                        {
                            cts.Cancel();
                            await ThrowsAsync<OperationCanceledException>(() => TcpRelay.PumpAsync(a, b, cts.Token), "cancelled");
                        }
                        Check.Equal(TcpCloseReasonEnum.ClientFin, await TcpRelay.PumpAsync(a, b), "two empty streams end, client first");
                    }
                }),

                PolicyTestKit.AsyncCase(s, "StorageRoundTrip", "tcp_endpoints.handler is stored, updated, cleared, and read back", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        TcpEndpointConfig config = TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "h1", Listener = "l1", OriginServers = new List<string> { "o" }, Handler = "resp-auth" });
                        await db.Client.TcpEndpoints.CreateAsync(config).ConfigureAwait(false);
                        TcpEndpointConfig? back = await db.Client.TcpEndpoints.GetByIdentifierAsync("h1").ConfigureAwait(false);
                        Check.Equal("resp-auth", back!.Handler, "stored");
                        back.Handler = "line-auth";
                        await db.Client.TcpEndpoints.UpdateAsync(back).ConfigureAwait(false);
                        Check.Equal("line-auth", (await db.Client.TcpEndpoints.GetByIdentifierAsync("h1").ConfigureAwait(false))!.Handler, "updated");
                        back.Handler = null;
                        await db.Client.TcpEndpoints.UpdateAsync(back).ConfigureAwait(false);
                        Check.True((await db.Client.TcpEndpoints.GetByIdentifierAsync("h1").ConfigureAwait(false))!.Handler == null, "cleared");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "Migration", "A tcp_endpoints table without handler gains it once; old rows read as null", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "old", Listener = "l1", OriginServers = new List<string> { "o" } })).ConfigureAwait(false);
                        await db.ExecuteRawAsync("ALTER TABLE tcp_endpoints DROP COLUMN handler").ConfigureAwait(false);
                        TestDatabaseLease.ClearPools();
                        Check.Equal(0L, await db.Lease.CountColumnsAsync("tcp_endpoints", "handler").ConfigureAwait(false), "column removed");

                        IDatabaseDriver second = db.Lease.CreateDriver();
                        try
                        {
                            await second.OpenAsync().ConfigureAwait(false);
                            await second.InitializeSchemaAsync().ConfigureAwait(false);
                            await second.InitializeSchemaAsync().ConfigureAwait(false);
                            Check.Equal(1L, await db.Lease.CountColumnsAsync("tcp_endpoints", "handler").ConfigureAwait(false), "column added once");
                        }
                        finally
                        {
                            second.Dispose();
                            TestDatabaseLease.ClearPools();
                        }
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.AsyncCase(s, "SettingsImport", "The settings file import stores Handler and updates it when the file changes", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.TcpEndpoints.Add(new TcpEndpoint { Identifier = "file-ep", Listener = "l1", OriginServers = new List<string> { "o" }, Handler = "resp-auth" });
                        LoggingModule logging = new LoggingModule();
                        logging.Settings.EnableConsole = false;
                        await new SettingsImportService(settings, db.Client, logging).ImportAsync().ConfigureAwait(false);
                        Check.Equal("resp-auth", (await db.Client.TcpEndpoints.GetByIdentifierAsync("file-ep").ConfigureAwait(false))!.Handler, "imported");
                        settings.TcpEndpoints[0].Handler = "line-auth";
                        ImportResult again = await new SettingsImportService(settings, db.Client, logging).ImportAsync().ConfigureAwait(false);
                        Check.Equal(1, again.TcpEndpointsUpdated, "a changed key updates the row");
                        Check.Equal("line-auth", (await db.Client.TcpEndpoints.GetByIdentifierAsync("file-ep").ConfigureAwait(false))!.Handler, "updated");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.Case(s, "SettingsFileComposer", "A settings save writes the file's TcpEndpoints back as they are, Handler included", () =>
                {
                    string file = "{\"TcpEndpoints\":[{\"Identifier\":\"t\",\"Listener\":\"l\",\"OriginServers\":[\"o\"],\"Handler\":\"resp-auth\"}]}";
                    string live = "{\"Logging\":{},\"TcpEndpoints\":[{\"Identifier\":\"t\",\"Listener\":\"l\",\"OriginServers\":[\"o\"],\"Handler\":null},{\"Identifier\":\"api\"}]}";
                    JsonObject written = JsonNode.Parse(SettingsFileComposer.Compose(live, file, null))!.AsObject();
                    JsonArray endpoints = written["TcpEndpoints"]!.AsArray();
                    Check.Equal(1, endpoints.Count, "only the file's own");
                    Check.Equal("resp-auth", endpoints[0]!["Handler"]!.GetValue<string>(), "key kept");
                }),

                PolicyTestKit.Case(s, "Serialization", "Handler serializes in the management API JSON and reads back from the settings file", () =>
                {
                    TcpEndpointConfig config = TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "t", Listener = "l", Handler = "resp-auth" });
                    string json = JsonSerializer.Serialize(config, PolicyCloner.JsonOptions);
                    Check.True(json.Contains("\"Handler\":\"resp-auth\"", StringComparison.Ordinal), "serialized: " + json);
                    TcpEndpoint? back = JsonSerializer.Deserialize<TcpEndpoint>("{\"Identifier\":\"t\",\"Handler\":\" k \"}", PolicyCloner.JsonOptions);
                    Check.Equal("k", back!.Handler, "deserialized and trimmed");
                })
            };

            return new TestSuiteDescriptor(
                suiteId: UnitSuiteId,
                displayName: "v7.1 E8 TCP session handlers (unit)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static void Add(List<KeyValuePair<string, Dictionary<string, string>>> seen, object gate, string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> tag in tags) map[tag.Key] = tag.Value?.ToString() ?? "";
            lock (gate) seen.Add(new KeyValuePair<string, Dictionary<string, string>>(name, map));
        }

        private static async Task ThrowsAsync<T>(Func<Task> action, string what) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T)
            {
                return;
            }
            throw new InvalidOperationException("expected " + typeof(T).Name + ": " + what);
        }

        #endregion
    }
}
