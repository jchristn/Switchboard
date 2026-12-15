#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Scripting;
    using Switchboard.Core.Settings;
    using Switchboard.Scripting;
    using Switchboard.Server;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.5.0: Python and JavaScript scripts, and since 7.6.0 C# scripts. The unit suite covers the settings, their validation, what a script gets, and
    /// how its result is applied, without an interpreter. The integration suite runs the same cases in every language
    /// through a gateway.
    /// </summary>
    public static partial class V75ScriptingSuites
    {
        #region Public-Members

        /// <summary>
        /// Suites without network and interpreters.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V75Unit_Scripting";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Scripting has no scripts by default; a script runs for requests and fails closed", () =>
                {
                    ScriptingSettings scripting = new SwitchboardSettings().Scripting;
                    Check.Equal(0, scripting.Scripts.Count, "scripts");
                    Check.Equal(ScriptLanguageSettings.DefaultScriptDirectory, scripting.Python.ScriptDirectory, "Python directory");
                    Check.Equal(ScriptLanguageSettings.DefaultScriptDirectory, scripting.JavaScript.ScriptDirectory, "JavaScript directory");
                    Check.Equal(ScriptLanguageSettings.DefaultScriptDirectory, scripting.CSharp.ScriptDirectory, "C# directory");
                    Check.True(scripting.CSharp.Executable == null && scripting.CSharp.ProjectFile == null, "dotnet comes from PATH, without packages");
                    Check.True(scripting.Python.Executable == null && scripting.JavaScript.Executable == null, "interpreters come from PATH");
                    Check.Equal(4, scripting.Python.WorkerCount, "workers");
                    Check.Equal(3000, scripting.Python.TimeoutMs, "time limit");
                    Check.True(scripting.Python.TimeoutMs < SwitchboardCallbacks.DefaultHookTimeoutMs, "the script's limit is reached before the hook timeout");
                    Check.True(scripting.Python.ReloadOnChange, "reload");
                    ScriptSettings script = new ScriptSettings();
                    Check.Equal(ScriptLanguageEnum.Python, script.Language, "language");
                    Check.True(script.OnRequest, "OnRequest");
                    Check.Equal(GatewayResponseModeEnum.None, script.OnResponse, "OnResponse");
                    Check.Equal(ScriptFailureEnum.Reject, script.OnFailure, "OnFailure");
                    Check.Equal(UnbufferableResponseEnum.Fail502, script.OnUnbufferableResponse, "OnUnbufferableResponse");
                }),

                PolicyTestKit.Case(s, "ClampsAndNulls", "Numbers are clamped, empty paths become null, and null sections become defaults", () =>
                {
                    PythonScriptingSettings python = new PythonScriptingSettings { WorkerCount = 0, TimeoutMs = 1, Executable = "  ", VirtualEnvironmentPath = "", ScriptDirectory = "", EnvironmentVariables = null! };
                    Check.Equal(1, python.WorkerCount, "workers min");
                    Check.Equal(ScriptLanguageSettings.MinTimeoutMs, python.TimeoutMs, "timeout min");
                    Check.True(python.Executable == null && python.VirtualEnvironmentPath == null, "empty paths");
                    Check.Equal(ScriptLanguageSettings.DefaultScriptDirectory, python.ScriptDirectory, "directory");
                    Check.Equal(0, python.EnvironmentVariables.Count, "variables");
                    python.WorkerCount = 100000;
                    python.TimeoutMs = Int32.MaxValue;
                    Check.Equal(256, python.WorkerCount, "workers max");
                    Check.Equal(ScriptLanguageSettings.MaxTimeoutMs, python.TimeoutMs, "timeout max");
                    ScriptSettings script = new ScriptSettings { Name = " a ", File = null!, MaxResponseBodyBytes = 1 };
                    Check.Equal("a", script.Name, "name trimmed");
                    Check.Equal("", script.File, "file");
                    Check.Equal(1024L, script.MaxResponseBodyBytes, "response limit min");
                    SwitchboardSettings settings = new SwitchboardSettings { Scripting = null! };
                    Check.True(settings.Scripting != null, "section");
                    settings.Scripting!.Scripts = null!;
                    settings.Scripting.Python = null!;
                    settings.Scripting.JavaScript = null!;
                    settings.Scripting.CSharp = null!;
                    Check.True(settings.Scripting.Scripts != null && settings.Scripting.Python != null && settings.Scripting.JavaScript != null && settings.Scripting.CSharp != null, "parts");
                    Check.Throws<ArgumentOutOfRangeException>(() => settings.Scripting.ForLanguage((ScriptLanguageEnum)99), "unknown language");
                }),

                PolicyTestKit.Case(s, "SettingsFile", "Every setting loads from a settings file, with languages and modes by name, and is written back by name", () =>
                {
                    using ScriptDirectory directory = new ScriptDirectory();
                    string path = directory.Write("sb.json", @"{ ""Scripting"": {
                        ""Python"": { ""Executable"": ""/opt/python3"", ""ScriptDirectory"": ""/srv/py"", ""VirtualEnvironmentPath"": ""/srv/venv"", ""RequirementsFile"": ""/srv/requirements.txt"", ""WorkerCount"": 2, ""TimeoutMs"": 900, ""ReloadOnChange"": false, ""EnvironmentVariables"": { ""A"": ""1"", ""B"": null } },
                        ""JavaScript"": { ""Executable"": ""/opt/node"", ""ScriptDirectory"": ""/srv/js"", ""PackageFile"": ""/srv/js/package.json"", ""NpmCommand"": ""pnpm"", ""WorkerCount"": 8 },
                        ""CSharp"": { ""Executable"": ""/opt/dotnet"", ""ScriptDirectory"": ""/srv/cs"", ""ProjectFile"": ""/srv/cs/packages.csproj"", ""WorkerCount"": 6 },
                        ""Scripts"": [ { ""Name"": ""tenant"", ""Language"": ""JavaScript"", ""File"": ""tenant.js"", ""OnRequest"": false, ""OnResponse"": ""Buffered"", ""MaxResponseBodyBytes"": 2048, ""OnUnbufferableResponse"": ""PassThrough"", ""OnFailure"": ""Continue"" } ] } }");
                    SwitchboardSettings settings = SettingsFileLoader.Load(path);
                    PythonScriptingSettings python = settings.Scripting.Python;
                    Check.Equal("/opt/python3|/srv/py|/srv/venv|/srv/requirements.txt|2|900|False", String.Join("|", python.Executable, python.ScriptDirectory, python.VirtualEnvironmentPath, python.RequirementsFile, python.WorkerCount, python.TimeoutMs, python.ReloadOnChange), "Python");
                    Check.True(python.EnvironmentVariables["A"] == "1" && python.EnvironmentVariables["B"] == null, "variables");
                    JavaScriptScriptingSettings js = settings.Scripting.JavaScript;
                    Check.Equal("/opt/node|/srv/js|/srv/js/package.json|pnpm|8", String.Join("|", js.Executable, js.ScriptDirectory, js.PackageFile, js.NpmCommand, js.WorkerCount), "JavaScript");
                    CSharpScriptingSettings cs = settings.Scripting.CSharp;
                    Check.Equal("/opt/dotnet|/srv/cs|/srv/cs/packages.csproj|6", String.Join("|", cs.Executable, cs.ScriptDirectory, cs.ProjectFile, cs.WorkerCount), "C#");
                    ScriptSettings script = settings.Scripting.Scripts.Single();
                    Check.Equal("tenant|JavaScript|tenant.js|False|Buffered|2048|PassThrough|Continue", String.Join("|", script.Name, script.Language, script.File, script.OnRequest, script.OnResponse, script.MaxResponseBodyBytes, script.OnUnbufferableResponse, script.OnFailure), "script");
                    string json = SettingsFileLoader.CreateSerializer().SerializeJson(settings, true);
                    foreach (string expected in new[] { "\"Language\": \"JavaScript\"", "\"OnResponse\": \"Buffered\"", "\"OnFailure\": \"Continue\"", "\"OnUnbufferableResponse\": \"PassThrough\"" })
                        Check.Contains(json, expected, "written by name");
                }),

                PolicyTestKit.Case(s, "UnknownLanguage", "A settings file with an unknown language is refused", () =>
                {
                    using ScriptDirectory directory = new ScriptDirectory();
                    string path = directory.Write("sb.json", @"{ ""Scripting"": { ""Scripts"": [ { ""Name"": ""a"", ""Language"": ""Cobol"", ""File"": ""a.cob"" } ] } }");
                    Check.Throws<SettingsFileException>(() => SettingsFileLoader.Load(path), "Cobol");
                }),

                PolicyTestKit.Case(s, "ValidateErrors", "Bad names, repeated names, missing files, files outside of the directory, and unsupported modes are errors", () =>
                {
                    using ScriptDirectory directory = new ScriptDirectory();
                    directory.Write("a.py", "def process(req): pass");
                    ScriptingSettings scripting = new ScriptingSettings();
                    scripting.Python.ScriptDirectory = directory.Path;
                    Check.Equal(0, ScriptingSettingsValidator.Validate(null).Count, "null");
                    Check.Equal(0, ScriptingSettingsValidator.Validate(scripting).Count, "no scripts");

                    scripting.Scripts.Add(new ScriptSettings { Name = "good", File = "a.py" });
                    Check.Equal("", Codes(scripting), "a good script");
                    OneProblem(scripting, new ScriptSettings { Name = "has space", File = "a.py" }, ScriptingSettingsValidator.InvalidScriptCode, "invalid Name");
                    OneProblem(scripting, new ScriptSettings { Name = "", File = "a.py" }, ScriptingSettingsValidator.InvalidScriptCode, "Scripting.Scripts[1]");
                    OneProblem(scripting, new ScriptSettings { Name = "good", File = "a.py" }, ScriptingSettingsValidator.InvalidScriptCode, "more than once");
                    OneProblem(scripting, new ScriptSettings { Name = "x" }, ScriptingSettingsValidator.InvalidScriptCode, "no File");
                    OneProblem(scripting, new ScriptSettings { Name = "x", File = "b.py" }, ScriptingSettingsValidator.ScriptFileNotFoundCode, "b.py");
                    OneProblem(scripting, new ScriptSettings { Name = "x", File = "../a.py" }, ScriptingSettingsValidator.InvalidScriptCode, "outside");
                    OneProblem(scripting, new ScriptSettings { Name = "x", File = Path.GetFullPath("/etc/hosts") }, ScriptingSettingsValidator.InvalidScriptCode, "outside");
                    OneProblem(scripting, new ScriptSettings { Name = "x", File = "a.py", Language = (ScriptLanguageEnum)9 }, ScriptingSettingsValidator.InvalidScriptCode, "Python, JavaScript, CSharp");
                    OneProblem(scripting, new ScriptSettings { Name = "x", File = "a.py", OnResponse = GatewayResponseModeEnum.Stream }, ScriptingSettingsValidator.InvalidScriptCode, "OnResponse");
                    OneProblem(scripting, new ScriptSettings { Name = "x", File = "a.py", OnUnbufferableResponse = UnbufferableResponseEnum.Stream }, ScriptingSettingsValidator.InvalidScriptCode, "OnUnbufferableResponse");
                    OneProblem(scripting, null!, ScriptingSettingsValidator.InvalidScriptCode, "null");
                }),

                PolicyTestKit.Case(s, "ValidateLanguageFiles", "Interpreter, requirements, and package files are checked only for languages in use", () =>
                {
                    using ScriptDirectory directory = new ScriptDirectory();
                    directory.Write("a.py", "");
                    directory.Write("a.js", "");
                    ScriptingSettings scripting = new ScriptingSettings();
                    scripting.Python.ScriptDirectory = directory.Path;
                    scripting.JavaScript.ScriptDirectory = directory.Path;
                    scripting.JavaScript.Executable = "/no/such/node";
                    scripting.JavaScript.PackageFile = "/no/such/package.json";
                    scripting.Scripts.Add(new ScriptSettings { Name = "py", File = "a.py" });
                    Check.Equal("", Codes(scripting), "JavaScript is not in use");
                    scripting.Scripts.Add(new ScriptSettings { Name = "js", File = "a.js", Language = ScriptLanguageEnum.JavaScript });
                    Check.Equal("ScriptFileNotFound,ScriptFileNotFound", Codes(scripting), "node and package.json");
                    scripting.CSharp.ScriptDirectory = directory.Path;
                    scripting.CSharp.Executable = "/no/such/dotnet";
                    scripting.CSharp.ProjectFile = "/no/such/packages.csproj";
                    Check.Equal(2, ScriptingSettingsValidator.Validate(scripting).Count, "C# is not in use");
                    directory.Write("a.cs", "");
                    scripting.Scripts.Add(new ScriptSettings { Name = "cs", File = "a.cs", Language = ScriptLanguageEnum.CSharp });
                    Check.Equal(4, ScriptingSettingsValidator.Validate(scripting).Count, "dotnet and the project file");
                    scripting.CSharp.Executable = null;
                    scripting.CSharp.ProjectFile = null;
                    scripting.JavaScript.Executable = null;
                    scripting.JavaScript.PackageFile = null;
                    scripting.JavaScript.NpmCommand = "npm";
                    scripting.Python.RequirementsFile = Path.Combine(directory.Path, "a.py");
                    List<ConfigurationIssue> issues = ScriptingSettingsValidator.Validate(scripting);
                    Check.Equal(2, issues.Count, "settings without effect");
                    Check.True(issues.All(i => i.IsWarning && i.Code == ScriptingSettingsValidator.ScriptSettingIgnoredCode), "warnings");
                    scripting.JavaScript.NpmCommand = null;
                    scripting.Python.RequirementsFile = null;
                    scripting.Python.EnvironmentVariables["A=B"] = "1";
                    Check.Equal("InvalidScript", Codes(scripting), "variable name");
                }),

                PolicyTestKit.Case(s, "ValidateNeverRuns", "A script that runs for neither requests nor responses is a warning", () =>
                {
                    using ScriptDirectory directory = new ScriptDirectory();
                    directory.Write("a.py", "");
                    ScriptingSettings scripting = new ScriptingSettings();
                    scripting.Python.ScriptDirectory = directory.Path;
                    scripting.Scripts.Add(new ScriptSettings { Name = "idle", File = "a.py", OnRequest = false });
                    ConfigurationIssue issue = ScriptingSettingsValidator.Validate(scripting).Single();
                    Check.True(issue.IsWarning, "warning");
                    Check.Contains(issue.Message, "never runs", "message");
                }),

                PolicyTestKit.Case(s, "ValidateCommand", "switchboard validate knows scripts as hook handlers, reports their files, and warns about a hook timeout that is too short", () =>
                {
                    using ScriptDirectory directory = new ScriptDirectory();
                    directory.Write("a.py", "");
                    string text(string file, int hookTimeoutMs, string handler) => @"{ ""Management"": { ""Hostname"": ""127.0.0.1"", ""Port"": 19000 }, ""Listeners"": { ""Http"": [ { ""Id"": ""default"", ""Hostname"": ""127.0.0.1"", ""Port"": 18000 } ] },
                        ""Scripting"": { ""Python"": { ""ScriptDirectory"": " + JsonSerializer.Serialize(directory.Path) + @" }, ""Scripts"": [ { ""Name"": ""a"", ""Language"": ""Python"", ""File"": """ + file + @""" } ] },
                        ""Origins"": [ { ""Identifier"": ""o1"", ""Hostname"": ""127.0.0.1"", ""Port"": 13000 } ],
                        ""Endpoints"": [ { ""Identifier"": ""e1"", ""OriginServers"": [ ""o1"" ], ""Unauthenticated"": { ""ParameterizedUrls"": { ""GET"": [ ""/"" ] } }, ""Hooks"": { ""DecisionHandler"": """ + handler + @""", ""DecisionTimeoutMs"": " + hookTimeoutMs + " } } ] }";

                    Check.Equal(ValidateCommand.ExitValid, RunValidate(directory.Write("good.json", text("a.py", 4000, "a")), out string good), "good");
                    Check.False(good.Contains("HookHandlerNotRegistered", StringComparison.Ordinal), "the script is the handler: " + good);
                    Check.False(good.Contains("ScriptSettingIgnored", StringComparison.Ordinal), "no timeout warning: " + good);
                    Check.Equal(ValidateCommand.ExitErrors, RunValidate(directory.Write("bad.json", text("b.py", 4000, "a")), out string bad), "bad");
                    Check.Contains(bad, "ScriptFileNotFound", "missing file");
                    RunValidate(directory.Write("short.json", text("a.py", 3000, "a")), out string shortTimeout);
                    Check.Contains(shortTimeout, "ScriptSettingIgnored", "timeout warning");
                    RunValidate(directory.Write("other.json", text("a.py", 4000, "b")), out string other);
                    Check.Contains(other, "HookHandlerNotRegistered", "a name that is not a script");
                }),

                PolicyTestKit.Case(s, "RequestInput", "A script gets the request with lowercase header names, text or base64 bodies, and null for what is absent", () =>
                {
                    GatewayDecisionContext context = new GatewayDecisionContext
                    {
                        RequestId = "r1",
                        EndpointId = "e1",
                        Method = "POST",
                        Path = "/a/b",
                        QueryString = "x=1&x=2",
                        Query = PolicyTestKit.Nvc("x", "1", "x", "2"),
                        Headers = PolicyTestKit.Nvc("X-Api-Key", "kéy", "Accept", "a", "Accept", "b"),
                        RouteParameters = PolicyTestKit.Nvc("Id", "7"),
                        ClientIp = "203.0.113.1",
                        BodyState = GatewayBodyStateEnum.Buffered,
                        Body = Encoding.UTF8.GetBytes("hé")
                    };
                    JsonElement req = Root(ScriptInput.ForRequest("tenant", context));
                    Check.Equal("request", req.GetProperty("stage").GetString(), "stage");
                    Check.Equal("tenant", req.GetProperty("script").GetString(), "script");
                    Check.Equal("kéy", req.GetProperty("headers").GetProperty("x-api-key").GetString(), "header");
                    Check.Equal("a, b", req.GetProperty("headers").GetProperty("accept").GetString(), "repeated header");
                    Check.Equal("1", req.GetProperty("query").GetProperty("x").GetString(), "first query value");
                    Check.Equal("x=1&x=2", req.GetProperty("queryString").GetString(), "query string");
                    Check.Equal("7", req.GetProperty("routeParameters").GetProperty("Id").GetString(), "route parameter keeps its name");
                    Check.Equal("hé", req.GetProperty("body").GetString(), "body");
                    Check.Equal(JsonValueKind.Null, req.GetProperty("bodyBase64").ValueKind, "no base64 for text");
                    Check.Equal(JsonValueKind.Null, req.GetProperty("traceId").ValueKind, "absent value");
                    foreach (string name in new[] { "requestId", "listener", "endpoint", "method", "path", "clientIp", "scheme", "host", "httpVersion", "webSocket", "contentLength", "bodyState" })
                        Check.True(req.TryGetProperty(name, out _), name + " is present");

                    GatewayDecisionContext binary = new GatewayDecisionContext { BodyState = GatewayBodyStateEnum.Buffered, Body = new byte[] { 0xff, 0x00 } };
                    JsonElement second = Root(ScriptInput.ForRequest("tenant", binary));
                    Check.Equal(JsonValueKind.Null, second.GetProperty("body").ValueKind, "binary is not text");
                    Check.Equal("/wA=", second.GetProperty("bodyBase64").GetString(), "binary is base64");
                    JsonElement third = Root(ScriptInput.ForRequest("tenant", new GatewayDecisionContext { BodyState = GatewayBodyStateEnum.Streamed }));
                    Check.True(third.GetProperty("body").ValueKind == JsonValueKind.Null && third.GetProperty("bodyBase64").ValueKind == JsonValueKind.Null, "a body that was not buffered");
                }),

                PolicyTestKit.Case(s, "ResponseInput", "A script gets the response and its own state", () =>
                {
                    GatewayResponseContext context = new GatewayResponseContext { RequestId = "r1", OriginId = "o1", StatusCode = 201, ContentType = "text/plain", Body = Encoding.UTF8.GetBytes("hi") };
                    context.Headers.Set("X-A", "1");
                    JsonElement req = Root(ScriptInput.ForResponse("tenant", context, "{\"a\":[1]}"));
                    Check.Equal("response|o1|201|text/plain|hi|1", String.Join("|", req.GetProperty("stage"), req.GetProperty("origin"), req.GetProperty("status"), req.GetProperty("contentType"), req.GetProperty("body"), req.GetProperty("headers").GetProperty("x-a")), "fields");
                    Check.Equal(1, req.GetProperty("state").GetProperty("a")[0].GetInt32(), "state");
                    Check.Equal(JsonValueKind.Null, Root(ScriptInput.ForResponse("tenant", context, null)).GetProperty("state").ValueKind, "no state");
                }),

                PolicyTestKit.Case(s, "RequestOutput", "Each field of a request result sets its part of the decision", () =>
                {
                    foreach (string? nothing in new[] { null, "", "null", "{}" })
                    {
                        GatewayDecision none = GatewayDecision.Continue();
                        Check.True(ScriptOutput.ApplyToRequest(nothing, none) == null, "no state");
                        Check.False(none.Identity != null || none.SetHeaders != null || none.ReplacementBody != null, "nothing changed for " + nothing);
                        Check.Equal(GatewayDecisionKindEnum.Continue, none.Kind, "continue");
                    }

                    GatewayDecision d = GatewayDecision.Continue();
                    string? state = ScriptOutput.ApplyToRequest(@"{ ""path"": ""/n"", ""query"": ""a=1"", ""setHeaders"": { ""X-A"": ""1"", ""X-N"": 5, ""X-B"": true }, ""removeHeaders"": [ ""Cookie"" ], ""body"": { ""a"": 1 }, ""identity"": ""joe"",
                        ""claims"": { ""role"": ""admin"" }, ""tags"": { ""t"": ""v"" }, ""captureBodies"": false, ""cacheVaryKey"": ""k"", ""state"": { ""n"": 1 } }", d);
                    Check.Equal("/n|a=1|joe|k|False", String.Join("|", d.RewritePath, d.RewriteQuery, d.Identity, d.CacheVaryKey, d.CaptureBodies), "values");
                    Check.Equal("1|5|true", String.Join("|", d.SetHeaders!["x-a"], d.SetHeaders["X-N"], d.SetHeaders["X-B"]), "headers");
                    Check.Equal("Cookie", d.RemoveHeaders!.Single(), "removed");
                    Check.Equal("{ \"a\": 1 }", Encoding.UTF8.GetString(d.ReplacementBody!), "JSON body");
                    Check.Equal("application/json", d.ReplacementContentType, "JSON content type");
                    Check.Equal("admin|v", d.Claims!["role"] + "|" + d.HistoryTags!["t"], "claims and tags");
                    Check.Equal("{ \"n\": 1 }", state, "state");

                    GatewayDecision binary = GatewayDecision.Continue();
                    ScriptOutput.ApplyToRequest(@"{ ""bodyBase64"": ""/wA="", ""contentType"": ""image/x"" }", binary);
                    Check.Equal("255,0|image/x", String.Join(",", binary.ReplacementBody!) + "|" + binary.ReplacementContentType, "base64 body");
                }),

                PolicyTestKit.Case(s, "Respond", "respond answers the request, with JSON for objects, text for strings, and 200 by default", () =>
                {
                    GatewayDecision json = GatewayDecision.Continue();
                    ScriptOutput.ApplyToRequest(@"{ ""respond"": { ""status"": 403, ""headers"": { ""X-Why"": ""key"" }, ""body"": { ""error"": ""no"" } } }", json);
                    Check.Equal("Respond|403|application/json|key", String.Join("|", json.Kind, json.ResponseStatusCode, json.ResponseContentType, json.ResponseHeaders!["X-Why"]), "JSON");
                    GatewayDecision text = GatewayDecision.Continue();
                    ScriptOutput.ApplyToRequest(@"{ ""respond"": { ""body"": ""hi"" } }", text);
                    Check.Equal("200|text/plain; charset=utf-8|hi", String.Join("|", text.ResponseStatusCode, text.ResponseContentType, Encoding.UTF8.GetString(text.ResponseBody!)), "text");
                    GatewayDecision typed = GatewayDecision.Continue();
                    ScriptOutput.ApplyToRequest(@"{ ""respond"": { ""body"": ""<p>"", ""contentType"": ""text/html"" } }", typed);
                    Check.Equal("text/html", typed.ResponseContentType, "its own content type");
                    GatewayDecision nothing = GatewayDecision.Continue();
                    ScriptOutput.ApplyToRequest(@"{ ""respond"": null }", nothing);
                    Check.Equal(GatewayDecisionKindEnum.Continue, nothing.Kind, "null continues");
                }),

                PolicyTestKit.Case(s, "InvalidOutput", "Unknown fields, wrong types, and the input itself are refused with a message that names the field and not its value", () =>
                {
                    Refused("[1]", "must return an object");
                    Refused("\"text\"", "must return an object");
                    Refused("NaN", "not valid JSON");
                    Refused(ScriptInput.ForRequest("x", new GatewayDecisionContext()), "returned its input");
                    Refused(@"{ ""headers"": {} }", "unknown field 'headers'");
                    Refused(@"{ ""respond"": { ""statuscode"": 1 } }", "unknown field 'respond.statuscode'");
                    Refused(@"{ ""respond"": 403 }", "'respond' must be an object");
                    Refused(@"{ ""respond"": { ""status"": 99 } }", "'status'");
                    Refused(@"{ ""respond"": { ""status"": ""403"" } }", "'status'");
                    Refused(@"{ ""setHeaders"": [ ""a"" ] }", "'setHeaders'");
                    Refused(@"{ ""setHeaders"": { ""a"": { ""hush"": 1 } } }", "'setHeaders'");
                    Refused(@"{ ""removeHeaders"": ""a"" }", "'removeHeaders'");
                    Refused(@"{ ""captureBodies"": ""hush"" }", "'captureBodies'");
                    Refused(@"{ ""bodyBase64"": ""hush!"" }", "'bodyBase64'");
                    Refused(@"{ ""contentType"": ""text/plain"" }", "'contentType' needs");
                    Refused(@"{ ""path"": { ""hush"": 1 } }", "'path' must be text");
                }),

                PolicyTestKit.Case(s, "ResponseOutput", "A response result changes the status, headers, and body, and drops validators of the old body", () =>
                {
                    GatewayResponseContext c = new GatewayResponseContext { Mode = GatewayResponseModeEnum.Buffered, StatusCode = 200, ContentType = "text/plain", Body = Encoding.UTF8.GetBytes("old") };
                    c.Headers.Set("ETag", "\"1\"");
                    c.Headers.Set("X-Gone", "1");
                    ScriptOutput.ApplyToResponse(@"{ ""status"": 202, ""setHeaders"": { ""X-New"": ""2"" }, ""removeHeaders"": [ ""X-Gone"" ], ""body"": { ""a"": 1 } }", c);
                    Check.Equal("202|application/json|2", String.Join("|", c.StatusCode, c.ContentType, c.Headers["X-New"]), "changed");
                    Check.True(c.Headers["X-Gone"] == null && c.Headers["ETag"] == null, "removed");
                    Check.Equal("{ \"a\": 1 }", Encoding.UTF8.GetString(c.Body!), "body");

                    GatewayResponseContext headersOnly = new GatewayResponseContext { Mode = GatewayResponseModeEnum.HeadersOnly };
                    Check.Throws<ScriptException>(() => ScriptOutput.ApplyToResponse(@"{ ""body"": ""x"" }", headersOnly), "body without Buffered");
                    Check.Throws<ScriptException>(() => ScriptOutput.ApplyToResponse(@"{ ""path"": ""/x"" }", headersOnly), "request fields are unknown");
                    ScriptOutput.ApplyToResponse("null", headersOnly);
                    Check.Equal(200, headersOnly.StatusCode, "nothing changed");
                }),

                PolicyTestKit.Case(s, "StatusModel", "A script status starts as not loaded and takes its settings", () =>
                {
                    ScriptStatus status = new ScriptStatus(new ScriptSettings { Name = "a", Language = ScriptLanguageEnum.JavaScript, File = "a.js", OnResponse = GatewayResponseModeEnum.Buffered });
                    Check.Equal("a|JavaScript|a.js|True|Buffered|Reject|NotLoaded|0|0", String.Join("|", status.Name, status.Language, status.File, status.OnRequest, status.OnResponse, status.OnFailure, status.State, status.Invocations, status.Failures), "fields");
                    ScriptingStatus all = new ScriptingStatus { Languages = null!, Scripts = null! };
                    Check.True(!all.Available && all.Languages.Count == 0 && all.Scripts.Count == 0, "empty lists");
                    Check.Throws<ArgumentNullException>(() => new ScriptStatus(null!), "null settings");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.5 scripting (unit)", cases: cases);
        }

        #endregion

        #region Helpers

        private static JsonElement Root(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        private static string Codes(ScriptingSettings scripting)
        {
            return String.Join(",", ScriptingSettingsValidator.Validate(scripting).Select(i => i.Code));
        }

        private static void OneProblem(ScriptingSettings scripting, ScriptSettings script, string code, string text)
        {
            scripting.Scripts.Add(script);
            List<ConfigurationIssue> issues = ScriptingSettingsValidator.Validate(scripting);
            scripting.Scripts.RemoveAt(scripting.Scripts.Count - 1);
            Check.Equal(1, issues.Count, "one problem for " + text);
            Check.Equal(code, issues[0].Code, "code for " + text);
            Check.False(issues[0].IsWarning, "an error for " + text);
            Check.Contains(issues[0].Message, text, "message");
        }

        private static void Refused(string data, string text)
        {
            try
            {
                ScriptOutput.ApplyToRequest(data, GatewayDecision.Continue());
            }
            catch (ScriptException e)
            {
                Check.Equal("invalid_result", e.Outcome, "outcome for " + data);
                Check.Contains(e.Message, text, "message");
                Check.False(e.Message.Contains("hush", StringComparison.Ordinal), "the message has no value: " + e.Message);
                return;
            }
            throw new InvalidOperationException("Accepted: " + data);
        }

        private static int RunValidate(string path, out string output)
        {
            using StringWriter writer = new StringWriter();
            int code = ValidateCommand.Run(path, false, writer, writer);
            output = writer.ToString();
            return code;
        }

        private sealed class ScriptDirectory : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sb_script_" + Guid.NewGuid().ToString("N"));

            public ScriptDirectory()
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

        #endregion
    }
}
