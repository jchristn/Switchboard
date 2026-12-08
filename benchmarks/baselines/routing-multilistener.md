# Switchboard benchmark: routing (multilistener, gate)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-08 03:33:33 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | 6b3f9e1216607866843f63bb85df8b13d32099c6-dirty |
| Harness | 1.0.0 at 6b3f9e1216607866843f63bb85df8b13d32099c6-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 1281f64ace61, core 1fc7ab825219) |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 16, timeout 60 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Server ready | 344 ms |
| Server memory at start | 109.3 MiB |
| Command line | `Switchboard.Benchmark gate --configuration Release --update` |
| Options | configuration=Release, environment-note=, history=true, keepalive=false, latency-tolerance=0, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, rate-limit-threshold=100000, repeat=2, repo-root=(found), server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, update=true |
| Dirty paths | M benchmarks/baselines/routing-multilistener.json, M benchmarks/baselines/routing-multilistener.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Core/Tcp/TcpProxyService.cs, M src/Switchboard.Server/Switchboard.Server.xml, M src/Test.Benchmark/Client/ArmEnum.cs, M src/Test.Benchmark/Client/ServerSettings/ServerListenersSection.cs, M src/Test.Benchmark/Client/ServerSettings/ServerManagementSection.cs, M src/Test.Benchmark/Client/ServerSettings/ServerSettingsDocument.cs, M src/Test.Benchmark/Client/SwitchboardClient.cs, M src/Test.Benchmark/Client/SwitchboardSettingsBuilder.cs, M src/Test.Benchmark/Load/OpenLoopDriver.cs, M src/Test.Benchmark/Probes/ProbeKindEnum.cs, M src/Test.Benchmark/Program.cs, M src/Test.Benchmark/Reporting/BenchReport.cs, M src/Test.Benchmark/Reporting/MarkdownRenderer.cs, M src/Test.Benchmark/Reporting/ReportComparer.cs, M src/Test.Benchmark/Runners/ConnectRunner.cs |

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

