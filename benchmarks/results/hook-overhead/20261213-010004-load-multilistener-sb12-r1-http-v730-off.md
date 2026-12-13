# Switchboard benchmark: load (multilistener, sb12-r1-http-v730-off)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:00:04 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | ee6b0186f5b2c1f7fb07e73ae32b54cd4e6e08ea-dirty |
| Harness | 1.0.0 at ee6b0186f5b2c1f7fb07e73ae32b54cd4e6e08ea-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 087e1972151c, core 383f6062943b) |
| Hooks arm | off |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r1 (forward) |
| Server ready | 458 ms |
| Server memory at start | 120.2 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (found) --configuration Release --label sb12-r1-http-v730-off --hooks off --environment-note SB-12 A/B round r1 (forward)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r1 (forward), history=true, hooks=off, inbound-proxy-v2=false, keepalive=true, label=sb12-r1-http-v730-off, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | RM STREAMING_BODY_HOOK_PLAN.md -> archive/STREAMING_BODY_HOOK_PLAN.md, M benchmarks/run-hook-overhead.bat, M benchmarks/run-hook-overhead.sh, M scripts/package-api-markers.json, M src/Switchboard.Core/Constants.cs, M src/Switchboard.Core/Switchboard.Core.csproj, M src/Test.Benchmark/Client/ServerSettings/ServerHooksSection.cs, M src/Test.Benchmark/Client/SwitchboardSettingsBuilder.cs, M src/Test.Benchmark/Sut/StackOptions.cs, M src/Test.BenchmarkHost/HookArms.cs, M src/Test.Shared/Harness/TestPorts.cs |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 4889 | 0.197 | 0.265 | 0.289 | 0.375 | 7.9 | 0.204 | 0 | 0.0000 | 152.8 MiB | 161.4 MiB |
| switchboard | closed | 64 | 29662 | 1.392 | 4.062 | 4.617 | 6.909 | 36.5 | 2.157 | 0 | 0.0000 | 242.5 MiB | 250.2 MiB |
| switchboard | open | 1000 | 1000 | 0.348 | 1.369 | 7.946 | 19.892 | 43.2 | 1.289 | 0 | 0.0000 | 254.7 MiB | 261.4 MiB |
| switchboard | open | 10000 | 9994 | 0.281 | 1.597 | 2.248 | 4.670 | 10.2 | 0.597 | 0 | 0.0000 | 255.4 MiB | 266.8 MiB |

