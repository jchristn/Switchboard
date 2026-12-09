# Switchboard benchmark: load (multilistener, e12-r2-post4k-body-transform)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 07:33:56 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Harness | 1.0.0 at 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 ff2b4be30ce5, core 433bcf65cfad) |
| Hooks arm | body-transform |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%. |
| Server ready | 360 ms |
| Server memory at start | 119.9 MiB |
| Command line | `Switchboard.Benchmark load --method POST --size 4096 --modes closed,open --concurrency 1,64 --rates 1000 --direct false --configuration Release --label e12-r2-post4k-body-transform --hooks body-transform --scrub --environment-note E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%.` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%., history=true, hooks=body-transform, inbound-proxy-v2=false, keepalive=true, label=e12-r2-post4k-body-transform, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=POST, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000, repo-root=(found), scrub=true, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=4096, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M benchmarks/.gitignore, M benchmarks/README.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- POST of a seeded 4096-byte body to the stub's echo operation (the response is the same 4096 bytes) per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Hook arm body-transform (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 6004 | 0.145 | 0.209 | 0.234 | 0.601 | 6.5 | 0.166 | 0 | 0.0000 | 153.1 MiB | 165.0 MiB |
| switchboard | closed | 64 | 21807 | 2.839 | 3.567 | 4.865 | 7.397 | 24.9 | 2.934 | 0 | 0.0000 | 345.0 MiB | 370.9 MiB |
| switchboard | open | 1000 | 1000 | 0.207 | 0.262 | 0.310 | 0.784 | 4.3 | 0.230 | 0 | 0.0000 | 366.0 MiB | 370.8 MiB |

