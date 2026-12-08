# Switchboard benchmark results

Where Switchboard stands after round 0 (2026-12-08): routing across four HTTP listeners and payload integrity are
exact (1.0000 on every probe, including 4 MiB streamed and chunked bodies in both directions). With listener
keep-alive on, the proxy adds about 0.1 ms at p50 for a single client and sustains about 41,000 requests per
second on this machine. With the shipped listener settings, Switchboard closes every client connection, which
caps throughput near 14,000 requests per second and exhausts a single client's ephemeral ports under sustained
load. A restarted origin takes about 22 s to come back, set by passive ejection rather than health checks.

## Hardware and environment

| | |
|---|---|
| Machine | Apple M5 Max, 18 logical processors, 128 GiB, macOS 26.6 (arm64) |
| Runtime | .NET 10.0.14, Release builds |
| Ephemeral ports | 49152 to 65535; `net.inet.tcp.msl` 15000 (30 s TIME_WAIT) |
| Shared with | Nothing else ran during the measurements. The harness, the stub origins, and Switchboard share the machine |
| Database | SQLite in a fresh `benchmarks/.run/server/` per run |

## Round 0 (`round0`)

Product commit `11486b9` (`feature/v7.0`), harness commit `ecac356`. Reports in `benchmarks/results/` (not
committed): `20261208-002258-routing-multilistener-round0`, `20261208-002301-load-multilistener-round0`,
`20261208-002608-load-multilistener-round0-keepalive`, `20261208-002911-connect-multilistener-round0`,
`20261208-002923-failover-multilistener-round0-keepalive`, `20261208-003040-load-multilistener-round0-history-off`,
`20261208-003112-load-multilistener-round0-origin-defaults`.

### Routing and payload integrity

| Arm | Executions | Passed | Correct-route rate | Integrity rate | Origins seen |
|---|---:|---:|---:|---:|---:|
| switchboard | 208 | 208 | 1.0000 | 1.0000 | 10/10 |
| direct | 176 | 176 | 1.0000 | 1.0000 | 10/10 |

Negative probes (a path another listener serves, or nothing serves) got `400` from Switchboard and never reached
a stub.

### Load, listener keep-alive on (`round0-keepalive`)

1 KiB responses, round robin over the four listeners' `/api/` routes; 5 s warmup and 10 s measured per level.

| Arm | Mode | Level | Req/s | p50 ms | p95 ms | p99 ms | Errors | Server peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 6,627 | 0.131 | 0.230 | 0.619 | 0 | 188 MiB |
| switchboard | closed | 16 | 37,053 | 0.333 | 1.240 | 1.405 | 0 | 211 MiB |
| switchboard | closed | 64 | 41,108 | 1.200 | 2.613 | 3.143 | 0 | 214 MiB |
| switchboard | open | 1,000/s | 999 | 0.186 | 0.276 | 0.371 | 0 | 216 MiB |
| switchboard | open | 5,000/s | 4,997 | 0.174 | 0.319 | 0.852 | 0 | 158 MiB |
| switchboard | open | 10,000/s | 9,994 | 0.216 | 0.793 | 1.643 | 0 | 219 MiB |
| direct | closed | 1 | 29,908 | 0.030 | 0.057 | 0.088 | 0 | |
| direct | closed | 16 | 138,707 | 0.107 | 0.137 | 0.163 | 0 | |
| direct | closed | 64 | 146,559 | 0.411 | 0.475 | 0.595 | 0 | |
| direct | open | 10,000/s | 9,994 | 0.040 | 0.118 | 2.955 | 0 | |

### Load, shipped listener settings (`round0`, keep-alive off)

| Arm | Mode | Level | Req/s | p50 ms | p95 ms | p99 ms | Errors |
|---|---|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 4,487 | 0.199 | 0.334 | 0.618 | 0 |
| switchboard | closed | 16 | 13,642 | 1.010 | 1.860 | 2.764 | 0 |
| switchboard | closed | 64 | 0 | | | | 35,828 |
| switchboard | open | 1,000/s | 1,000 | 0.273 | 0.454 | 14.441 | 0 |
| switchboard | open | 5,000/s | 4,997 | 0.300 | 1.108 | 11.857 | 0 |
| switchboard | open | 10,000/s | 1,867 | 0.372 | 8,644.8 | 8,772.2 | 72,381 |
| direct | closed | 64 | 147,703 | 0.403 | 0.460 | 1.726 | 0 |

