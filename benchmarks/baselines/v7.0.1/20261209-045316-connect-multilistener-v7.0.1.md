# Switchboard benchmark: connect (multilistener, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:53:16 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | raw sockets, one HTTP/1.1 request per new connection, Connection: close |
| Server ready | 451 ms |
| Server memory at start | 117.5 MiB |
| Command line | `Switchboard.Benchmark connect --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, configuration=Release, connect-concurrency=16, connections=500, direct=true, duration=3, environment-note=, history=true, hold=1000, keepalive=true, label=v7.0.1, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Each new connection sends one GET with Connection: close and waits for the server to close, so TIME_WAIT stays on the server side.
- Memory per held connection: server resident memory growth after opening the connections (each with one completed keep-alive request), divided by the connections still open. Indicative: the runtime's heap growth is not linear.

## Connection setup

| Arm | Connections | Connect p50 ms | Connect p95 ms | Connect p99 ms | First request p50 ms | First request p95 ms | First request p99 ms | Sequential conn/s | Parallel conn/s | Errors |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | 500 | 0.039 | 0.057 | 0.067 | 0.246 | 0.322 | 0.395 | 3655 | 15983 (16 workers) | 0 |
| direct | 500 | 0.039 | 0.069 | 0.083 | 0.077 | 0.133 | 0.146 | 10044 | 23901 (16 workers) | 0 |

Idle keep-alive connections held through switchboard: 1000 of 1000 open; server memory per connection 55.8 KiB.

