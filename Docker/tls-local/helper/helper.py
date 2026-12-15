# Helper services for the local automatic TLS setup (Docker/tls-local). Not part of Switchboard.
#
# ROLE=origin   A demo origin on :8080 that echoes the request as JSON.
# ROLE=helper   Two small services:
#   :8000  the on-demand TLS ask URL: GET /ask?domain=<name> answers 200 to allow and 403 to refuse.
#          Names whose first label starts with "denied" are refused; so is every name in DENY (comma-separated).
#   :8001  a DNS-01 webhook (lego "httpreq" format, what Acme.Dns.Webhook sends): POST /present and /cleanup with
#          {"fqdn": "_acme-challenge.x.", "value": "..."}, passed on to pebble-challtestsrv's set-txt and clear-txt.
import json, os, threading, urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs

ROLE = os.environ.get("ROLE", "origin")
NAME = os.environ.get("NAME", "origin")
CHALLTESTSRV = os.environ.get("CHALLTESTSRV", "http://challtestsrv:8055")
DENY = {n.strip().lower() for n in os.environ.get("DENY", "").split(",") if n.strip()}


def send(handler, code, body):
    data = json.dumps(body, indent=2).encode()
    handler.send_response(code)
    handler.send_header("Content-Type", "application/json")
    handler.send_header("Content-Length", str(len(data)))
    handler.end_headers()
    if handler.command != "HEAD":
        handler.wfile.write(data)


class Origin(BaseHTTPRequestHandler):
    def handle_any(self):
        n = int(self.headers.get("Content-Length") or 0)
        if n:
            self.rfile.read(n)
        send(self, 200, {"origin": NAME, "method": self.command, "path": self.path, "host": self.headers.get("Host")})
    do_GET = do_POST = do_PUT = do_DELETE = do_PATCH = do_HEAD = handle_any

    def log_message(self, *a):
        pass


class Ask(BaseHTTPRequestHandler):
    def do_GET(self):
        url = urlparse(self.path)
        domain = (parse_qs(url.query).get("domain") or [""])[0].strip().lower()
        allowed = url.path == "/ask" and domain != "" and not domain.split(".")[0].startswith("denied") and domain not in DENY
        print(("allow " if allowed else "refuse ") + domain, flush=True)
        send(self, 200 if allowed else 403, {"domain": domain, "allowed": allowed})

    def log_message(self, *a):
        pass


class Webhook(BaseHTTPRequestHandler):
    def do_POST(self):
        n = int(self.headers.get("Content-Length") or 0)
        body = json.loads(self.rfile.read(n) or b"{}")
        fqdn = body.get("fqdn", "")
        if self.path.rstrip("/") == "/present":
            target, payload = "/set-txt", {"host": fqdn, "value": body.get("value", "")}
        elif self.path.rstrip("/") == "/cleanup":
            target, payload = "/clear-txt", {"host": fqdn}
        else:
            return send(self, 404, {"error": "use /present or /cleanup"})
        req = urllib.request.Request(CHALLTESTSRV + target, data=json.dumps(payload).encode(), method="POST",
                                     headers={"Content-Type": "application/json"})
        try:
            urllib.request.urlopen(req, timeout=5).read()
        except Exception as e:  # report the failure to Switchboard, which retries the order later
            print("webhook " + self.path + " " + fqdn + " failed: " + str(e), flush=True)
            return send(self, 502, {"error": str(e)})
        print("webhook " + self.path + " " + fqdn, flush=True)
        send(self, 200, {"ok": True})

    def log_message(self, *a):
        pass


if ROLE == "helper":
    threading.Thread(target=ThreadingHTTPServer(("0.0.0.0", 8001), Webhook).serve_forever, daemon=True).start()
    ThreadingHTTPServer(("0.0.0.0", 8000), Ask).serve_forever()
else:
    ThreadingHTTPServer(("0.0.0.0", 8080), Origin).serve_forever()
