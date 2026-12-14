#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Server;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: the standalone server's command line. <see cref="ServerCommandLine"/> parses the run, <c>proxy</c>,
    /// <c>validate</c>, <c>help</c>, and <c>version</c> commands; <see cref="QuickProxy"/> builds the quick proxy's settings
    /// in memory; <see cref="ValidateCommand"/> checks a settings file through <see cref="SwitchboardSettingsValidator"/>
    /// and returns 0, 1, or 2. Everything runs in process.
    /// </summary>
    public static class V74CliSuites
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

        private const string UnitSuiteId = "V74Unit_Cli";
        private const string IntSuiteId = "V74Int_Cli";
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Helpers

        private static ServerCommandLine Parse(params string[] args)
        {
            return ServerCommandLine.Parse(args);
        }

        private static void ParseError(string expected, params string[] args)
        {
            ServerCommandLine c = Parse(args);
            Check.True(c.Error != null, "error for: " + String.Join(" ", args));
            Check.Contains(c.Error!, expected, String.Join(" ", args));
        }

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sb_cli_" + Guid.NewGuid().ToString("N"));

            public TempDir()
            {
                Directory.CreateDirectory(Path);
            }

            public string Write(string name, string content)
            {
                string file = System.IO.Path.Combine(Path, name);
                File.WriteAllText(file, content);
                return file;
            }

            public void Dispose()
            {
                try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static int RunValidate(string path, bool json, out string output, out string error)
        {
            using StringWriter o = new StringWriter();
            using StringWriter e = new StringWriter();
            int code = ValidateCommand.Run(path, json, o, e);
            output = o.ToString();
            error = e.ToString();
            return code;
        }

        private const string ValidSettings = @"{
  ""Listeners"": { ""Http"": [ { ""Id"": ""default"", ""Hostname"": ""127.0.0.1"", ""Port"": 18000 } ] },
  ""Management"": { ""Hostname"": ""127.0.0.1"", ""Port"": 19000 },
  ""Database"": { ""Type"": ""Sqlite"", ""Filename"": ""never-created.db"" },
  ""Origins"": [ { ""Identifier"": ""o1"", ""Hostname"": ""127.0.0.1"", ""Port"": 13000 } ],
  ""Endpoints"": [ { ""Identifier"": ""e1"", ""OriginServers"": [ ""o1"" ],
    ""Unauthenticated"": { ""ParameterizedUrls"": { ""GET"": [ ""/{*path}"" ] } },
    ""Match"": { ""Any"": [ { ""Condition"": { ""Source"": ""Method"", ""Operator"": ""Equals"", ""Value"": ""GET"" } } ] } } ]
}";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 command line: parsing, quick proxy settings, validate (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "RunUnchanged", "No arguments runs from the settings file; --settings=<path> and --settings <path> pick the file; unknown arguments are ignored with a note, as before", () =>
                {
                    ServerCommandLine none = Parse();
                    Check.Equal(ServerCommandEnum.Run, none.Command, "no arguments");
                    Check.True(none.SettingsFile == null && none.Error == null && none.Warnings.Count == 0, "nothing else");
                    Check.Equal(ServerCommandEnum.Run, ServerCommandLine.Parse(null!).Command, "null");
                    Check.Equal("/etc/sb.json", Parse("--settings=/etc/sb.json").SettingsFile, "--settings=");
                    Check.Equal("other.json", Parse("--settings", "other.json").SettingsFile, "--settings value");
                    ServerCommandLine unknown = Parse("--settings=a.json", "--verbose");
                    Check.Equal(ServerCommandEnum.Run, unknown.Command, "still runs");
                    Check.True(unknown.Error == null, "no error");
                    Check.Contains(unknown.Warnings.Single(), "--verbose", "note");
                    Check.Contains(Parse("--settings").Error ?? "", "needs a file path", "missing path");
                    Check.Contains(Parse("--settings=").Error ?? "", "needs a file path", "empty path");
                }),

                PolicyTestKit.Case(s, "HelpAndVersion", "help, --help, -h, and help <command> show usage; version and --version show the version", () =>
                {
                    foreach (string arg in new[] { "help", "--help", "-h", "-?" })
                        Check.Equal(ServerCommandEnum.Help, Parse(arg).Command, arg);
                    Check.Equal(ServerCommandEnum.Proxy, Parse("help", "proxy").HelpTopic, "help proxy");
                    Check.Equal(ServerCommandEnum.Validate, Parse("validate", "--help").HelpTopic, "validate --help");
                    Check.Equal(ServerCommandEnum.Proxy, Parse("proxy", "-h").HelpTopic, "proxy -h");
                    Check.Equal(ServerCommandEnum.Help, Parse("--settings=x.json", "--help").Command, "run --help");
                    Check.Equal(ServerCommandEnum.Version, Parse("--version").Command, "--version");
                    Check.Equal(ServerCommandEnum.Version, Parse("version").Command, "version");

                    string general = ServerUsage.Text(null);
                    foreach (string word in new[] { "proxy --from", "validate [path] [--json]", "--settings=<path>", "--version" })
                        Check.Contains(general, word, "general usage: " + word);
                    Check.Contains(ServerUsage.Text(ServerCommandEnum.Proxy), "--management[=port]", "proxy usage");
                    Check.Contains(ServerUsage.Text(ServerCommandEnum.Proxy), "LatencyBased", "modes listed");
                    Check.Contains(ServerUsage.Text(ServerCommandEnum.Validate), "0 valid (warnings allowed), 1 errors found, 2 the file cannot be read", "exit codes");
                }),

                PolicyTestKit.Case(s, "ProxyArguments", "proxy reads --from, repeated --to, --management[=port], and --lb in either value form", () =>
                {
                    ServerCommandLine c = Parse("proxy", "--from", ":8080", "--to", "http://localhost:3000", "--to=https://api.internal:8443", "--lb", "leastconnections", "--management=9100");
                    Check.True(c.Error == null, "no error: " + c.Error);
                    Check.Equal(ServerCommandEnum.Proxy, c.Command, "command");
                    Check.Equal("*", c.Proxy.ListenHostname, "every interface");
                    Check.Equal(8080, c.Proxy.ListenPort, "port");
                    Check.Equal(2, c.Proxy.Origins.Count, "two origins");
                    Check.Equal("https://api.internal:8443/", c.Proxy.Origins[1].ToString(), "second origin");
                    Check.Equal(LoadBalancingMode.LeastConnections, c.Proxy.LoadBalancing, "mode, any case");
                    Check.True(c.Proxy.ManagementEnabled, "management on");
                    Check.Equal(9100, c.Proxy.ManagementPort, "management port");

                    ServerCommandLine d = Parse("proxy", "--from=127.0.0.1:8081", "--to", "localhost:3000", "--management");
                    Check.Equal("127.0.0.1", d.Proxy.ListenHostname, "host");
                    Check.Equal(QuickProxyOptions.DefaultManagementPort, d.Proxy.ManagementPort, "default management port");
                    Check.Equal("http://localhost:3000/", d.Proxy.Origins[0].ToString(), "scheme defaults to http");
                    Check.Equal(LoadBalancingMode.RoundRobin, d.Proxy.LoadBalancing, "default mode");
                    Check.False(Parse("proxy", "--from", "8080", "--to", "http://a").Proxy.ManagementEnabled, "management off by default");
                }),

                PolicyTestKit.Case(s, "ProxyArgumentErrors", "Missing or unusable proxy arguments are errors that name the problem", () =>
                {
                    ParseError("--from is required", "proxy", "--to", "http://localhost:3000");
                    ParseError("at least one --to is required", "proxy", "--from", ":8080");
                    ParseError("--from needs a value", "proxy", "--from");
                    ParseError("--to needs a value", "proxy", "--from", ":8080", "--to", "--lb", "Random");
                    ParseError("needs a port from 1 to 65535", "proxy", "--from", ":70000", "--to", "http://a");
                    ParseError("needs a port from 1 to 65535", "proxy", "--from", "localhost:", "--to", "http://a");
                    ParseError("listens on plain HTTP", "proxy", "--from", "https://localhost:8443", "--to", "http://a");
                    ParseError("put an IPv6 address in brackets", "proxy", "--from", "::1:8080", "--to", "http://a");
                    ParseError("has a path or query", "proxy", "--from", ":8080", "--to", "http://localhost:3000/api");
                    ParseError("must use http or https", "proxy", "--from", ":8080", "--to", "ftp://files");
                    ParseError("is not a load balancing mode", "proxy", "--from", ":8080", "--to", "http://a", "--lb", "Fastest");
                    ParseError("is not a load balancing mode", "proxy", "--from", ":8080", "--to", "http://a", "--lb", "3");
                    ParseError("must be a number from 1 to 65535", "proxy", "--from", ":8080", "--to", "http://a", "--management=abc");
                    ParseError("is the gateway port", "proxy", "--from", ":9000", "--to", "http://a", "--management");
                    ParseError("unknown argument '--tls'", "proxy", "--from", ":8080", "--to", "http://a", "--tls");
                }),

                PolicyTestKit.Case(s, "ListenAddresses", "--from accepts :port, port, host:port, [ipv6]:port, and an http URL", () =>
                {
                    void Listen(string value, string host, int port)
                    {
                        Check.True(ServerCommandLine.TryParseListen(value, out string h, out int p, out string? error), value + ": " + error);
                        Check.Equal(host, h, value + " host");
                        Check.Equal(port, p, value + " port");
                    }
                    Listen(":8080", "*", 8080);
                    Listen("8080", "*", 8080);
                    Listen("localhost:8080", "localhost", 8080);
                    Listen("0.0.0.0:80", "0.0.0.0", 80);
                    Listen("[::1]:8080", "::1", 8080);
                    Listen("http://127.0.0.1:9001", "127.0.0.1", 9001);
                    Listen("http://localhost", "localhost", 80);
                }),

                PolicyTestKit.Case(s, "ValidateArguments", "validate takes an optional path (default sb.json) and --json; other options and a second path are errors", () =>
                {
                    ServerCommandLine d = Parse("validate");
                    Check.Equal(ServerCommandEnum.Validate, d.Command, "command");
                    Check.Equal("sb.json", d.ValidatePath, "default path");
                    Check.False(d.Json, "text by default");
                    ServerCommandLine j = Parse("validate", "conf/prod.json", "--json");
                    Check.Equal("conf/prod.json", j.ValidatePath, "path");
                    Check.True(j.Json, "json");
                    Check.True(Parse("validate", "--json", "x.json").Json && Parse("validate", "--json", "x.json").ValidatePath == "x.json", "any order");
                    Check.Equal("y.json", Parse("validate", "--settings=y.json").ValidatePath, "--settings= form");
                    ParseError("unknown option '--strict'", "validate", "--strict");
                    ParseError("only one settings file", "validate", "a.json", "b.json");
                }),

                PolicyTestKit.Case(s, "QuickProxySettings", "The quick proxy has one plain-HTTP listener, an in-memory database, no log file, one catch-all endpoint for every method, health-checked origins, and management off unless asked", () =>
                {
                    QuickProxyOptions o = Parse("proxy", "--from", "127.0.0.1:18080", "--to", "http://127.0.0.1:13000", "--to", "https://[::1]", "--lb", "Random").Proxy;
                    SwitchboardSettings settings = QuickProxy.BuildSettings(o);
                    Check.Equal(DatabaseTypeEnum.Sqlite, settings.Database.Type, "sqlite");
                    Check.True(settings.Database.IsInMemory(), "in memory");
                    Check.True(String.IsNullOrEmpty(settings.Logging.LogFilename) && String.IsNullOrEmpty(settings.Logging.LogDirectory), "no log file");
                    HttpListenerSettings listener = settings.Listeners.Http.Single();
                    Check.Equal("127.0.0.1", listener.Hostname, "listen host");
                    Check.Equal(18080, listener.Port, "listen port");
                    Check.False(listener.Ssl.Enable, "plain HTTP");
                    Check.False(settings.Management.Enable, "management off");

                    ApiEndpoint ep = settings.Endpoints.Single();
                    Check.Equal(QuickProxy.EndpointIdentifier, ep.Identifier, "endpoint");
                    Check.Equal(LoadBalancingMode.Random, ep.LoadBalancing, "mode");
                    foreach (string method in new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" })
                        Check.Equal("/{*path}", ep.Unauthenticated.ParameterizedUrls[method].Single(), method);
                    Check.Equal(0, ep.Authenticated.ParameterizedUrls.Count, "no authenticated routes");
                    Check.Equal("origin-1,origin-2", String.Join(",", ep.OriginServers), "origin bindings");

                    OriginServer first = settings.Origins[0];
                    OriginServer second = settings.Origins[1];
                    Check.Equal("127.0.0.1", first.Hostname, "origin host");
                    Check.Equal(13000, first.Port, "origin port");
                    Check.False(first.Ssl, "http origin");
                    Check.Equal("::1", second.Hostname, "IPv6 origin host");
                    Check.Equal(443, second.Port, "https default port");
                    Check.True(second.Ssl, "https origin");
                    Check.Equal(QuickProxy.HealthCheckIntervalMs, first.HealthCheckIntervalMs, "health check interval");
                    Check.Equal("200-499", first.HealthCheckRules.ExpectedStatusCodes, "any answer below 500 is up");
                    Check.Equal(1, first.HealthyThreshold, "one passing check");

                    List<ConfigurationIssue> issues = SwitchboardSettingsValidator.Validate(settings);
                    Check.False(issues.Any(i => !i.IsWarning), "valid: " + String.Join(" | ", issues.Select(i => i.Code + " " + i.Message)));

                    SwitchboardHostOptions host = QuickProxy.BuildHostOptions();
                    Check.True(host.SettingsFilePath == null, "no settings file");
                    Check.False(host.PersistGeneratedSecrets, "secrets stay in memory");

                    QuickProxyOptions m = Parse("proxy", "--from", ":18080", "--to", "http://a", "--management=19001").Proxy;
                    SwitchboardSettings ms = QuickProxy.BuildSettings(m);
                    Check.True(ms.Management.Enable, "management on");
                    Check.Equal(19001, ms.Management.Port, "management port");
                    Check.Equal("*", ms.Listeners.Http[0].Hostname, "every interface");
                    Check.True(QuickProxy.Describe(m).Any(l => l.Contains("Management API on http://localhost:19001/")), "described");
                    Check.Throws<ArgumentException>(() => QuickProxy.BuildSettings(new QuickProxyOptions()), "no origin");
                }),

                PolicyTestKit.Case(s, "ValidateValidFile", "A valid file exits 0, prints a summary line, and creates no database, log, or settings file", () =>
                {
                    using TempDir dir = new TempDir();
                    string file = dir.Write("sb.json", ValidSettings);
                    int code = RunValidate(file, false, out string output, out string error);
                    Check.Equal(ValidateCommand.ExitValid, code, "exit 0: " + output + error);
                    Check.Contains(output, file + ": valid, 0 error(s), 0 warning(s)", "summary");
                    Check.Equal("", error, "nothing on stderr");
                    Check.Equal(1, Directory.GetFiles(dir.Path).Length, "only the settings file");
                    Check.False(File.Exists("never-created.db"), "no database file in the working directory");
                }),

                PolicyTestKit.Case(s, "ValidateWarningsOnly", "Warnings alone still exit 0", () =>
                {
                    using TempDir dir = new TempDir();
                    string file = dir.Write("sb.json", ValidSettings.Replace("\"OriginServers\": [ \"o1\" ],", "\"OriginServers\": [ \"o1\" ], \"Hooks\": { \"DecisionHandler\": \"auth\" },"));
                    int code = RunValidate(file, false, out string output, out _);
                    Check.Equal(ValidateCommand.ExitValid, code, "exit 0: " + output);
                    Check.Contains(output, "warning HookHandlerNotRegistered", "hook warning (the server registers no hooks)");
                    Check.Contains(output, "valid, 0 error(s), 1 warning(s)", "summary");
                }),

                PolicyTestKit.Case(s, "ValidateErrors", "Errors exit 1 and are listed with their codes, as text and as JSON", () =>
                {
                    using TempDir dir = new TempDir();
                    string bad = ValidSettings
                        .Replace("\"OriginServers\": [ \"o1\" ]", "\"OriginServers\": [ \"o1\", \"ghost\" ]")
                        .Replace("\"Port\": 19000", "\"Port\": 18000")
                        .Replace("\"Value\": \"GET\"", "\"Value\": null");
                    string file = dir.Write("sb.json", bad);
                    int code = RunValidate(file, false, out string output, out _);
                    Check.Equal(ValidateCommand.ExitErrors, code, "exit 1");
                    Check.Contains(output, "error   OriginNotFound:", "missing origin");
                    Check.Contains(output, "error   ManagementPortConflict:", "listener rule");
                    Check.Contains(output, "error   InvalidMatchExpression: Endpoint 'e1': Match.Any[0].Condition (Method): requires a value", "expression");
                    Check.Contains(output, "not valid, 3 error(s)", "summary");

                    int jsonCode = RunValidate(file, true, out string json, out string jsonError);
                    Check.Equal(ValidateCommand.ExitErrors, jsonCode, "json exit 1");
                    Check.Equal("", jsonError, "nothing on stderr");
                    using JsonDocument doc = JsonDocument.Parse(json);
                    JsonElement root = doc.RootElement;
                    Check.Equal(file, root.GetProperty("file").GetString(), "file");
                    Check.False(root.GetProperty("valid").GetBoolean(), "valid false");
                    Check.Equal(3, root.GetProperty("errorCount").GetInt32(), "errorCount");
                    Check.Equal(0, root.GetProperty("warningCount").GetInt32(), "warningCount");
                    List<string> codes = root.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("code").GetString()!).ToList();
                    Check.True(codes.Contains("OriginNotFound") && codes.Contains("ManagementPortConflict") && codes.Contains("InvalidMatchExpression"), "codes: " + String.Join(",", codes));
                    JsonElement missing = root.GetProperty("errors").EnumerateArray().First(e => e.GetProperty("code").GetString() == "OriginNotFound");
                    Check.Equal("e1", missing.GetProperty("endpoint").GetString(), "endpoint field");
                    Check.Equal("ghost", missing.GetProperty("origin").GetString(), "origin field");
                    Check.Contains(json, "Match.Any[0].Condition (Method)", "no escaping of quotes and brackets");
                }),

                PolicyTestKit.Case(s, "ValidateUnreadable", "A missing file, malformed JSON, a removed database type, and an empty file exit 2", () =>
                {
                    using TempDir dir = new TempDir();
                    int missing = RunValidate(System.IO.Path.Combine(dir.Path, "nope.json"), false, out string o1, out string e1);
                    Check.Equal(ValidateCommand.ExitUnreadable, missing, "missing");
                    Check.Contains(e1, "cannot be read", "message on stderr");
                    Check.Equal("", o1, "nothing on stdout");

                    string broken = dir.Write("broken.json", "{ \"Listeners\": ");
                    Check.Equal(ValidateCommand.ExitUnreadable, RunValidate(broken, false, out _, out string e2), "malformed");
                    Check.Contains(e2, "is not valid settings JSON", "parse message");

                    int jsonCode = RunValidate(broken, true, out string json, out string e3);
                    Check.Equal(ValidateCommand.ExitUnreadable, jsonCode, "malformed, json");
                    Check.Equal("", e3, "json mode keeps stderr empty");
                    using (JsonDocument doc = JsonDocument.Parse(json))
                    {
                        Check.False(doc.RootElement.GetProperty("valid").GetBoolean(), "valid false");
                        Check.Contains(doc.RootElement.GetProperty("readError").GetString() ?? "", "is not valid settings JSON", "readError");
                    }

                    string mysql = dir.Write("mysql.json", "{ \"Database\": { \"Type\": \"Mysql\" } }");
                    Check.Equal(ValidateCommand.ExitUnreadable, RunValidate(mysql, false, out _, out string e4), "removed provider");
                    Check.Contains(e4, "no longer supported", "provider message");

                    string empty = dir.Write("null.json", "null");
                    Check.Equal(ValidateCommand.ExitUnreadable, RunValidate(empty, false, out _, out string e5), "null document");
                    Check.Contains(e5, "holds no settings object", "empty message");

                    string badValue = dir.Write("port.json", "{ \"Origins\": [ { \"Identifier\": \"o\", \"HealthCheckIntervalMs\": 5 } ] }");
                    Check.Equal(ValidateCommand.ExitUnreadable, RunValidate(badValue, false, out _, out string e6), "a setter rejects a value");
                    Check.Contains(e6, "HealthCheckIntervalMs", "names the setting");
                }),

                PolicyTestKit.Case(s, "SettingsValidatorChecks", "The settings validator reports deprecated sections, identifiers, and global policies, and never probes ports", () =>
                {
                    using TcpListener busy = new TcpListener(IPAddress.Loopback, 0);
                    busy.Start();
                    int busyPort = ((IPEndPoint)busy.LocalEndpoint).Port;

                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Listeners.Http.Add(new HttpListenerSettings("default", "127.0.0.1", busyPort));
                    settings.Management.Hostname = "127.0.0.1";
                    settings.Management.Port = busyPort + 1 > 65535 ? busyPort - 1 : busyPort + 1;
                    settings.Listeners.ShutdownTimeoutMs = 5000;
                    settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "127.0.0.1", Port = 1 });
                    settings.Origins.Add(new OriginServer { Identifier = "o1", Hostname = "127.0.0.1", Port = 2 });
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e1", Name = "e1", OriginServers = new List<string> { "o1" } };
                    ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/x" };
                    settings.Endpoints.Add(ep);
                    settings.Forwarding.TrustedProxies.Add("not-a-cidr");

                    List<ConfigurationIssue> issues = SwitchboardSettingsValidator.Validate(settings);
                    string all = String.Join(" | ", issues.Select(i => (i.IsWarning ? "W " : "E ") + i.Code + " " + i.Message));
                    Check.True(issues.Any(i => i.Code == SwitchboardSettingsValidator.CodeDeprecatedSetting && i.IsWarning && i.Message.Contains("ShutdownTimeoutMs")), "deprecated: " + all);
                    Check.Equal(5000, settings.Shutdown.DrainTimeoutMs, "applied as startup applies it");
                    Check.True(issues.Any(i => i.Code == "DuplicateIdentifier" && !i.IsWarning), "duplicate origin: " + all);
                    Check.True(issues.Any(i => i.Code == SwitchboardSettingsValidator.CodeInvalidGlobalPolicy && !i.IsWarning && i.Message.Contains("not-a-cidr")), "global policy: " + all);
                    Check.False(issues.Any(i => i.Code == ListenerValidator.CodePortInUse), "no port probe");
                    busy.Stop();

                    SwitchboardSettings nameless = new SwitchboardSettings();
                    nameless.Listeners.Http.Add(new HttpListenerSettings("default", "127.0.0.1", 18000));
                    nameless.Endpoints.Add(new ApiEndpoint { Identifier = null!, Name = "x" });
                    List<ConfigurationIssue> nIssues = SwitchboardSettingsValidator.Validate(nameless);
                    Check.True(nIssues.Any(i => i.Code == "IdentifierRequired"), "an endpoint without an identifier is reported, not thrown");
                    Check.Throws<ArgumentNullException>(() => SwitchboardSettingsValidator.Validate(null!), "null settings");
                }),
            });
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 command line: quick proxy (integration)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "QuickProxyForwards", "proxy --from --to forwards every path and method to the origins, round robin, with the management API off", async () =>
                {
                    int proxyPort = TestPorts.Next();
                    int managementPort = TestPorts.Next();
                    int portA = TestPorts.Next();
                    int portB = TestPorts.Next();
                    OriginHost a = new OriginHost("Server A", portA);
                    OriginHost b = new OriginHost("Server B", portB);
                    a.Start();
                    b.Start();
                    try
                    {
                        ServerCommandLine c = ServerCommandLine.Parse(new[]
                        {
                            "proxy", "--from", "127.0.0.1:" + proxyPort,
                            "--to", "http://127.0.0.1:" + portA, "--to", "http://127.0.0.1:" + portB
                        });
                        Check.True(c.Error == null, "parsed: " + c.Error);
                        c.Proxy.ManagementPort = managementPort;
                        SwitchboardSettings settings = QuickProxy.BuildSettings(c.Proxy);
                        settings.Logging.ConsoleLogging = false;
                        using SwitchboardDaemon daemon = new SwitchboardDaemon(settings, QuickProxy.BuildHostOptions());
                        await WaitHealthyAsync(settings).ConfigureAwait(false);

                        string baseUrl = "http://127.0.0.1:" + proxyPort;
                        HashSet<string> servedBy = new HashSet<string>();
                        for (int i = 0; i < 4; i++)
                        {
                            using HttpResponseMessage r = await _Http.GetAsync(baseUrl + "/some/deep/path?q=" + i).ConfigureAwait(false);
                            Check.Equal(200, (int)r.StatusCode, "GET " + i);
                            if (r.Headers.TryGetValues("x-sb-origin-id", out IEnumerable<string>? ids)) servedBy.Add(ids.First());
                        }
                        Check.True(servedBy.SetEquals(new[] { "origin-1", "origin-2" }), "round robin over both: " + String.Join(",", servedBy));
                        Check.True((a.LastRequestUrl ?? "").StartsWith("/some/deep/path", StringComparison.Ordinal), "path forwarded: " + a.LastRequestUrl);

                        using (HttpResponseMessage post = await _Http.PostAsync(baseUrl + "/submit", new StringContent("{\"x\":1}", Encoding.UTF8, "application/json")).ConfigureAwait(false))
                            Check.True(post.IsSuccessStatusCode, "POST " + (int)post.StatusCode);
                        using (HttpRequestMessage del = new HttpRequestMessage(HttpMethod.Delete, baseUrl + "/items/7"))
                        using (HttpResponseMessage resp = await _Http.SendAsync(del).ConfigureAwait(false))
                            Check.True(resp.IsSuccessStatusCode, "DELETE " + (int)resp.StatusCode);

                        bool managementAnswered;
                        try
                        {
                            using HttpResponseMessage m = await _Http.GetAsync("http://127.0.0.1:" + managementPort + "/_sb/health").ConfigureAwait(false);
                            managementAnswered = true;
                        }
                        catch (HttpRequestException)
                        {
                            managementAnswered = false;
                        }
                        Check.False(managementAnswered, "management API off");
                    }
                    finally
                    {
                        a.Dispose();
                        b.Dispose();
                    }
                }),

                PolicyTestKit.AsyncCase(s, "QuickProxyManagement", "With --management the management API runs on its port; the configuration has no settings file", async () =>
                {
                    int proxyPort = TestPorts.Next();
                    int managementPort = TestPorts.Next();
                    int portA = TestPorts.Next();
                    OriginHost a = new OriginHost("Server A", portA);
                    a.Start();
                    try
                    {
                        ServerCommandLine c = ServerCommandLine.Parse(new[]
                        {
                            "proxy", "--from", "127.0.0.1:" + proxyPort, "--to", "127.0.0.1:" + portA, "--management=" + managementPort
                        });
                        Check.True(c.Error == null, "parsed: " + c.Error);
                        SwitchboardSettings settings = QuickProxy.BuildSettings(c.Proxy);
                        settings.Logging.ConsoleLogging = false;
                        settings.Management.Hostname = "127.0.0.1";
                        using SwitchboardDaemon daemon = new SwitchboardDaemon(settings, QuickProxy.BuildHostOptions());
                        await WaitHealthyAsync(settings).ConfigureAwait(false);

                        string mgmt = "http://127.0.0.1:" + managementPort;
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, mgmt + "/_sb/v1.0/endpoints/" + QuickProxy.EndpointIdentifier))
                        {
                            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Constants.DefaultAdminToken);
                            using HttpResponseMessage r = await _Http.SendAsync(req).ConfigureAwait(false);
                            Check.Equal(200, (int)r.StatusCode, "endpoint listed");
                        }
                        using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, mgmt + "/_sb/v1.0/settings"))
                        {
                            put.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Constants.DefaultAdminToken);
                            put.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                            using HttpResponseMessage r = await _Http.SendAsync(put).ConfigureAwait(false);
                            Check.Equal(409, (int)r.StatusCode, "no settings file to save to");
                        }
                        using (HttpResponseMessage g = await _Http.GetAsync("http://127.0.0.1:" + proxyPort + "/").ConfigureAwait(false))
                            Check.Equal(200, (int)g.StatusCode, "proxied");
                    }
                    finally
                    {
                        a.Dispose();
                    }
                }),
            });
        }

        private static async Task WaitHealthyAsync(SwitchboardSettings settings)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (settings.Origins.Any(o => !o.Healthy))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Origins did not become healthy.");
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
