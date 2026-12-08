# Switchboard benchmark: routing (multilistener-tcp, gate)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-08 03:33:36 |
| SUT URL | tcp://127.0.0.1:26050 |
| Product commit | 6b3f9e1216607866843f63bb85df8b13d32099c6-dirty |
| Harness | 1.0.0 at 6b3f9e1216607866843f63bb85df8b13d32099c6-dirty |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 1281f64ace61, core 1fc7ab825219) |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener-tcp (sha256 65dc612e6500) |
| HTTP client | raw sockets, one connection per probe |
| Server ready | 330 ms |
| Server memory at start | 108.5 MiB |
| Command line | `Switchboard.Benchmark gate --configuration Release --update` |
| Options | configuration=Release, environment-note=, history=true, keepalive=false, latency-tolerance=0, listeners=4, max-parallel=1024, max-retries=1, origins-per-group=2, port-base=26000, rate-limit-threshold=100000, repeat=2, repo-root=(found), server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, update=true |
| Dirty paths | M benchmarks/baselines/routing-multilistener.json, M benchmarks/baselines/routing-multilistener.md, M src/LoadGenerator/LoadGenerator.xml, M src/SampleApplication/SampleApplication.xml, M src/Switchboard.Core/Switchboard.Core.xml, M src/Switchboard.Core/Tcp/TcpProxyService.cs, M src/Switchboard.Server/Switchboard.Server.xml, M src/Test.Benchmark/Client/ArmEnum.cs, M src/Test.Benchmark/Client/ServerSettings/ServerListenersSection.cs, M src/Test.Benchmark/Client/ServerSettings/ServerManagementSection.cs, M src/Test.Benchmark/Client/ServerSettings/ServerSettingsDocument.cs, M src/Test.Benchmark/Client/SwitchboardClient.cs, M src/Test.Benchmark/Client/SwitchboardSettingsBuilder.cs, M src/Test.Benchmark/Load/OpenLoopDriver.cs, M src/Test.Benchmark/Probes/ProbeKindEnum.cs, M src/Test.Benchmark/Program.cs, M src/Test.Benchmark/Reporting/BenchReport.cs, M src/Test.Benchmark/Reporting/MarkdownRenderer.cs, M src/Test.Benchmark/Reporting/ReportComparer.cs, M src/Test.Benchmark/Runners/ConnectRunner.cs |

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

