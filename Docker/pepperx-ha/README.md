# PepperX high availability behind Switchboard v7

[PepperX](https://github.com/jchristn/pepperx) nodes in Durable mode behind one Switchboard v7, with every
PepperX surface on PepperX's own port layout. This is the stack for V7_PLAN.md R3 and D1 and PepperX's
`HA_PLAN.md` H-07: clients keep their ports and only change the host name. The nodes are one scalable compose
service (`node`, two replicas by default), and Switchboard finds them through DNS, so adding or removing a node
needs no Switchboard change.

| Surface | Protocol | Port | Switchboard listener | Endpoint | Origins |
|---|---|---|---|---|---|
| REST | HTTP | 8000 | `rest` (HTTP) | `pepperx-rest` | `pepperx-rest` (one instance per node) |
| S3 | HTTP | 8001 | `s3` (HTTP) | `pepperx-s3` | `pepperx-s3` (one instance per node) |
| WebSockets | HTTP upgrade | 8002 | `ws` (HTTP) | `pepperx-ws` | `pepperx-ws` (one instance per node) |
| MCP (Streamable HTTP) | HTTP and SSE | 8003 | `mcp` (HTTP) | `pepperx-mcp` | `pepperx-mcp` (one instance per node) |
| MCP (TCP JSON-RPC) | TCP | 8004 | `mcp-tcp` (TCP) | `pepperx-mcp-tcp` | `pepperx-mcp-tcp` (one instance per node) |
| RESP | TCP | 6379 | `resp` (TCP) | `pepperx-resp` | `pepperx-resp` (one instance per node) |
| Switchboard management API | HTTP | 9000 | management | | |
| Grafana | HTTP | 3001 | | | |
| Prometheus | HTTP | 9090 | | | |
| PostgreSQL | TCP | 5442 | | | |

The nodes publish no ports of their own; everything goes through Switchboard.

## Files

- `compose.yaml`: PostgreSQL (PepperX's `pepperx` database and Switchboard's `switchboard` database), the
  `node` service (PepperX, `PEPPERX_HA_NODES` replicas, default 2), Switchboard, the optional Switchboard
  dashboard (`COMPOSE_PROFILES=ui`), and the telemetry stack from `../telemetry` (OpenTelemetry Collector,
  Prometheus, Tempo, Loki, and Grafana with the Switchboard and PepperX dashboard folders). Switchboard and every
  node push OTLP to the collector.
- `sb.json`: Switchboard's settings. Origins, endpoints, and TCP endpoints are in the file, so the API reports
  them with `Source` `SettingsFile`; drain and undrain work on them.
- `pepperx/pepperx.json`: the node settings (PepperX's `docker/config/node1.json`), shared by every node. It pins
  no `Cluster.NodeId`: each node generates one at startup and registers it in the database, so replicas of one
  file are distinct cluster members. Every node mounts the same extent volume, which is what lets any node serve
  any object; a new node needs nothing else to join.
- `postgres-init/10-switchboard.sql`: creates Switchboard's role and database on a fresh volume. On an existing
  volume run it by hand: `docker exec -i pepperx-ha-postgres psql -U pepperx -d pepperx < postgres-init/10-switchboard.sql`.
- `smoke/smoke.py`: the H-05 smoke tests and a load generator (below).
- `rolling-restart.sh`: rolling restart of every node through the drain API.

## Start

```bash
cd Docker/pepperx-ha
docker compose up -d
curl -s http://localhost:8000/v1.0/api/health
curl -s -H "Authorization: Bearer sbadmin" http://localhost:9000/_sb/v1.0/origins/pepperx-rest/health   # Instances
```

The replicas start together, and on a fresh volume each runs PepperX's schema migrations, which take no lock. If
two collide, that node's start fails and `restart: unless-stopped` starts it again against the finished schema (in
the D1 run both started cleanly).

The image tags, the published ports, and the container name prefix come from variables: `SWITCHBOARD_IMAGE`,
`SWITCHBOARD_VERSION`, `PEPPERX_SERVER_IMAGE`, `PEPPERX_VERSION`, `PEPPERX_HA_PREFIX`, `PEPPERX_HA_PROJECT`,
`PEPPERX_HA_NODES`, and `PEPPERX_HA_*_PORT` (see `compose.yaml`). Node containers are named by compose,
`<PEPPERX_HA_PROJECT>-node-<n>` (`pepperx-ha-node-1`); the prefix names the other containers. For example, to
run a locally built Switchboard on other ports, put them in an env file and pass `--env-file`.

## How it is configured

- Origins: one per surface, all with the host name `node` (the compose service, which Docker's DNS resolves to
  every replica's address) and `"Connection": { "ExpandAddresses": true, "DnsRefreshSeconds": 5 }`. Switchboard
  resolves `node` every 5 seconds and keeps one instance per address, named `<origin>@<address>` (for example
  `pepperx-rest@172.30.0.8`), each with its own health, ejection, drain state, and connections
  (LOAD_BALANCING.md, "Origins expanded from DNS"). `pepperx-rest` checks `GET /v1.0/api/health` every 2 seconds;
  the other five origins name it in `HealthFrom`, and between expanded origins that pairs instances by address, so
  `pepperx-resp@172.30.0.8` follows `pepperx-rest@172.30.0.8` and draining `pepperx-rest@<address>` drains that
  whole node. `Labels` carry `surface` into telemetry; origin metrics name the instance, so they show the node's
  address. `MaxParallelRequests` is 256 per instance (the default of 10 queues S3 and REST traffic).
- HTTP endpoints: one per listener, a `/{*path}` catch-all per method, round robin, `MaxRetries` 1. A request that
  never reached a node (connection refused while a node stops) is retried on another node for every method,
  POST included; an idempotent request is also retried after other failures. REST and S3 have no body limit
  (`MaxRequestBodySize` 0) and a 60-second idle timeout rather than a total timeout, so large uploads stream.
- MCP over HTTP: affinity learned from the `MCP-Session-Id` response header, so each session stays on the node that
  issued it. With more than one Switchboard instance, set `SharedState.Store` so the instances share what they
  learn.
- TCP endpoints: least connections, no idle timeout (subscribers and `BLPOP` callers are not cut), a 5-minute drain
  timeout, and no PROXY protocol header (PepperX v0.2.0 does not accept one).

## Smoke tests

```bash
cd Docker/pepperx-ha/smoke
python -m venv .venv && .venv/bin/pip install -r requirements.txt
.venv/bin/python smoke.py smoke                  # every surface once; 1 GiB multipart and REST uploads
.venv/bin/python smoke.py load --seconds 120     # every surface in a loop, failures per surface
.venv/bin/python smoke.py client-list            # RESP CLIENT LIST as the node behind Switchboard sees it
```

`smoke` runs REST CRUD, a WebSocket round trip, MCP over HTTP (`initialize`, then `tools/call`, checking that the
session stays on one node), MCP over TCP (`initialize`, `tools/call`, `tools/list`), RESP (`SET`/`GET`,
`SUBSCRIBE` with `PUBLISH` from a second connection, `BLPOP` woken by `LPUSH` from a second connection), an S3
single `PutObject`, a 1 GiB S3 multipart upload (64 MiB parts), and a 1 GiB REST single `PUT`, each read back and
compared by SHA-256. PepperX v0.2.0 refuses an S3 single `PutObject` larger than 128 MiB (`EntityTooLarge`), so
the S3 single upload is 128 MiB (`--s3-single-mib`). Use `--s3-mib` for smaller large objects (`--s3-mib 160
--s3-single-mib 16` still makes a multipart upload). The 1 GiB uploads need about 3 GiB free in Docker.

`load` keeps REST, S3, WebSocket, and MCP over HTTP clients busy, plus long-lived MCP over TCP, RESP, subscriber,
and `BLPOP` connections that reconnect when their connection drops. Run it while stopping a node
(`docker stop pepperx-ha-node-1`), while scaling, or during a rolling restart.

## Scaling

```bash
docker compose up -d --scale node=3     # sb.json does not change
docker compose up -d --scale node=2
```

A new replica's address is in Switchboard's next resolution (at most `DnsRefreshSeconds`, 5 seconds), joins every
origin as an instance that starts unhealthy, and takes traffic once its REST instance passes two checks; its other
five instances follow it. Running `docker compose up -d` without `--scale` goes back to `PEPPERX_HA_NODES`.

Scaling down stops the highest-numbered replica (`pepperx-ha-node-3`). Its address leaves Docker's DNS only once
the container is stopping, so Switchboard's drain of a removed address (D1.3) has nothing left to wait for: requests
sent to the node while it stops fail, and `MaxRetries` 1 retries them on another node. To scale down with no failed
attempts at all, drain the node first:

```bash
ip=$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' pepperx-ha-node-3)
curl -s -X POST -H "Authorization: Bearer sbadmin" "http://localhost:9000/_sb/v1.0/origins/pepperx-rest%40$ip/drain"
curl -s -H "Authorization: Bearer sbadmin" "http://localhost:9000/_sb/v1.0/origins/pepperx-rest%40$ip/drain"
# wait for InFlightRequests 0 and AffinityPinsUntilUtc in the past (30 s for MCP sessions), then
docker compose up -d --scale node=2
```

Open TCP connections on the removed node (RESP, MCP over TCP) are closed when PepperX stops, and their clients
reconnect to another node. The drain status lists the node's other instances in `Followers` and counts their
connections in `TcpConnections`.

Results of the D1 run (2026-12-08, Switchboard v7 built from source, PepperX v0.2.0, small objects): from two
nodes to three, every origin listed three instances 1 to 5 seconds after `--scale node=3` returned and all were
healthy within 6 seconds (two runs). The third node served REST, S3, WebSockets, MCP over HTTP, MCP over TCP, and
RESP (per-instance counts from `switchboard_origin_requests_total` and
`switchboard_tcp_connect_duration_seconds_count`). A load run across the scale-up had 0 failed HTTP requests out
of about 8,400, and its RESP, subscriber, and `BLPOP` connections were not interrupted. Back to two nodes: 0
failed HTTP requests out of about 6,300 with a plain `--scale node=2` (4 attempts retried), and 0 failed out of
about 7,800 with no retries when the node was drained first. The only TCP disconnects were PepperX's own MCP over
TCP close (below) and the RESP connection on the removed node, which reconnected.

## Rolling restart

```bash
SB=http://localhost:9000 ./rolling-restart.sh
```

For each running replica: drain `pepperx-rest@<address>`, wait until no HTTP request is in flight and affinity pins
have moved (`GET /origins/{id}/drain`), restart the container, wait until healthy, undrain. Open TCP connections do
not hold the restart back; their clients reconnect to another node. The drain of an instance is held by this
Switchboard only, so with several Switchboard instances drain it on each. `PROJECT` names the compose project
(default `pepperx-ha`). Requires `jq`.

## Why one scalable service

R3 ran two named services (`pepperx-node1`, `pepperx-node2`), each its own origin. The scalable service covers
everything R3 tested: the smoke tests, stopping a node, and the rolling restart all pass against it (D1 run, 0
failed HTTP requests in each), and it adds scaling without editing `sb.json`. Two named services are no longer
needed, so the stack has one form. For nodes that cannot share a DNS name (different hosts or networks), list one
origin per node as R3 did, without `ExpandAddresses`.

## Known PepperX behavior (v0.2.0)

- S3 single `PutObject` is limited to 128 MiB (the S3Server library's default `MaxPutObjectSize`); larger objects
  need a multipart upload.
- A busy MCP over TCP connection is closed by the node after about 40 seconds (an idle one stays open), with or
  without Switchboard. Clients have to reconnect.
- `CLIENT LIST` shows Switchboard's address for every RESP client, since PepperX does not accept the PROXY
  protocol yet (`ProxyProtocol` stays `None`).
