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

## Round 2 open-loop failure at 5,000/s (`round2-d7050f2`): the machine slept

In round 2 (`d7050f2`, analytics merged) the HTTP open loop at 5,000/s failed in both passes while 1,000/s and
10,000/s were clean: 3,238 req/s, p99 3,724 ms, 13,768 errors (9,341 `502`, 4,427 over the in-flight cap) with
shipped settings; 1,983 req/s, p99 13,309 ms, 7,928 errors in the `-keepalive` pass. Nothing in Switchboard caused
it. The laptop was on battery with a 1 minute idle sleep timer, and `pmset -g log` shows `Entering Sleep state due
to 'Idle Sleep'` at 14:50:13 and 14:53:57 UTC, inside the 5,000/s window of each pass (both started about 60 s into
their run, which is why the offset matched). While the machine sleeps nothing runs; at wake every in-flight health
check has timed out, so every origin goes unhealthy at once and requests get `502` ("after 0 origin attempts")
until the checks pass again, while the open loop's backlog hits `--max-outstanding`.

Evidence from a reproduction on 2026-12-08 (`stall-r1`, before the fix): request history recorded no request
between 15:09:21 and 15:12:32 and between 15:13:18 and 15:14:17 UTC, yet the requests on either side of each gap
took at most 6 ms (`Stopwatch` does not advance during sleep on macOS); an independent shell sampler stopped for the
same 59 s; `pmset -g log` has `Sleep` at 15:09:20 and 15:13:17 (`Maintenance Sleep`) and wake at 15:12:32 and
15:14:17. At 15:14:19 to 15:14:21 the server logged every origin unhealthy (`Timeout`) and the `502`s followed. With
the machine awake the same build ran open 5,000/s with p99 0.766 ms and 0 errors (`stall-repro`).

Fix (harness): every command now holds an idle-sleep assertion while it runs (`caffeinate -i -s -w` on macOS,
`SetThreadExecutionState` on Windows) and watches for sleeps and freezes; a report that spans one is marked
incomplete (exit 3) with the window in UTC, instead of reading as a latency regression. A 5 s `SIGSTOP` of the harness
was reported as `freeze of 4.9 s` and exit 3.

Reruns after the fix (`b1stall-a`, `b1stall-b`, each with its `-keepalive` pass, product `af9c5da`):

| Report | Open 1,000/s p99 | Open 5,000/s p99 | Open 10,000/s p99 | Errors |
|---|---:|---:|---:|---:|
| `b1stall-a` | 0.374 ms | 0.796 ms | 1.240 ms | 0 |
| `b1stall-a-keepalive` | 0.341 ms | 0.814 ms | 1.248 ms | 0 |
| `b1stall-b` | 0.297 ms | 0.841 ms | 3,554.541 ms (3,968 req/s) | 50,946 at 10,000/s |
| `b1stall-b-keepalive` | 0.412 ms | 0.818 ms | 1.359 ms | 0 |

Open 5,000/s is clean in all four (p99 0.80 to 0.84 ms, 0 errors; round 1 had 0.825 ms). One level of `b1stall-b`
failed with no sleep or freeze detected and no sleep in `pmset -g log`: open 10,000/s at about 15:27:45 UTC, 32,411
`502` and 18,535 over the in-flight cap, max 3.9 s, the same shape as the sleeps (every origin unhealthy at once).
It did not come back in eight more runs of the switchboard arm (three full sequences, four of closed 64 then open
10,000/s, one of open 10,000/s for 120 s, all 0 errors, a liveness probe every 100 ms never slower than 200 ms), so
its cause is open. The bench origins check health every 1,000 ms with a 1,000 ms timeout and `UnhealthyThreshold`
2, so any stall of about 2 s on the gateway or in the harness process (which hosts the stub origins) marks every
origin unhealthy and turns into seconds of `502`.

## TCP SNI capture cost (`Listeners.Tcp[].CaptureSni`)

Product `af9c5da`, 2026-12-08, `--protocol tcp --direct false --proxy-v2 false`, run once each in the order on,
off, off, on (`--capture-sni`). The clients send plain bytes, so every connection pays the capture's look at its
first read and finds no ClientHello, the common case for RESP and MCP over TCP.

