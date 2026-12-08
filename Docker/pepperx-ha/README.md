# PepperX high availability behind Switchboard v7

Two [PepperX](https://github.com/jchristn/pepperx) nodes in Durable mode behind one Switchboard v7, with every
PepperX surface on PepperX's own port layout. This is the stack for V7_PLAN.md R3 and PepperX's `HA_PLAN.md`
H-07: clients keep their ports and only change the host name.

| Surface | Protocol | Port | Switchboard listener | Endpoint | Origins |
|---|---|---|---|---|---|
| REST | HTTP | 8000 | `rest` (HTTP) | `pepperx-rest` | `pepperx1-rest`, `pepperx2-rest` |
| S3 | HTTP | 8001 | `s3` (HTTP) | `pepperx-s3` | `pepperx1-s3`, `pepperx2-s3` |
| WebSockets | HTTP upgrade | 8002 | `ws` (HTTP) | `pepperx-ws` | `pepperx1-ws`, `pepperx2-ws` |
| MCP (Streamable HTTP) | HTTP and SSE | 8003 | `mcp` (HTTP) | `pepperx-mcp` | `pepperx1-mcp`, `pepperx2-mcp` |
| MCP (TCP JSON-RPC) | TCP | 8004 | `mcp-tcp` (TCP) | `pepperx-mcp-tcp` | `pepperx1-mcp-tcp`, `pepperx2-mcp-tcp` |
| RESP | TCP | 6379 | `resp` (TCP) | `pepperx-resp` | `pepperx1-resp`, `pepperx2-resp` |
| Switchboard management API | HTTP | 9000 | management | | |
| Grafana | HTTP | 3001 | | | |
| Prometheus | HTTP | 9090 | | | |
| PostgreSQL | TCP | 5442 | | | |

The nodes publish no ports of their own; everything goes through Switchboard.

## Files

- `compose.yaml`: PostgreSQL (PepperX's `pepperx` database and Switchboard's `switchboard` database), the two
  nodes, Switchboard, the optional Switchboard dashboard (`COMPOSE_PROFILES=ui`), and the telemetry stack from
  `../telemetry` (OpenTelemetry Collector, Prometheus, Tempo, Loki, and Grafana with the Switchboard and PepperX
  dashboard folders). Switchboard and both nodes push OTLP to the collector.
- `sb.json`: Switchboard's settings. Origins, endpoints, and TCP endpoints are in the file, so the API reports
  them with `Source` `SettingsFile`; drain and undrain work on them.
- `pepperx/pepperx.json`: the node settings (PepperX's `docker/config/node1.json`), shared by both nodes.
- `postgres-init/10-switchboard.sql`: creates Switchboard's role and database on a fresh volume. On an existing
  volume run it by hand: `docker exec -i pepperx-ha-postgres psql -U pepperx -d pepperx < postgres-init/10-switchboard.sql`.
- `smoke/smoke.py`: the H-05 smoke tests and a load generator (below).
- `rolling-restart.sh`: rolling restart of both nodes through the drain API.

## Start

```bash
cd Docker/pepperx-ha
docker compose up -d
curl -s http://localhost:8000/v1.0/api/health
```

The image tags, the published ports, and the container name prefix come from variables: `SWITCHBOARD_IMAGE`,
`SWITCHBOARD_VERSION`, `PEPPERX_SERVER_IMAGE`, `PEPPERX_VERSION`, `PEPPERX_HA_PREFIX`, `PEPPERX_HA_PROJECT`, and
`PEPPERX_HA_*_PORT` (see `compose.yaml`). For example, to run a locally built Switchboard on other ports, put them
in an env file and pass `--env-file`.

## How it is configured

- Origins: one per node and surface. `pepperxN-rest` checks `GET /v1.0/api/health` every 2 seconds; the other
  five origins of the node take their health and drain state from it (`HealthFrom`), so draining
  `pepperxN-rest` drains the whole node. `Labels` carry `node` and `surface` into telemetry.
  `MaxParallelRequests` is 256 (the default of 10 queues S3 and REST traffic).
- HTTP endpoints: one per listener, a `/{*path}` catch-all per method, round robin, `MaxRetries` 1. A request that
  never reached a node (connection refused while a node stops) is retried on the other node for every method,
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
compared by SHA-256. PepperX v0.2.0 refuses an S3 single `PutObject` larger than 128 MiB (`EntityTooLarge`), so the
S3 single upload is 128 MiB (`--s3-single-mib`). Use `--s3-mib` for smaller large objects. The large uploads need
about 3 GiB free in Docker.

`load` keeps REST, S3, WebSocket, and MCP over HTTP clients busy, plus long-lived MCP over TCP, RESP, subscriber,
and `BLPOP` connections that reconnect when their connection drops. Run it while stopping a node
(`docker stop pepperx-ha-node1`) or during a rolling restart.

## Rolling restart

```bash
SB=http://localhost:9000 ./rolling-restart.sh
```

For each node: drain `pepperxN-rest`, wait until no HTTP request is in flight and affinity pins have moved
(`GET /origins/{id}/drain`), restart the container, wait until healthy, undrain. Open TCP connections do not hold
the restart back; their clients reconnect to the other node. Requires `jq`.

## Known PepperX behavior (v0.2.0)

- S3 single `PutObject` is limited to 128 MiB (the S3Server library's default `MaxPutObjectSize`); larger objects
  need a multipart upload.
- A busy MCP over TCP connection is closed by the node after about 40 seconds (an idle one stays open), with or
  without Switchboard. Clients have to reconnect.
- `CLIENT LIST` shows Switchboard's address for every RESP client, since PepperX does not accept the PROXY
  protocol yet (`ProxyProtocol` stays `None`).
