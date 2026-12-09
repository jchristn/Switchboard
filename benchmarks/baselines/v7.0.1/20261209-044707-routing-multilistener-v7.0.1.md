# Switchboard benchmark: routing (multilistener, v7.0.1)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-09 04:47:07 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Harness | 1.0.0 at a14299bf970d829589c9c1687a0bf171406a1886-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 6864fc588522, core 65b51995797a) |
| Machine | (scrubbed) (id a4770c99b950a2b5) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 16, timeout 60 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Server ready | 549 ms |
| Server memory at start | 119.3 MiB |
| Command line | `Switchboard.Benchmark routing --configuration Release --label v7.0.1 --scrub` |
| Options | analytics=true, capture-sni=true, configuration=Release, direct=true, environment-note=, history=true, keepalive=true, label=v7.0.1, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, repeat=2, repo-root=(found), scrub=true, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2 |
| Dirty paths | M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Server/Switchboard.Server.xml |

## Notes

- Negative probes run only through Switchboard; the direct arm has no routing to get wrong and validates the stubs and the checksum oracle.

## Routing and payload integrity

| Arm | Executions | Passed | Correct-route rate | Integrity checks | Integrity rate | Origins seen |
|---|---:|---:|---:|---:|---:|---:|
| switchboard | 208 | 208 | 1.0000 | 144 | 1.0000 | 10/10 |
| direct | 176 | 176 | 1.0000 | 144 | 1.0000 | 10/10 |

### By probe type (switchboard)

| Type | Passed | Total | Rate |
|---|---:|---:|---:|
| download-buffered | 40 | 40 | 1.0000 |
| download-large-chunked | 8 | 8 | 1.0000 (indicative) |
| download-large-streamed | 16 | 16 | 1.0000 (indicative) |
| download-shared | 8 | 8 | 1.0000 (indicative) |
| echo | 32 | 32 | 1.0000 |
| negative-other-listener-prefix | 24 | 24 | 1.0000 |
| negative-unknown-prefix | 8 | 8 | 1.0000 (indicative) |
| route-api | 8 | 8 | 1.0000 (indicative) |
| route-noretry | 8 | 8 | 1.0000 (indicative) |
| route-own-prefix | 8 | 8 | 1.0000 (indicative) |
| route-shared | 8 | 8 | 1.0000 (indicative) |
| upload-buffered | 16 | 16 | 1.0000 (indicative) |
| upload-large-chunked | 8 | 8 | 1.0000 (indicative) |
| upload-large-streamed | 8 | 8 | 1.0000 (indicative) |
| upload-small-chunked | 8 | 8 | 1.0000 (indicative) |

### By listener (switchboard)

| Listener | Passed | Total | Rate |
|---|---:|---:|---:|
| mcp | 52 | 52 | 1.0000 |
| rest | 52 | 52 | 1.0000 |
| s3 | 52 | 52 | 1.0000 |
| ws | 52 | 52 | 1.0000 |

### By probe type (direct)

| Type | Passed | Total | Rate |
|---|---:|---:|---:|
| download-buffered | 40 | 40 | 1.0000 |
| download-large-chunked | 8 | 8 | 1.0000 (indicative) |
| download-large-streamed | 16 | 16 | 1.0000 (indicative) |
| download-shared | 8 | 8 | 1.0000 (indicative) |
| echo | 32 | 32 | 1.0000 |
| route-api | 8 | 8 | 1.0000 (indicative) |
| route-noretry | 8 | 8 | 1.0000 (indicative) |
| route-own-prefix | 8 | 8 | 1.0000 (indicative) |
| route-shared | 8 | 8 | 1.0000 (indicative) |
| upload-buffered | 16 | 16 | 1.0000 (indicative) |
| upload-large-chunked | 8 | 8 | 1.0000 (indicative) |
| upload-large-streamed | 8 | 8 | 1.0000 (indicative) |
| upload-small-chunked | 8 | 8 | 1.0000 (indicative) |

### By listener (direct)

| Listener | Passed | Total | Rate |
|---|---:|---:|---:|
| mcp | 44 | 44 | 1.0000 |
| rest | 44 | 44 | 1.0000 |
| s3 | 44 | 44 | 1.0000 |
| ws | 44 | 44 | 1.0000 |

## Failures

None.

