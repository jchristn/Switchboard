#!/usr/bin/env python3
"""Check that the management API documentation covers every route and model.

Sources of truth:
  * Routes: every `Routes.PreAuthentication.(Static|Parameter).Add(HttpMethod.X, basePath + "/path", ...)`
    call in src/Switchboard.Core/Services/ManagementService*.cs.
  * Models: every schema under `components.schemas` in the management OpenAPI document.

Checked against:
  * docs/REST_API.md: each route as `METHOD /_sb/v1.0/path` (code blocks, tables, or prose; a `{guid}` or `{id}`
    placeholder matches any placeholder), and each model name mentioned (in REST_API.md or a topic document it
    delegates to: ANALYTICS.md, POLICIES.md, CACHING.md, LOAD_BALANCING.md).
  * postman/Switchboard.postman_collection.json: one request per route (method and path, query ignored), a
    description on every folder, and a description on every request.
  * The management OpenAPI document: one operation per route, and no operation without a route.

Request bodies and examples (checked against the OpenAPI document's schemas, which describe what the server reads):
  * Every Postman request with a raw JSON body: the route's operation must have a request body schema, and every key
    must be a property of that schema with the exact spelling (the management API reads bodies case-sensitively, so
    a camelCase key is silently ignored), recursively through objects and arrays; enum values must be listed in the
    schema (exact spelling), and values must have the schema's type. Query parameters must be parameters of the
    operation.
  * docs/REST_API.md: a fenced JSON block right after a marker comment is checked the same way:
        <!-- body: POST /_sb/v1.0/routes -->     the request body of that route
        <!-- schema: OriginServerConfig -->       the named component schema (model and response examples)
    A JSON block whose lead-in names a request body ("Request body", "Body", "body:") must carry a marker.
  * Every document in docs/ and README.md: a request written as `METHOD /_sb/v1.0/path` followed by a JSON body in a
    code block, and every `curl ... -d '{...}'` to a /_sb/v1.0 route, are checked as that route's request body.
  Tolerated: keys starting with "_" (comments such as "_note", which the server ignores), "..." keys and values
  (elisions such as { "Identifier": "a", "...": "..." }), Postman {{variables}}
  (quoted or not), and placeholder strings ("<endpoint-guid>", "...", "…") in place of any value. JSON bodies may hold
  "[ ... ]" and "{ ... }" elisions and // comments. The settings file (sb.json) is read by a different deserializer
  and is not checked here.

The OpenAPI document is read from --openapi (a file path or URL). Without it, the script starts the server
(`dotnet run --project src/Switchboard.Server`, so build first) with a throwaway settings file in a temporary
directory, its management listener on --port (default 9150), fetches /openapi.json, and stops the process it
started. Pass --skip-openapi to check only REST_API.md and Postman.

Exit status: 0 when nothing is missing, 1 when there are gaps, 2 on a usage or startup error.

Usage:
  python3 scripts/check-api-docs.py                     # start the server and check everything
  python3 scripts/check-api-docs.py --openapi doc.json  # use a saved document
  python3 scripts/check-api-docs.py --skip-openapi      # documents and Postman only (bodies: JSON syntax and markers only)
  python3 scripts/check-api-docs.py --list              # print the routes and models found, then exit
"""

import argparse
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BASE = "/_sb/v1.0"
METHODS = ("GET", "POST", "PUT", "DELETE", "PATCH", "HEAD")

# The management OpenAPI document and Swagger UI are registered in a loop (always under the base path, and at
# the root paths too unless the gateway document uses them), not with a literal route, so they are added here
# when the source registers them. The OpenAPI document lists them at the root paths; both forms compare equal
# because the base path is stripped before comparing.
DOCUMENT_ROUTES = (("GET", "/openapi.json"), ("GET", "/swagger"))

# Routes served at the root of the management listener, outside the base path, at a configurable path (v7.4.0: the
# Prometheus scrape endpoint at Telemetry.Metrics.Prometheus.Path, default /metrics). Each is added when the source
# contains its marker; REST_API.md documents it as "METHOD /path" and Postman requests it as {{managementUrl}}/path.
ROOT_ROUTES = (("GET", "/metrics", "InitializePrometheusRoute"),)

