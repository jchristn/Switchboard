# Switchboard improvements from benchmarking

Candidate changes found by the benchmark suite ([`BENCHMARKING.md`](BENCHMARKING.md)), ranked by value (measured
or estimated effect on a named metric) and simplicity (size and risk). Each entry names its evidence in
[`benchmarks/RESULTS.md`](../benchmarks/RESULTS.md) and, once built, the measured result. One change per round,
compared with `compare` against the previous round on the same machine.

Items 1 and 2 were built in v7.0.0 (see [`RESULTS.md`](../benchmarks/RESULTS.md)), and the history writes in item 3
are now batched (`RequestHistory.BatchSize`). Items 4 and 5 are open. The plan they went through is
[`archive/V7_PLAN.md`](../archive/V7_PLAN.md).

## 1. Keep client connections alive on gateway listeners by default

- **Evidence (round 0).** Every response from a gateway listener carries `Connection: close`, because
  `Listeners.Http[].IO.EnableKeepAlive` defaults to false (Watson's default). With 16 workers, the shipped setting
  gives 13,642 req/s and p95 1.860 ms; with keep-alive on, 37,053 req/s and p95 1.240 ms (2.7 times the throughput).
  At 64 workers and at 10,000 req/s open loop, the shipped setting failed outright: the client used up its 16,384
  ephemeral ports on closed connections (`Can't assign requested address`). A real client fleet spreads this over
  many hosts, but a single busy client (another proxy, a service mesh sidecar, a load test) hits it.
- **Change.** Default `IO.EnableKeepAlive` to true for gateway listeners (v7 is a breaking release, and every
  other mainstream proxy keeps connections alive), or at least set it in `Docker/sb.json` and document it in the
  README's Listeners section.
- **Value:** high (throughput, latency, client port use). **Simplicity:** high (one default, docs, a test).
- **Measure with:** `load` and `connect` without `--keepalive` after the change; the shipped run should match the
  `round0-keepalive` numbers.

## 2. Let a passing health check end a passive ejection

- **Evidence (round 0).** After an origin was stopped for 8 s and restarted, it served its first request 22.0 s
  later in both failover scenarios; stopped for 6 s, 24 s later. That is the 30 s `EjectionDurationMs` default
  counted from the ejection, not the health checks (2 passing checks at 1 s, so about 2 s). For the whole time,
  the remaining origin carries all the traffic.
- **Change.** Clear `EjectedUntilUtc` when active health checks mark the origin healthy again after it was
  unhealthy, or shorten the default ejection. Decide in `V7_PLAN.md` which one; the first keeps ejection useful for
  origins that pass health checks but fail real traffic.
- **Value:** medium (recovery time from about 22 s to about 2 s). **Simplicity:** medium (touches the selection
  path; needs a test for an origin that passes checks but keeps failing requests).
- **Measure with:** `failover --keepalive`; recovery should drop to about `HealthyThreshold x HealthCheckIntervalMs`.

## 3. Reduce the per-request cost of request history

- **Evidence (round 0).** With keep-alive on and 64 workers, history on (the shipped default) gives 41,108 req/s
  and a 214 MiB server peak; history off gives 50,805 req/s (+24%) and 143 MiB.
- **Change.** Profile the capture path (`RequestHistoryCaptureService.Submit` and the background writer). Options:
  batch inserts, sample by default on high-volume endpoints (`History.SampleRate`), or document the cost next to
  the setting.
- **Value:** medium. **Simplicity:** medium (profiling first).
- **Measure with:** `load --keepalive` with `--history true` and `--history false`.

## 4. Answer 404 for a path no endpoint serves

- **Evidence (round 0).** Every negative probe got `400` with "No matching API endpoint found". A path that no
  endpoint on the listener serves is a missing resource, and `404` is what clients, caches, and monitoring
  expect; `400` reads as a malformed request.
- **Change.** Return `404` from the no-match branch of `GatewayService`. Existing users may depend on 400, so it
  belongs in the v7 breaking changes and the upgrade guide.
- **Value:** low. **Simplicity:** high. The routing probes accept any 4xx, so the gate does not need to change.

## 5. Find where the proxy's per-request time goes

- **Evidence (round 0).** With keep-alive and one worker, p50 is 0.131 ms through Switchboard against 0.030 ms
  direct; at 64 workers Switchboard tops out at 41,108 req/s while the same harness drives the stubs at 146,559.
  The harness shares the machine, so part of the gap is contention, but the shape points at per-request work.
- **Change.** None yet. Add server-side stage attribution (an OTLP collector in the bench stack, Phase 4 of the
  plan) and profile one closed-loop level, then rank what it finds.
- **Value:** unknown until measured. **Simplicity:** low.
