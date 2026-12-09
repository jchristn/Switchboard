# Switchboard benchmark: load (multilistener, e12-r2-http-off)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 07:28:58 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Harness | 1.0.0 at 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 5ac535719c59, core 433bcf65cfad) |
| Hooks arm | off |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%. |
| Server ready | 356 ms |
| Server memory at start | 119.3 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --configuration Release --label e12-r2-http-off --hooks off --scrub --environment-note E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%.` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%., history=true, hooks=off, inbound-proxy-v2=false, keepalive=true, label=e12-r2-http-off, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M benchmarks/.gitignore, M benchmarks/README.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 7296 | 0.121 | 0.180 | 0.198 | 0.272 | 4.7 | 0.137 | 0 | 0.0000 | 146.8 MiB | 156.7 MiB |
| switchboard | closed | 64 | 36625 | 1.285 | 2.848 | 3.025 | 3.901 | 13.5 | 1.747 | 0 | 0.0000 | 231.7 MiB | 238.9 MiB |
| switchboard | open | 1000 | 999 | 0.190 | 0.218 | 0.235 | 0.410 | 3.9 | 0.202 | 0 | 0.0000 | 237.9 MiB | 239.0 MiB |
| switchboard | open | 10000 | 9994 | 0.221 | 0.389 | 1.026 | 2.183 | 6.2 | 0.317 | 0 | 0.0000 | 204.6 MiB | 241.8 MiB |

