# Switchboard benchmark: failover (multilistener-tcp, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:58:51 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets |
| Server ready | 782 ms |
| Server memory at start | 121.7 MiB |
| Command line | `Switchboard.Benchmark failover --protocol tcp --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, concurrency=8, configuration=Release, environment-note=, history=true, keepalive=true, label=v7.0.1, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=tcp, rate-limit-threshold=100000, recovery-timeout=60, repo-root=(found), scenarios=connect,persistent, scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, startup-timeout=60, steady=3, stopped=8, tcp-drain-timeout=5000, tcp-listeners=2, think-ms=0 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- TCP failover on listener resp: origin resp-a is stopped (its open connections reset, its port refusing), then restarted. TCP endpoints fail over at connect time (the next origin is tried when a connect is refused), so MaxRetries does not apply and shows 0.
- connect: each operation is a new connection with one echo (ONCE), so errors are connections in flight on the stopped origin. persistent: each worker holds one connection and echoes on it; a connection on the stopped origin breaks once (an error), and the worker reconnects.
- Recovery is the time from the restart to the first new connection greeted by the restarted origin; a prober opens one connection every 20 ms after the restart, since persistent workers never reconnect on their own.
- Origins are health checked by TCP connect every 1000 ms with UnhealthyThreshold 2 and HealthyThreshold 2; passive ejection uses Switchboard's defaults.

## Failover

One origin of a two-origin group is stopped mid-run (connections closed, port refused), then restarted. Failover time is the time from the stop to the last client-visible error.

| Scenario | MaxRetries | Workers | Stopped origin | Requests while stopped | Errors while stopped | Failover ms | Served by stopped origin | Steady p99 ms | Stopped p99 ms | Stopped max ms | Recovery ms |
|---|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|
| connect | 0 | 8 | resp-a | 0 | 5951 | 8002 | 0 | 34.505 | 0.000 | 0.0 | 1223 |
| persistent | 0 | 8 | resp-a | 369398 | 4 | 0 | 0 | 0.253 | 0.251 | 19.6 | 1297 |

- connect errors: socket-AddressNotAvailable 1, socket-ConnectionReset 5942, timeout 8
- persistent errors: closed 4