# Topic documents REST_API.md delegates model details to.
MODEL_DOCS = ("REST_API.md", "ANALYTICS.md", "POLICIES.md", "CACHING.md", "LOAD_BALANCING.md")

ROUTE_RE = re.compile(
    r'Routes\.PreAuthentication\.(?:Static|Parameter)\.Add\(\s*HttpMethod\.([A-Z]+)\s*,\s*basePath\s*\+\s*"([^"]+)"')
DOC_ROUTE_RE = re.compile(r'\b(' + "|".join(METHODS) + r')\s+(?:`)?' + re.escape(BASE) + r'(/[A-Za-z0-9_\-/{}.]*)')


def normalize(path):
    """Collapse every {placeholder} to {} and drop a trailing slash."""
    path = re.sub(r"\{[^}]*\}", "{}", path)
    if len(path) > 1 and path.endswith("/"):
        path = path[:-1]
    return path


def source_routes():
    routes = set()
    pattern = os.path.join(ROOT, "src", "Switchboard.Core", "Services", "ManagementService*.cs")
    files = sorted(glob.glob(pattern))
    if not files:
        print("error: no ManagementService*.cs files under " + pattern, file=sys.stderr)
        sys.exit(2)
    for f in files:
        with open(f, encoding="utf-8") as fh:
            text = fh.read()
        for method, path in ROUTE_RE.findall(text):
            routes.add((method, normalize(path)))
        for method, path in DOCUMENT_ROUTES:
            if 'basePath + "' + path + '"' in text:
                routes.add((method, path))
        for method, path, marker in ROOT_ROUTES:
            if marker + "(" in text:
                routes.add((method, path))
    return routes


def doc_routes(md_text):
    found = set()
    # A code block line may list a second route after a slash-separated list such as "GET / PUT / DELETE";
    # the regular expression already finds every "METHOD /_sb/v1.0/..." occurrence on a line.
    for method, path in DOC_ROUTE_RE.findall(md_text):
        path = path.split("?")[0].rstrip(".,;:)`")
        found.add((method, normalize(path)))
    for method, path, _ in ROOT_ROUTES:
        if re.search(r'\b' + method + r'\s+`?' + re.escape(path) + r'(?![A-Za-z0-9_\-/{}.])', md_text):
            found.add((method, path))
    return found


def postman_walk(items, folder, out_requests, out_folders):
    for item in items:
        if "item" in item:
            out_folders.append((item.get("name", ""), bool(item.get("description"))))
            postman_walk(item["item"], item.get("name", ""), out_requests, out_folders)
        else:
            req = item.get("request", {})
            url = req.get("url", "")
            raw = url.get("raw", "") if isinstance(url, dict) else url
            path = raw.replace("{{baseUrl}}", "").replace("{{managementUrl}}", "").split("?")[0]
            path = re.sub(r"\{\{[^}]*\}\}", "{}", path)
            out_requests.append({
                "folder": folder,
                "name": item.get("name", ""),
                "method": req.get("method", ""),
                "path": normalize(path),
                "described": bool(req.get("description")),
            })


def postman_routes():
    path = os.path.join(ROOT, "postman", "Switchboard.postman_collection.json")
    with open(path, encoding="utf-8") as fh:
        collection = json.load(fh)
    requests = []
    folders = []
    postman_walk(collection.get("item", []), "", requests, folders)
    return requests, folders


