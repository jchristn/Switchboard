# Switchboard benchmark: load (multilistener, sb12-r1-http-v730-decision)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 01:02:10 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 2145e67e1c87d5938b81887711eeeb743fa19d41-dirty |
| Harness | 1.0.0 at 2145e67e1c87d5938b81887711eeeb743fa19d41-dirty |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 a2c2ae6f7829, core 383f6062943b) |
| Hooks arm | decision |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r1 (forward) |
| Server ready | 1760 ms |
| Server memory at start | 124.9 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (found) --configuration Release --label sb12-r1-http-v730-decision --hooks decision --environment-note SB-12 A/B round r1 (forward)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r1 (forward), history=true, hooks=decision, inbound-proxy-v2=false, keepalive=true, label=sb12-r1-http-v730-decision, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | D STREAMING_BODY_HOOK_PLAN.md, M benchmarks/run-hook-overhead.bat, M benchmarks/run-hook-overhead.sh, M scripts/package-api-markers.json, M src/Switchboard.Core/Constants.cs, M src/Switchboard.Core/Switchboard.Core.csproj, M src/Test.Benchmark/Client/ServerSettings/ServerHooksSection.cs, M src/Test.Benchmark/Client/SwitchboardSettingsBuilder.cs, M src/Test.Benchmark/Sut/StackOptions.cs, M src/Test.BenchmarkHost/HookArms.cs, ?? archive/STREAMING_BODY_HOOK_PLAN.md |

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
| switchboard | closed | 1 | 4010 | 0.235 | 0.307 | 0.333 | 0.656 | 10.7 | 0.249 | 0 | 0.0000 | 155.0 MiB | 160.5 MiB |
| switchboard | closed | 64 | 27093 | 1.426 | 4.273 | 4.736 | 6.736 | 49.2 | 2.362 | 0 | 0.0000 | 239.4 MiB | 257.4 MiB |
| switchboard | open | 1000 | 1000 | 0.281 | 0.372 | 0.405 | 1.075 | 6.6 | 0.304 | 0 | 0.0000 | 254.3 MiB | 258.4 MiB |
| switchboard | open | 10000 | 9994 | 0.268 | 1.455 | 2.127 | 4.667 | 13.0 | 0.566 | 0 | 0.0000 | 246.0 MiB | 259.0 MiB |

