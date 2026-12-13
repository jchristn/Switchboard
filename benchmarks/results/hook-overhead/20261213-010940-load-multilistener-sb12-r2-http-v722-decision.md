# Switchboard benchmark: load (multilistener, sb12-r2-http-v722-decision)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:09:40 |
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
| Server ready | 697 ms |
| Server memory at start | 120.2 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (v7.2.2 tree) --configuration Release --label sb12-r2-http-v722-decision --hooks decision --environment-note SB-12 A/B round r2 (reverse)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r2 (reverse), history=true, hooks=decision, inbound-proxy-v2=false, keepalive=true, label=sb12-r2-http-v722-decision, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Hook arm decision (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 4446 | 0.214 | 0.273 | 0.296 | 0.382 | 9.8 | 0.224 | 0 | 0.0000 | 149.2 MiB | 157.5 MiB |
| switchboard | closed | 64 | 28421 | 1.344 | 4.067 | 4.524 | 7.073 | 36.0 | 2.251 | 0 | 0.0000 | 236.0 MiB | 255.5 MiB |
| switchboard | open | 1000 | 1000 | 0.230 | 0.306 | 0.339 | 0.943 | 10.1 | 0.261 | 0 | 0.0000 | 259.3 MiB | 260.1 MiB |
| switchboard | open | 10000 | 9994 | 0.294 | 1.822 | 2.530 | 5.272 | 14.3 | 0.681 | 0 | 0.0000 | 243.1 MiB | 264.2 MiB |