def postman_bodies():
    """Every Postman request with its method, path, raw URL, query keys, and raw JSON body (or None)."""
    path = os.path.join(ROOT, "postman", "Switchboard.postman_collection.json")
    with open(path, encoding="utf-8") as fh:
        collection = json.load(fh)
    out = []

    def walk(items, folder):
        for item in items:
            if "item" in item:
                walk(item["item"], item.get("name", ""))
                continue
            req = item.get("request", {})
            url = req.get("url", "")
            raw = url.get("raw", "") if isinstance(url, dict) else url
            query = [q.get("key", "") for q in (url.get("query") or [])] if isinstance(url, dict) else []
            body = req.get("body") or {}
            text = body.get("raw") if body.get("mode") == "raw" else None
            language = ((body.get("options") or {}).get("raw") or {}).get("language")
            out.append({"where": "Postman " + folder + " > " + item.get("name", ""), "method": req.get("method", ""),
                        "raw": raw, "query": query, "body": text, "language": language})

    walk(collection.get("item", []), "")
    return out


# ---- Request body checks --------------------------------------------------------------------------------------

PLACEHOLDER_RE = re.compile(r"^(<[^>]*>|\.\.\.|…|.*\{\{[^}]*\}\}.*)$")
BODY_MARKER_RE = re.compile(r"<!--\s*body:\s*(" + "|".join(METHODS) + r")\s+(\S+)\s*-->")
SCHEMA_MARKER_RE = re.compile(r"<!--\s*schema:\s*([A-Za-z0-9_]+)\s*-->")
REQUEST_LINE_RE = re.compile(r"^\s*(" + "|".join(METHODS) + r")\s+(?:https?://[^/\s]+)?(" + re.escape(BASE) + r"/\S*)\s*$")
BODY_LEAD_IN_RE = re.compile(r"(request body|\bbody\b\s*(\(|:|\[)|^\*\*body)", re.IGNORECASE)


def lenient_json(text):
    """Parse a JSON example: // comments, '[ ... ]' and '{ ... }' elisions, and Postman {{variables}} are allowed."""
    t = re.sub(r'(?m)^\s*//.*$', "", text)
    t = re.sub(r'(?m)(?<=[\[{,\s])\s*//[^\n]*$', "", t)
    t = re.sub(r'\s//\s[^\n"]*$', "", t, flags=re.M)
    t = re.sub(r"\[\s*(\.\.\.|…)\s*\]", "[]", t)
    t = re.sub(r"\{\s*(\.\.\.|…)\s*\}", "{}", t)
    t = re.sub(r",\s*(\.\.\.|…)\s*(?=[}\]])", "", t)
    t = re.sub(r'(?m)^\s*(\.\.\.|…)\s*,?\s*$', "", t)
    t = re.sub(r'(?<!")\{\{[^}]*\}\}(?!")', '"{{variable}}"', t)
    t = re.sub(r",\s*([}\]])", r"\1", t)
    return json.loads(t)


