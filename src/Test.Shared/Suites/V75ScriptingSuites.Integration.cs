#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Scripting;
    using Switchboard.Core.Settings;
    using Switchboard.Scripting;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Scripts through a running gateway, every case in every language.
    /// </summary>
    public static partial class V75ScriptingSuites
    {
        #region Public-Members

        /// <summary>
        /// Suites that start a gateway and interpreters.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V75Int_Scripting";
        private const string _Name = "under-test";
        private static readonly HttpClient _Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
        private static readonly Lazy<bool> _HasPython = new Lazy<bool>(() => OnPath("python3") || OnPath("python"));
        private static readonly Lazy<bool> _HasNode = new Lazy<bool>(() => OnPath("node"));
        private static readonly Lazy<bool> _HasDotnet = new Lazy<bool>(() => OnPath("dotnet"));

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            Every(cases, "Respond", "A script answers a request itself, and the origin is not called",
                "def process(req):\n  if req['headers'].get('x-api-key') != 'k': return {'respond': {'status': 403, 'headers': {'X-Why': 'key'}, 'body': {'error': 'no key'}}}",
                "function process(req) { if (req.headers['x-api-key'] !== 'k') return { respond: { status: 403, headers: { 'X-Why': 'key' }, body: { error: 'no key' } } }; }",
                """static object? Process(JsonNode req) => (string?)req["headers"]!["x-api-key"] != "k" ? new { respond = new { status = 403, headers = new Dictionary<string, string> { ["X-Why"] = "key" }, body = new { error = "no key" } } } : null;""",
                null, async rig =>
                {
                    Reply denied = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal("403|key|application/json", denied.Status + "|" + denied.Header("X-Why") + "|" + denied.Header("Content-Type"), "denied");
                    Check.Equal("no key", JsonNode.Parse(denied.Text)!["error"]!.GetValue<string>(), "body");
                    Check.Equal(0, rig.Origin.Count("/s/text"), "the origin was not called");
                    Reply allowed = await rig.GetAsync("/s/text", "X-Api-Key", "k").ConfigureAwait(false);
                    Check.Equal("200|hello", allowed.Status + "|" + allowed.Text, "allowed");
                });

            Every(cases, "Rewrite", "A script changes the path, query, and headers the origin gets",
                "def process(req):\n  return {'path': '/s/other', 'query': 'n=' + req['query']['n'] + '1', 'setHeaders': {'X-Tenant': req['routeParameters']['rest']}, 'removeHeaders': ['X-Gone']}",
                "module.exports = function (req) { return { path: '/s/other', query: 'n=' + req.query.n + '1', setHeaders: { 'X-Tenant': req.routeParameters.rest }, removeHeaders: ['X-Gone'] }; };",
                """public class Script { public object Process(JsonNode req) => new { path = "/s/other", query = "n=" + req["query"]!["n"] + "1", setHeaders = new Dictionary<string, object?> { ["X-Tenant"] = req["routeParameters"]!["rest"] }, removeHeaders = new[] { "X-Gone" } }; }""",
                null, async rig =>
                {
                    Reply reply = await rig.GetAsync("/s/text?n=4", "X-Gone", "1").ConfigureAwait(false);
                    Check.Equal("200|GET /s/other?n=41", reply.Status + "|" + reply.Text, "request line at the origin");
                    Check.Equal("text", rig.Origin.LastHeader("/s/other", "X-Tenant"), "header added");
                    Check.True(rig.Origin.LastHeader("/s/other", "X-Gone") == null, "header removed");
                });

            Every(cases, "RequestBody", "A script reads and replaces a buffered request body",
                "import json\ndef process(req):\n  o = json.loads(req['body'])\n  o['seen'] = req['contentLength']\n  return {'body': o}",
                "function process(req) { const o = JSON.parse(req.body); o.seen = req.contentLength; return { body: o }; }",
                """static object Process(JsonNode req) { JsonNode o = JsonNode.Parse((string)req["body"]!)!; o["seen"] = (long)req["contentLength"]!; return new { body = o }; }""",
                settings => settings.Endpoints[0].Hooks.DecisionBodyLimitBytes = 65536, async rig =>
                {
                    Reply reply = await rig.SendAsync(HttpMethod.Post, "/api/data", "{\"a\":1}").ConfigureAwait(false);
                    Check.Equal(201, reply.Status, "the echo origin answers 201: " + reply.Text);
                    JsonNode body = JsonNode.Parse(rig.Harness.Origins[0].LastRequestBody!)!;
                    Check.Equal("1|7", body["a"] + "|" + body["seen"], "body at the origin");
                });

            Every(cases, "BodyNotBuffered", "Replacing a body the script was not given is an invalid result",
                "def process(req):\n  return {'body': 'x'}",
                "function process(req) { return { body: 'x' }; }",
                """static object Process(JsonNode req) => new { body = "x" };""",
                null, async rig =>
                {
                    Reply reply = await rig.SendAsync(HttpMethod.Post, "/api/data", "{\"a\":1}").ConfigureAwait(false);
                    Check.Equal(500, reply.Status, "status");
                    Check.Contains(rig.Status().LastError!, "DecisionBodyLimitBytes", "the status says what to set");
                });

            Every(cases, "ResponseBody", "A script changes the status, headers, and body of a response, and gets its state back",
                "def process(req):\n  if req['stage'] == 'request': return {'state': {'n': 5}}\n  return {'status': 202, 'body': req['body'].upper() + str(req['state']['n']), 'setHeaders': {'X-Origin': req['origin']}, 'removeHeaders': ['X-Internal']}",
                "function process(req) { if (req.stage === 'request') return { state: { n: 5 } }; return { status: 202, body: req.body.toUpperCase() + req.state.n, setHeaders: { 'X-Origin': req.origin }, removeHeaders: ['X-Internal'] }; }",
                """static object Process(JsonNode req) { if ((string)req["stage"]! == "request") return new { state = new { n = 5 } }; return new { status = 202, body = ((string)req["body"]!).ToUpper() + req["state"]!["n"], setHeaders = new Dictionary<string, object?> { ["X-Origin"] = req["origin"] }, removeHeaders = new[] { "X-Internal" } }; }""",
                settings => settings.Scripting.Scripts[0].OnResponse = GatewayResponseModeEnum.Buffered, async rig =>
                {
                    Reply reply = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal("202|HELLO5|" + rig.Origin.Name, reply.Status + "|" + reply.Text + "|" + reply.Header("X-Origin"), "response");
                    Check.True(reply.Header("X-Internal") == null, "header removed");
                    Check.Equal(2L, rig.Status().Invocations, "two calls");
                });

            Every(cases, "ResponseHeadersOnly", "With HeadersOnly the script gets no body and the body is relayed unchanged; OnRequest false skips requests",
                "def process(req):\n  return {'setHeaders': {'X-Seen': req['stage'] + str(req['body'])}}",
                "function process(req) { return { setHeaders: { 'X-Seen': req.stage + (req.body === null ? 'None' : req.body) } }; }",
                """static object Process(JsonNode req) => new { setHeaders = new Dictionary<string, string> { ["X-Seen"] = (string)req["stage"]! + ((string?)req["body"] ?? "None") } };""",
                settings =>
                {
                    settings.Scripting.Scripts[0].OnResponse = GatewayResponseModeEnum.HeadersOnly;
                    settings.Scripting.Scripts[0].OnRequest = false;
                }, async rig =>
                {
                    Reply reply = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal("200|hello|responseNone", reply.Status + "|" + reply.Text + "|" + reply.Header("X-Seen"), "response");
                    Check.Equal(1L, rig.Status().Invocations, "one call");
                });

            Every(cases, "Unbufferable", "A response the script cannot get in full is refused by default and relayed with PassThrough",
                "def process(req):\n  if req['stage'] == 'response': return {'setHeaders': {'X-Body': str(req['body'] is not None)}}",
                "function process(req) { if (req.stage === 'response') return { setHeaders: { 'X-Body': req.body !== null ? 'True' : 'False' } }; }",
                """static object? Process(JsonNode req) => (string)req["stage"]! == "response" ? new { setHeaders = new Dictionary<string, string> { ["X-Body"] = (req["body"] != null).ToString() } } : null;""",
                settings =>
                {
                    settings.Scripting.Scripts[0].OnResponse = GatewayResponseModeEnum.Buffered;
                    settings.Scripting.Scripts[0].MaxResponseBodyBytes = 1024;
                    settings.Scripting.Scripts.Add(new ScriptSettings { Name = "relay", Language = settings.Scripting.Scripts[0].Language, File = settings.Scripting.Scripts[0].File, OnResponse = GatewayResponseModeEnum.Buffered, MaxResponseBodyBytes = 1024, OnUnbufferableResponse = UnbufferableResponseEnum.PassThrough });
                    ApiEndpoint relay = V6IntKit.Endpoint("relay", "scripted", "/relay/{*rest}");
                    relay.Hooks.DecisionHandler = "relay";
                    settings.Endpoints.Add(relay);
                }, async rig =>
                {
                    Check.Equal("200|True", Join(await rig.GetAsync("/s/text").ConfigureAwait(false), "X-Body"), "small");
                    Check.Equal(502, (await rig.GetAsync("/s/large").ConfigureAwait(false)).Status, "large is refused");
                    Check.Equal(502, (await rig.GetAsync("/s/events").ConfigureAwait(false)).Status, "an event stream is refused");
                    Reply relayed = await rig.GetAsync("/relay/large").ConfigureAwait(false);
                    Check.Equal("200|False", Join(relayed, "X-Body"), "relayed");
                    Check.Equal(5000, relayed.Text.Length, "the whole body");
                });

            Every(cases, "FailClosed", "A script that throws answers 500, without its message, and the status and log say why",
                "def process(req):\n  raise ValueError('kaboom')",
                "function process(req) { throw new TypeError('kaboom'); }",
                """static object Process(JsonNode req) => throw new InvalidOperationException("kaboom");""",
                null, async rig =>
                {
                    Reply reply = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal(500, reply.Status, "status");
                    Check.False(reply.Text.Contains("kaboom", StringComparison.Ordinal), "the client is not told: " + reply.Text);
                    Check.Equal(0, rig.Origin.Count("/s/text"), "the origin was not called");
                    ScriptStatus status = rig.Status();
                    Check.Equal("Failed|1|1", String.Join("|", status.State, status.Invocations, status.Failures), "status");
                    Check.Contains(status.LastError!, rig.Language == ScriptLanguageEnum.CSharp ? "InvalidOperationException: kaboom" : "Error: kaboom", "last error on one line");
                    Check.True(status.LastErrorUtc != null, "time of the last error");
                });

            Every(cases, "FailOpen", "OnFailure Continue goes on without the script, for requests and responses, and drops half-applied changes",
                "def process(req):\n  if req['stage'] == 'request': return {'setHeaders': {'X-Half': '1'}, 'nonsense': 1}\n  raise ValueError('kaboom')",
                "function process(req) { if (req.stage === 'request') return { setHeaders: { 'X-Half': '1' }, nonsense: 1 }; throw new Error('kaboom'); }",
                """static object Process(JsonNode req) { if ((string)req["stage"]! == "request") return new { setHeaders = new Dictionary<string, string> { ["X-Half"] = "1" }, nonsense = 1 }; throw new Exception("kaboom"); }""",
                settings =>
                {
                    settings.Scripting.Scripts[0].OnFailure = ScriptFailureEnum.Continue;
                    settings.Scripting.Scripts[0].OnResponse = GatewayResponseModeEnum.Buffered;
                }, async rig =>
                {
                    Reply reply = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal("200|hello", reply.Status + "|" + reply.Text, "response");
                    Check.True(rig.Origin.LastHeader("/s/text", "X-Half") == null, "no half-applied change");
                    Check.Equal(2L, rig.Status().Failures, "both calls failed");
                });

            Every(cases, "Timeout", "A script that runs too long is stopped; the next request gets a fresh worker",
                "import time\ndef process(req):\n  if 'slow' in req['queryString']: time.sleep(30)",
                "function process(req) { if (req.queryString.includes('slow')) for (;;) { } }",
                """static void Process(JsonNode req) { if (((string)req["queryString"]!).Contains("slow")) while (true) { } }""",
                settings =>
                {
                    ScriptLanguageSettings language = settings.Scripting.ForLanguage(settings.Scripting.Scripts[0].Language);
                    language.TimeoutMs = 1500;
                    language.WorkerCount = 1;
                }, async rig =>
                {
                    Reply slow = await rig.GetAsync("/s/text?slow").ConfigureAwait(false);
                    Check.Equal(500, slow.Status, "status");
                    Check.Contains(rig.Status().LastError!, "did not finish in time", "last error");
                    Reply next = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal("200|hello", next.Status + "|" + next.Text, "next request");
                    Check.Equal(ScriptStateEnum.Ready, rig.Status().State, "ready again");
                });

            Every(cases, "HookTimeoutRaised", "A script time limit above the hook timeout raises the hook timeout, so the script's limit decides",
                "def process(req):\n  pass",
                "function process(req) { }",
                """static void Process(JsonNode req) { }""",
                settings => settings.Scripting.ForLanguage(settings.Scripting.Scripts[0].Language).TimeoutMs = 8000, rig =>
                {
                    Check.Equal(9000, rig.Harness.Daemon!.Callbacks.HookTimeoutMs, "hook timeout");
                    return Task.CompletedTask;
                });

            Every(cases, "Reload", "A changed script file is used by the next request",
                "def process(req):\n  return {'respond': {'body': 'one'}}",
                "function process(req) { return { respond: { body: 'one' } }; }",
                """static object Process(JsonNode req) => new { respond = new { body = "one" } };""",
                null, async rig =>
                {
                    Check.Equal("one", (await rig.GetAsync("/s/text").ConfigureAwait(false)).Text, "first version");
                    string file = Path.Combine(rig.Directory, rig.File);
                    File.WriteAllText(file, File.ReadAllText(file).Replace("one", "two and more", StringComparison.Ordinal));
                    Check.Equal("two and more", (await rig.GetAsync("/s/text").ConfigureAwait(false)).Text, "second version");
                });

            Every(cases, "BrokenScript", "A script that does not load fails at startup, and works once it is corrected",
                "def process(req:\n  pass",
                "function process(req { }",
                """static void Process(JsonNode req { }""",
                null, async rig =>
                {
                    ScriptStatus status = rig.Status();
                    Check.Equal("Failed|0", status.State + "|" + status.Invocations, "known before the first request");
                    Check.Contains(status.LastError!, rig.Language == ScriptLanguageEnum.CSharp ? "script.cs(1,34): error CS1026" : "SyntaxError", "what is wrong");
                    Check.Equal(500, (await rig.GetAsync("/s/text").ConfigureAwait(false)).Status, "requests fail closed");
                    File.WriteAllText(Path.Combine(rig.Directory, rig.File), rig.Language switch
                    {
                        ScriptLanguageEnum.Python => "def process(req):\n  pass\n",
                        ScriptLanguageEnum.JavaScript => "function process(req) { }\n",
                        _ => "static void Process(JsonNode req) { }\n"
                    });
                    Check.Equal(200, (await rig.GetAsync("/s/text").ConfigureAwait(false)).Status, "corrected");
                    Check.Equal(ScriptStateEnum.Ready, rig.Status().State, "ready");
                });

            Every(cases, "Environment", "The environment variables in the settings reach the script, and GET /settings masks them",
                "import os\ndef process(req):\n  return {'respond': {'body': os.environ['SB_TEST'] + str('SB_GONE' in os.environ)}}",
                "function process(req) { return { respond: { body: process_env() } }; } function process_env() { return globalThis.process.env.SB_TEST + ('SB_GONE' in globalThis.process.env ? 'True' : 'False'); }",
                """static object Process(JsonNode req) => new { respond = new { body = Environment.GetEnvironmentVariable("SB_TEST") + (Environment.GetEnvironmentVariable("SB_GONE") != null) } };""",
                settings =>
                {
                    ScriptLanguageSettings language = settings.Scripting.ForLanguage(settings.Scripting.Scripts[0].Language);
                    language.EnvironmentVariables["SB_TEST"] = "hush";
                    language.EnvironmentVariables["SB_GONE"] = null;
                }, async rig =>
                {
                    Check.Equal("hushFalse", (await rig.GetAsync("/s/text").ConfigureAwait(false)).Text, "variable");
                    Reply settings = await rig.ManageAsync(HttpMethod.Get, "settings", null).ConfigureAwait(false);
                    Check.Contains(settings.Text, "SB_TEST", "the name is shown");
                    Check.False(settings.Text.Contains("hush", StringComparison.Ordinal), "the value is not");
                });

            Every(cases, "ManagementApi", "GET /scripts needs a sign-in and reports interpreters and scripts",
                "def process(req):\n  pass",
                "function process(req) { }",
                """static void Process(JsonNode req) { }""",
                null, async rig =>
                {
                    using HttpRequestMessage anonymous = new HttpRequestMessage(HttpMethod.Get, rig.Harness.ManagementUrl("/_sb/v1.0/scripts"));
                    using HttpResponseMessage refused = await _Http.SendAsync(anonymous).ConfigureAwait(false);
                    Check.Equal(401, (int)refused.StatusCode, "anonymous");
                    await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Reply reply = await rig.ManageAsync(HttpMethod.Get, "scripts", null).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "status");
                    JsonNode body = JsonNode.Parse(reply.Text)!;
                    Check.True(body["Available"]!.GetValue<bool>(), "available");
                    JsonNode language = body["Languages"]!.AsArray().Single()!;
                    Check.Equal(rig.Language.ToString(), language["Language"]!.GetValue<string>(), "language");
                    Check.True(language["Version"]!.GetValue<string>().Contains('.', StringComparison.Ordinal), "version");
                    JsonNode script = body["Scripts"]!.AsArray().Single()!;
                    Check.Equal(_Name + "|Ready|1|0", String.Join("|", script["Name"], script["State"], script["Invocations"], script["Failures"]), "script");
                });

            Every(cases, "SettingsApiCannotChange", "PUT /settings refuses to change Scripting, and accepts what GET /settings returned",
                "def process(req):\n  pass",
                "function process(req) { }",
                """static void Process(JsonNode req) { }""",
                settings => settings.Scripting.ForLanguage(settings.Scripting.Scripts[0].Language).EnvironmentVariables["SB_TEST"] = "hush", async rig =>
                {
                    JsonObject settings = JsonNode.Parse((await rig.ManageAsync(HttpMethod.Get, "settings", null).ConfigureAwait(false)).Text)!.AsObject();
                    string file = rig.Harness.Settings.Scripting.Scripts[0].File;

                    JsonObject changed = settings.DeepClone().AsObject();
                    changed["Scripting"]!["Scripts"]![0]!["File"] = "other";
                    Reply refused = await rig.ManageAsync(HttpMethod.Put, "settings", changed.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(400, refused.Status, "a changed file");
                    Check.Contains(refused.Text, "settings file", "the answer says where to change it");

                    changed = settings.DeepClone().AsObject();
                    changed["Scripting"]![rig.Language.ToString()]!["Executable"] = "/bin/sh";
                    Check.Equal(400, (await rig.ManageAsync(HttpMethod.Put, "settings", changed.ToJsonString()).ConfigureAwait(false)).Status, "a changed executable");

                    changed = settings.DeepClone().AsObject();
                    changed["Scripting"]![rig.Language.ToString()]!["EnvironmentVariables"]!["SB_TEST"] = "other";
                    Check.Equal(400, (await rig.ManageAsync(HttpMethod.Put, "settings", changed.ToJsonString()).ConfigureAwait(false)).Status, "a changed variable");

                    Reply same = await rig.ManageAsync(HttpMethod.Put, "settings", settings.ToJsonString()).ConfigureAwait(false);
                    Check.False(same.Text.Contains("Scripting can be changed only", StringComparison.Ordinal), "unchanged is accepted: " + same.Text);
                    Check.Equal(file, rig.Harness.Settings.Scripting.Scripts[0].File, "the file setting is as it was");
                    Check.Equal("hush", rig.Harness.Settings.Scripting.ForLanguage(rig.Language).EnvironmentVariables["SB_TEST"], "the variable is not replaced by its mask");
                });

            Every(cases, "Concurrent", "Concurrent requests share the workers without mixing their results",
                "def process(req):\n  return {'setHeaders': {'X-N': req['query']['n']}, 'path': '/s/echo'}",
                "async function process(req) { await new Promise(r => setTimeout(r, 1)); return { setHeaders: { 'X-N': req.query.n }, path: '/s/echo' }; }",
                """static async Task<object> Process(JsonNode req) { await Task.Delay(1); return new { setHeaders = new Dictionary<string, object?> { ["X-N"] = req["query"]!["n"] }, path = "/s/echo" }; }""",
                null, async rig =>
                {
                    Reply[] replies = await Task.WhenAll(Enumerable.Range(0, 80).Select(i => rig.GetAsync("/s/text?n=" + i))).ConfigureAwait(false);
                    for (int i = 0; i < replies.Length; i++) Check.Equal("200|" + i, replies[i].Status + "|" + replies[i].Text, "request " + i);
                    Check.Equal(80L, rig.Status().Invocations, "calls");
                });

            Every(cases, "Metrics", "Calls are counted by script, language, stage, and outcome",
                "def process(req):\n  if req['stage'] == 'response': raise ValueError('x')",
                "function process(req) { if (req.stage === 'response') throw new Error('x'); }",
                """static void Process(JsonNode req) { if ((string)req["stage"]! == "response") throw new Exception("x"); }""",
                settings =>
                {
                    settings.Scripting.Scripts[0].OnResponse = GatewayResponseModeEnum.HeadersOnly;
                    settings.Scripting.Scripts[0].Name = "metered-" + settings.Scripting.Scripts[0].Language;
                    settings.Endpoints[0].Hooks.DecisionHandler = settings.Scripting.Scripts[0].Name;
                }, async rig =>
                {
                    using ScriptCounter counter = new ScriptCounter("metered-" + rig.Language);
                    await rig.GetAsync("/s/text").ConfigureAwait(false);
                    Check.Equal(1, counter.Count(rig.Language + "|request|ok"), "request");
                    Check.Equal(1, counter.Count(rig.Language + "|response|error"), "response");
                });

            Every(cases, "ClientLeaves", "A client that leaves during a call is counted as cancelled, not as a failure of the script",
                "import time\ndef process(req):\n  if req['query'].get('wait'): time.sleep(1.5)",
                "async function process(req) { if (req.query.wait) await new Promise(r => setTimeout(r, 1500)); }",
                """static async Task Process(JsonNode req) { if (req["query"]!["wait"] != null) await Task.Delay(1500); }""",
                settings =>
                {
                    settings.Scripting.Scripts[0].Name = "left-" + settings.Scripting.Scripts[0].Language;
                    settings.Endpoints[0].Hooks.DecisionHandler = settings.Scripting.Scripts[0].Name;
                }, async rig =>
                {
                    using ScriptCounter counter = new ScriptCounter("left-" + rig.Language);
                    await rig.GetAsync("/s/text").ConfigureAwait(false);
                    using (CancellationTokenSource leave = new CancellationTokenSource(300))
                    {
                        await Check.ThrowsAsync<OperationCanceledException>(() => _Http.GetAsync(rig.Harness.Url("/s/text?wait=1"), leave.Token), "the client gives up").ConfigureAwait(false);
                    }

                    for (int i = 0; i < 100 && rig.Status().Invocations < 2; i++) await Task.Delay(50).ConfigureAwait(false);
                    ScriptStatus status = rig.Status();
                    Check.Equal("2|0|Ready", status.Invocations + "|" + status.Failures + "|" + status.State, "status");
                    Check.Equal(1, counter.Count(rig.Language + "|request|cancelled"), "metric");
                    Check.Equal(200, (await rig.GetAsync("/s/text").ConfigureAwait(false)).Status, "the next request");
                });

            Every(cases, "MissingInterpreter", "Without its interpreter a script fails by its OnFailure, and the gateway still starts",
                "def process(req):\n  pass",
                "function process(req) { }",
                """static void Process(JsonNode req) { }""",
                settings =>
                {
                    ScriptLanguageSettings language = settings.Scripting.ForLanguage(settings.Scripting.Scripts[0].Language);
                    // Exists, and is not an interpreter.
                    language.Executable = Path.Combine(language.ScriptDirectory, settings.Scripting.Scripts[0].File);
                }, async rig =>
                {
                    Check.Equal(500, (await rig.GetAsync("/s/text").ConfigureAwait(false)).Status, "Reject");
                    ScriptingStatus status = rig.Host!.GetStatus();
                    Check.True(status.Languages.Single().Version == null && !String.IsNullOrEmpty(status.Languages.Single().Error), "the interpreter's error");
                    Check.Equal(ScriptStateEnum.Failed, rig.Status().State, "script");
                });

            Every(cases, "PackagesInstalledLater", "Packages that cannot be installed fail the scripts, requests do not install them, and a corrected file is picked up without a restart",
                "def process(req):\n  return {'respond': {'body': 'ok'}}",
                "function process(req) { return { respond: { body: 'ok' } }; }",
                """static object Process(JsonNode req) => new { respond = new { body = "ok" } };""",
                settings =>
                {
                    ScriptingSettings scripting = settings.Scripting;
                    ScriptLanguageEnum language = scripting.Scripts[0].Language;
                    string file = PackageFile(scripting.ForLanguage(language).ScriptDirectory, language);
                    File.WriteAllText(file, language == ScriptLanguageEnum.Python ? "./no-such-package" : "{ not valid");
                    scripting.Python.VirtualEnvironmentPath = Path.Combine(scripting.Python.ScriptDirectory, "venv");
                    if (language == ScriptLanguageEnum.Python) scripting.Python.RequirementsFile = file;
                    else if (language == ScriptLanguageEnum.JavaScript) scripting.JavaScript.PackageFile = file;
                    else scripting.CSharp.ProjectFile = file;
                }, async rig =>
                {
                    rig.Host!.RestartIntervalMs = 3600000;
                    ScriptLanguageStatus failed = rig.Host.GetStatus().Languages.Single();
                    Check.True(!String.IsNullOrEmpty(failed.Error) && failed.Version == null, "the reason");

                    File.WriteAllText(PackageFile(rig.Directory, rig.Language), rig.Language switch
                    {
                        ScriptLanguageEnum.Python => "# nothing",
                        ScriptLanguageEnum.JavaScript => "{ }",
                        _ => "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup></Project>"
                    });
                    Check.Equal(500, (await rig.GetAsync("/s/text").ConfigureAwait(false)).Status, "a request does not install packages");
                    Check.Contains(rig.Status().LastError!, "could not be started", "script status");

                    rig.Host.RestartIntervalMs = 0;
                    Reply reply = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    for (int i = 0; i < 600 && reply.Status != 200; i++)
                    {
                        await Task.Delay(200).ConfigureAwait(false);
                        reply = await rig.GetAsync("/s/text").ConfigureAwait(false);
                    }

                    Check.Equal("200|ok", reply.Status + "|" + reply.Text, "after the file was corrected");
                    ScriptLanguageStatus started = rig.Host.GetStatus().Languages.Single();
                    Check.True(started.Error == null && started.Version != null, "language status: " + started.Error);
                });

            Every(cases, "InvalidScriptLeftOut", "A script with a configuration error is reported and left out; the others run",
                "def process(req):\n  return {'respond': {'body': 'ok'}}",
                "function process(req) { return { respond: { body: 'ok' } }; }",
                """static object Process(JsonNode req) => new { respond = new { body = "ok" } };""",
                settings => settings.Scripting.Scripts.Add(new ScriptSettings { Name = "missing", Language = settings.Scripting.Scripts[0].Language, File = "nope" }), async rig =>
                {
                    Check.Equal("ok", (await rig.GetAsync("/s/text").ConfigureAwait(false)).Text, "the good one");
                    ScriptStatus missing = rig.Host!.GetStatus().Scripts.Single(x => x.Name == "missing");
                    Check.Equal(ScriptStateEnum.Failed, missing.State, "state");
                    Check.Contains(missing.LastError!, "does not exist", "why");
                    Check.False(rig.Harness.Daemon!.Callbacks.DecisionHandlers.ContainsKey("missing"), "not registered");
                });

            cases.Add(new TestCaseDescriptor(IntSuiteId, "AttachRules", "Attach returns null without scripts, checks its arguments, and refuses a name the application uses", executeAsync: async ct =>
            {
                await Check.ThrowsAsync<ArgumentNullException>(() => ScriptHost.AttachAsync(null!, new SwitchboardSettings()), "daemon").ConfigureAwait(false);
                using ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                await harness.StartAsync(ct).ConfigureAwait(false);
                await Check.ThrowsAsync<ArgumentNullException>(() => ScriptHost.AttachAsync(harness.Daemon!, null!), "settings").ConfigureAwait(false);
                Check.True(await ScriptHost.AttachAsync(harness.Daemon!, harness.Settings, ct).ConfigureAwait(false) == null, "no scripts, no host");

                using ScriptDirectory directory = new ScriptDirectory();
                directory.Write("a.py", "def process(req): pass");
                SwitchboardSettings settings = new SwitchboardSettings();
                settings.Scripting.Python.ScriptDirectory = directory.Path;
                settings.Scripting.Scripts.Add(new ScriptSettings { Name = "taken", File = "a.py" });
                harness.Daemon!.Callbacks.DecisionHandlers["taken"] = (c, t) => Task.FromResult(GatewayDecision.Continue());
                await Check.ThrowsAsync<InvalidOperationException>(() => ScriptHost.AttachAsync(harness.Daemon!, settings, ct), "a name in use").ConfigureAwait(false);
                Check.True(harness.Daemon!.ScriptHost == null, "nothing attached");
            }));

            cases.Add(new TestCaseDescriptor(IntSuiteId, "WithoutPackage", "GET /scripts lists configured scripts as not loaded when nothing runs them", executeAsync: async ct =>
            {
                using ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: s => s.Scripting.Scripts.Add(new ScriptSettings { Name = "a", File = "a.py" }));
                await harness.StartAsync(ct).ConfigureAwait(false);
                using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, harness.ManagementUrl("/_sb/v1.0/scripts"));
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer sbadmin");
                using HttpResponseMessage response = await _Http.SendAsync(request, ct).ConfigureAwait(false);
                JsonNode body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))!;
                Check.Equal("false|a|NotLoaded", String.Join("|", body["Available"]!.ToJsonString(), body["Scripts"]![0]!["Name"], body["Scripts"]![0]!["State"]), "status");
            }));

            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v7.5 scripting (Python, JavaScript, and C# through the gateway)", cases: cases);
        }

        #endregion

        #region Integration-Helpers

        private static void Every(List<TestCaseDescriptor> cases, string id, string name, string python, string javaScript, string cSharp, Action<SwitchboardSettings>? configure, Func<ScriptRig, Task> body)
        {
            cases.Add(Case(ScriptLanguageEnum.Python, id, name, python, configure, body, _HasPython.Value ? null : "python3 is not in PATH"));
            cases.Add(Case(ScriptLanguageEnum.JavaScript, id, name, javaScript, configure, body, _HasNode.Value ? null : "node is not in PATH"));
            cases.Add(Case(ScriptLanguageEnum.CSharp, id, name, cSharp, configure, body, _HasDotnet.Value ? null : "dotnet is not in PATH"));
        }

        private static TestCaseDescriptor Case(ScriptLanguageEnum language, string id, string name, string source, Action<SwitchboardSettings>? configure, Func<ScriptRig, Task> body, string? skipReason)
        {
            return new TestCaseDescriptor(suiteId: IntSuiteId, caseId: language + "_" + id, displayName: language + ": " + name, executeAsync: async ct =>
            {
                using ScriptRig rig = new ScriptRig(language, source, configure);
                await rig.StartAsync(ct).ConfigureAwait(false);
                await body(rig).ConfigureAwait(false);
            }, tags: null, skipReason: skipReason);
        }

        private static string Join(Reply reply, string header)
        {
            return reply.Status + "|" + reply.Header(header);
        }

        private static string PackageFile(string directory, ScriptLanguageEnum language)
        {
            return Path.Combine(directory, language switch
            {
                ScriptLanguageEnum.Python => "requirements.txt",
                ScriptLanguageEnum.JavaScript => "package.json",
                _ => "packages.csproj"
            });
        }

        private static bool OnPath(string command)
        {
            string[] names = OperatingSystem.IsWindows() ? new[] { command + ".exe" } : new[] { command };
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Any(directory => names.Any(n => File.Exists(Path.Combine(directory, n))));
        }

        private sealed class Reply
        {
            public int Status { get; init; }

            public string Text { get; init; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        /// <summary>
        /// A gateway with one script on one endpoint (/s/... to a scripted origin, POST /api/data to an echoing one).
        /// </summary>
        private sealed class ScriptRig : IDisposable
        {
            public ScriptLanguageEnum Language { get; }

            public string File { get; }

            public string Directory => _Directory.Path;

            public ProxyHarness Harness { get; }

            public ScriptedOrigin Origin { get; } = new ScriptedOrigin("scripted");

            public ScriptHost? Host { get; private set; }

            private readonly ScriptDirectory _Directory = new ScriptDirectory();

            public ScriptRig(ScriptLanguageEnum language, string source, Action<SwitchboardSettings>? configure)
            {
                Language = language;
                File = language switch
                {
                    ScriptLanguageEnum.Python => "script.py",
                    ScriptLanguageEnum.JavaScript => "script.js",
                    _ => "script.cs"
                };
                _Directory.Write(File, source);

                foreach (string prefix in new[] { "/s", "/relay" })
                {
                    Origin.Map(prefix + "/text", ScriptedResponse.Text(200, "text/plain", "hello").With("X-Internal", "1"));
                    Origin.Map(prefix + "/large", ScriptedResponse.Text(200, "text/plain", new string('a', 5000)));
                }
                Origin.Map("/s/events", ScriptedResponse.EventStream(new[] { Encoding.UTF8.GetBytes("data: one\n\n") }, 0));
                Origin.Map("/s/other", head => ScriptedResponse.Text(200, "text/plain", head.Split("\r\n")[0].Replace(" HTTP/1.1", "", StringComparison.Ordinal)));
                Origin.Map("/s/echo", head => ScriptedResponse.Text(200, "text/plain", ScriptedOrigin.HeaderValue(head, "X-N") ?? ""));

                Harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: settings =>
                {
                    settings.Scripting.ForLanguage(language).ScriptDirectory = _Directory.Path;
                    settings.Scripting.ForLanguage(language).WorkerCount = 2;
                    // Slow machines start interpreters slowly; cases about time limits set their own.
                    settings.Scripting.ForLanguage(language).TimeoutMs = 30000;
                    settings.Scripting.Scripts.Add(new ScriptSettings { Name = _Name, Language = language, File = File });

                    ApiEndpoint scripted = V6IntKit.Endpoint("scripted", Origin.Name, "/s/{*rest}");
                    scripted.Hooks.DecisionHandler = _Name;
                    ApiEndpoint echo = settings.Endpoints[0];
                    echo.Hooks.DecisionHandler = _Name;
                    settings.Endpoints.Add(scripted);
                    settings.Origins.Add(new OriginServer
                    {
                        Identifier = Origin.Name,
                        Name = Origin.Name,
                        Hostname = "127.0.0.1",
                        Port = Origin.Port,
                        Ssl = false,
                        HealthCheckIntervalMs = 60000,
                        UnhealthyThreshold = 2,
                        HealthyThreshold = 1,
                        MaxParallelRequests = 100,
                        RateLimitRequestsThreshold = 1000
                    });
                    configure?.Invoke(settings);
                    foreach (ApiEndpoint endpoint in settings.Endpoints.Where(e => e.Identifier == "scripted"))
                        endpoint.Hooks.DecisionHandler = settings.Scripting.Scripts[0].Name;
                }, hostOptions: new SwitchboardHostOptions { AutoStart = false }, beforeStart: async daemon => Host = await ScriptHost.AttachAsync(daemon, Harness!.Settings).ConfigureAwait(false));
            }

            public Task StartAsync(CancellationToken token)
            {
                return Harness.StartAsync(token);
            }

            public ScriptStatus Status()
            {
                return Host!.GetStatus().Scripts[0];
            }

            public Task<Reply> GetAsync(string path, string? header = null, string? value = null)
            {
                return SendAsync(HttpMethod.Get, path, null, header, value);
            }

            public async Task<Reply> SendAsync(HttpMethod method, string path, string? body, string? header = null, string? value = null)
            {
                using HttpRequestMessage request = new HttpRequestMessage(method, Harness.Url(path));
                if (header != null) request.Headers.TryAddWithoutValidation(header, value);
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                return await ReadAsync(request).ConfigureAwait(false);
            }

            public async Task<Reply> ManageAsync(HttpMethod method, string route, string? body)
            {
                using HttpRequestMessage request = new HttpRequestMessage(method, Harness.ManagementUrl("/_sb/v1.0/" + route));
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer sbadmin");
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                return await ReadAsync(request).ConfigureAwait(false);
            }

            public void Dispose()
            {
                Harness.Dispose();
                Host?.Dispose();
                Origin.Dispose();
                _Directory.Dispose();
            }

            private static async Task<Reply> ReadAsync(HttpRequestMessage request)
            {
                using HttpResponseMessage response = await _Http.SendAsync(request).ConfigureAwait(false);
                Reply reply = new Reply { Status = (int)response.StatusCode, Text = await response.Content.ReadAsStringAsync().ConfigureAwait(false) };
                foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers.Concat(response.Content.Headers)) reply.Headers[h.Key] = String.Join(",", h.Value);
                return reply;
            }
        }

        /// <summary>
        /// Counts <c>switchboard_script_invocations_total</c> of one script by language, stage, and outcome.
        /// </summary>
        private sealed class ScriptCounter : IDisposable
        {
            private readonly System.Diagnostics.Metrics.MeterListener _Listener = new System.Diagnostics.Metrics.MeterListener();
            private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _Counts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);

            public ScriptCounter(string script)
            {
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Name == "switchboard_script_invocations_total") l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    Dictionary<string, string?> map = new Dictionary<string, string?>();
                    foreach (KeyValuePair<string, object?> tag in tags) map[tag.Key] = tag.Value?.ToString();
                    if (map["script"] == script) _Counts.AddOrUpdate(map["language"] + "|" + map["stage"] + "|" + map["outcome"], (int)value, (k, v) => v + (int)value);
                });
                _Listener.Start();
            }

            public int Count(string key)
            {
                return _Counts.TryGetValue(key, out int n) ? n : 0;
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        #endregion
    }
}
