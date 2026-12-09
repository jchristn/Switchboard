# Switchboard benchmark: load (multilistener-ws, e12-r2-ws-websocket)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 07:35:16 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Harness | 1.0.0 at 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 ff2b4be30ce5, core 433bcf65cfad) |
| Hooks arm | websocket |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-ws (sha256 65dc612e6500) |
| HTTP client | System.Net.WebSockets.ClientWebSocket, one connection per closed-loop worker, keep-alive pings off |
| Environment note | E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%. |
| Server ready | 355 ms |
| Server memory at start | 118.8 MiB |
| Command line | `Switchboard.Benchmark load --protocol websocket --concurrency 1,16 --direct false --configuration Release --label e12-r2-ws-websocket --hooks websocket --scrub --environment-note E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%.` |
| Options | analytics=true, capture-sni=true, concurrency=1,16, configuration=Release, direct=false, duration=10, environment-note=E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%., history=true, hooks=websocket, inbound-proxy-v2=false, keepalive=true, label=e12-r2-ws-websocket, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed, origins-per-group=2, port-base=26000, protocol=websocket, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M benchmarks/.gitignore, M benchmarks/README.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- WebSocket echo: one operation is a binary message of 1024 seeded bytes sent on an open connection and echoed whole by the stub, checked byte for byte; Req/s is round trips per second. Each worker holds one connection (on listener i % listeners); opening it is not timed. The 101 must carry the expected group's X-Stub-Group header.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Hook arm websocket (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 10598 | 0.090 | 0.121 | 0.133 | 0.157 | 7.2 | 0.094 | 0 | 0.0000 | 126.8 MiB | 129.4 MiB |
| switchboard | closed | 16 | 52795 | 0.298 | 0.343 | 0.358 | 0.393 | 9.0 | 0.303 | 0 | 0.0000 | 132.3 MiB | 137.7 MiB |