class Schemas:
    def __init__(self, doc):
        self.doc = doc
        self.components = doc.get("components", {}).get("schemas", {})
        self.operations = []
        for path, item in doc.get("paths", {}).items():
            for method, op in item.items():
                if method.upper() not in METHODS:
                    continue
                stripped = path[len(BASE):] if path.startswith(BASE) else path
                self.operations.append((method.upper(), normalize(stripped), op))

    def operation(self, method, path):
        """The operation for a path with {placeholders} or concrete values; the match with the most literal segments wins."""
        segments = normalize(path).split("/")
        best = None
        best_literal = -1
        for m, p, op in self.operations:
            route = p.split("/")
            if m != method or len(route) != len(segments):
                continue
            if all(r == s or r == "{}" or s == "{}" for r, s in zip(route, segments)):
                literal = sum(1 for r in route if r != "{}")
                if literal > best_literal:
                    best, best_literal = op, literal
        return best

    def body_schema(self, op):
        content = ((op.get("requestBody") or {}).get("content") or {})
        media = content.get("application/json") or (list(content.values())[0] if content else None)
        return (media or {}).get("schema")

    def resolve(self, schema, depth=0):
        """Follow $ref and merge allOf (the nullable wrapper) into one schema."""
        if not isinstance(schema, dict) or depth > 20:
            return schema or {}
        if "$ref" in schema:
            name = schema["$ref"].rsplit("/", 1)[-1]
            merged = dict(self.resolve(self.components.get(name, {}), depth + 1))
            merged["x-name"] = name
            return merged
        if "allOf" in schema:
            merged = {k: v for k, v in schema.items() if k != "allOf"}
            props = {}
            for part in schema["allOf"]:
                r = self.resolve(part, depth + 1)
                for k, v in r.items():
                    if k == "properties":
                        props.update(v)
                    elif k not in merged:
                        merged[k] = v
            if props:
                merged["properties"] = props
            return merged
        return schema

    def check(self, value, schema, path, issues):
        s = self.resolve(schema)
        if isinstance(value, str) and PLACEHOLDER_RE.match(value):
            return
        if value is None:
            if s.get("type") and not s.get("nullable") and s.get("type") not in ("object", "array"):
                issues.append(path + ": null for a value that is not nullable (" + s.get("type") + ")")
            return
        if "enum" in s and not isinstance(value, (dict, list)):
            if value not in s["enum"]:
                close = [e for e in s["enum"] if isinstance(e, str) and isinstance(value, str) and e.lower() == value.lower()]
                hint = " (spelled " + close[0] + ")" if close else ""
                issues.append(path + ": " + json.dumps(value) + " is not one of " + ", ".join(json.dumps(e) for e in s["enum"]) + hint)
            return
        t = s.get("type")
        if t == "object" or (t is None and ("properties" in s or "additionalProperties" in s)):
            if not isinstance(value, dict):
                issues.append(path + ": expected an object, found " + type(value).__name__)
                return
            props = s.get("properties")
            extra = s.get("additionalProperties")
            if props is None and not isinstance(extra, dict):
                return  # an opaque object: any members
            props = props or {}
            lower = {k.lower(): k for k in props}
            for k, v in value.items():
                if k.startswith("_") or k in ("...", "…"):
                    continue
                if k in props:
                    self.check(v, props[k], path + "." + k, issues)
                elif isinstance(extra, dict):
                    self.check(v, extra, path + "." + k, issues)
                elif extra is True:
                    continue
                elif k.lower() in lower:
                    issues.append(path + "." + k + ": the server reads " + lower[k.lower()] + " (case-sensitive); this key is ignored")
                else:
                    issues.append(path + "." + k + ": " + (s.get("x-name") or "the schema") + " has no member " + k)
        elif t == "array":
            if not isinstance(value, list):
                issues.append(path + ": expected an array, found " + type(value).__name__)
                return
            for i, v in enumerate(value):
                self.check(v, s.get("items") or {}, path + "[" + str(i) + "]", issues)
        elif t == "string":
            if not isinstance(value, str):
                issues.append(path + ": expected a string, found " + json.dumps(value))
        elif t == "integer":
            if isinstance(value, bool) or not isinstance(value, int):
                issues.append(path + ": expected an integer, found " + json.dumps(value))
        elif t == "number":
            if isinstance(value, bool) or not isinstance(value, (int, float)):
                issues.append(path + ": expected a number, found " + json.dumps(value))
        elif t == "boolean":
            if not isinstance(value, bool):
                issues.append(path + ": expected true or false, found " + json.dumps(value))


def check_route_body(schemas, where, method, path, text, gaps):
    """Check one request body example against its route. schemas is None with --skip-openapi (syntax only)."""
    # A placeholder the server refuses on purpose, so that sending it unedited changes nothing (PUT /settings).
    if text.lstrip().startswith('[ "Replace this'):
        return
    try:
        value = lenient_json(text)
    except ValueError as e:
        gaps.append(where + ": request body is not valid JSON (" + str(e) + ")")
        return
    if schemas is None:
        return
    op = schemas.operation(method, path)
    if op is None:
        gaps.append(where + ": " + method + " " + BASE + path + " is not an operation of the OpenAPI document")
        return
    schema = schemas.body_schema(op)
    if schema is None:
        gaps.append(where + ": the OpenAPI document has no request body schema for " + method + " " + BASE + path)
        return
    issues = []
    schemas.check(value, schema, "$", issues)
    for i in issues:
        gaps.append(where + " (" + method + " " + BASE + path + "): " + i)


