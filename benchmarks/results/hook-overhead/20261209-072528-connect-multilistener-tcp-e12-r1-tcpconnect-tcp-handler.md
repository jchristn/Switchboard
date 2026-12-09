# Switchboard benchmark: connect (multilistener-tcp, e12-r1-tcpconnect-tcp-handler)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 07:25:28 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Harness | 1.0.0 at 8f1f977915188a244c0b0a8adcc3e53523666ae6-dirty |
| Server assembly | src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll (sha256 ff2b4be30ce5, core 433bcf65cfad) |
| Hooks arm | tcp-handler |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one 64-byte echo per new connection, the stub closes first |
| Environment note | E12 e12-r1 (reverse order). Before: 0 test processes of other agents running, load averages 11.21 13.41 10.78, CPU idle 94.62%. |
| Server ready | 356 ms |
| Server memory at start | 119.0 MiB |
| Command line | `Switchboard.Benchmark connect --protocol tcp --hold 0 --direct false --proxy-v2 false --configuration Release --label e12-r1-tcpconnect-tcp-handler --hooks tcp-handler --scrub --environment-note E12 e12-r1 (reverse order). Before: 0 test processes of other agents running, load averages 11.21 13.41 10.78, CPU idle 94.62%.` |
| Options | analytics=true, capture-sni=true, configuration=Release, connect-concurrency=16, connections=500, direct=false, duration=3, environment-note=E12 e12-r1 (reverse order). Before: 0 test processes of other agents running, load averages 11.21 13.41 10.78, CPU idle 94.62%., history=true, hold=0, hooks=tcp-handler, inbound-proxy-v2=false, keepalive=true, label=e12-r1-tcpconnect-tcp-handler, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=tcp, proxy-v2=false, rate-limit-threshold=100000, repo-root=(found), scrub=true, server=src/Test.BenchmarkHost/bin/Release/net10.0/Switchboard.BenchmarkHost.dll, server-log-severity=2, size=64, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M benchmarks/.gitignore, M benchmarks/README.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Each new TCP connection reads the stub's greeting (which names the origin; the right group must answer), echoes 64 seeded bytes with ONCE, and waits for the stub to close first, so TIME_WAIT stays off the client's ports. First request is connect, greeting, and echo.
- Arms: switchboard is the resp listener; switchboard-pp2 is resp-pp2, whose endpoint writes a PROXY v2 header to the origin before the first relayed byte; direct is one stub of the plain group. The difference between the two Switchboard arms is the header's cost per connection.
- Memory per held connection: server resident memory growth after opening the relayed connections (each left idle in ECHO mode after one round trip, so Switchboard holds a client socket, an origin socket, and two pump buffers), divided by the connections still open. Indicative: the runtime's heap growth is not linear.

## Connection setup

| Arm | Connections | Connect p50 ms | Connect p95 ms | Connect p99 ms | First request p50 ms | First request p95 ms | First request p99 ms | Sequential conn/s | Parallel conn/s | Errors |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | 500 | 0.047 | 0.076 | 0.085 | 0.263 | 0.384 | 0.489 | 3349 | 8250 (16 workers) | 0 |

