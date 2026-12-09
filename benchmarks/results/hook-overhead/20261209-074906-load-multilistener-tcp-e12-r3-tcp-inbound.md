# Switchboard benchmark: load (multilistener-tcp, e12-r3-tcp-inbound)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 07:49:06 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Harness | 1.0.0 at 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 5ac535719c59, core 433bcf65cfad) |
| Hooks arm | off |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one connection per closed-loop worker, pooled connections in open loop |
| Environment note | E12 e12-r3 (reverse order). Before: 0 test processes of other agents running, load averages 4.33 9.20 10.65, CPU idle 96.33%. |
| Server ready | 358 ms |
| Server memory at start | 119.2 MiB |
| Command line | `Switchboard.Benchmark load --protocol tcp --modes closed --concurrency 1,64 --direct false --proxy-v2 false --configuration Release --label e12-r3-tcp-inbound --hooks off --inbound-proxy-v2 true --scrub --environment-note E12 e12-r3 (reverse order). Before: 0 test processes of other agents running, load averages 4.33 9.20 10.65, CPU idle 96.33%.` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, direct=false, duration=10, environment-note=E12 e12-r3 (reverse order). Before: 0 test processes of other agents running, load averages 4.33 9.20 10.65, CPU idle 96.33%., history=true, hooks=off, inbound-proxy-v2=true, keepalive=true, label=e12-r3-tcp-inbound, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed, origins-per-group=2, port-base=26000, protocol=tcp, proxy-v2=false, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M benchmarks/.gitignore, M benchmarks/README.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- TCP echo: one operation is a round trip of 1024 seeded bytes on an open connection, checked byte for byte; Req/s is round trips per second. Closed loop holds one connection per worker; open loop draws connections from a pool and opens more as needed (connection setup then counts in that round trip's latency).
- Arms: switchboard spreads over the plain TCP listeners (resp, mcp-tcp); switchboard-pp2 uses resp-pp2, whose endpoint sends a PROXY v2 header once per connection (its cost per round trip is near zero; the connect command shows it per connection); direct goes straight to the plain listeners' stubs.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Inbound PROXY v2 on (--inbound-proxy-v2): the plain TCP listeners require a PROXY v2 header from 127.0.0.1, and the switchboard arm writes one on every connection it opens (its source is the client socket).

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 11960 | 0.079 | 0.106 | 0.117 | 0.141 | 8.7 | 0.083 | 0 | 0.0000 | 127.3 MiB | 131.5 MiB |
| switchboard | closed | 64 | 57752 | 1.110 | 1.214 | 1.246 | 1.331 | 3.5 | 1.107 | 0 | 0.0000 | 140.4 MiB | 145.0 MiB |