def fenced_blocks(text):
    """(start line number, language, lines) of every fenced code block."""
    lines = text.split("\n")
    i = 0
    previous_end = 0
    while i < len(lines):
        m = re.match(r"^\s*```\s*([A-Za-z0-9_+-]*)", lines[i])
        if m:
            j = i + 1
            while j < len(lines) and not re.match(r"^\s*```\s*$", lines[j]):
                j += 1
            # The lead-in: up to six lines before the block, never reaching into the previous block.
            yield i + 1, m.group(1).lower(), lines[i + 1:j], lines[max(previous_end, i - 6):i]
            previous_end = j + 1
            i = j
        i += 1


def doc_request_examples(name, text):
    """Request bodies in a document: METHOD /_sb/v1.0/... followed by JSON in a code block, and curl -d bodies."""
    out = []
    for line_no, lang, lines, _ in fenced_blocks(text):
        if lang in ("", "json", "jsonc", "http", "text"):
            k = 0
            while k < len(lines):
                m = REQUEST_LINE_RE.match(lines[k])
                if not m:
                    k += 1
                    continue
                body = []
                k2 = k + 1
                while k2 < len(lines) and not REQUEST_LINE_RE.match(lines[k2]):
                    if not body and re.match(r"^\s*[A-Za-z][A-Za-z-]*:\s", lines[k2]):
                        k2 += 1  # an HTTP header line
                        continue
                    if not body and not lines[k2].strip():
                        k2 += 1
                        continue
                    if body and not lines[k2].strip():
                        break
                    body.append(lines[k2])
                    k2 += 1
                text_body = "\n".join(body).strip()
                if text_body.startswith("{") or text_body.startswith("["):
                    out.append((name + ":" + str(line_no + 1 + k), m.group(1), m.group(2)[len(BASE):].split("?")[0], text_body))
                k = k2
        if lang in ("", "bash", "sh", "shell", "console", "powershell"):
            joined = "\n".join(lines).replace("\\\n", " ").replace("`\n", " ")
            for cmd in re.split(r"\n(?=\S)", joined):
                if "curl" not in cmd:
                    continue
                url = re.search(r"https?://[^\s'\"]+", cmd)
                data = re.search(r"(?:-d|--data(?:-raw|-binary)?)\s+'([^']*)'", cmd, re.S)
                if not url or not data:
                    continue
                method = re.search(r"(?:-X|--request)\s+([A-Z]+)", cmd)
                path = re.sub(r"^https?://[^/]+", "", url.group(0)).split("?")[0]
                if not path.startswith(BASE):
                    continue
                out.append((name + ":" + str(line_no + 1), method.group(1) if method else "POST", path[len(BASE):], data.group(1)))
    return out


