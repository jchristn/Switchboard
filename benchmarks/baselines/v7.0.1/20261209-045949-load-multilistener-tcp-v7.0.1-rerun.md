# Switchboard benchmark: load (multilistener-tcp, v7.0.1-rerun)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:59:49 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one connection per closed-loop worker, pooled connections in open loop |
| Server ready | 352 ms |
| Server memory at start | 118.1 MiB |
| Command line | `Switchboard.Benchmark load --protocol tcp --configuration Release --label v7.0.1-rerun --scrub` |
| Options | analytics=true, capture-sni=true, concurrency=1,16,64, configuration=Release, direct=true, duration=10, environment-note=, history=true, keepalive=true, label=v7.0.1-rerun, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed,open, origins-per-group=2, port-base=26000, protocol=tcp, proxy-v2=true, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- TCP echo: one operation is a round trip of 1024 seeded bytes on an open connection, checked byte for byte; Req/s is round trips per second. Closed loop holds one connection per worker; open loop draws connections from a pool and opens more as needed (connection setup then counts in that round trip's latency).
- Arms: switchboard spreads over the plain TCP listeners (resp, mcp-tcp); switchboard-pp2 uses resp-pp2, whose endpoint sends a PROXY v2 header once per connection (its cost per round trip is near zero; the connect command shows it per connection); direct goes straight to the plain listeners' stubs.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 10758 | 0.085 | 0.129 | 0.145 | 0.176 | 6.0 | 0.093 | 0 | 0.0000 | 124.4 MiB | 128.4 MiB |
| switchboard | closed | 16 | 52555 | 0.301 | 0.350 | 0.365 | 0.400 | 3.9 | 0.304 | 0 | 0.0000 | 131.0 MiB | 134.7 MiB |
| switchboard | closed | 64 | 52955 | 1.143 | 1.314 | 1.370 | 1.572 | 60.4 | 1.208 | 0 | 0.0000 | 138.3 MiB | 146.8 MiB |
| switchboard | open | 1000 | 999 | 0.142 | 0.225 | 4.368 | 27.176 | 50.6 | 1.117 | 0 | 0.0000 | 146.9 MiB | 155.4 MiB |
| switchboard | open | 5000 | 4998 | 0.111 | 0.151 | 0.168 | 0.224 | 7.1 | 0.127 | 0 | 0.0000 | 155.3 MiB | 155.6 MiB |
| switchboard | open | 10000 | 9994 | 0.123 | 0.156 | 0.169 | 0.253 | 3.9 | 0.132 | 0 | 0.0000 | 163.2 MiB | 170.9 MiB |
| switchboard-pp2 | closed | 1 | 8640 | 0.115 | 0.151 | 0.162 | 0.184 | 1.8 | 0.116 | 0 | 0.0000 | 171.3 MiB | 173.9 MiB |
| switchboard-pp2 | closed | 16 | 54483 | 0.290 | 0.338 | 0.353 | 0.388 | 4.4 | 0.293 | 0 | 0.0000 | 175.1 MiB | 176.5 MiB |
| switchboard-pp2 | closed | 64 | 61579 | 1.014 | 1.125 | 1.164 | 1.361 | 24.2 | 1.039 | 0 | 0.0000 | 177.1 MiB | 179.6 MiB |
| switchboard-pp2 | open | 1000 | 999 | 0.137 | 0.182 | 0.201 | 0.359 | 35.3 | 0.217 | 0 | 0.0000 | 179.7 MiB | 179.8 MiB |
| switchboard-pp2 | open | 5000 | 4997 | 0.122 | 0.160 | 0.174 | 0.210 | 2.3 | 0.125 | 0 | 0.0000 | 179.5 MiB | 179.8 MiB |
| switchboard-pp2 | open | 10000 | 9994 | 0.123 | 0.159 | 0.173 | 0.259 | 9.2 | 0.142 | 0 | 0.0000 | 179.6 MiB | 181.0 MiB |
| direct | closed | 1 | 28555 | 0.029 | 0.058 | 0.068 | 0.088 | 5.7 | 0.035 | 0 | 0.0000 | 181.2 MiB | 181.2 MiB |
| direct | closed | 16 | 138179 | 0.112 | 0.137 | 0.146 | 0.168 | 3.6 | 0.115 | 0 | 0.0000 | 180.9 MiB | 181.2 MiB |
| direct | closed | 64 | 151458 | 0.419 | 0.455 | 0.469 | 0.528 | 10.8 | 0.422 | 0 | 0.0000 | 180.9 MiB | 181.0 MiB |
| direct | open | 1000 | 1000 | 0.059 | 0.092 | 0.114 | 0.156 | 1.8 | 0.067 | 0 | 0.0000 | 181.0 MiB | 182.2 MiB |
| direct | open | 5000 | 4997 | 0.036 | 0.080 | 0.098 | 0.139 | 9.3 | 0.062 | 0 | 0.0000 | 178.7 MiB | 178.8 MiB |
| direct | open | 10000 | 9994 | 0.033 | 0.062 | 0.075 | 0.108 | 9.9 | 0.045 | 0 | 0.0000 | 178.7 MiB | 180.2 MiB |

