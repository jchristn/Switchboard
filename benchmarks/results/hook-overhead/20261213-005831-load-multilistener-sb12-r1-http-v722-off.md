# Switchboard benchmark: load (multilistener, sb12-r1-http-v722-off)

**Result: passed**

## Provenance

| Field | Value |
|---|---|
| Started (UTC) | 2026-12-13 00:58:31 |
| SUT URL | http://127.0.0.1:26000 |
| Product commit | unknown |
| Harness | 1.0.0 at unknown |
| Server assembly | src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll (sha256 b21fd7fc5a8e, core c00070482717) |
| Hooks arm | off |
| Machine | (scrubbed) (id 39f56b3124f4907c) |
| OS | macOS 26.6.0 (Arm64) |
| CPU | Apple M5 Max, 18 logical processors, 131072.0 MiB |
| Runtime | .NET 10.0.14 |
| Dataset | multilistener (sha256 65dc612e6500) |
| HTTP client | SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer 1024, timeout 30 s, pooled lifetime 10 min, no proxy, no redirects, no decompression |
| Environment note | SB-12 A/B round r1 (forward) |
| Server ready | 656 ms |
| Server memory at start | 121.6 MiB |
| Command line | `Switchboard.Benchmark load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false --repo-root (v7.2.2 tree) --configuration Release --label sb12-r1-http-v722-off --hooks off --environment-note SB-12 A/B round r1 (forward)` |
| Options | analytics=true, capture-sni=true, concurrency=1,64, configuration=Release, connections=1024, diagnostics=true, direct=false, duration=10, environment-note=SB-12 A/B round r1 (forward), history=true, hooks=off, inbound-proxy-v2=false, keepalive=true, label=sb12-r1-http-v722-off, listeners=4, max-outstanding=10000, max-parallel=1024, max-retries=1, method=GET, modes=closed,open, origins-per-group=2, port-base=26000, protocol=http, rate-limit-threshold=100000, rates=1000,10000, repo-root=(given), scrub=false, server=src/Switchboard.Server/bin/Release/net10.0/Switchboard.Server.dll, server-log-severity=2, size=1024, startup-timeout=60, tcp-drain-timeout=5000, tcp-listeners=2, warmup=5 |

## Notes

- Response body 1024 bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).
- Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.
- Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.
- Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.

## Load

Closed loop: latency from the actual send. Open loop: latency from the scheduled send (no coordinated omission).

| Arm | Mode | Level | Req/s | p50 ms | p90 ms | p95 ms | p99 ms | Max ms | Mean ms | Errors | Error rate | Server mem start | Server mem peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 3943 | 0.246 | 0.314 | 0.337 | 0.442 | 6.3 | 0.253 | 0 | 0.0000 | 152.1 MiB | 160.1 MiB |
| switchboard | closed | 64 | 32105 | 1.225 | 3.612 | 3.924 | 6.293 | 24.1 | 1.993 | 0 | 0.0000 | 233.9 MiB | 244.0 MiB |
| switchboard | open | 1000 | 999 | 0.365 | 0.494 | 0.754 | 2.750 | 10.4 | 0.446 | 0 | 0.0000 | 243.6 MiB | 245.2 MiB |
| switchboard | open | 10000 | 9994 | 0.404 | 3.742 | 6.151 | 23.644 | 58.6 | 1.783 | 0 | 0.0000 | 646.0 MiB | 746.4 MiB |

### Timeline around the failure: switchboard/open/10000

Evidence (server data and logs, the whole timeline, every health check): `benchmarks/results/20261213-005831-load-multilistener-sb12-r1-http-v722-off/failed-switchboard-open-10000`.

- [gateway or network] Probes reached the stubs and were answered within 50 ms, but the gateway recorded the result up to 1108 ms later at 00:59:23. The response's way back (loopback) or the gateway's continuation after it (thread pool) was slow.
- [gateway] The gateway's liveness route answered slowly or not at all while the harness ran on time: 00:59:21 1883 ms; 00:59:23 4062 ms.
- Points at: gateway or network, then gateway.

Client: sent, ok, failed (main kind), in flight, slowest ms. Gateway: `/_sb/health` slowest ms (failed), `analytics/live` ActiveRequests and call ms, unhealthy HTTP origins, health checks recorded ok/failed (failed with no stub arrival), slowest stub-arrival-to-recorded ms. Stubs: origins that got a health check / all, longest gap between health checks ms, requests, slowest handler ms. Harness: GC pause ms, thread pool queue, monitor tick late ms, CPU %. Server: CPU %. Empty: not measured.

