# Switchboard benchmark: load (multilistener, sb12-r2-http-v722-off)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:07:35 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | unknown |
| Harness | 1.0.0 at unknown |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 b21fd7fc5a8e, core c00070482717) |
| Hooks arm | off |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r2 (reverse) |
| Server ready | 458 ms |
| Server memory at start | 121.0 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (v7.2.2 tree) --configuration Release --label sb12-r2-http-v722-off --hooks off --environment-note SB-12 A/B round r2 (reverse)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r2 (reverse), history=true, hooks=off, inbound-proxy-v2=false, keepalive=true, label=sb12-r2-http-v722-off, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 4020 | 0.240 | 0.320 | 0.346 | 0.465 | 5.5 | 0.248 | 0 | 0.0000 | 150.4 MiB | 158.1 MiB |
| switchboard | closed | 64 | 28339 | 1.304 | 4.257 | 4.696 | 7.046 | 37.8 | 2.258 | 0 | 0.0000 | 238.0 MiB | 251.0 MiB |
| switchboard | open | 1000 | 999 | 0.268 | 0.340 | 0.370 | 0.527 | 5.5 | 0.285 | 0 | 0.0000 | 253.0 MiB | 254.1 MiB |
| switchboard | open | 10000 | 9994 | 0.256 | 1.310 | 2.014 | 4.466 | 10.6 | 0.521 | 0 | 0.0000 | 229.5 MiB | 255.0 MiB |

