# Switchboard benchmark: load (multilistener, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:47:10 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Server ready | 353 ms |
| Server memory at start | 117.6 MiB |
| Command line | `Switchboard.Benchmark load --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, concurrency=1,16,64, configuration=Release, connections=1024, diagnostics=true, direct=true, duration=10, environment-note=, history=true, keepalive=true, label=v7.0.1, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 1815 | 0.218 | 0.484 | 1.828 | 9.002 | 30.1 | 0.550 | 0 | 0.0000 | 146.0 MiB | 149.5 MiB |
| switchboard | closed | 16 | 33531 | 0.340 | 0.949 | 1.499 | 2.151 | 10.4 | 0.477 | 0 | 0.0000 | 224.8 MiB | 227.2 MiB |
| switchboard | closed | 64 | 34924 | 1.310 | 3.027 | 3.246 | 4.504 | 12.3 | 1.832 | 0 | 0.0000 | 228.4 MiB | 239.4 MiB |
| switchboard | open | 1000 | 1000 | 0.196 | 0.253 | 0.294 | 2.066 | 33.2 | 0.346 | 0 | 0.0000 | 236.6 MiB | 240.3 MiB |
| switchboard | open | 5000 | 4997 | 0.173 | 0.242 | 0.284 | 0.975 | 3.5 | 0.196 | 0 | 0.0000 | 168.8 MiB | 246.6 MiB |
| switchboard | open | 10000 | 9994 | 0.221 | 0.447 | 1.091 | 2.366 | 8.4 | 0.330 | 0 | 0.0000 | 217.2 MiB | 242.8 MiB |
| direct | closed | 1 | 26875 | 0.032 | 0.054 | 0.064 | 0.085 | 17.2 | 0.037 | 0 | 0.0000 | 243.7 MiB | 249.5 MiB |
| direct | closed | 16 | 134684 | 0.109 | 0.133 | 0.143 | 0.169 | 8.0 | 0.118 | 0 | 0.0000 | 252.5 MiB | 258.6 MiB |
| direct | closed | 64 | 143921 | 0.418 | 0.461 | 0.481 | 0.612 | 8.8 | 0.444 | 0 | 0.0000 | 261.2 MiB | 261.3 MiB |
| direct | open | 1000 | 1000 | 0.071 | 0.080 | 0.091 | 0.159 | 4.9 | 0.077 | 0 | 0.0000 | 181.0 MiB | 183.9 MiB |
| direct | open | 5000 | 4997 | 0.039 | 0.049 | 0.057 | 0.102 | 5.7 | 0.046 | 0 | 0.0000 | 183.9 MiB | 186.1 MiB |
| direct | open | 10000 | 9994 | 0.037 | 0.047 | 0.055 | 0.101 | 6.3 | 0.046 | 0 | 0.0000 | 187.9 MiB | 191.3 MiB |