| UTC | Phase | Sent | Ok | Failed | In flight | Client max ms | Liveness ms | GW active | Mgmt ms | Unhealthy | Checks ok/fail | Probe to recorded ms | Probed | Probe gap ms | Stub req | Stub max ms | GC pause ms | TP queue | Tick late ms | Harness CPU % | Server CPU % |
|---|---|---:|---:|---|---:|---:|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 00:59:18 | warmup | 3084 | 3081 | 0 | 3 | 3.8 | 0.4 | 2 | 0.5 | 0 |  |  | 0/10 |  | 3777 | 0.1 | 0.8 | 0 | 2 | 401 | 422 |
| 00:59:19 | warmup | 10000 | 10000 | 0 | 3 | 12.1 | 0.2 | 24 | 3.2 | 0 |  |  | 10/10 | 899 | 10010 | 0.1 | 4.8 | 3 | 2 | 405 | 419 |
| 00:59:20 | warmup | 10000 | 9984 | 0 | 19 | 7.1 | 0.1 | 1 | 2.3 | 0 |  |  | 10/10 | 1000 | 9994 | 0.1 | 4.5 | 1 | 2 | 409 | 407 |
| 00:59:21 | warmup | 9999 | 4697 | 0 | 5321 | 531.8 | 1882.7 | 4021 | 1500.9 |  | 10/0 | 0.1 | 10/10 | 1001 | 5893 | 6.2 | 5.1 | 27 | 2 | 278 | 342 |
| 00:59:22 | warmup | 10000 | 658 | 4663 (dropped-outstanding-cap) | 10000 | 1553.2 |  |  |  |  |  |  | 10/10 | 1119 | 935 | 0.0 | 18.5 | 46 | 2 | 152 | 658 |
| 00:59:23 | warmup | 6917 | 787 | 6258 (dropped-outstanding-cap) | 9872 | 2414.2 | 4061.9 | 4003 | 16.9 | 10 | 0/10 | 1107.9 | 0/10 | 1785 | 1534 | 0.1 | 0.0 | 1 | 1 | 101 | 970 |
| 00:59:24 | warmup | 0 | 197 | 181 (status-502) | 9494 | 3334.1 |  |  |  |  | 0/10 (10 no arrival) |  | 0/10 | 2785 | 1138 | 0.2 | 0.0 | 1 | 1 | 25 | 960 |
| 00:59:25 | warmup | 0 | 548 | 563 (status-502) | 8383 | 4394.7 |  |  |  |  | 0/10 (10 no arrival) |  | 0/10 | 3785 | 530 | 0.1 | 0.0 | 0 | 1 | 41 | 756 |
| 00:59:26 | warmup | 0 | 567 | 885 (status-502) | 6931 | 5179.8 |  |  |  |  | 0/10 (10 no arrival) |  | 0/10 | 4785 | 65 | 0.1 | 0.0 | 1 | 1 | 45 | 400 |
| 00:59:27 | warmup | 0 | 573 | 855 (status-502) | 5503 | 6248.7 | 33.8 | 2466 | 126.2 | 10 | 0/10 (7 no arrival) | 203.5 | 3/10 | 5785 | 3 | 0.0 | 0.0 | 0 | 1 | 44 | 422 |
| 00:59:28 | warmup | 0 | 1694 | 1303 (status-502) | 2506 | 7285.5 | 1074.5 |  |  |  | 0/10 (10 no arrival) |  | 0/10 | 6785 | 0 | 0.0 | 0.0 | 1 | 1 | 50 | 335 |
| 00:59:29 | warmup | 0 | 356 | 2149 (status-502) | 1 | 7609.9 | 13.3 | 22 | 19.1 | 9 | 11/9 (1 no arrival) | 151.7 | 10/10 | 7232 | 19 | 0.0 | 0.0 | 0 | 1 | 40 | 131 |
| 00:59:30 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.3 | 0 | 0.5 | 9 | 10/0 | 0.1 | 10/10 | 1000 | 10 | 0.0 | 0.0 | 0 | 1 | 4 | 4 |
| 00:59:31 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.5 | 0 | 0.7 | 0 | 10/0 | 0.1 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 0 | 1 | 7 | 2 |
| 00:59:32 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.5 | 0 | 0.6 | 0 | 10/0 | 0.1 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 4 | 5 |
| 00:59:33 | warmup | 0 | 0 | 0 | 1 | 0.0 | 4.0 | 0 | 0.5 | 0 | 10/0 | 3.8 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 7 | 3 |
| 00:59:34 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.6 | 0 | 0.5 | 0 | 10/0 | 0.2 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 6 | 2 |
| 00:59:35 | warmup | 0 | 0 | 0 | 1 | 0.0 | 10.1 | 0 | 0.5 | 0 | 10/0 | 8.3 | 10/10 | 1011 | 10 | 0.0 | 0.0 | 1 | 1 | 5 | 4 |
| 00:59:36 | warmup | 0 | 0 | 0 | 1 | 0.0 | 21.6 | 0 | 0.5 | 0 | 10/0 | 0.9 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 1 | 1 | 12 | 2 |
| 00:59:37 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 0.6 | 0 | 10/0 | 0.2 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 4 | 2 |
| 00:59:38 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 1.0 | 0 | 10/0 | 0.3 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 0 | 1 | 5 | 5 |
| 00:59:39 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.5 | 0 | 0.5 | 0 | 10/0 | 0.3 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 0 | 1 | 4 | 2 |
| 00:59:40 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 0.4 | 0 | 10/0 | 0.1 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 1 | 1 | 5 | 3 |
| 00:59:41 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 0.5 | 0 | 10/0 | 0.1 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 4 | 3 |
| 00:59:42 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.6 | 0 | 0.6 | 0 | 10/0 | 0.3 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 0 | 1 | 5 | 2 |
| 00:59:43 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.5 | 0 | 0.4 | 0 | 10/0 | 0.1 | 10/10 | 1003 | 10 | 0.0 | 0.0 | 0 | 1 | 5 | 2 |
| 00:59:44 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 1.0 | 0 | 10/0 | 0.1 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 0 | 1 | 8 | 2 |
| 00:59:45 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 0.4 | 0 | 10/0 | 0.2 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 1 | 1 | 5 | 3 |
| 00:59:46 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.5 | 0 | 0.5 | 0 | 10/0 | 0.1 | 10/10 | 1003 | 10 | 0.0 | 0.0 | 0 | 1 | 5 | 16 |
| 00:59:47 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.3 | 0 | 53.6 | 0 | 10/0 | 0.1 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 3 | 22 |
| 00:59:48 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.3 | 0 | 0.5 | 0 | 10/0 | 0.1 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 1 | 1 | 4 | 24 |
| 00:59:49 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 0.5 | 0 | 10/0 | 0.2 | 10/10 | 1001 | 10 | 0.0 | 0.0 | 0 | 1 | 5 | 22 |
| 00:59:50 | warmup | 0 | 0 | 0 | 1 | 0.0 | 0.4 | 0 | 1.9 | 0 | 10/0 | 0.1 | 10/10 | 1002 | 10 | 0.0 | 0.0 | 0 | 1 | 3 | 26 |
| 00:59:51 | measured | 839 | 821 | 1 (timeout) | 18 | 3.5 | 0.4 | 0 | 0.5 | 0 | 10/0 | 0.1 | 10/10 | 1002 | 832 | 0.0 | 0.0 | 0 | 1 | 54 | 87 |
| 00:59:52 | measured | 10000 | 10015 | 0 | 3 | 9.1 | 1.0 | 2 | 8.9 | 0 | 10/0 | 0.7 | 10/10 | 1001 | 10025 | 0.1 | 0.0 | 4 | 1 | 381 | 559 |
| 00:59:53 | measured | 10000 | 9975 | 0 | 28 | 56.8 | 10.1 | 31 | 5.3 | 0 | 10/0 | 0.6 | 10/10 | 1001 | 9991 | 0.1 | 0.0 | 2 | 1 | 340 | 543 |
| 00:59:54 | measured | 10000 | 10024 | 0 | 4 | 12.9 | 0.4 | 1 | 27.2 | 0 | 10/0 | 1.2 | 10/10 | 1001 | 10029 | 0.1 | 0.0 | 0 | 1 | 376 | 561 |
| 00:59:55 | measured | 10000 | 10001 | 0 | 3 | 10.3 | 1.6 | 8 | 11.1 | 0 | 10/0 | 1.0 | 10/10 | 1002 | 10009 | 0.0 | 0.0 | 1 | 1 | 400 | 566 |
| 00:59:56 | measured | 10000 | 10000 | 0 | 3 | 30.4 | 1.0 | 180 | 9.0 | 0 | 10/0 | 0.9 | 10/10 | 1003 | 10011 | 0.1 | 16.2 | 0 | 1 | 403 | 554 |

