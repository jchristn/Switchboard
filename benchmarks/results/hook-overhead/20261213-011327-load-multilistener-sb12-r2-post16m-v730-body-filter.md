# Switchboard benchmark: load (multilistener, sb12-r2-post16m-v730-body-filter)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:13:27 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 2145e67e1c87d5938b81887711eeeb743fa19d41-dirty |
| Harness | 1.0.0 at 2145e67e1c87d5938b81887711eeeb743fa19d41-dirty |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 a2c2ae6f7829, core 383f6062943b) |
| Hooks arm | body-filter |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r2 (reverse) |
| Server ready | 463 ms |
| Server memory at start | 120.7 MiB |
| Command line | `Switchboard.Benchmark load --method POST --size 16777216 --modes closed --concurrency 1,4 --direct false --repo-root (found) --configuration Release --label sb12-r2-post16m-v730-body-filter --hooks body-filter --environment-note SB-12 A/B round r2 (reverse)` |
| Options | analytics=true, capture-sni=true, concurrency=1,4, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r2 (reverse), history=true, hooks=body-filter, inbound-proxy-v2=false, keepalive=true, label=sb12-r2-post16m-v730-body-filter, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=POST, modes=closed, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(given), scrub=false, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=16777216, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | D STREAMING_BODY_HOOK_PLAN.md, M benchmarks/run-hook-overhead.bat, M benchmarks/run-hook-overhead.sh, M scripts/package-api-markers.json, M src/Switchboard.Core/Constants.cs, M src/Switchboard.Core/Switchboard.Core.csproj, M src/Test.Benchmark/Client/ServerSettings/ServerHooksSection.cs, M src/Test.Benchmark/Client/SwitchboardSettingsBuilder.cs, M src/Test.Benchmark/Sut/StackOptions.cs, M src/Test.BenchmarkHost/HookArms.cs, ?? archive/STREAMING_BODY_HOOK_PLAN.md |

## Notes

- POST of a seeded 16777216-byte body to the stub's echo operation (the response is the same 16777216 bytes) per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Hook arm body-filter (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 62 | 15.163 | 18.520 | 22.320 | 41.469 | 54.0 | 16.172 | 0 | 0.0000 | 150.2 MiB | 155.7 MiB |
| switchboard | closed | 4 | 84 | 38.410 | 75.101 | 82.384 | 109.920 | 170.1 | 47.485 | 0 | 0.0000 | 162.5 MiB | 168.9 MiB |

