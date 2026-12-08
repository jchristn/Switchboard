"""
Smoke and load tests for PepperX behind Switchboard (V7_PLAN.md R3, PepperX HA_PLAN.md H-05).

  pip install -r requirements.txt
  python smoke.py smoke                    # every surface once, with 1 GiB S3 uploads
  python smoke.py smoke --s3-mib 64        # smaller S3 objects
  python smoke.py load --seconds 120       # every surface in a loop; prints failures per surface
  python smoke.py client-list              # RESP CLIENT LIST as seen by the node behind Switchboard

Host and ports default to the compose file's defaults (localhost, PepperX's port layout); override with
--host and the --*-port options, or the PEPPERX_HA_* variables compose reads.
"""

import argparse
import asyncio
import hashlib
import json
import os
import socket
import sys
import threading
import time
import uuid

import boto3
import redis
import requests
import websockets
from boto3.s3.transfer import TransferConfig
from botocore.config import Config


def env_port(name, default):
    return int(os.environ.get(name, default))


def parse_args():
    p = argparse.ArgumentParser(description="PepperX through Switchboard smoke and load tests")
    p.add_argument("mode", choices=["smoke", "load", "client-list"])
    p.add_argument("--host", default=os.environ.get("PEPPERX_HA_HOST", "127.0.0.1"))
    p.add_argument("--rest-port", type=int, default=env_port("PEPPERX_HA_REST_PORT", 8000))
    p.add_argument("--s3-port", type=int, default=env_port("PEPPERX_HA_S3_PORT", 8001))
    p.add_argument("--ws-port", type=int, default=env_port("PEPPERX_HA_WS_PORT", 8002))
    p.add_argument("--mcp-http-port", type=int, default=env_port("PEPPERX_HA_MCP_HTTP_PORT", 8003))
    p.add_argument("--mcp-tcp-port", type=int, default=env_port("PEPPERX_HA_MCP_TCP_PORT", 8004))
    p.add_argument("--resp-port", type=int, default=env_port("PEPPERX_HA_RESP_PORT", 6379))
    p.add_argument("--s3-mib", type=int, default=1024,
                   help="multipart and REST single-PUT object size in MiB (smoke)")
    p.add_argument("--s3-single-mib", type=int, default=128,
                   help="S3 single PutObject size in MiB; PepperX v0.2.0 refuses more than 128 (smoke)")
    p.add_argument("--seconds", type=int, default=60, help="load duration")
    p.add_argument("--json", default=None, help="write results as JSON to this file")
    return p.parse_args()


class Results:
    def __init__(self):
        self.lock = threading.Lock()
        self.ok = {}
        self.fail = {}
        self.errors = {}
        self.origins = {}
        self.events = []

    def record(self, surface, success, detail=None, origin=None):
        with self.lock:
            if success:
                self.ok[surface] = self.ok.get(surface, 0) + 1
            else:
                self.fail[surface] = self.fail.get(surface, 0) + 1
                self.errors.setdefault(surface, [])
                if len(self.errors[surface]) < 20:
                    self.errors[surface].append(f"{time.strftime('%H:%M:%S')} {detail}")
            if origin:
                key = f"{surface}:{origin}"
                self.origins[key] = self.origins.get(key, 0) + 1

    def event(self, text):
        with self.lock:
            self.events.append(f"{time.strftime('%H:%M:%S')} {text}")
        print(f"  [{time.strftime('%H:%M:%S')}] {text}", flush=True)

    def summary(self):
        surfaces = sorted(set(self.ok) | set(self.fail))
        out = {"surfaces": {}, "origins": self.origins, "events": self.events}
        for s in surfaces:
            out["surfaces"][s] = {"ok": self.ok.get(s, 0), "fail": self.fail.get(s, 0),
                                  "errors": self.errors.get(s, [])}
        return out


# ------------------------------------------------------------------------------------------------- REST

