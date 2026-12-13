# Switchboard benchmark: load (multilistener, sb12-r2-post16m-v722-decision)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:12:21 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | unknown |
| Harness | 1.0.0 at unknown |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 fa7598acd5d7, core c00070482717) |
| Hooks arm | decision |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r2 (reverse) |
| Server ready | 459 ms |
| Server memory at start | 120.6 MiB |
| Command line | `Switchboard.Benchmark load --method POST --size 16777216 --modes closed --concurrency 1,4 --direct false --repo-root (v7.2.2 tree) --configuration Release --label sb12-r2-post16m-v722-decision --hooks decision --environment-note SB-12 A/B round r2 (reverse)` |
| Options | analytics=true, capture-sni=true, concurrency=1,4, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r2 (reverse), history=true, hooks=decision, inbound-proxy-v2=false, keepalive=true, label=sb12-r2-post16m-v722-decision, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=POST, modes=closed, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(given), scrub=false, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=16777216, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |

## Notes

- POST of a seeded 16777216-byte body to the stub's echo operation (the response is the same 16777216 bytes) per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Hook arm decision (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 54 | 16.436 | 26.127 | 40.059 | 50.865 | 67.3 | 18.554 | 0 | 0.0000 | 150.3 MiB | 159.1 MiB |
| switchboard | closed | 4 | 81 | 37.564 | 82.494 | 89.027 | 115.949 | 177.7 | 49.311 | 0 | 0.0000 | 161.5 MiB | 172.0 MiB |

