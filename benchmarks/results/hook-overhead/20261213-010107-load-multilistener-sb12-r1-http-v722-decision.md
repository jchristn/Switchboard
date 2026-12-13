# Switchboard benchmark: load (multilistener, sb12-r1-http-v722-decision)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:01:07 |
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
| Environment note | SB-12 A/B round r1 (forward) |
| Server ready | 790 ms |
| Server memory at start | 122.0 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (v7.2.2 tree) --configuration Release --label sb12-r1-http-v722-decision --hooks decision --environment-note SB-12 A/B round r1 (forward)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r1 (forward), history=true, hooks=decision, inbound-proxy-v2=false, keepalive=true, label=sb12-r1-http-v722-decision, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |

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
| switchboard | closed | 1 | 4021 | 0.237 | 0.306 | 0.331 | 0.493 | 6.2 | 0.248 | 0 | 0.0000 | 150.3 MiB | 160.6 MiB |
| switchboard | closed | 64 | 23045 | 1.718 | 5.079 | 5.883 | 9.992 | 105.6 | 2.775 | 0 | 0.0000 | 230.2 MiB | 244.9 MiB |
| switchboard | open | 1000 | 1000 | 0.429 | 0.709 | 1.043 | 1.961 | 5.7 | 0.496 | 0 | 0.0000 | 245.6 MiB | 250.9 MiB |
| switchboard | open | 10000 | 9995 | 0.421 | 2.822 | 3.994 | 7.181 | 14.3 | 1.123 | 0 | 0.0000 | 252.2 MiB | 259.5 MiB |

