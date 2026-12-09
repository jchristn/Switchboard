# Switchboard benchmark: connect (multilistener-tcp, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:58:36 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one 64-byte echo per new connection, the stub closes first |
| Server ready | 349 ms |
| Server memory at start | 117.7 MiB |
| Command line | `Switchboard.Benchmark connect --protocol tcp --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, configuration=Release, connect-concurrency=16, connections=500, direct=true, duration=3, environment-note=, history=true, hold=1000, keepalive=true, label=v7.0.1, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=tcp, proxy-v2=true, rate-limit-threshold=100000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=64, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Each new TCP connection reads the stub's greeting (which names the origin; the right group must answer), echoes 64 seeded bytes with ONCE, and waits for the stub to close first, so TIME_WAIT stays off the client's ports. First request is connect, greeting, and echo.
- Arms: switchboard is the resp listener; switchboard-pp2 is resp-pp2, whose endpoint writes a PROXY v2 header to the origin before the first relayed byte; direct is one stub of the plain group. The difference between the two Switchboard arms is the header's cost per connection.
- Memory per held connection: server resident memory growth after opening the relayed connections (each left idle in ECHO mode after one round trip, so Switchboard holds a client socket, an origin socket, and two pump buffers), divided by the connections still open. Indicative: the runtime's heap growth is not linear.

## Connection setup

| Arm | Connections | Connect p50 ms | Connect p95 ms | Connect p99 ms | First request p50 ms | First request p95 ms | First request p99 ms | Sequential conn/s | Parallel conn/s | Errors |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | 500 | 0.039 | 0.067 | 0.081 | 0.229 | 0.372 | 0.411 | 3752 | 8832 (16 workers) | 0 |
| switchboard-pp2 | 500 | 0.053 | 0.088 | 0.099 | 0.317 | 0.412 | 0.470 | 2884 | 6817 (16 workers) | 0 |
| direct | 500 | 0.093 | 0.139 | 0.157 | 0.232 | 0.295 | 0.330 | 4120 | 13248 (16 workers) | 0 |

Idle keep-alive connections held through switchboard: 1000 of 1000 open; server memory per connection 56.0 KiB.

