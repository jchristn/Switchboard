# Switchboard benchmark: load (multilistener-tcp, e12-r2-tcp-completion)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 07:37:27 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Harness | 1.0.0 at 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 ff2b4be30ce5, core 433bcf65cfad) |
| Hooks arm | completion |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one connection per closed-loop worker, pooled connections in open loop |
| Environment note | E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%. |
| Server ready | 348 ms |
| Server memory at start | 119.0 MiB |
| Command line | `Switchboard.Benchmark load --protocol tcp --modes closed --concurrency 1,64 --direct false --proxy-v2 false --configuration Release --label e12-r2-tcp-completion --hooks completion --scrub --environment-note E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%.` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, direct=false, duration=10, environment-note=E12 e12-r2 (forward order). Before: 0 test processes of other agents running, load averages 2.26 8.33 10.32, CPU idle 95.86%., history=true, hooks=completion, inbound-proxy-v2=false, keepalive=true, label=e12-r2-tcp-completion, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed, origins-per-group=2, port-base=26000, protocol=tcp, proxy-v2=false, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M benchmarks/.gitignore, M benchmarks/README.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- TCP echo: one operation is a round trip of 1024 seeded bytes on an open connection, checked byte for byte; Req/s is round trips per second. Closed loop holds one connection per worker; open loop draws connections from a pool and opens more as needed (connection setup then counts in that round trip's latency).
- Arms: switchboard spreads over the plain TCP listeners (resp, mcp-tcp); switchboard-pp2 uses resp-pp2, whose endpoint sends a PROXY v2 header once per connection (its cost per round trip is near zero; the connect command shows it per connection); direct goes straight to the plain listeners' stubs.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Hook arm completion (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 11809 | 0.079 | 0.106 | 0.117 | 0.140 | 48.4 | 0.085 | 0 | 0.0000 | 127.3 MiB | 131.0 MiB |
| switchboard | closed | 64 | 45051 | 1.243 | 1.556 | 2.796 | 5.651 | 29.9 | 1.419 | 0 | 0.0000 | 146.7 MiB | 148.5 MiB |