The 64-worker and 10,000/s levels failed with `Can't assign requested address`: by then the client had used its
16,384 ephemeral ports on connections Switchboard closed after one response. A 3 s smoke run at 64 workers
(before the ports ran out) reached 16,851 req/s.

### Variants (keep-alive on, closed loop)

| Variant | 16 workers | 64 workers | Server peak |
|---|---:|---:|---:|
| `round0-keepalive` (history on, bench origin limits) | 37,053 req/s | 41,108 req/s | 214 MiB |
| `round0-history-off` | 45,914 req/s | 50,805 req/s | 143 MiB |
| `round0-origin-defaults` (`MaxParallelRequests` 10, `RateLimitRequestsThreshold` 30; 5 s windows) | 36,073 req/s | 37,926 req/s | 206 MiB |

### Connection setup (`round0`, shipped listener settings)

| Arm | Connect p50 | First request p50 | First request p99 | Sequential conn/s | Parallel conn/s (16 workers) |
|---|---:|---:|---:|---:|---:|
| switchboard | 0.045 ms | 0.271 ms | 0.846 ms | 3,034 | 16,043 |
| direct | 0.048 ms | 0.106 ms | 0.190 ms | 8,013 | 23,628 |

1,000 idle keep-alive connections held through Switchboard: all stayed open; about 1.7 KiB of server memory each.

### Failover (`round0-keepalive`)

One origin of `rest` stopped after 3 s of steady load (8 workers), restarted 8 s later.

| Scenario | Requests while stopped | Errors while stopped | Failover time | Served by stopped origin | p99 steady / stopped | Recovery |
|---|---:|---:|---:|---:|---:|---:|
| retry (`MaxRetries` 1) | 248,171 | 0 | 0 ms | 0 | 1.26 / 1.02 ms | 22.0 s |
| noretry | 247,880 | 6 (502, in flight at the stop) | 2 ms | 0 | 1.00 / 1.01 ms | 22.0 s |

Recovery is 30 s (`EjectionDurationMs` default) minus the 8 s the origin was down; a run with 6 s down recovered in
24 s. Health checks pass about 2 s after the restart, but the passive ejection keeps the origin out.

## Round 1 (`round1-c72ddc4`, `round1-tcp-9e768dd`)

Product commit `c72ddc4` for HTTP and `9e768dd` for TCP (`feature/v7.0`, after K1: keep-alive on by default, early
return from passive ejection). Same machine as round 0. The stack now has 4 HTTP and 4 TCP listeners, 10 HTTP and 6
TCP stubs. Reports in `benchmarks/results/` (not committed) with those labels.

### HTTP load, shipped listener settings (keep-alive now on)

| Arm | Mode | Level | Req/s | p50 ms | p95 ms | p99 ms | Errors | Server peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 7,728 | 0.117 | 0.182 | 0.236 | 0 | 139 MiB |
| switchboard | closed | 16 | 33,665 | 0.334 | 1.453 | 2.645 | 0 | 216 MiB |
| switchboard | closed | 64 | 36,697 | 1.104 | 3.381 | 5.451 | 0 | 224 MiB |
| switchboard | open | 10,000/s | 9,994 | 0.212 | 0.664 | 1.222 | 0 | 168 MiB |
| direct | closed | 64 | 149,841 | 0.405 | 0.458 | 0.546 | 0 | |

The `-keepalive` pass (now the same setting) measured 37,778 req/s and p99 4.365 ms at 64 workers. Round 0 with
keep-alive on measured 41,108 req/s and p99 3.143 ms with only HTTP listeners in the stack; the difference (about 8%)
is to be checked in round 2. With shipped settings the stack no longer exhausts client ports (round 0: 13,642 req/s).

Connection setup: first request p50 0.236 ms, 16,332 connections per second in parallel, 62.8 KiB per held
connection. Failover: 0 errors of 236,474 requests while an origin was stopped (with retries), recovery 1,352 ms
(round 0: the full 30 s ejection window); without retries 6 errors, recovery 1,842 ms.