| `CaptureSni` | Closed 64 round trips/s | Closed 64 p99 | First round trip p50 | First round trip p99 | New conn/s |
|---|---:|---:|---:|---:|---:|
| true | 55,794 / 56,803 | 1.323 / 1.302 ms | 0.242 / 0.250 ms | 0.385 / 0.419 ms | 8,568 / 8,280 |
| false | 56,284 / 55,584 | 1.313 / 1.327 ms | 0.259 / 0.288 ms | 0.444 / 0.378 ms | 8,336 / 8,210 |

No measurable cost: the means differ by under 1% (56,299 against 55,934 round trips/s, capture on faster) and the
first round trip by less than run-to-run noise. Keep the default on.

## v7.0.1 baseline (`v7.0.1`, 2026-12-09 UTC)

The reference for the 7.1.0 work (E0.1 in [`archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md`](../archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md)):
`run-baseline.sh v7.0.1 --scrub` on a clean worktree at `a14299b` (the v7.0.1 release plus the plan; the tree was
dirty only with generated `*.xml` files). Same machine as above, nothing else running. The reports are committed in
[`baselines/v7.0.1/`](baselines/v7.0.1/). Listener keep-alive is on in both HTTP load runs (the shipped default
since v7), so `v7.0.1` and `v7.0.1-keepalive` are two samples of the same configuration.

| Measurement | Through Switchboard | Direct (no proxy) |
|---|---|---|
| HTTP routing and integrity (208 / 176 executions) | 1.0000 / 1.0000 | 1.0000 / 1.0000 |
| HTTP closed loop, 1 worker: req/s, p50 (two samples) | 1,815 and 6,304; 0.218 and 0.133 ms | 26,875 and 21,808; 0.032 and 0.037 ms |
| HTTP closed loop, 16 workers: req/s, p95 | 33,531 and 34,668; 1.499 and 1.405 ms | 134,684; 0.143 ms |
| HTTP closed loop, 64 workers: req/s, p50 / p95 / p99 | 34,924; 1.310 / 3.246 / 4.504 ms (second sample 37,003) | 143,921; 0.418 / 0.481 / 0.612 ms |
| HTTP open loop 10,000/s: p50 / p95 / p99 | 0.221 / 1.091 / 2.366 ms | 0.037 / 0.055 / 0.101 ms |
| HTTP new connection: connect p50; first request p50 / p99 | 0.039 ms; 0.246 / 0.395 ms | 0.039 ms; 0.077 / 0.146 ms |
| HTTP new connections per second, 16 workers | 15,983 | 23,901 |
| HTTP failover with retries: errors while stopped; recovery | 0 of 233,008; 1.3 s | |
| HTTP failover without retries: errors; failover time; recovery | 8 of 237,791; 4 ms; 1.8 s | |
| TCP routing and integrity (80 / 78 executions) | 1.0000 / 1.0000 | 1.0000 / 1.0000 |
| TCP closed loop, 64 connections: round trips/s, p50 | 56,250; 1.136 ms (rerun 52,955) | 143,317; 0.435 ms |
| TCP open loop 10,000/s: p50 / p99 | 0.115 / 0.194 ms | 0.034 / 3.432 ms |
| TCP PROXY v2 arm, closed 64: round trips/s, p50 | 57,506; 1.096 ms (rerun 61,579) | |
| TCP new connection: first round trip p50; connections per second | 0.229 ms; 8,832 (PROXY v2: 0.317 ms; 6,817) | 0.232 ms; 13,248 |
| TCP failover, new connection per operation: errors while stopped; recovery | 5,951 of 5,951; 1.2 s | |
| TCP failover, held connections: errors; recovery | 4 of 369,402; 1.3 s | |
| TCP drain: early closes; still open after `DrainTimeoutMs`; new connections to the drained origin | 0; 0; 0 of 238 | |

One level failed in the first TCP load run: the PROXY v2 arm at open 5,000/s had 33,243 errors (32,703
`AddressNotAvailable` and 540 `ConnectionReset` on connect), and the 10,000/s level right after it was clean. That is
the client running out of ephemeral ports (about 3,100 sockets were still in `TIME_WAIT` after the run), not the
proxy. `load --protocol tcp` run again on its own (`v7.0.1-rerun`) passed every level with no errors. Both reports
are kept. The closed-loop 1-worker HTTP numbers differ by a factor of three between the two samples, with p99 of
9.0 ms in the slower one; compare single-worker HTTP numbers only across several samples.

