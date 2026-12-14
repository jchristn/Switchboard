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

The OpenAPI document is read from --openapi (a file path or URL). Without it, the script starts the server
(`dotnet run --project src/Switchboard.Server`, so build first) with a throwaway settings file in a temporary
directory, its management listener on --port (default 9150), fetches /openapi.json, and stops the process it
started. Pass --skip-openapi to check only REST_API.md and Postman.

Exit status: 0 when nothing is missing, 1 when there are gaps, 2 on a usage or startup error.

Usage:
  python3 scripts/check-api-docs.py                     # start the server and check everything
  python3 scripts/check-api-docs.py --openapi doc.json  # use a saved document
  python3 scripts/check-api-docs.py --skip-openapi      # documents and Postman only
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

    for g in gaps:
        print(g)
    print("%d routes, %d gaps" % (len(routes), len(gaps)))
    return 1 if gaps else 0


if __name__ == "__main__":
    sys.exit(main())