### TCP routing and integrity

| Arm | Executions | Passed | Correct-route rate | Integrity rate | Origins seen |
|---|---:|---:|---:|---:|---:|
| switchboard | 80 | 80 | 1.0000 | 1.0000 | 6/6 |
| direct | 78 | 78 | 1.0000 | 1.0000 | 6/6 |

### TCP load (round trips on held connections)

| Arm | Mode | Level | Round trips/s | p50 ms | p95 ms | p99 ms | Errors | Server peak |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| switchboard | closed | 1 | 12,372 | 0.077 | 0.114 | 0.137 | 0 | 119 MiB |
| switchboard | closed | 16 | 54,383 | 0.292 | 0.351 | 0.379 | 0 | 122 MiB |
| switchboard | closed | 64 | 57,103 | 1.118 | 1.236 | 1.294 | 0 | 129 MiB |
| switchboard | open | 10,000/s | 9,994 | 0.108 | 0.149 | 0.170 | 0 | 136 MiB |
| switchboard-pp2 | closed | 64 | 56,563 | 1.129 | 1.249 | 1.317 | 0 | 136 MiB |
| switchboard-pp2 | open | 10,000/s | 9,994 | 0.110 | 0.155 | 0.178 | 0 | 139 MiB |
| direct | closed | 64 | 147,912 | 0.430 | 0.474 | 0.504 | 0 | |
| direct | open | 10,000/s | 9,994 | 0.032 | 0.042 | 0.062 | 0 | |

PROXY v2 costs about 1% of round-trip throughput at 64 connections and 0.02 ms at p99.

### TCP connection setup, failover, and drain

| Arm | Connect p50 | First round trip p50 | First round trip p99 | Parallel conn/s | Memory per held connection |
|---|---:|---:|---:|---:|---:|
| switchboard | 0.038 ms | 0.232 ms | 0.423 ms | 8,771 | 54.2 KiB |
| switchboard-pp2 | 0.057 ms | 0.333 ms | 0.426 ms | 8,146 | |
| direct | 0.042 ms | 0.090 ms | 0.147 ms | 18,855 | |

Failover with an origin stopped mid-run: new connections, 2 errors of 64,212, recovery 1,142 ms; persistent
connections, 4 errors of 381,073, recovery 1,931 ms; no connection reached the stopped origin. Drain: 10 of 10 held
connections stayed until the drain timeout (closed at 5,077 ms against `DrainTimeoutMs` 5000), 0 of 242 new
connections reached the drained origin, undrain recovery 29 ms.

## Defects found by the benchmarks

| Finding | Status |
|---|---|
| Gateway listeners send `Connection: close` on every response by default (`IO.EnableKeepAlive` false) | Fixed in K1 (D24), measured in round 1 |
| A passive ejection outlasts passing health checks after an origin recovers | Fixed in K1 (D25), measured in round 1 |
| TCP `RoundRobin` sent every connection to the first origin (selection on a cloned endpoint) | Fixed in bfa02cd, `V7Int_Tcp` `RoundRobinSpread` |
| A path no endpoint serves gets `400 No matching API endpoint found` rather than `404` | Open, `IMPROVEMENTS.md` 4 |

Harness defects found and fixed during round 0: the stub parsed payload seeds above 2^63 as 0 (half the
download checksums failed in both arms; the direct arm caught it); the open-loop scheduler first used
`Task.Delay(1)` and sent in timer-tick bursts, which inflated direct-arm p50 to 0.7 ms.

## Environment notes

- Without keep-alive, sustained load from one client exhausts macOS's 16,384 ephemeral ports in seconds (TIME_WAIT
  is 30 s). This is a property of the client host, triggered by the product default above.
- Direct-arm throughput (about 147,000 req/s) is the ceiling of the harness and the Kestrel stubs on this machine,
  not a property of Switchboard.

## Known weaknesses of the suite

- Harness, stubs, and Switchboard share one machine, so absolute numbers include contention between them.
- No confidence intervals on latency yet; one run per level.
- No server-side stage breakdown (Switchboard exports OTLP only).
- The load mix is uniform 1 KiB, all 200, with no origin latency.
- HTTP/1.1 only, no TLS. No TCP scenarios until the TCP proxy lands.