## Hook overhead (7.1.0)

What the 7.1.0 hooks cost when an embedding application assigns them and they do nothing, and whether a server
that assigns none pays anything (item E12 of [`archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md`](../archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md)).
The arms and hypotheses are in [`BENCHMARKING.md`](../docs/BENCHMARKING.md#hook-overhead-710); the scrubbed reports
are committed in [`results/hook-overhead/`](results/hook-overhead/).

Provenance: commit `8f1f977` (tree dirty only with the generated `*.xml` files and the benchmark documents being
written), Release build, Apple M5 Max (18 cores), macOS 26.6, .NET 10.0.14, machine fingerprint `a4770c99b950a2b5`
(the round 0 and v7.0.1 machine). 2026-12-09 UTC. Four rounds of `benchmarks/run-hook-overhead.sh` with `--scrub`:
`e12-r0` and `e12-r2` in forward order, `e12-r1` and `e12-r3` reversed, about 10 minutes each. Other agents run test
suites on this machine, so each round waited until no test process ran and the CPU was at least 85% idle (polled
every 3 minutes), and the load is in each report's environment note:

| Round | Started (UTC) | Before | After |
|---|---|---|---|
| `e12-r0` | 07:05 | no test process; load 4.38; CPU 94% idle | no test process; load 13.9 (the round's own) |
| `e12-r1` | 07:15 | no test process; load 11.2 (the previous round); CPU 95% idle | one test process; load 14.1 |
| `e12-r2` | 07:28 | no test process; load 2.26; CPU 96% idle | one test process; load 14.2 |
| `e12-r3` | 07:42 | no test process; load 4.33; CPU 96% idle | one test process; load 13.2 |
| `e12-ab1` to `e12-ab4` | 08:39 | one test process of another agent (22% of one core); CPU 86 to 96% idle for the 45 minutes before; load 1.56 | load 18.6 |

Two levels were plainly disturbed: `e12-r0` `off` closed 64 (7,783 req/s, p95 22 ms) and `e12-r3` `off` closed 1
(932 req/s; closed 64 30,938 in the same run). No level had an error.

Values are medians of the four rounds, through Switchboard only (`--direct false`). HTTP and WebSocket at 1 KiB, keep-alive
on, history and analytics on (shipped defaults).

| Shape | Arm | Closed 1: req/s, p50 ms | Closed 64 (WebSocket: 16): req/s | Open 1,000/s p50 ms | Open 10,000/s p50 ms |
|---|---|---|---|---|---|
| HTTP GET | `off` (server) | 6,427; 0.131 | 33,423 (undisturbed rounds 35,908 and 36,625) | 0.200 | 0.223 |
| HTTP GET | `none` (host) | 7,122; 0.122 | 34,894 | 0.193 | 0.223 |
| HTTP GET | `decision` | 7,113; 0.125 | 35,504 | 0.193 | 0.226 |
| HTTP GET | `completion` | 5,937; 0.143 (0.123 to 0.154 in the three undisturbed rounds) | 36,358 | 0.190 | 0.223 |
| HTTP GET | v7.0.1 baseline | 1,815 and 6,304; 0.218 and 0.133 | 34,924 and 37,003 | 0.196 and 0.233 | 0.221 and 0.244 |
| HTTP POST 4 KiB | `none` | 6,172; 0.139 | 22,588 | 0.199 | |
| HTTP POST 4 KiB | `body-transform` | 5,996; 0.145 | 21,834 (-3.3%) | 0.206 | |
| WebSocket 1 KiB | `none` (byte tunnel) | 10,533; 0.091 | 52,189 | | |
| WebSocket 1 KiB | `websocket` (interceptor) | 10,578; 0.091 | 52,672 | | |

TCP, 1 KiB echo round trips on held connections, and `connect --protocol tcp --hold 0` (16 workers):

| Arm | Closed 1: round trips/s, p50 ms | Closed 64: round trips/s | New connections per second | First round trip p50 ms |
|---|---|---|---|---|
| `off` (server, byte relay) | 12,077; 0.079 | 56,162 | 8,428 | 0.258 |
| `none` (host) | 12,158; 0.078 | 56,197 | 8,196 | 0.257 |
| `tcp-handler` (`TcpRelay.PumpAsync`) | 12,013; 0.079 | 56,104 | 8,174 | 0.255 |
| `completion` | 12,040; 0.079 | 56,097 | 8,225 | 0.261 |
| `inbound` (`off` with `--inbound-proxy-v2 true`) | 12,137; 0.078 | 56,696 | 7,975 | 0.294 |
| v7.0.1 baseline | 11,065 and 10,758; 0.082 and 0.085 | 56,250 and 52,955 | 8,832 | 0.229 |

TCP relay against a v7.0.1 build in one session (`e12-ab1` to `e12-ab4`: the v7.0.1 server from `a14299b` passed with
`--server`, alternating with this commit, `connect --connections 2000 --duration 5` and closed 64):

| Build | New connections per second (4 runs) | First round trip p50 ms | Closed 64 round trips/s |
|---|---|---|---|
| v7.0.1 | 8,541, 8,056, 8,138, 8,111 (median 8,125) | 0.262, 0.228, 0.237, 0.253 (median 0.245) | 56,056, 56,552, 56,151, 56,500 (median 56,325) |
| 7.1.0 work, no handler | 8,029, 8,116, 8,059, 8,011 (median 8,044, -1.0%) | 0.246, 0.242, 0.253, 0.247 (median 0.247) | 56,678, 58,427, 55,752, 57,359 (median 57,018) |

What it means:

- **No hook assigned costs nothing measurable.** HTTP closed 64 through the server matches v7.0.1 in the undisturbed
  rounds; TCP matches it in the same session (-1.0% connections per second, +1.2% round trips per second). The 4.6%
  gap to the committed TCP baseline came from comparing across sessions: the same-session A/B does not show it, so
  E8's shared pump (a few objects per connection) is not visible at this resolution.
- **The embedded host is the server.** `none` against `off`: identical on TCP; on HTTP inside the 3 to 4% spread that
  separates host arms that differ in nothing on the request path.
- **An empty decision hook costs about 2 to 3 microseconds at p50**, far under the 50 microsecond budget.
- **A 4 KiB buffered body and a `Buffered` transform cost about 6 to 7 microseconds at p50 and 3.3% of closed 64
  throughput.**
- **A pass-through TCP handler and a forwarding WebSocket interceptor cost nothing measurable.**
- **Completion callbacks with a no-op delegate cost nothing measurable.**
- **Inbound PROXY v2 costs about 0.035 ms per new connection and 5.4% of the connection rate**, and nothing on held
  connections.

## Request body filter (7.3.0)

Whether endpoints and decisions that do not ask for a request body filter (SB-12) pay anything, and what a
pass-through filter costs when one is asked for. Method in
[`BENCHMARKING.md`](../docs/BENCHMARKING.md#request-body-filter-730); scrubbed reports in
[`results/hook-overhead/`](results/hook-overhead/) (labels `sb12-r1-*` and `sb12-r2-*`).

Provenance: the 7.3.0 tree (`feature/sb12-request-body-filter` at `2145e67`, version bump uncommitted) against a
`git archive` of `main` at `f7423b8` (7.2.2 plus the plan document), both Release builds, same session, 2026-12-13
UTC, Apple M5 Max, .NET 10.0.14. Two rounds, the second in reverse order (each pair alternates the two builds). The
machine was **not quiet**: other agents ran test suites throughout (load averages 5 to 15), so run-to-run spread is
large (closed 64 differs by up to 25% between two runs of one build) and only differences larger than that would
show. Values are `req/s, p50 ms` for round 1 / round 2.

| Shape and arm | Level | v7.2.2 | v7.3.0 |
|---|---|---|---|
| HTTP GET 1 KiB, `off` (server, no hooks) | closed 1 | 3,943, 0.246 / 4,020, 0.240 | 4,889, 0.197 / 4,625, 0.204 |
| | closed 64 | 32,105, 1.225 / 28,339, 1.304 | 29,662, 1.392 / 27,171, 1.391 |
| | open 10,000/s p50 | 0.404 / 0.256 | 0.281 / 0.271 |
| HTTP GET 1 KiB, `decision` (no filter asked for) | closed 1 | 4,021, 0.237 / 4,446, 0.214 | 4,010, 0.235 / 4,691, 0.203 |
| | closed 64 | 23,045, 1.718 / 28,421, 1.344 | 27,093, 1.426 / 28,640, 1.294 |
| | open 10,000/s p50 | 0.421 / 0.294 | 0.268 / 0.268 |
| POST 4 KiB, `decision` | closed 1 | 3,936, 0.242 / 4,948, 0.187 | 4,460, 0.211 / 3,161, 0.296 |
| | closed 64 | 16,430, 3.782 / 18,737, 3.060 | 16,637, 3.754 / 18,411, 3.353 |
| POST 16 MiB, `decision` | closed 1 | 46, 20.6 / 54, 16.4 | 44, 22.1 / 55, 17.2 |
| | closed 4 | 75, 43.1 / 81, 37.6 | 72, 47.6 / 77, 42.2 |
| POST 4 KiB, `body-filter` (in memory, before the origin) | closed 1 | | 2,827, 0.335 / 4,613, 0.203 |
| | closed 64 | | 12,918, 4.497 / 17,514, 3.371 |
| POST 16 MiB, `body-filter` (streamed) | closed 1 | | 46, 20.8 / 62, 15.2 |
| | closed 4 | | 75, 45.9 / 84, 38.4 |

Reading:

- No opt-in, no cost: every v7.3.0 value of `off` and `decision` is inside the spread of the v7.2.2 runs, in both
  directions (v7.3.0 is ahead at closed 1 and open 10,000/s and behind at `off` closed 64, by less than the two
  v7.2.2 runs differ from each other). The code path adds one null check per request when no filter is asked for.
- Streamed filter: a pass-through `Inspect` filter on 16 MiB uploads runs at the `decision` arm's rate (58 and 79
  req/s against 49.5 and 74.5, medians of the two rounds), so the filter's reads cost nothing measurable next to
  moving the bytes.
- In-memory filter on 4 KiB bodies: about 10 to 13% fewer requests per second at closed 64 than `decision` (15,216
  against 17,554, medians) and a p50 within the noise at closed 1; the body is copied once into a held output buffer
  that is reserved against the hook buffer budget. This cost applies only to requests whose decision asks for a
  filter.

## Defects found by the benchmarks

| Finding | Status |
|---|---|
| Gateway listeners send `Connection: close` on every response by default (`IO.EnableKeepAlive` false) | Fixed in K1 (D24), measured in round 1 |
| A passive ejection outlasts passing health checks after an origin recovers | Fixed in K1 (D25), measured in round 1 |
| TCP `RoundRobin` sent every connection to the first origin (selection on a cloned endpoint) | Fixed in bfa02cd, `V7Int_Tcp` `RoundRobinSpread` |
| A path no endpoint serves gets `400 No matching API endpoint found` rather than `404` | Open, `IMPROVEMENTS.md` 4 |
| Round 2 open loop at 5,000/s failed (`502`s, p99 3.7 s) | Not a product defect: the machine slept mid-level. The harness now keeps the machine awake and marks a run spanning a sleep incomplete |

Harness defect found during E12 (7.1.0): `--environment-note` was refused as an unknown option by every command,
because the report read it only after the usage check. Fixed in `8f1f977`.

Harness defects found and fixed during round 0: the stub parsed payload seeds above 2^63 as 0 (half the
download checksums failed in both arms; the direct arm caught it); the open-loop scheduler first used
`Task.Delay(1)` and sent in timer-tick bursts, which inflated direct-arm p50 to 0.7 ms.

## Environment notes

- Without keep-alive, sustained load from one client exhausts macOS's 16,384 ephemeral ports in seconds (TIME_WAIT
  is 30 s). This is a property of the client host, triggered by the product default above.
- Direct-arm throughput (about 147,000 req/s) is the ceiling of the harness and the Kestrel stubs on this machine,
  not a property of Switchboard.
- The machine is a laptop whose idle sleep timer is 1 minute on battery. A run started from a session nobody is
  typing into sleeps unless something holds an assertion; the harness now holds one (`caffeinate`) for its own
  lifetime. Closing the lid on battery still sleeps it.

## Known weaknesses of the suite

- Harness, stubs, and Switchboard share one machine, so absolute numbers include contention between them.
- No confidence intervals on latency yet; one run per level.
- No server-side stage breakdown (Switchboard exports OTLP only).
- The load mix is uniform 1 KiB, all 200, with no origin latency.
- HTTP/1.1 only, no TLS. No TCP scenarios until the TCP proxy lands.
