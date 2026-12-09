# Switchboard benchmark: routing (multilistener-tcp, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:53:56 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one connection per probe |
| Server ready | 351 ms |
| Server memory at start | 117.6 MiB |
| Command line | `Switchboard.Benchmark routing --protocol tcp --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, configuration=Release, direct=true, environment-note=, history=true, keepalive=true, label=v7.0.1, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=tcp, rate-limit-threshold=100000, repeat=2, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Negative probes run only through Switchboard; the direct arm has no routing to get wrong and validates the stubs and the checksum oracle.
- Each probe opens its own connection. The stub's greeting names the origin a connection reached; payloads are seeded, and the harness computes every expected checksum and PROXY header itself.
- The direct arm sends the PROXY v2 header itself to the resp-pp2 stubs, which validates the stubs' header parser against the harness's own encoder.

## Routing and payload integrity

| Arm | Executions | Passed | Correct-route rate | Integrity checks | Integrity rate | Origins seen |
|---|---:|---:|---:|---:|---:|---:|
| switchboard | 80 | 80 | 1.0000 | 66 | 1.0000 | 6/6 |
| direct | 78 | 78 | 1.0000 | 66 | 1.0000 | 6/6 |

### By probe type (switchboard)

| Type | Passed | Total | Rate |
|---|---:|---:|---:|
| download | 18 | 18 | 1.0000 (indicative) |
| download-large | 6 | 6 | 1.0000 (indicative) |
| echo | 18 | 18 | 1.0000 (indicative) |
| echo-large | 12 | 12 | 1.0000 (indicative) |
| negative-no-endpoint | 2 | 2 | 1.0000 (indicative) |
| proxy-none | 4 | 4 | 1.0000 (indicative) |
| proxy-v2-header | 2 | 2 | 1.0000 (indicative) |
| route-greeting | 6 | 6 | 1.0000 (indicative) |
| upload | 6 | 6 | 1.0000 (indicative) |
| upload-large | 6 | 6 | 1.0000 (indicative) |

### By listener (switchboard)

| Listener | Passed | Total | Rate |
|---|---:|---:|---:|
| mcp-tcp | 26 | 26 | 1.0000 |
| resp | 26 | 26 | 1.0000 |
| resp-pp2 | 26 | 26 | 1.0000 |
| tcp-none | 2 | 2 | 1.0000 |

### By probe type (direct)

| Type | Passed | Total | Rate |
|---|---:|---:|---:|
| download | 18 | 18 | 1.0000 (indicative) |
| download-large | 6 | 6 | 1.0000 (indicative) |
| echo | 18 | 18 | 1.0000 (indicative) |
| echo-large | 12 | 12 | 1.0000 (indicative) |
| proxy-none | 4 | 4 | 1.0000 (indicative) |
| proxy-v2-header | 2 | 2 | 1.0000 (indicative) |
| route-greeting | 6 | 6 | 1.0000 (indicative) |
| upload | 6 | 6 | 1.0000 (indicative) |
| upload-large | 6 | 6 | 1.0000 (indicative) |

### By listener (direct)

| Listener | Passed | Total | Rate |
|---|---:|---:|---:|
| mcp-tcp | 26 | 26 | 1.0000 |
| resp | 26 | 26 | 1.0000 |
| resp-pp2 | 26 | 26 | 1.0000 |

## Failures

None.

