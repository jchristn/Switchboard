# Switchboard benchmark: failover (multilistener, v7.0.1-keepalive)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:53:28 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 16, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Server ready | 456 ms |
| Server memory at start | 119.5 MiB |
| Command line | `Switchboard.Benchmark failover --configuration Release --label v7.0.1-keepalive --keepalive --scrub` |
| Options | analytics=true, capture-sni=true, concurrency=8, configuration=Release, environment-note=, history=true, keepalive=true, label=v7.0.1-keepalive, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, recovery-timeout=60, repo-root=(found), scenarios=retry,noretry, scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, startup-timeout=60, steady=3, stopped=8, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Origins are health checked every 1000 ms with UnhealthyThreshold 2 and HealthyThreshold 2; passive ejection uses Switchboard's defaults.
- Errors while stopped are expected without retries; the scenario fails only if the stopped origin keeps serving or never comes back.

## Failover

One origin of a two-origin group is stopped mid-run (connections closed, port refused), then restarted. Failover time is the time from the stop to the last client-visible error.

| Scenario | MaxRetries | Workers | Stopped origin | Requests while stopped | Errors while stopped | Failover ms | Served by stopped origin | Steady p99 ms | Stopped p99 ms | Stopped max ms | Recovery ms |
|---|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|
| retry | 1 | 8 | rest-a | 233008 | 0 | 0 | 0 | 1.596 | 1.340 | 10.8 | 1279 |
| noretry | 0 | 8 | rest-a | 237783 | 8 | 4 | 0 | 1.272 | 1.237 | 16.2 | 1821 |

- noretry errors: status-502 8