def check_bodies(schemas, gaps):
    # Postman.
    for r in postman_bodies():
        path = r["raw"].replace("{{baseUrl}}", "").replace("{{managementUrl}}", "").split("?")[0]
        path = re.sub(r"\{\{[^}]*\}\}", "{}", path)
        if schemas is not None:
            op = schemas.operation(r["method"], path)
            if op is not None:
                names = set(p.get("name") for p in op.get("parameters", []) if p.get("in") == "query")
                for q in r["query"]:
                    if q and q not in names:
                        gaps.append(r["where"] + ": query parameter " + q + " is not a parameter of " + r["method"] + " " + BASE + path)
        if r["body"] is None or not r["body"].strip():
            continue
        if r["language"] != "json":
            gaps.append(r["where"] + ": raw body is not marked as JSON (body.options.raw.language)")
        check_route_body(schemas, r["where"], r["method"], path, r["body"], gaps)

    # REST_API.md markers.
    rest_path = os.path.join(ROOT, "docs", "REST_API.md")
    with open(rest_path, encoding="utf-8") as fh:
        rest_text = fh.read()
    for line_no, lang, lines, before in fenced_blocks(rest_text):
        if lang not in ("json", "jsonc"):
            continue
        where = "REST_API.md:" + str(line_no)
        lead = "\n".join(before)
        body_marker = BODY_MARKER_RE.findall(lead)
        schema_marker = SCHEMA_MARKER_RE.findall(lead)
        text = "\n".join(lines)
        if body_marker:
            method, path = body_marker[-1]
            if not path.startswith(BASE):
                gaps.append(where + ": body marker path must start with " + BASE)
                continue
            check_route_body(schemas, where, method, path[len(BASE):], text, gaps)
        elif schema_marker:
            try:
                value = lenient_json(text)
            except ValueError as e:
                gaps.append(where + ": example is not valid JSON (" + str(e) + ")")
                continue
            if schemas is None:
                continue
            name = schema_marker[-1]
            if name not in schemas.components:
                gaps.append(where + ": schema marker names " + name + ", which is not a component schema")
                continue
            issues = []
            schemas.check(value, {"$ref": "#/components/schemas/" + name}, "$", issues)
            for i in issues:
                gaps.append(where + " (" + name + "): " + i)
        else:
            nonblank = [l for l in before if l.strip() and not l.strip().startswith("```")]
            if nonblank and BODY_LEAD_IN_RE.search(nonblank[-1]):
                gaps.append(where + ": JSON block after '" + nonblank[-1].strip()[:60] + "' has no <!-- body: METHOD /path --> marker")

    # Request lines and curl bodies in every document.
    names = sorted(glob.glob(os.path.join(ROOT, "docs", "*.md"))) + [os.path.join(ROOT, "README.md")]
    for doc_path in names:
        with open(doc_path, encoding="utf-8") as fh:
            text = fh.read()
        for where, method, path, body in doc_request_examples(os.path.relpath(doc_path, ROOT), text):
            check_route_body(schemas, where, method, path, body, gaps)


def fetch(url):
    with urllib.request.urlopen(url, timeout=10) as resp:
        return resp.read().decode("utf-8")


def openapi_from_server(port):
    workdir = tempfile.mkdtemp(prefix="sb-apidocs-")
    settings = {
        "Logging": {"LogDirectory": os.path.join(workdir, "logs") + os.sep, "ConsoleLogging": False},
        "Database": {"Type": "Sqlite", "Filename": os.path.join(workdir, "sb.db")},
        "Management": {"Enable": True, "Hostname": "127.0.0.1", "Port": port, "Ssl": {"Enable": False},
                       "BasePath": BASE + "/", "AdminToken": "sbadmin", "RequireAuthentication": True},
        "Endpoints": [],
        "Origins": [],
        "Listeners": {"Http": [], "Tcp": []},
    }
    settings_path = os.path.join(workdir, "sb.json")
    with open(settings_path, "w", encoding="utf-8") as fh:
        json.dump(settings, fh)
    project = os.path.join(ROOT, "src", "Switchboard.Server")
    log_path = os.path.join(workdir, "server.log")
    log = open(log_path, "w", encoding="utf-8")
    proc = subprocess.Popen(
        ["dotnet", "run", "--no-build", "--project", project, "--", "--settings=" + settings_path],
        cwd=workdir, stdout=log, stderr=subprocess.STDOUT)
    try:
        url = "http://127.0.0.1:%d/openapi.json" % port
        deadline = time.time() + 90
        while time.time() < deadline:
            if proc.poll() is not None:
                break
            try:
                return fetch(url)
            except Exception:
                time.sleep(1)
        log.flush()
        with open(log_path, encoding="utf-8", errors="replace") as fh:
            tail = fh.read()[-2000:]
        print("error: the server did not serve " + url + " (build first with dotnet build src/Switchboard.sln)\n"
              + tail, file=sys.stderr)
        sys.exit(2)
    finally:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=15)
            except subprocess.TimeoutExpired:
                proc.kill()
        log.close()
        shutil.rmtree(workdir, ignore_errors=True)


