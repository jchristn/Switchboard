# Switchboard benchmark: load (multilistener, sb12-r2-http-v730-off)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:06:32 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 2145e67e1c87d5938b81887711eeeb743fa19d41-dirty |
| Harness | 1.0.0 at 2145e67e1c87d5938b81887711eeeb743fa19d41-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 087e1972151c, core 383f6062943b) |
| Hooks arm | off |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r2 (reverse) |
| Server ready | 670 ms |
| Server memory at start | 121.3 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (found) --configuration Release --label sb12-r2-http-v730-off --hooks off --environment-note SB-12 A/B round r2 (reverse)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r2 (reverse), history=true, hooks=off, inbound-proxy-v2=false, keepalive=true, label=sb12-r2-http-v730-off, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | D STREAMING_BODY_HOOK_PLAN.md, M benchmarks/run-hook-overhead.bat, M benchmarks/run-hook-overhead.sh, M scripts/package-api-markers.json, M src/Switchboard.Core/Constants.cs, M src/Switchboard.Core/Switchboard.Core.csproj, M src/Test.Benchmark/Client/ServerSettings/ServerHooksSection.cs, M src/Test.Benchmark/Client/SwitchboardSettingsBuilder.cs, M src/Test.Benchmark/Sut/StackOptions.cs, M src/Test.BenchmarkHost/HookArms.cs, ?? archive/STREAMING_BODY_HOOK_PLAN.md |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 4625 | 0.204 | 0.265 | 0.290 | 0.516 | 5.1 | 0.216 | 0 | 0.0000 | 151.5 MiB | 161.0 MiB |
| switchboard | closed | 64 | 27171 | 1.391 | 4.375 | 4.995 | 7.406 | 27.2 | 2.354 | 0 | 0.0000 | 239.1 MiB | 256.0 MiB |
| switchboard | open | 1000 | 1000 | 0.359 | 0.443 | 0.476 | 1.217 | 5.1 | 0.371 | 0 | 0.0000 | 256.0 MiB | 258.6 MiB |
| switchboard | open | 10000 | 9994 | 0.271 | 1.461 | 2.168 | 4.584 | 10.8 | 0.562 | 0 | 0.0000 | 252.6 MiB | 262.5 MiB |

