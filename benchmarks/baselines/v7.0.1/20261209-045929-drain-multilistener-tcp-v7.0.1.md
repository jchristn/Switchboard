# Switchboard benchmark: drain (multilistener-tcp, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:59:29 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets; management API over HttpClient |
| Server ready | 352 ms |
| Server memory at start | 117.6 MiB |
| Command line | `Switchboard.Benchmark drain --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, configuration=Release, environment-note=, grace=3000, held=20, history=true, keepalive=true, label=v7.0.1, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, ping-interval=50, port-base=26000, rate-limit-threshold=100000, recovery-timeout=30, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, startup-timeout=60, steady=1, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Held connections ping every 50 ms, so a close is seen up to one interval (plus the round trip) after it happens. Switchboard applies drain deadlines in a 200 ms sweep.
- A connection counts as closed early when it ends before DrainTimeoutMs minus 50 ms after the drain call started. New connections count against the drained origin when they started more than 100 ms after the drain call returned.
- The bench sets the endpoint's DrainTimeoutMs to 5000 ms (--tcp-drain-timeout; shipped default 30000) to keep the run short.

## Drain

Connections are held open on every origin of a TCP endpoint, one origin is drained through the management API, then undrained. Times are milliseconds after the drain call returned. Held connections on the drained origin must keep working until DrainTimeoutMs and then close; new connections must go elsewhere at once.

| Scenario | Listener | Drained origin | DrainTimeoutMs | Held (drained / others) | Round trips during drain | Closed early | Still open | First close ms | Last close ms | Others closed | New conns during drain | To drained | New conn errors | Undrain recovery ms | Result |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| tcp-drain | resp | resp-a | 5000 | 10 / 10 | 980 | 0 | 0 | 5047 | 5048 | 0 | 238 | 0 | 0 | 6 | passed |

- tcp-drain drained connections ended with: closed 10