def load_openapi(arg, port):
    if arg is None:
        text = openapi_from_server(port)
    elif arg.startswith("http://") or arg.startswith("https://"):
        text = fetch(arg)
    else:
        with open(arg, encoding="utf-8") as fh:
            text = fh.read()
    return json.loads(text)


def openapi_routes(doc):
    routes = set()
    for path, item in doc.get("paths", {}).items():
        for method in item:
            if method.upper() in METHODS:
                routes.add((method.upper(), normalize(path[len(BASE):] if path.startswith(BASE) else path)))
    return routes


def fmt(route):
    if any(route[0] == m and route[1] == p for m, p, _ in ROOT_ROUTES):
        return route[0].ljust(6) + " " + route[1]
    return route[0].ljust(6) + " " + BASE + route[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--openapi", help="management OpenAPI document: a file path or URL")
    parser.add_argument("--skip-openapi", action="store_true", help="do not check the OpenAPI document")
    parser.add_argument("--port", type=int, default=9150, help="management port for the server this script starts")
    parser.add_argument("--list", action="store_true", help="print the routes (and models) found, then exit")
    args = parser.parse_args()

    routes = source_routes()
    doc = None
    if not args.skip_openapi:
        doc = load_openapi(args.openapi, args.port)

    if args.list:
        for r in sorted(routes, key=lambda x: (x[1], x[0])):
            print(fmt(r))
        if doc is not None:
            for name in sorted(doc.get("components", {}).get("schemas", {})):
                print("model " + name)
        return 0

    gaps = []

    with open(os.path.join(ROOT, "docs", "REST_API.md"), encoding="utf-8") as fh:
        rest_text = fh.read()
    documented = doc_routes(rest_text)
    for r in sorted(routes - documented, key=lambda x: (x[1], x[0])):
        gaps.append("REST_API.md is missing route " + fmt(r))
    for r in sorted(documented - routes, key=lambda x: (x[1], x[0])):
        gaps.append("REST_API.md documents a route the service does not register: " + fmt(r))

    requests, folders = postman_routes()
    in_postman = set((r["method"], r["path"]) for r in requests)
    for r in sorted(routes - in_postman, key=lambda x: (x[1], x[0])):
        gaps.append("Postman is missing route " + fmt(r))
    for r in sorted(in_postman - routes, key=lambda x: (x[1], x[0])):
        gaps.append("Postman has a request for a route the service does not register: " + fmt(r))
    for name, described in folders:
        if not described:
            gaps.append("Postman folder has no description: " + name)
    for r in requests:
        if not r["described"]:
            gaps.append("Postman request has no description: " + r["folder"] + " > " + r["name"])

    if doc is not None:
        in_openapi = openapi_routes(doc)
        for r in sorted(routes - in_openapi, key=lambda x: (x[1], x[0])):
            gaps.append("OpenAPI document is missing route " + fmt(r))
        for r in sorted(in_openapi - routes, key=lambda x: (x[1], x[0])):
            gaps.append("OpenAPI document has an operation the service does not register: " + fmt(r))

        model_text = ""
        for name in MODEL_DOCS:
            p = os.path.join(ROOT, "docs", name)
            if os.path.exists(p):
                with open(p, encoding="utf-8") as fh:
                    model_text += fh.read() + "\n"
        def named(model):
            return re.search(r"(?<![A-Za-z0-9_])" + re.escape(model) + r"(?![A-Za-z0-9_])", model_text) is not None

        for name in sorted(doc.get("components", {}).get("schemas", {})):
            # EnumerationResult<T> envelopes are registered as TEnumerationResult; REST_API.md documents the
            # envelope once and names T at each collection route.
            if name.endswith("EnumerationResult") and len(name) > len("EnumerationResult"):
                if named(name[:-len("EnumerationResult")]):
                    continue
            if not named(name):
                gaps.append("No document names model " + name)

    check_bodies(Schemas(doc) if doc is not None else None, gaps)

    for g in gaps:
        print(g)
    print("%d routes, %d gaps" % (len(routes), len(gaps)))
    return 1 if gaps else 0


if __name__ == "__main__":
    sys.exit(main())