def rest_crud(a, session, container):
    base = f"http://{a.host}:{a.rest_port}/v1.0"
    key = f"k-{uuid.uuid4().hex[:8]}"
    body = os.urandom(4096)
    r = session.put(f"{base}/containers/{container}/object", params={"key": key}, data=body,
                    headers={"Content-Type": "application/octet-stream"}, timeout=30)
    if r.status_code not in (200, 201):
        return False, f"PUT object {r.status_code} {r.text[:200]}", r.headers.get("x-sb-origin-id")
    r = session.get(f"{base}/containers/{container}/object", params={"key": key}, timeout=30)
    if r.status_code != 200 or r.content != body:
        return False, f"GET object {r.status_code} len={len(r.content)}", r.headers.get("x-sb-origin-id")
    r = session.head(f"{base}/containers/{container}/object", params={"key": key}, timeout=30)
    if r.status_code != 200:
        return False, f"HEAD object {r.status_code}", r.headers.get("x-sb-origin-id")
    r = session.delete(f"{base}/containers/{container}/object", params={"key": key}, timeout=30)
    if r.status_code not in (200, 204):
        return False, f"DELETE object {r.status_code} {r.text[:200]}", r.headers.get("x-sb-origin-id")
    return True, None, r.headers.get("x-sb-origin-id")


def rest_container(a, session, name, create):
    base = f"http://{a.host}:{a.rest_port}/v1.0/containers"
    if create:
        r = session.put(base, json={"Name": name}, timeout=30)
        return r.status_code in (200, 201, 409), f"create container {r.status_code} {r.text[:200]}"
    r = session.delete(f"{base}/{name}", params={"force": "true"}, timeout=60)
    return r.status_code in (200, 204, 404), f"delete container {r.status_code} {r.text[:200]}"


# --------------------------------------------------------------------------------------------------- S3

def s3_client(a):
    return boto3.client(
        "s3", endpoint_url=f"http://{a.host}:{a.s3_port}", region_name="us-west-1",
        aws_access_key_id="pepperx", aws_secret_access_key="pepperx",
        config=Config(s3={"addressing_style": "path"}, retries={"max_attempts": 1},
                      request_checksum_calculation="when_required",
                      response_checksum_validation="when_required",
                      read_timeout=600, connect_timeout=10))


