# Switchboard benchmark: load (multilistener, v7.0.1-keepalive)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:50:13 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Server ready | 356 ms |
| Server memory at start | 116.7 MiB |
| Command line | `Switchboard.Benchmark load --configuration Release --label v7.0.1-keepalive --keepalive --scrub` |
| Options | analytics=true, capture-sni=true, concurrency=1,16,64, configuration=Release, connections=1024, diagnostics=true, direct=true, duration=10, environment-note=, history=true, keepalive=true, label=v7.0.1-keepalive, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 6304 | 0.133 | 0.205 | 0.234 | 0.477 | 49.2 | 0.158 | 0 | 0.0000 | 143.7 MiB | 151.4 MiB |
| switchboard | closed | 16 | 34668 | 0.338 | 0.911 | 1.405 | 1.991 | 25.9 | 0.461 | 0 | 0.0000 | 221.2 MiB | 233.2 MiB |
| switchboard | closed | 64 | 37003 | 1.217 | 2.887 | 3.094 | 4.198 | 23.5 | 1.729 | 0 | 0.0000 | 238.9 MiB | 241.8 MiB |
| switchboard | open | 1000 | 1000 | 0.233 | 0.318 | 0.381 | 23.027 | 94.4 | 0.881 | 0 | 0.0000 | 240.7 MiB | 242.8 MiB |
| switchboard | open | 5000 | 4997 | 0.233 | 0.658 | 2.770 | 27.770 | 64.0 | 1.112 | 0 | 0.0000 | 244.6 MiB | 248.2 MiB |
| switchboard | open | 10000 | 9995 | 0.244 | 0.867 | 1.538 | 3.216 | 10.1 | 0.423 | 0 | 0.0000 | 252.6 MiB | 262.4 MiB |
| direct | closed | 1 | 21808 | 0.037 | 0.076 | 0.088 | 0.111 | 5.8 | 0.046 | 0 | 0.0000 | 265.1 MiB | 271.0 MiB |
| direct | closed | 16 | 132822 | 0.111 | 0.137 | 0.147 | 0.172 | 7.7 | 0.120 | 0 | 0.0000 | 274.2 MiB | 280.4 MiB |
| direct | closed | 64 | 145198 | 0.411 | 0.458 | 0.480 | 0.604 | 26.6 | 0.440 | 0 | 0.0000 | 284.7 MiB | 286.7 MiB |
| direct | open | 1000 | 1000 | 0.069 | 0.101 | 0.121 | 0.180 | 5.4 | 0.078 | 0 | 0.0000 | 198.6 MiB | 198.7 MiB |
| direct | open | 5000 | 4997 | 0.043 | 0.082 | 0.096 | 0.133 | 5.8 | 0.057 | 0 | 0.0000 | 198.6 MiB | 199.8 MiB |
| direct | open | 10000 | 9994 | 0.042 | 0.086 | 0.098 | 0.132 | 5.5 | 0.059 | 0 | 0.0000 | 199.8 MiB | 205.2 MiB |

