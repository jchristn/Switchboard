# Scripting with Python, JavaScript, and C#

A script is a small Python, JavaScript, or C# file that Switchboard runs for the requests of an endpoint. It can answer a
request itself, change it before an origin gets it, or change the response on the way back. You do not need to rebuild
anything: put the file in a directory, name it in `sb.json`, and choose it on an endpoint.

Scripting needs v7.5.0 or later, and C# scripts v7.6.0. The standalone server and the Docker image include it. If you embed Switchboard in your own
application, add the [`SwitchboardApplicationProxy.Scripting`](#in-your-own-application) package.

- [Quick start](#quick-start)
- [Authenticating requests](#authenticating-requests)
- [Choosing a language](#choosing-a-language)
- [What a script gets](#what-a-script-gets)
- [What a script returns](#what-a-script-returns)
- [Changing responses](#changing-responses)
- [When a script fails](#when-a-script-fails)
- [Settings](#settings)
- [Packages](#packages)
- [Docker](#docker)
- [Watching scripts](#watching-scripts)
- [Performance](#performance)
- [Security](#security)
- [In your own application](#in-your-own-application)
- [What scripts cannot do](#what-scripts-cannot-do)

## Quick start

This example lets in only requests that have a known API key, and tells the origin which tenant the key belongs to.

**1. Install the interpreter.** Python 3.9 or later, or Node.js 20 or later. C# scripts use the .NET that runs the
server. The Docker image has all three.

**2. Write the script.** Save it as `scripts/tenant.py`, next to `sb.json`:

```python
TENANTS = {"key-of-acme": "acme", "key-of-globex": "globex"}


def process(req):
    tenant = TENANTS.get(req["headers"].get("x-api-key"))
    if tenant is None:
        return {"respond": {"status": 403, "body": {"error": "unknown API key"}}}

    return {
        "identity": tenant,
        "setHeaders": {"X-Tenant": tenant},
        "removeHeaders": ["X-Api-Key"],
    }
```

The same script in JavaScript, as `scripts/tenant.js`:

```javascript
const TENANTS = new Map([['key-of-acme', 'acme'], ['key-of-globex', 'globex']]);

function process(req) {
  const tenant = TENANTS.get(req.headers['x-api-key']);
  if (!tenant) return { respond: { status: 403, body: { error: 'unknown API key' } } };

  return {
    identity: tenant,
    setHeaders: { 'X-Tenant': tenant },
    removeHeaders: ['X-Api-Key'],
  };
}
```

And in C#, as `scripts/tenant.cs`:

```csharp
static readonly Dictionary<string, string> Tenants = new() { ["key-of-acme"] = "acme", ["key-of-globex"] = "globex" };

static object Process(JsonNode req)
{
    string key = (string?)req["headers"]!["x-api-key"] ?? "";
    if (!Tenants.TryGetValue(key, out string? tenant))
        return new { respond = new { status = 403, body = new { error = "unknown API key" } } };

    return new
    {
        identity = tenant,
        setHeaders = new Dictionary<string, string> { ["X-Tenant"] = tenant },
        removeHeaders = new[] { "X-Api-Key" }
    };
}
```

**3. Name it in `sb.json`**, and use the name on an endpoint:

```json
{
  "Listeners": {
    "Http": [ { "Id": "default", "Hostname": "localhost", "Port": 8000 } ]
  },
  "Scripting": {
    "Scripts": [
      { "Name": "tenant", "Language": "Python", "File": "tenant.py" }
    ]
  },
  "Origins": [
    { "Identifier": "orders", "Hostname": "127.0.0.1", "Port": 5000 }
  ],
  "Endpoints": [
    {
      "Identifier": "orders-api",
      "OriginServers": [ "orders" ],
      "Unauthenticated": { "ParameterizedUrls": { "GET": [ "/orders/{*path}" ] } },
      "Hooks": { "DecisionHandler": "tenant" }
    }
  ]
}
```

For the JavaScript version, use `"Language": "JavaScript", "File": "tenant.js"`, and for the C# version
`"Language": "CSharp", "File": "tenant.cs"`.

For an endpoint you made in the dashboard, open it, choose **Hooks** among its policies, and pick the script under
**Script to run**.

**4. Check and start.**

```bash
dotnet Switchboard.Server.dll validate sb.json
dotnet Switchboard.Server.dll
```

```bash
curl -i http://localhost:8000/orders/1                               # 403, {"error": "unknown API key"}
curl -i -H "X-Api-Key: key-of-acme" http://localhost:8000/orders/1   # the origin's answer
```

Edit the script while the server runs, and the next request uses the new version.

## Authenticating requests

This script authenticates the caller with a bearer token, and refuses changes by users who may only read. The quick start's
steps apply; here are the files.

**`sb.json`**

```json
{
  "Listeners": {
    "Http": [ { "Id": "default", "Hostname": "localhost", "Port": 8000 } ]
  },
  "Scripting": {
    "Python": {
      "EnvironmentVariables": {
        "API_KEYS": "{\"alice-secret\": {\"user\": \"alice\", \"role\": \"admin\"}, \"bob-secret\": {\"user\": \"bob\", \"role\": \"reader\"}}"
      }
    },
    "Scripts": [
      { "Name": "auth", "Language": "Python", "File": "auth.py", "OnFailure": "Reject" }
    ]
  },
  "Origins": [
    { "Identifier": "orders", "Hostname": "127.0.0.1", "Port": 5000 }
  ],
  "Endpoints": [
    {
      "Identifier": "orders-api",
      "OriginServers": [ "orders" ],
      "Unauthenticated": {
        "ParameterizedUrls": {
          "GET": [ "/orders", "/orders/{id}" ],
          "POST": [ "/orders" ]
        }
      },
      "Hooks": { "DecisionHandler": "auth" }
    }
  ]
}
```

**`scripts/auth.py`**

```python
import hmac
import json
import os

# Runs once, when the script is loaded.
KEYS = json.loads(os.environ["API_KEYS"])


def deny(status, message):
    response = {"status": status, "body": {"error": message}}
    if status == 401:
        response["headers"] = {"WWW-Authenticate": "Bearer"}
    return {"respond": response}


def find_user(token):
    found = None
    for key, user in KEYS.items():
        # Takes the same time whether or not the key matches.
        if hmac.compare_digest(key.encode(), token.encode()):
            found = user
    return found


def process(req):
    # Authentication: who is this?
    scheme, _, token = (req["headers"].get("authorization") or "").partition(" ")
    if scheme.lower() != "bearer" or not token:
        return deny(401, "missing bearer token")

    user = find_user(token.strip())
    if user is None:
        return deny(401, "invalid token")

    # Authorization: may they do this?
    if req["method"] != "GET" and user["role"] != "admin":
        return deny(403, "read-only access")

    # Let the request through, and tell the origin who it is.
    return {
        "identity": user["user"],
        "setHeaders": {"X-User": user["user"], "X-Role": user["role"]},
        "removeHeaders": ["Authorization"],
    }
```

<details>
<summary>The same script in JavaScript, <code>scripts/auth.js</code></summary>

Use `"Language": "JavaScript", "File": "auth.js"`, and put `EnvironmentVariables` in `Scripting.JavaScript`.

```javascript
const crypto = require('node:crypto');

// Runs once, when the script is loaded.
const KEYS = Object.entries(JSON.parse(process.env.API_KEYS));
const hash = text => crypto.createHash('sha256').update(text).digest();

function deny(status, message) {
  const headers = status === 401 ? { 'WWW-Authenticate': 'Bearer' } : {};
  return { respond: { status, headers, body: { error: message } } };
}

function findUser(token) {
  let found = null;
  for (const [key, user] of KEYS) {
    // Takes the same time whether or not the key matches.
    if (crypto.timingSafeEqual(hash(key), hash(token))) found = user;
  }
  return found;
}

module.exports = function (req) {
  // Authentication: who is this?
  const match = /^bearer +(\S+)$/i.exec(req.headers.authorization ?? '');
  if (!match) return deny(401, 'missing bearer token');

  const user = findUser(match[1]);
  if (!user) return deny(401, 'invalid token');

  // Authorization: may they do this?
  if (req.method !== 'GET' && user.role !== 'admin') return deny(403, 'read-only access');

  // Let the request through, and tell the origin who it is.
  return {
    identity: user.user,
    setHeaders: { 'X-User': user.user, 'X-Role': user.role },
    removeHeaders: ['Authorization'],
  };
};
```

</details>

<details>
<summary>The same script in C#, <code>scripts/auth.cs</code></summary>

Use `"Language": "CSharp", "File": "auth.cs"`, and put `EnvironmentVariables` in `Scripting.CSharp`.

```csharp
using System.Security.Cryptography;
using System.Text;

// Read once, when the script is loaded.
static readonly JsonObject Keys = JsonNode.Parse(Environment.GetEnvironmentVariable("API_KEYS")!)!.AsObject();

static object Deny(int status, string message)
{
    var headers = new Dictionary<string, string>();
    if (status == 401) headers["WWW-Authenticate"] = "Bearer";
    return new { respond = new { status, headers, body = new { error = message } } };
}

static JsonNode? FindUser(string token)
{
    JsonNode? found = null;
    foreach (var (key, user) in Keys)
    {
        // Takes the same time whether or not the key matches.
        if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(token))) found = user;
    }
    return found;
}

static object Process(JsonNode req)
{
    // Authentication: who is this?
    string header = (string?)req["headers"]!["authorization"] ?? "";
    if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Deny(401, "missing bearer token");

    JsonNode? user = FindUser(header.Substring(7).Trim());
    if (user == null) return Deny(401, "invalid token");

    // Authorization: may they do this?
    string name = (string)user["user"]!, role = (string)user["role"]!;
    if ((string)req["method"]! != "GET" && role != "admin") return Deny(403, "read-only access");

    // Let the request through, and tell the origin who it is.
    return new
    {
        identity = name,
        setHeaders = new Dictionary<string, string> { ["X-User"] = name, ["X-Role"] = role },
        removeHeaders = new[] { "Authorization" }
    };
}
```

</details>

| Request to `/orders` | Answer |
|---|---|
| Without a token | `401`, `{"error": "missing bearer token"}` |
| `Authorization: Bearer nope` | `401`, `{"error": "invalid token"}` |
| `GET` with `Bearer bob-secret` | The origin's. It gets `X-User: bob` and `X-Role: reader`, also when the client sends other values for these headers |
| `POST` with `Bearer bob-secret` | `403`, `{"error": "read-only access"}` |
| `POST` with `Bearer alice-secret` | The origin's. It gets `X-User: alice` and `X-Role: admin` |

- **The routes are under `Unauthenticated`** because the script authenticates, not Switchboard. The script still runs for every
  request to them. A route under `Authenticated` must also pass the endpoint's
  [API key, JWT, Basic, or forward authentication](POLICIES.md#authentication), which runs before the script.
- **Every endpoint names its own script.** An endpoint without `Hooks.DecisionHandler` is not protected by it.
- **Keep `OnFailure` at `Reject`.** A script that fails then answers `500`, and the request does not reach the origin. With
  `Continue` the request would go on without authentication.
- **Make sure that clients cannot reach the origin directly**, because it trusts `X-User` and `X-Role`.
- **The keys are in plain text in `sb.json`** here, and changing them needs a restart. In production, have the script look them up
  in your own store. The management API masks the values of `EnvironmentVariables`.
- **`identity`** says who the caller is, for example to a [rate limit](POLICIES.md#ratelimit) with the `AuthIdentity` key. Request
  history marks the request as authenticated, and does not record the name.

## Choosing a language

`Language` is `Python`, `JavaScript`, or `CSharp`. All get the same input and return the same things, and one server can run
scripts in all of them. Pick the one you know.

Every script has a function named `process` that takes one argument. In JavaScript it can be `async`, and you can also write
it as `module.exports = function (req) { ... }` or `export function process(req) { ... }`.

### C# scripts

A C# script is an ordinary `.cs` file with a method named `Process`. You do not need a project, a class, or `using` lines for
the common namespaces (`System`, `System.Collections.Generic`, `System.IO`, `System.Linq`, `System.Net.Http`,
`System.Text.Json`, `System.Text.Json.Nodes`, `System.Threading`, and `System.Threading.Tasks`).

- **Input.** Take a `JsonNode`, as in the examples, and read it like a dictionary: `(string?)req["path"]`. You can also take a
  class or record of your own with the fields you need: `record Request(string Path, Dictionary<string, string> Headers);`.
- **Output.** Return an anonymous object, a `Dictionary`, a `JsonObject`, or `null`. Write the names as in the tables below, in
  lower camel case: `setHeaders`, not `SetHeaders`. Header names are not valid C# names, so put headers in a `Dictionary`.
- **Waiting.** `Process` can be `async` and return a `Task` or `Task<object>`.
- **Fields.** A `static` field keeps its value between calls, in one worker process. Workers handle one call at a time.
- **More files.** Lines such as `#load "shared.cs"` and `#r "Library.dll"` at the top of the file add another source file or a
  library. For NuGet packages, see [Packages](#packages).

The server compiles a script when it starts and when the file changes. A compile error does not stop the server. The log and
the [script status](#watching-scripts) name the line, as in `tenant.cs(6,18): error CS0103`, and the script fails until you
correct it.

## What a script gets

`process` is called once for each request (the *request stage*), and, if you ask for it, once for its response (the
*response stage*). `req` is a dictionary in Python, an object in JavaScript, and a `JsonNode` or a type of your own in C#. A value that is absent is
`None` or `null`.

| Field | Stage | Description |
|---|---|---|
| `stage` | both | `"request"` or `"response"` |
| `script` | both | Name of the script |
| `requestId`, `traceId` | both | Identifiers, as in logs and request history. `traceId` is null when tracing is off |
| `listener`, `endpoint` | both | Identifiers of the listener and endpoint |
| `method`, `path` | both | Request method and path. In the response stage, the path the client asked for. Escapes such as `%20` are not decoded |
| `headers` | both | Headers of the request, or of the response in the response stage. Names are in lower case. A repeated header is one value, separated by commas |
| `body` | both | The body as text, or null when there is none, it is not text, or it was [not handed to the script](#request-bodies) |
| `bodyBase64` | both | A body that is not text, in base64. Null otherwise |
| `contentLength` | both | Length the sender announced. Negative when it did not |
| `queryString` | request | Query string without the `?` |
| `query` | request | Query parameters. Of a repeated one, the first value; `queryString` has them all |
| `routeParameters` | request | Values of the placeholders in the route, such as `id` for `/orders/{id}`. Not decoded either |
| `clientIp` | request | Client address, with [trusted proxies](../README.md#trusted-proxies-and-forwarded-headers) taken into account |
| `scheme`, `host`, `httpVersion` | request | How the client connected |
| `webSocket` | request | True for a WebSocket upgrade |
| `bodyState` | request | Why `body` is or is not there: `None` (there is none), `Buffered` (it is), `Streamed`, `TooLarge`, or `OverBudget` |
| `status`, `contentType` | response | Status code and content type from the origin |
| `origin` | response | Identifier of the origin that answered |
| `state` | response | What the request stage returned in `state` |

Scripts run after the endpoint's IP filter, maintenance mode, and authentication, so a request that one of those refuses never
reaches a script. Rate limits come after scripts, so a limit with the `AuthIdentity` key can count by the `identity` a script returns.

### Request bodies

Request bodies stream to the origin, so a script does not see them by default. To hand them over, set how many bytes may be
held in memory on the endpoint:

```json
"Hooks": { "DecisionHandler": "tenant", "DecisionBodyLimitBytes": 65536 }
```

A longer body still reaches the origin in full, and the script gets `bodyState` `TooLarge` and no body. A body sent without a
length (chunked) is `Streamed`, also without a body for the script, unless you set `DecisionBodyBufferUnknownLength`. A script
that must check every body has to refuse every state except `None` and `Buffered`.
[POLICIES.md](POLICIES.md#request-bodies-in-the-hook) has the details.

## What a script returns

Return nothing to let the request or response through unchanged. Otherwise return only the changes. Do not return `req`
itself: that is reported as a mistake, and so is a field that is not in these tables, so a typing error does not go
unnoticed.

In the **request stage**:

| Field | Description |
|---|---|
| `respond` | Answer the request. The origin is not contacted. An object with `status` (200 to 599, default 200), `headers`, `contentType`, and `body` or `bodyBase64` |
| `path`, `query` | New path or query string for the origin |
| `setHeaders` | Headers to add or replace, as names and values |
| `removeHeaders` | List of headers to remove |
| `body` or `bodyBase64` | New request body. Needs [`DecisionBodyLimitBytes`](#request-bodies) |
| `contentType` | Content type of the new body |
| `identity` | Who the caller is, for rate limits with the `AuthIdentity` key, sticky sessions, and the `AuthContextHeader`. Request history marks the request as authenticated |
| `claims` | Names and text values about the caller, sent to the origin in the endpoint's [`AuthContextHeader`](../README.md#authentication-context-forwarding) |
| `tags` | Up to 8 names and text values to store with the request in history, where you can filter by them. A name has 1 to 32 letters, digits, `_`, `.`, or `-`; a value at most 128 characters |
| `captureBodies` | `false` keeps the bodies of this request out of request history |
| `cacheVaryKey` | Text of 1 to 256 characters that keeps responses apart in the response cache, such as a tenant. A request whose path, query, headers, or body a script changes uses the cache only when you set this |
| `state` | Any value; the response stage of the same request gets it back |

With `respond`, the fields that change the request have no effect. A `body` that is an object or a list is sent as JSON. Text is sent as `text/plain`. Set `contentType` for anything else.

`Host` and the headers that frame a message, such as `Content-Length` and `Transfer-Encoding`, cannot be set. In `respond` and
in the response stage, use `contentType` instead of a `Content-Type` header. Anything else makes the script fail.

## Changing responses

Set `OnResponse` on the script to have it run for responses too:

| `OnResponse` | The script gets | Use it to |
|---|---|---|
| `None` (default) | Nothing | |
| `HeadersOnly` | Status and headers. The body passes through without being held in memory | Add, change, or remove headers |
| `Buffered` | Status, headers, and the body, up to `MaxResponseBodyBytes` | Change the status or the body |

In the **response stage** a script can return:

| Field | Description |
|---|---|
| `status` | New status code, 200 to 599. Needs `Buffered` |
| `setHeaders`, `removeHeaders` | As for requests |
| `body` or `bodyBase64` | New body. Needs `Buffered` |
| `contentType` | New content type |

This script hides e-mail addresses. It has no use for requests, so it runs for responses only:

```javascript
const EMAIL = /[\w.+-]+@[\w-]+(\.[\w-]+)+/g;

function process(req) {
  if (req.body === null) return null;
  const masked = req.body.replace(EMAIL, '***@***');
  if (masked === req.body) return null;
  return { body: masked, contentType: req.contentType };
}
```

```json
{ "Name": "mask", "Language": "JavaScript", "File": "mask_email.js", "OnRequest": false, "OnResponse": "Buffered" }
```

Some bodies cannot be handed to a script: those larger than `MaxResponseBodyBytes`, event streams, and those compressed in a
way Switchboard cannot decode. By default the client gets `502` instead, so a script that removes data from responses cannot
be bypassed. Set `OnUnbufferableResponse` to `PassThrough` to relay such a body unchanged; the script then runs without it.

Responses without a body (to `HEAD` requests, and `204` and `304`) and bodies that were passed through reach the script with
`body` and `bodyBase64` null. For these it can change only headers; returning `status` or `body` makes it fail. Check for null
first, as the example does.

Use one script for both stages when they belong together. `state` carries a value from the first to the second:

```python
import time


def process(req):
    if req["stage"] == "request":
        return {"state": {"started": time.time()}}
    elapsed = time.time() - req["state"]["started"]
    return {"setHeaders": {"X-Elapsed-Ms": str(round(elapsed * 1000))}}
```

Responses that Switchboard makes itself, gRPC responses, and responses from the cache do not go through scripts, and a
response that does is not cached.

## When a script fails

A script fails when it raises an error, runs longer than `TimeoutMs`, returns something Switchboard cannot use, has a
syntax or compile error, or has no interpreter to run it. `OnFailure` says what happens then:

| `OnFailure` | What happens |
|---|---|
| `Reject` (default) | The client gets `500`. Keep this for a script that decides who may do what |
| `Continue` | The request goes on as if the script had changed nothing |

Clients never see the error. The server log has the error, with the line of the script, and the
[script status](#watching-scripts) has the last one. A script that runs too long is stopped, and the next request gets a
fresh process.

A problem with one script does not stop the server or the other scripts. If a script's settings are wrong, for example its
file does not exist, it is left out, and endpoints that name it answer `503`. So are all scripts of a language when a file named in its settings,
such as `Executable`, does not exist. `OnFailure` does not apply to these.

An endpoint's own `Hooks.DecisionTimeoutMs`, if you set it, should be longer than `TimeoutMs`. Otherwise it ends a slow
request with `504` before `OnFailure` can act. `switchboard validate` warns about it.

## Settings

Everything is in the `Scripting` section of `sb.json`. A change needs a restart; a change to a script file does not.

```json
"Scripting": {
  "Python": {
    "Executable": null,
    "ScriptDirectory": "./scripts/",
    "VirtualEnvironmentPath": null,
    "RequirementsFile": null,
    "WorkerCount": 4,
    "TimeoutMs": 3000,
    "ReloadOnChange": true,
    "EnvironmentVariables": {}
  },
  "JavaScript": {
    "Executable": null,
    "ScriptDirectory": "./scripts/",
    "PackageFile": null,
    "NpmCommand": null,
    "WorkerCount": 4,
    "TimeoutMs": 3000,
    "ReloadOnChange": true,
    "EnvironmentVariables": {}
  },
  "CSharp": {
    "Executable": null,
    "ScriptDirectory": "./scripts/",
    "ProjectFile": null,
    "WorkerCount": 4,
    "TimeoutMs": 3000,
    "ReloadOnChange": true,
    "EnvironmentVariables": {}
  },
  "Scripts": []
}
```

All languages have these. Relative paths start at the directory you start the server in, where `sb.json` is.

| Setting | Default | Description |
|---|---|---|
| `Executable` | `null` | Full path of the interpreter, such as `/usr/bin/python3.13`, `/opt/node/bin/node`, or `/usr/bin/dotnet`. `null` uses the first one in `PATH`: `python3` or `python`, `node`, and `dotnet` |
| `ScriptDirectory` | `./scripts/` | Directory of the scripts, and the directory they run in |
| `WorkerCount` | `4` | Interpreter processes to keep running, 1 to 256. This is how many scripts of the language run at the same time; further requests wait |
| `TimeoutMs` | `3000` | Most time a call may take, including the wait, in milliseconds. 10 to 50,000 |
| `ReloadOnChange` | `true` | Use a changed script file without a restart. Files that a script imports are not checked, except those that a C# script names with `#load` or `#r` |
| `EnvironmentVariables` | `{}` | Variables for the interpreter, on top of the server's own. `null` removes one. The management API and the dashboard show the names and hide the values |

| Python only | Default | Description |
|---|---|---|
| `VirtualEnvironmentPath` | `null` | Directory of a virtual environment to run in. It is created at startup if it does not exist |
| `RequirementsFile` | `null` | `requirements.txt` to install when the virtual environment is created |

| JavaScript only | Default | Description |
|---|---|---|
| `PackageFile` | `null` | `package.json` whose packages are installed at startup if there is no `node_modules` next to it |
| `NpmCommand` | `null` | Command that installs them, as a path or a name in `PATH`. `null` uses the npm that comes with Node.js |

| C# only | Default | Description |
|---|---|---|
| `ProjectFile` | `null` | `.csproj` whose packages are installed at startup if there is no `packages` directory for it next to it. Needs the .NET SDK |

Each entry of `Scripts`:

| Setting | Default | Description |
|---|---|---|
| `Name` | | What endpoints call it. 1 to 64 letters, digits, `_`, `-`, `.`, and `:`. Upper and lower case differ |
| `Language` | `Python` | `Python`, `JavaScript`, or `CSharp` |
| `File` | | File in the script directory |
| `OnRequest` | `true` | Run for requests |
| `OnResponse` | `None` | Run for responses: `None`, `HeadersOnly`, or `Buffered`. See [Changing responses](#changing-responses) |
| `MaxResponseBodyBytes` | `1048576` | Largest response body to hand over with `Buffered`. 1 KiB to 256 MiB |
| `OnUnbufferableResponse` | `Fail502` | What to do with a body that cannot be handed over: `Fail502` or `PassThrough` |
| `OnFailure` | `Reject` | What to do when the script fails: `Reject` or `Continue` |

An interpreter starts only if a script uses it.

## Packages

**Python.** List the packages in a `requirements.txt` and name a virtual environment:

```json
"Python": { "VirtualEnvironmentPath": "./venv", "RequirementsFile": "./scripts/requirements.txt" }
```

The first start creates the environment and installs the packages, which can take a minute. Later starts use what is there. To
install a changed `requirements.txt`, delete the contents of the environment's directory and restart.

If the installation fails, see [below](#when-packages-cannot-be-installed).

**JavaScript.** Put a `package.json` in the script directory:

```json
"JavaScript": { "PackageFile": "./scripts/package.json" }
```

The first start runs `npm install` without development packages, or `npm ci` if there is a `package-lock.json`. To
install changed packages, delete `node_modules` and restart.

**C#.** List the packages in a project file, such as `scripts/scripts.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Humanizer.Core" Version="2.14.1" />
  </ItemGroup>
</Project>
```

```json
"CSharp": { "ProjectFile": "./scripts/scripts.csproj" }
```

The first start runs `dotnet publish` on it, which needs the .NET SDK; running scripts needs only the runtime. The packages go to
`packages/scripts/` next to the project file: the last part is the project file's name. To install changed
packages, delete that directory and restart.

The server does not accept requests until its packages are installed.

### When packages cannot be installed

The server starts anyway, and every script of that language fails, also those that need no packages. The log has the output of
`pip`, `npm`, or `dotnet`, and the [script status](#watching-scripts) shows the language's error. Correct the cause; a restart is not needed. While requests for these
scripts arrive, the server tries again in the background, at most every 10 seconds. Requests do not wait for it and fail as
`OnFailure` says until it succeeds. The same goes for an interpreter that cannot be started.

## Docker

The `jchristn77/switchboard` image has Python, with `venv` and `pip`, Node.js, with `npm`, and the .NET SDK. Mount your scripts over
`/app/scripts`:

```yaml
services:
  switchboard:
    image: jchristn77/switchboard:v7.6.0
    volumes:
      - ./sb.json:/app/sb.json
      - ./scripts/:/app/scripts/
```

The `compose*.yaml` files in [`Docker/`](../Docker) do this already, with a sample script in each language. To try one, add it to the
`Scripting` section of the settings file that your compose file mounts, which is `Docker/sb.json` for `compose.yaml`.

If you install packages, also mount a directory for them, so a new container does not install them again. For Python,
mount `./venv/:/app/venv/` and set `VirtualEnvironmentPath` to `/app/venv`. JavaScript packages are installed next to
`package.json` and C# packages next to the project file, so they are kept when that file is in the mounted `scripts` directory.

## Watching scripts

**Dashboard.** The **Scripts** page shows each interpreter with its version, and each script with its state, number of calls
and failures, and last error.

**Management API.** `GET /_sb/v1.0/scripts` returns the same. See [REST_API.md](REST_API.md#scripts).

**Log.** What a script prints goes to the server log with its name. Failures are logged with the request's identifier.

**Metrics.**

| Metric | Labels | Description |
|---|---|---|
| `switchboard_script_invocations_total` | `script`, `language`, `stage` (`request`, `response`), `outcome` (`ok`, `error`, `timeout`, `invalid_result`, or `cancelled` when the client left first) | Calls |
| `switchboard_script_duration_seconds` (histogram) | `script`, `language`, `stage` | Time per call, including the wait for a free process |

Scripts run as [hooks](POLICIES.md#hooks), so the `switchboard_hook_*` metrics count them too.

## Performance

The interpreters keep running between requests, and scripts stay loaded, so a call costs far less than starting a process. On
an Apple M-series laptop, a script that does almost nothing takes less than 0.1 ms in every language. What your own code does comes on top.

`WorkerCount` is the number of calls in progress at once. If a script waits for something, such as a database, raise it: four
workers and a script that waits 100 ms can serve 40 requests a second. Each worker is a process of its own, so variables are
not shared between them. Keep counters and caches that must agree in a database or Redis.

## Security

- Scripts run with the permissions of the server. Anyone who can change the files in the script directory can run code as
  that user, so protect the directory like `sb.json` itself.
- Scripts come only from the server's disk. The management API and the dashboard show them, and choose which one an endpoint
  runs, but cannot add one, change one, or change the `Scripting` settings. `PUT /_sb/v1.0/settings` refuses a changed section.
- A script file must be inside of its script directory.
- A script is not a sandbox. It can read files, open connections, and see the server's environment variables.
- `Reject`, the default, refuses requests when a script that guards them fails.

## In your own application

Add both packages:

```bash
dotnet add package SwitchboardApplicationProxy
dotnet add package SwitchboardApplicationProxy.Scripting
```

Create the daemon without starting it, attach the scripts, and start it:

```csharp
using Switchboard.Core;
using Switchboard.Core.Settings;
using Switchboard.Scripting;

SwitchboardSettings settings = new SwitchboardSettings();
settings.Scripting.Python.ScriptDirectory = "/srv/app/scripts";
settings.Scripting.Scripts.Add(new ScriptSettings { Name = "tenant", Language = ScriptLanguageEnum.Python, File = "tenant.py" });
// ... listeners, origins, and endpoints ...

using SwitchboardDaemon daemon = new SwitchboardDaemon(settings, new SwitchboardHostOptions { AutoStart = false });
ScriptHost? scripts = await ScriptHost.AttachAsync(daemon, settings);
await daemon.StartAsync();

// ... when your application stops ...
await daemon.StopAsync();
daemon.Dispose();
scripts?.Dispose();
```

`AttachAsync` registers each script in `daemon.Callbacks.DecisionHandlers` and `ResponseTransforms` under its name, next to
your own [handlers](EMBEDDING.md#the-decision-hook). It throws `InvalidOperationException` if a name is taken. If you assign
a new object to `daemon.Callbacks`, do so before you attach. `daemon.ScriptHost.GetStatus()` returns what `GET /scripts` does.

The packages use [PythonSharp](https://github.com/jchristn/PythonSharp),
[JavaScriptSharp](https://github.com/jchristn/JavaScriptSharp), and [Inception](https://github.com/jchristn/Inception) to run the scripts. `SwitchboardApplicationProxy` on its
own does not depend on them.

## What scripts cannot do

These need [.NET code in an embedding application](EMBEDDING.md):

- Change a stream as it passes, such as server-sent events one by one, or bodies too large for memory
- See WebSocket messages. A script can refuse the upgrade
- Handle TCP connections

An endpoint runs one script. To combine several steps, import one file from another, or use `#load` in C#.