def make_file(path, mib):
    if os.path.exists(path) and os.path.getsize(path) == mib * 1024 * 1024:
        pass
    else:
        with open(path, "wb") as f:
            chunk = os.urandom(1024 * 1024)
            for i in range(mib):
                f.write(hashlib.sha256(chunk + i.to_bytes(4, "big")).digest() * 32768)
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(8 * 1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def s3_download_sha(s3, bucket, key):
    obj = s3.get_object(Bucket=bucket, Key=key)
    h = hashlib.sha256()
    n = 0
    for block in obj["Body"].iter_chunks(8 * 1024 * 1024):
        h.update(block)
        n += len(block)
    return h.hexdigest(), n


def s3_large(a, res, bucket, path, digest, single_path, single_digest):
    s3 = s3_client(a)
    size = os.path.getsize(path)
    # Single PutObject. PepperX v0.2.0 refuses one larger than 128 MiB (EntityTooLarge, the S3Server library's
    # default MaxPutObjectSize), so its size is --s3-single-mib.
    single_size = os.path.getsize(single_path)
    t = time.time()
    try:
        with open(single_path, "rb") as f:
            s3.put_object(Bucket=bucket, Key="single.bin", Body=f, ContentLength=single_size)
        got, n = s3_download_sha(s3, bucket, "single.bin")
        ok = got == single_digest and n == single_size
        res.record("s3-single", ok, None if ok else f"sha mismatch n={n}")
        res.event(f"S3 single PUT+GET {single_size / 1048576:.0f} MiB: {'ok' if ok else 'FAIL'} in {time.time() - t:.1f}s")
        s3.delete_object(Bucket=bucket, Key="single.bin")
    except Exception as e:
        res.record("s3-single", False, repr(e)[:300])
        res.event(f"S3 single FAIL {e!r}"[:300])
    # Multipart upload, 64 MiB parts.
    t = time.time()
    try:
        cfg = TransferConfig(multipart_threshold=64 * 1048576, multipart_chunksize=64 * 1048576,
                             max_concurrency=4, use_threads=True)
        s3.upload_file(path, bucket, "multipart.bin", Config=cfg)
        got, n = s3_download_sha(s3, bucket, "multipart.bin")
        ok = got == digest and n == size
        res.record("s3-multipart", ok, None if ok else f"sha mismatch n={n}")
        res.event(f"S3 multipart ({max(1, size // (64 * 1048576))} parts) + GET {size / 1048576:.0f} MiB: "
                  f"{'ok' if ok else 'FAIL'} in {time.time() - t:.1f}s")
        s3.delete_object(Bucket=bucket, Key="multipart.bin")
    except Exception as e:
        res.record("s3-multipart", False, repr(e)[:300])
        res.event(f"S3 multipart FAIL {e!r}"[:300])


def rest_large(a, res, container, path, digest):
    # Single REST PUT of the whole object (streamed), then GET.
    base = f"http://{a.host}:{a.rest_port}/v1.0/containers/{container}/object"
    size = os.path.getsize(path)
    t = time.time()
    try:
        with open(path, "rb") as f:
            r = requests.put(base, params={"key": "large.bin"}, data=f, timeout=600,
                             headers={"Content-Type": "application/octet-stream", "Content-Length": str(size)})
        if r.status_code not in (200, 201):
            raise RuntimeError(f"PUT {r.status_code} {r.text[:200]}")
        h = hashlib.sha256()
        n = 0
        with requests.get(base, params={"key": "large.bin"}, stream=True, timeout=600) as g:
            for block in g.iter_content(8 * 1048576):
                h.update(block)
                n += len(block)
        ok = h.hexdigest() == digest and n == size
        res.record("rest-single-large", ok, None if ok else f"sha mismatch n={n}")
        res.event(f"REST single PUT+GET {size / 1048576:.0f} MiB: {'ok' if ok else 'FAIL'} in {time.time() - t:.1f}s")
        requests.delete(base, params={"key": "large.bin"}, timeout=60)
    except Exception as e:
        res.record("rest-single-large", False, repr(e)[:300])
        res.event(f"REST single large FAIL {e!r}"[:300])


def s3_small(a, s3, bucket):
    key = f"small-{uuid.uuid4().hex[:8]}"
    body = os.urandom(16384)
    s3.put_object(Bucket=bucket, Key=key, Body=body)
    got = s3.get_object(Bucket=bucket, Key=key)
    origin = got["ResponseMetadata"]["HTTPHeaders"].get("x-sb-origin-id")
    data = got["Body"].read()
    s3.delete_object(Bucket=bucket, Key=key)
    return data == body, origin


# ----------------------------------------------------------------------------------------------- WebSocket

async def ws_round_trip(a, container, ops=3):
    async with websockets.connect(f"ws://{a.host}:{a.ws_port}/", open_timeout=10, max_size=None) as ws:
        for i in range(ops):
            rid = uuid.uuid4().hex
            await ws.send(json.dumps({"RequestId": rid, "Operation": "ObjectWrite", "Container": container,
                                      "Key": f"ws-{rid}", "Body": {"ContentType": "text/plain",
                                                                   "DataBase64": "aGVsbG8="}}))
            reply = await ws_wait(ws, rid)
            if not reply.get("Success", reply.get("StatusCode", 200) < 300):
                return False, f"write: {json.dumps(reply)[:200]}"
            rid2 = uuid.uuid4().hex
            await ws.send(json.dumps({"RequestId": rid2, "Operation": "ObjectRead", "Container": container,
                                      "Key": f"ws-{rid}"}))
            reply = await ws_wait(ws, rid2)
            if "aGVsbG8=" not in json.dumps(reply) and "hello" not in json.dumps(reply):
                return False, f"read: {json.dumps(reply)[:200]}"
        return True, None


async def ws_wait(ws, rid):
    while True:
        msg = json.loads(await asyncio.wait_for(ws.recv(), timeout=15))
        if msg.get("RequestId") == rid:
            return msg


# ----------------------------------------------------------------------------------------------- MCP HTTP

def mcp_parse(r):
    ctype = r.headers.get("Content-Type", "")
    if "text/event-stream" in ctype:
        for line in r.text.splitlines():
            if line.startswith("data:"):
                return json.loads(line[5:].strip())
        return None
    return r.json() if r.text else None


def mcp_http(a, session, container):
    url = f"http://{a.host}:{a.mcp_http_port}/mcp"
    hdr = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream"}
    r = session.post(url, headers=hdr, timeout=30, json={
        "jsonrpc": "2.0", "id": 1, "method": "initialize",
        "params": {"protocolVersion": "2025-03-26", "capabilities": {},
                   "clientInfo": {"name": "r3-smoke", "version": "1.0"}}})
    sid = r.headers.get("MCP-Session-Id")
    first = r.headers.get("x-sb-origin-id")
    if r.status_code != 200 or not sid:
        return False, f"initialize {r.status_code} {r.text[:200]}", first
    hdr["MCP-Session-Id"] = sid
    session.post(url, headers=hdr, timeout=30, json={"jsonrpc": "2.0", "method": "notifications/initialized"})
    origins = {first}
    for i in range(3):
        r = session.post(url, headers=hdr, timeout=30, json={
            "jsonrpc": "2.0", "id": 2 + i, "method": "tools/call",
            "params": {"name": "pepperx_object_write",
                       "arguments": {"container": container, "key": f"mcp-{uuid.uuid4().hex[:8]}",
                                     "dataBase64": "aGVsbG8gZnJvbSBNQ1A=", "contentType": "text/plain"}}})
        origins.add(r.headers.get("x-sb-origin-id"))
        body = mcp_parse(r) if r.status_code == 200 else None
        if r.status_code != 200 or body is None or "error" in body or body.get("result", {}).get("isError"):
            return False, f"tools/call {r.status_code} {r.text[:200]}", first
    if len(origins) != 1:
        return False, f"session moved between origins {origins}", first
    return True, None, first


# ------------------------------------------------------------------------------------------------ MCP TCP

class McpTcp:
    def __init__(self, host, port):
        self.sock = socket.create_connection((host, port), timeout=15)
        self.buf = b""
        self.next_id = 1

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass

    def send(self, obj):
        data = json.dumps(obj).encode()
        self.sock.sendall(f"Content-Length: {len(data)}\r\n\r\n".encode() + data)

    def recv(self):
        while b"\r\n\r\n" not in self.buf:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise ConnectionError("closed")
            self.buf += chunk
        head, rest = self.buf.split(b"\r\n\r\n", 1)
        length = int([h.split(b":")[1] for h in head.split(b"\r\n") if h.lower().startswith(b"content-length")][0])
        while len(rest) < length:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise ConnectionError("closed")
            rest += chunk
        self.buf = rest[length:]
        return json.loads(rest[:length])

    def call(self, method, params=None):
        rid = self.next_id
        self.next_id += 1
        self.send({"jsonrpc": "2.0", "id": rid, "method": method, "params": params or {}})
        while True:
            msg = self.recv()
            if msg.get("id") == rid:
                return msg

    def initialize(self):
        r = self.call("initialize", {"protocolVersion": "2025-03-26", "capabilities": {},
                                     "clientInfo": {"name": "r3-smoke", "version": "1.0"}})
        self.send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        return r

    def write(self, container):
        r = self.call("tools/call", {"name": "pepperx_object_write",
                                     "arguments": {"container": container, "key": f"tcp-{uuid.uuid4().hex[:8]}",
                                                   "dataBase64": "aGVsbG8=", "contentType": "text/plain"}})
        return "error" not in r and not r.get("result", {}).get("isError"), r


# --------------------------------------------------------------------------------------------------- RESP

def resp_client(a):
    return redis.Redis(host=a.host, port=a.resp_port, socket_timeout=15, socket_connect_timeout=10)


def resp_smoke(a, res):
    r1 = resp_client(a)
    r2 = resp_client(a)
    try:
        key = f"r3:{uuid.uuid4().hex[:8]}"
        r1.set(key, "value-1")
        ok = r2.get(key) == b"value-1"
        res.record("resp-set-get", ok, None if ok else "GET mismatch")
        # SUBSCRIBE on one connection, PUBLISH on another (LeastConnections puts them on different nodes).
        sub = r1.pubsub()
        chan = f"r3-chan-{uuid.uuid4().hex[:6]}"
        sub.subscribe(chan)
        first = sub.get_message(timeout=5)
        time.sleep(0.5)
        receivers = r2.publish(chan, "hello")
        got = None
        deadline = time.time() + 10
        while time.time() < deadline:
            m = sub.get_message(timeout=1)
            if m and m.get("type") == "message":
                got = m["data"]
                break
        ok = got == b"hello"
        res.record("resp-subscribe", ok, None if ok else f"no message (subscribe={first}, receivers={receivers})")
        sub.close()
        # BLPOP on one connection, LPUSH on the other.
        lst = f"r3:list:{uuid.uuid4().hex[:6]}"
        out = {}

        def waiter():
            c = resp_client(a)
            try:
                out["v"] = c.blpop([lst], timeout=10)
            except Exception as e:
                out["e"] = repr(e)
            finally:
                c.close()

        t = threading.Thread(target=waiter)
        t.start()
        time.sleep(1.0)
        r2.lpush(lst, "job-1")
        t.join(15)
        ok = out.get("v") == (lst.encode(), b"job-1")
        res.record("resp-blpop", ok, None if ok else f"BLPOP got {out}")
    finally:
        r1.close()
        r2.close()


def client_list(a):
    c = resp_client(a)
    try:
        info = c.execute_command("CLIENT", "INFO")
        lst = c.execute_command("CLIENT", "LIST")
        print("CLIENT INFO:", info.decode() if isinstance(info, bytes) else info)
        print("CLIENT LIST:")
        print(lst.decode() if isinstance(lst, bytes) else lst)
    finally:
        c.close()


# ----------------------------------------------------------------------------------------------- smoke mode

def run_smoke(a):
    res = Results()
    session = requests.Session()
    container = f"r3smoke{uuid.uuid4().hex[:6]}"
    ok, detail = rest_container(a, session, container, True)
    res.record("rest-crud", ok, detail)
    for _ in range(4):
        ok, detail, origin = rest_crud(a, session, container)
        res.record("rest-crud", ok, detail, origin)
    res.event(f"REST CRUD: {res.ok.get('rest-crud', 0)} ok, {res.fail.get('rest-crud', 0)} failed")

    for _ in range(2):
        ok, detail = asyncio.run(ws_round_trip(a, container))
        res.record("ws", ok, detail)
    res.event(f"WebSocket round trips: {res.ok.get('ws', 0)} ok, {res.fail.get('ws', 0)} failed")

    for _ in range(4):
        ok, detail, origin = mcp_http(a, requests.Session(), container)
        res.record("mcp-http", ok, detail, origin)
    res.event(f"MCP HTTP initialize + tools/call: {res.ok.get('mcp-http', 0)} ok, {res.fail.get('mcp-http', 0)} failed")

    try:
        m = McpTcp(a.host, a.mcp_tcp_port)
        init = m.initialize()
        ok = "result" in init
        if ok:
            ok, r = m.write(container)
        res.record("mcp-tcp", ok, None if ok else json.dumps(init)[:200])
        tl = m.call("tools/list")
        res.event(f"MCP TCP initialize + tools/call: {'ok' if ok else 'FAIL'}; tools/list "
                  f"{len(tl.get('result', {}).get('tools', []))} tools")
        m.close()
    except Exception as e:
        res.record("mcp-tcp", False, repr(e))

    resp_smoke(a, res)
    res.event("RESP: " + ", ".join(f"{k} {'ok' if res.fail.get(k, 0) == 0 else 'FAIL'}"
                                   for k in ("resp-set-get", "resp-subscribe", "resp-blpop")))

    bucket = f"r3bucket{uuid.uuid4().hex[:6]}"
    s3 = s3_client(a)
    s3.create_bucket(Bucket=bucket)
    ok, origin = s3_small(a, s3, bucket)
    res.record("s3-small", ok, None, origin)
    if a.s3_mib > 0:
        path = os.path.join(os.environ.get("TMPDIR", "/tmp"), f"r3-s3-{a.s3_mib}mib.bin")
        res.event(f"preparing {a.s3_mib} MiB test file {path}")
        digest = make_file(path, a.s3_mib)
        single_mib = min(a.s3_single_mib, a.s3_mib)
        single_path = os.path.join(os.environ.get("TMPDIR", "/tmp"), f"r3-s3-{single_mib}mib.bin")
        single_digest = make_file(single_path, single_mib)
        s3_large(a, res, bucket, path, digest, single_path, single_digest)
        rest_large(a, res, container, path, digest)
    rest_container(a, session, bucket, False)
    rest_container(a, session, container, False)
    return res


# ------------------------------------------------------------------------------------------------ load mode

def run_load(a):
    res = Results()
    stop = threading.Event()
    container = f"r3load{uuid.uuid4().hex[:6]}"
    rest_container(a, requests.Session(), container, True)
    bucket = f"r3loadbucket{uuid.uuid4().hex[:6]}"
    s3_client(a).create_bucket(Bucket=bucket)

    def loop(name, fn, pause=0.05):
        while not stop.is_set():
            try:
                fn()
            except Exception as e:
                res.record(name, False, repr(e)[:300])
            time.sleep(pause)

    def rest_fn(session=requests.Session()):
        ok, detail, origin = rest_crud(a, session, container)
        res.record("rest-crud", ok, detail, origin)

    s3c = s3_client(a)

    def s3_fn():
        ok, origin = s3_small(a, s3c, bucket)
        res.record("s3-small", ok, None if ok else "body mismatch", origin)

    def ws_fn():
        ok, detail = asyncio.run(ws_round_trip(a, container, ops=1))
        res.record("ws", ok, detail)

    def mcp_fn():
        ok, detail, origin = mcp_http(a, requests.Session(), container)
        res.record("mcp-http", ok, detail, origin)

    # Long-lived TCP clients: they keep one connection, report when it drops, and reconnect.
    def mcp_tcp_loop():
        conn = None
        while not stop.is_set():
            try:
                if conn is None:
                    conn = McpTcp(a.host, a.mcp_tcp_port)
                    conn.initialize()
                    res.event("mcp-tcp connected")
                ok, r = conn.write(container)
                res.record("mcp-tcp", ok, None if ok else json.dumps(r)[:200])
            except Exception as e:
                res.record("mcp-tcp-disconnect", False, repr(e)[:200])
                res.event(f"mcp-tcp connection lost ({type(e).__name__}); reconnecting")
                if conn:
                    conn.close()
                conn = None
                time.sleep(0.5)
            time.sleep(0.1)

    def resp_loop():
        c = None
        while not stop.is_set():
            try:
                if c is None:
                    c = redis.Redis(host=a.host, port=a.resp_port, socket_timeout=10, socket_connect_timeout=5,
                                    retry_on_timeout=False)
                    laddr = dict(x.split("=", 1) for x in c.execute_command("CLIENT", "INFO").decode().split()
                                 if "=" in x).get("laddr")
                    res.event(f"resp connected (node {laddr})")
                key = f"r3:load:{uuid.uuid4().hex[:6]}"
                c.set(key, "v")
                res.record("resp-set-get", c.get(key) == b"v", "mismatch")
            except Exception as e:
                res.record("resp-disconnect", False, repr(e)[:200])
                res.event(f"resp connection lost ({type(e).__name__}); reconnecting")
                c = None
                time.sleep(0.5)
            time.sleep(0.1)

    def subscriber_loop():
        while not stop.is_set():
            c = None
            try:
                c = redis.Redis(host=a.host, port=a.resp_port, socket_timeout=None, socket_connect_timeout=5)
                p = c.pubsub()
                p.subscribe("r3-load-chan")
                res.event("subscriber connected")
                while not stop.is_set():
                    m = p.get_message(timeout=1)
                    if m and m["type"] == "message":
                        res.record("resp-subscribe", True)
            except Exception as e:
                res.record("resp-subscriber-disconnect", False, repr(e)[:200])
                res.event(f"subscriber lost ({type(e).__name__}); resubscribing")
                time.sleep(0.5)
            finally:
                if c:
                    c.close()

    def publisher_loop():
        c = None
        while not stop.is_set():
            try:
                if c is None:
                    c = redis.Redis(host=a.host, port=a.resp_port, socket_timeout=10, socket_connect_timeout=5)
                c.publish("r3-load-chan", "tick")
            except Exception:
                c = None
                time.sleep(0.5)
            time.sleep(0.5)

    def blpop_loop():
        c = None
        while not stop.is_set():
            try:
                if c is None:
                    c = redis.Redis(host=a.host, port=a.resp_port, socket_timeout=20, socket_connect_timeout=5)
                    p = redis.Redis(host=a.host, port=a.resp_port, socket_timeout=10, socket_connect_timeout=5)
                lst = f"r3:q:{uuid.uuid4().hex[:6]}"
                threading.Timer(0.3, lambda: p.lpush(lst, "x")).start()
                v = c.blpop([lst], timeout=10)
                res.record("resp-blpop", v == (lst.encode(), b"x"), f"got {v}")
            except Exception as e:
                res.record("resp-blpop-disconnect", False, repr(e)[:200])
                res.event(f"blpop connection lost ({type(e).__name__}); reconnecting")
                c = None
                time.sleep(0.5)

    threads = [threading.Thread(target=loop, args=("rest-crud", rest_fn), daemon=True),
               threading.Thread(target=loop, args=("rest-crud", rest_fn), daemon=True),
               threading.Thread(target=loop, args=("s3-small", s3_fn), daemon=True),
               threading.Thread(target=loop, args=("ws", ws_fn, 0.2), daemon=True),
               threading.Thread(target=loop, args=("mcp-http", mcp_fn, 0.2), daemon=True),
               threading.Thread(target=mcp_tcp_loop, daemon=True),
               threading.Thread(target=resp_loop, daemon=True),
               threading.Thread(target=subscriber_loop, daemon=True),
               threading.Thread(target=publisher_loop, daemon=True),
               threading.Thread(target=blpop_loop, daemon=True)]
    for t in threads:
        t.start()
    end = time.time() + a.seconds
    while time.time() < end:
        time.sleep(10)
        with res.lock:
            line = ", ".join(f"{s} {res.ok.get(s, 0)}/{res.fail.get(s, 0)}" for s in sorted(set(res.ok) | set(res.fail)))
        print(f"  [{time.strftime('%H:%M:%S')}] ok/fail: {line}", flush=True)
    stop.set()
    for t in threads:
        t.join(25)
    try:
        rest_container(a, requests.Session(), container, False)
    except Exception:
        pass
    return res


def main():
    a = parse_args()
    if a.mode == "client-list":
        client_list(a)
        return 0
    res = run_smoke(a) if a.mode == "smoke" else run_load(a)
    s = res.summary()
    print(json.dumps(s, indent=2))
    if a.json:
        with open(a.json, "w") as f:
            json.dump(s, f, indent=2)
    return 0 if all(v["fail"] == 0 for v in s["surfaces"].values()) else 1


if __name__ == "__main__":
    sys.exit(main())
