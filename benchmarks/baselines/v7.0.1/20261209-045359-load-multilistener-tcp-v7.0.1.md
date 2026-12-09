# Switchboard benchmark: load (multilistener-tcp, v7.0.1)

**Result: FAILED**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:53:59 |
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
| Server ready | 351 ms |
| Server memory at start | 117.3 MiB |
| Command line | `Switchboard.Benchmark load --protocol tcp --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, concurrency=1,16,64, configuration=Release, direct=true, duration=10, environment-note=, history=true, keepalive=true, label=v7.0.1, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, modes=closed,open, origins-per-group=2, port-base=26000, protocol=tcp, proxy-v2=true, rate-limit-threshold=100000, rates=1000,5000,10000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- TCP echo: one operation is a round trip of 1024 seeded bytes on an open connection, checked byte for byte; Req/s is round trips per second. Closed loop holds one connection per worker; open loop draws connections from a pool and opens more as needed (connection setup then counts in that round trip's latency).
- Arms: switchboard spreads over the plain TCP listeners (resp, mcp-tcp); switchboard-pp2 uses resp-pp2, whose endpoint sends a PROXY v2 header once per connection (its cost per round trip is near zero; the connect command shows it per connection); direct goes straight to the plain listeners' stubs.
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 11065 | 0.082 | 0.126 | 0.143 | 0.173 | 1.1 | 0.090 | 0 | 0.0000 | 124.0 MiB | 127.4 MiB |
| switchboard | closed | 16 | 52121 | 0.304 | 0.352 | 0.368 | 0.400 | 3.2 | 0.307 | 0 | 0.0000 | 129.9 MiB | 134.8 MiB |
| switchboard | closed | 64 | 56250 | 1.136 | 1.231 | 1.262 | 1.331 | 4.6 | 1.137 | 0 | 0.0000 | 138.0 MiB | 141.7 MiB |
| switchboard | open | 1000 | 1000 | 0.127 | 0.153 | 0.168 | 0.213 | 3.9 | 0.136 | 0 | 0.0000 | 141.9 MiB | 151.8 MiB |
| switchboard | open | 5000 | 4997 | 0.080 | 0.137 | 0.154 | 0.189 | 2.9 | 0.092 | 0 | 0.0000 | 152.6 MiB | 152.8 MiB |
| switchboard | open | 10000 | 9994 | 0.115 | 0.154 | 0.167 | 0.194 | 2.4 | 0.120 | 0 | 0.0000 | 152.9 MiB | 153.0 MiB |
| switchboard-pp2 | closed | 1 | 9947 | 0.092 | 0.145 | 0.160 | 0.187 | 1.0 | 0.100 | 0 | 0.0000 | 153.1 MiB | 153.1 MiB |
| switchboard-pp2 | closed | 16 | 53191 | 0.298 | 0.346 | 0.362 | 0.395 | 2.8 | 0.300 | 0 | 0.0000 | 153.3 MiB | 154.8 MiB |
| switchboard-pp2 | closed | 64 | 57506 | 1.096 | 1.198 | 1.232 | 1.398 | 30.2 | 1.112 | 0 | 0.0000 | 153.7 MiB | 159.3 MiB |
| switchboard-pp2 | open | 1000 | 1000 | 0.129 | 0.168 | 0.186 | 0.243 | 5.7 | 0.153 | 0 | 0.0000 | 159.3 MiB | 159.4 MiB |
| switchboard-pp2 | open | 5000 | 1251 | 0.086 | 0.197 | 0.515 | 3958.021 | 5853.7 | 56.030 | 33243 | 0.6649 | 159.3 MiB | 166.3 MiB |
| switchboard-pp2 | open | 10000 | 9994 | 0.113 | 0.151 | 0.163 | 0.193 | 5.2 | 0.119 | 0 | 0.0000 | 172.5 MiB | 182.3 MiB |
| direct | closed | 1 | 35805 | 0.024 | 0.041 | 0.054 | 0.078 | 0.7 | 0.028 | 0 | 0.0000 | 187.9 MiB | 188.1 MiB |
| direct | closed | 16 | 138142 | 0.113 | 0.138 | 0.146 | 0.165 | 6.7 | 0.115 | 0 | 0.0000 | 187.5 MiB | 187.8 MiB |
| direct | closed | 64 | 143317 | 0.435 | 0.495 | 0.549 | 0.621 | 7.6 | 0.446 | 0 | 0.0000 | 187.5 MiB | 187.5 MiB |
| direct | open | 1000 | 1000 | 0.068 | 0.078 | 0.090 | 0.207 | 5.6 | 0.085 | 0 | 0.0000 | 187.5 MiB | 187.6 MiB |
| direct | open | 5000 | 4997 | 0.035 | 0.053 | 0.070 | 0.115 | 5.9 | 0.049 | 0 | 0.0000 | 187.5 MiB | 187.6 MiB |
| direct | open | 10000 | 9995 | 0.034 | 0.070 | 0.094 | 3.432 | 45.0 | 0.247 | 0 | 0.0000 | 187.5 MiB | 187.6 MiB |

### Errors by kind

- switchboard-pp2/open/5000: connect-socket-AddressNotAvailable 32703, connect-socket-ConnectionReset 540

