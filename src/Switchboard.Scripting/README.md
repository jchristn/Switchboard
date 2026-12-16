# SwitchboardApplicationProxy.Scripting

Runs Python, JavaScript, and C# scripts in an application that embeds
[Switchboard](https://github.com/jchristn/switchboard), the reverse proxy and API gateway. A script can answer a request,
change it before an origin gets it, or change the response.

The standalone Switchboard server has this package built in. Add it only if your application uses the
`SwitchboardApplicationProxy` package.

```bash
dotnet add package SwitchboardApplicationProxy
dotnet add package SwitchboardApplicationProxy.Scripting
```

You also need the interpreter: Python 3.9 or later, or Node.js 20 or later. C# scripts need the .NET runtime, version 8 or later.

```python
# scripts/tenant.py
def process(req):
    if req["headers"].get("x-api-key") != "secret":
        return {"respond": {"status": 403, "body": {"error": "unknown API key"}}}
    return {"setHeaders": {"X-Tenant": "acme"}}
```

```csharp
using Switchboard.Core;
using Switchboard.Core.Settings;
using Switchboard.Scripting;

SwitchboardSettings settings = new SwitchboardSettings();
settings.Scripting.Scripts.Add(new ScriptSettings { Name = "tenant", Language = ScriptLanguageEnum.Python, File = "tenant.py" });
// ... listeners, origins, and an endpoint with Hooks.DecisionHandler = "tenant" ...

using SwitchboardDaemon daemon = new SwitchboardDaemon(settings, new SwitchboardHostOptions { AutoStart = false });
ScriptHost? scripts = await ScriptHost.AttachAsync(daemon, settings);
await daemon.StartAsync();

// ... when your application stops ...
await daemon.StopAsync();
daemon.Dispose();
scripts?.Dispose();
```

The [scripting guide](https://github.com/jchristn/switchboard/blob/main/docs/SCRIPTING.md) has everything a script gets and
can return, and all settings.

MIT licensed. The interpreters run through [PythonSharp](https://github.com/jchristn/PythonSharp),
[JavaScriptSharp](https://github.com/jchristn/JavaScriptSharp), and [Inception](https://github.com/jchristn/Inception).
