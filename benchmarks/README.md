# Switchboard benchmarks: operator guide

This folder holds the scripts, baselines, and results of the Switchboard benchmark suite. The harness is
`src/Test.Benchmark` (process and assembly name `Switchboard.Benchmark`). The plan, hypotheses, and status are in
[`BENCHMARKING.md`](../docs/BENCHMARKING.md) at the repository root, the numbers in [`RESULTS.md`](RESULTS.md), and the
changes they point to in [`IMPROVEMENTS.md`](../docs/IMPROVEMENTS.md).

## What runs where

The suite needs nothing but the .NET 10 SDK. There is no Docker stack, because Switchboard has no dependency
worth isolating for these measurements: it runs with a fresh SQLite file, and the origins are stubs.

- **Switchboard** runs as a child process from the working tree's build (`src/Switchboard.Server/bin/<configuration>/net10.0`),
  in `benchmarks/.run/server/`, with an `sb.json` the harness writes on every start. The folder is deleted first,
  so no settings or database survive between runs.
- **Stub origins** are Kestrel servers inside the harness process, two per group. They answer any path and tag
  every response with `X-Stub-Id` and `X-Stub-Group`.
- **TCP stub origins** are raw socket servers inside the harness process, two per TCP group. On every connection
  they read a PROXY v2 header first (on the `resp-pp2` group), then send a greeting line,
  `SBTCP {origin} {group} {proxy}` (`proxy` is `-`, `v2,{source},{destination},{listener}`, or `bad,{reason}`),
  then answer one command line: `ECHO` (echo until the client half-closes), `ONCE n` (echo n bytes and close
  first), `UPLOAD` (read to the half-close, answer `length:sha256`), or `DOWNLOAD size seed`.
- **The reference arm** sends the same requests straight to the stubs, so the difference between the arms is
  what the proxy costs.
- **The benchmark host** (`src/Test.BenchmarkHost`, process `Switchboard.BenchmarkHost`) runs in place of
  `Switchboard.Server` when a command gets `--hooks` with any value but `off`. It embeds `SwitchboardDaemon` the way an
  application does (`AutoStart` false, callbacks assigned, then `StartAsync`), reads the same `sb.json`, and assigns
  the hooks of one arm in code. Every hook does nothing, so a run measures what Switchboard spends calling it. The
  arms are in [`BENCHMARKING.md`](../docs/BENCHMARKING.md#hook-overhead-710).

Everything binds to `127.0.0.1`. The port block starts at 26000 (`--port-base`):

| Ports | Use |
|---|---|
| 26000 to 26003 | Switchboard HTTP listeners `rest`, `s3`, `ws`, `mcp` |
| 26050 to 26052 | Switchboard TCP listeners `resp`, `mcp-tcp`, `resp-pp2` (PROXY v2) |
| 26059 | Switchboard TCP listener `tcp-none` (no TCP endpoint: connections are closed) |
| 26090 | Switchboard management API |
| 26100 to 26109 | Stub origins (`rest-a`, `rest-b`, ..., `shared-a`, `shared-b`) |
| 26250 to 26255 | TCP stub origins (`resp-a`, `resp-b`, `mcp-tcp-a`, `mcp-tcp-b`, `resp-pp2-a`, `resp-pp2-b`) |

The block sits below every OS's ephemeral port range and away from the 15xxx, 18xxx, 25xxx, 28xxx, 35xxx, and
38xxx blocks used by sibling suites.

### Topology

| Endpoint | Listeners | Routes | Origins | Retries |
|---|---|---|---|---|
| `bench-<id>` (one per listener) | that listener | `/api/{*path}`, `/<id>/{*path}` | `<id>-a`, `<id>-b` | 1 |
| `bench-<id>-noretry` | that listener | `/noretry/{*path}` | `<id>-a`, `<id>-b` | 0 |
| `bench-shared` | all | `/shared/{*path}` | `shared-a`, `shared-b` | 1 |

Every listener serves `/api/` from a different group, so a request that lands on the wrong group exposes a
listener binding error. `/<other-id>/` on a listener is a negative probe: no endpoint serves it there, and the
correct outcome is a 4xx from Switchboard with no stub reached.

Each TCP listener except `tcp-none` has one TCP endpoint with the same identifier, `RoundRobin` over its own two
`Tcp` origins, and `DrainTimeoutMs` from `--tcp-drain-timeout`; `resp-pp2` sends `ProxyProtocol` `V2`. TCP groups
never share origins with HTTP groups, so TCP adds no executions to the HTTP reports.

## Commands

Build first (the scripts do this for you):

```bash
dotnet build src/Switchboard.Server -c Release
dotnet build src/Test.Benchmark -c Release
BENCH="dotnet src/Test.Benchmark/bin/Release/net10.0/Switchboard.Benchmark.dll"
```

| Command | Measures | Exit codes |
|---|---|---|
| `routing` | Correct-route rate across listeners, negative routes, payload integrity (download, upload, echo; buffered and streamed, with and without Content-Length) | 0, 1 on any failed probe, 3 |
| `load` | Requests per second, p50/p90/p95/p99/max latency, error rate, server memory; closed loop per concurrency and open loop per arrival rate | 0, 1 on any failed request, 3 |
| `connect` | TCP connect time, first request on a new connection, new connections per second, server memory per held keep-alive connection | 0, 1, 3 |
| `failover` | One origin stopped mid-run and restarted: errors, failover time, latency while degraded, recovery time; with and without retries | 0, 1 if the stopped origin keeps serving or never recovers, 3 |
| `drain` | TCP only: one origin drained through the management API while connections are held on both: early closes, connections left open past `DrainTimeoutMs`, new connections reaching the drained origin, recovery after undrain | 0, 1 on any failed check, 3 |
| `compare` | Paired comparison of two reports of the same kind | 0, 1 on regression |
| `gate` | What `ci-gate` runs | 0, 1, 3 |
| `stub` | The stub origins alone, until Ctrl+C | 0 |

`routing`, `load`, `connect`, and `failover` take `--protocol http` (default) or `--protocol tcp`; `load` also
takes `--protocol websocket`. TCP reports use
the dataset name `multilistener-tcp`, so they never pair with HTTP reports in `compare`. With `--protocol tcp`:

- `routing` runs 40 TCP probes per arm: the greeting route on every endpoint listener, the PROXY v2 header (its
  source, destination, and listener TLV) on `resp-pp2` and its absence elsewhere, echo of 1 B to 64 MiB, upload and
  download integrity, and a negative probe on `tcp-none`.
- `load` measures echo round trips of `--size` bytes on open connections. Arms: `switchboard` (`resp`, `mcp-tcp`),
  `switchboard-pp2` (`resp-pp2`), and `direct` (the plain groups' stubs).
- `connect` opens a new connection per operation (connect, greeting, one echo, the stub closes first), on the same
  three arms; `--hold` measures server memory per relayed connection.
- `failover` stops `resp-a` behind `resp`; scenarios `connect` (a new connection per operation) and `persistent`
  (held connections, reconnecting after a failure).

With `--protocol websocket`, `load` holds one WebSocket connection per closed-loop worker on each HTTP listener's
`/api/` route (arm `switchboard`) or straight to the stubs (`direct`), sends a seeded binary message of `--size` bytes,
and waits for the stub's echo, checked byte for byte; the 101 must carry the right group's `X-Stub-Group`. Closed
loop only. Its reports use the dataset `multilistener-ws`.

Every command exits 2 on bad usage (including an unknown option) and 130 on Ctrl+C. Exit 3 means the stack did not
come up (a listener never answered `/_sb/ready`, or an origin was never reached through Switchboard); the report
says so in a banner and its numbers are not comparable. Exit 3 also means the host was suspended during the run:
the harness keeps the machine from idle sleep while it runs (`caffeinate -i -s` on macOS, `SetThreadExecutionState`
on Windows; nothing on Linux, and nothing stops a sleep you ask for, such as closing the lid on battery) and watches
for a sleep (the wall clock moving more than 1 s past the monotonic clock) or a freeze (its watch thread not running
for more than 3 s). A report spanning one is incomplete, names the window in UTC, and the harness prints it when it
happens. On macOS, `pmset -g log | grep -E "Entering Sleep|Wake from|DarkWake from"` lists the machine's sleeps.

### Examples

```bash
$BENCH routing --label round1
$BENCH load --label round1 --concurrency 1,16,64 --rates 1000,5000,10000 --duration 10 --warmup 5
$BENCH load --label round1-keepalive --keepalive
$BENCH load --label history-off --history false --modes closed --concurrency 64
$BENCH load --label analytics-off --analytics false --keepalive --modes closed --concurrency 64 --direct false
$BENCH load --protocol tcp --label sni-off --capture-sni false --modes closed --concurrency 64 --direct false --proxy-v2 false
$BENCH connect --label round1 --connections 500 --hold 1000
$BENCH failover --label round1 --keepalive
$BENCH routing --protocol tcp --label round1
$BENCH load --protocol tcp --label round1 --concurrency 1,16,64 --rates 1000,5000,10000
$BENCH connect --protocol tcp --label round1 --connections 500 --hold 1000
$BENCH failover --protocol tcp --label round1
$BENCH drain --label round1
$BENCH load --label hooks-decision --hooks decision --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false
$BENCH load --label hooks-body --hooks body-transform --method POST --size 4096 --direct false
$BENCH load --protocol websocket --label hooks-ws --hooks websocket --concurrency 1,16
$BENCH connect --protocol tcp --label hooks-tcp --hooks tcp-handler --hold 0 --direct false --proxy-v2 false
$BENCH connect --protocol tcp --label inbound-pp2 --inbound-proxy-v2 true --hold 0 --direct false --proxy-v2 false
$BENCH compare --baseline benchmarks/results/A.json --candidate benchmarks/results/B.json --latency-tolerance 0.2
benchmarks/run-baseline.sh round1
benchmarks/run-analytics-overhead.sh round1
benchmarks/run-hook-overhead.sh e12-r0 --scrub
BENCH_HOOK_ORDER=reverse benchmarks/run-hook-overhead.sh e12-r1 --scrub
benchmarks/ci-gate.sh
benchmarks/ci-gate.sh --update
benchmarks/ci-gate.sh --latency-tolerance 0.2
```

### Options

Options common to every command that starts the stack:

| Option | Default | Meaning |
|---|---|---|
| `--label` | none | Round or variant name, appended to the report file name |
| `--configuration` | `Release` | Build configuration of `Switchboard.Server` to run |
| `--server` | the working tree's build | Path of the server assembly (`Switchboard.Server.dll`, or `Switchboard.BenchmarkHost.dll` with `--hooks`) |
| `--hooks` | `off` | Hook arm: `off` runs `Switchboard.Server`; `none`, `decision`, `body-transform`, `body-filter`, `websocket`, `tcp-handler`, and `completion` run the benchmark host with that arm's hooks assigned, and add the `Hooks` policy (key `bench`) or TCP `Handler` the arm needs to `sb.json` |
| `--inbound-proxy-v2` | false | The plain TCP listeners require an inbound PROXY v2 header from 127.0.0.1 (`AcceptProxyProtocol` `V2`), and the harness writes one on every connection it opens to them. `load` and `connect` only; the other commands refuse it |
| `--listeners` | 4 | HTTP listeners (1 to 16) |
| `--origins-per-group` | 2 | Stub origins per group |
| `--port-base` | 26000 | First port of the block |
| `--keepalive` | true | `IO.EnableKeepAlive` on the gateway listeners (shipped default true since v7; `--keepalive false` measures v6's `Connection: close`) |
| `--history` | true | Request history (shipped default true) |
| `--analytics` | true | Traffic analytics, `Analytics.Enable` (shipped default true); `false` is the reference arm of the analytics overhead budget |
| `--max-parallel` | 1024 | Origin `MaxParallelRequests` (shipped default 10) |
| `--rate-limit-threshold` | 100000 | Origin `RateLimitRequestsThreshold` (shipped default 30) |
| `--max-retries` | 1 | Endpoint `MaxRetries` on the main routes |
| `--startup-timeout` | 60 | Seconds to wait for readiness and every origin |
| `--tcp-listeners` | 2 | Plain TCP listeners with an endpoint (0 to 8); `resp-pp2` and `tcp-none` are added when above 0 |
| `--tcp-drain-timeout` | 5000 | TCP endpoint `DrainTimeoutMs` (shipped default 30000) |
| `--capture-sni` | true | TCP listener `CaptureSni` (shipped default true); `false` is the reference arm of the SNI capture cost |
| `--server-log-severity` | 2 | Server `Logging.MinimumSeverity` (0 debug to 4 alert). 2 logs warnings: an origin going unhealthy or healthy, and each request that found no origin. Nothing per request in a clean run |
| `--scrub` | false | Replace the machine name in the report (for anything committed) |
| `--environment-note` | none | Anything else running on the machine, recorded in the report |
| `--repo-root` | found | Repository root, when it cannot be found from the executable |

Command options:

| Command | Option | Default | Meaning |
|---|---|---|---|
| `routing`, `gate` | `--repeat` | 2 | Runs per probe per arm (2 reaches both origins of a group) |
| `routing`, `load`, `connect` | `--direct` | true | Also run the reference arm |
| `routing`, `load`, `connect`, `failover` | `--protocol` | `http` | `http` or `tcp` |
| `load`, `connect` | `--proxy-v2` | true | With `--protocol tcp`, also run the `switchboard-pp2` arm |
| `connect` | `--size` | 64 | With `--protocol tcp`, bytes echoed per new connection |
| `load` | `--concurrency` | `1,16,64` | Closed-loop worker counts |
| `load` | `--rates` | `1000,5000,10000` | Open-loop arrival rates per second |
| `load` | `--modes` | `closed,open` | Which loops to run |
| `load` | `--size` | 1024 | Response body bytes (TCP: bytes per round trip; WebSocket: bytes per message; minimum 1 for both) |
| `load` | `--method` | `GET` | HTTP only. `POST` sends a seeded body of `--size` bytes to the stub's echo operation, so the response has the same size |
| `load` | `--duration`, `--warmup` | 10, 5 | Seconds per level, measured and untimed |
| `load` | `--connections` | 1024 | HTTP client connection limit per host (HTTP only) |
| `load` | `--max-outstanding` | 10000 | Open-loop in-flight cap; sends past it count as errors |
| `load` | `--diagnostics` | true | HTTP only: watch every level second by second and keep the evidence of a level with errors (see [Evidence of a failed level](#evidence-of-a-failed-level)) |
| `connect` | `--connections` | 500 | Sequential new connections |
| `connect` | `--connect-concurrency`, `--duration` | 16, 3 | Workers and seconds for the parallel connection rate |
| `connect` | `--hold` | 1000 | Keep-alive connections held open for the memory measurement (0 skips) |
| `failover` | `--concurrency` | 8 | Closed-loop workers |
| `failover` | `--steady`, `--stopped` | 3, 8 | Seconds before the stop, and with the origin stopped |
| `failover` | `--recovery-timeout` | 60 | Seconds to wait for the restarted origin to serve again |
| `failover` | `--scenarios` | `retry,noretry` (TCP: `connect,persistent`) | Which scenarios to run |
| `failover` | `--think-ms` | 0 | With `--protocol tcp`, pause per worker between operations |
| `drain` | `--held` | 20 | Connections held open (they alternate between the two origins) |
| `drain` | `--ping-interval` | 50 | Milliseconds between round trips on each held connection |
| `drain` | `--steady` | 1 | Seconds before the drain call |
| `drain` | `--grace` | 3000 | Milliseconds past `DrainTimeoutMs` to wait for the drained origin's connections to close |
| `drain` | `--recovery-timeout` | 30 | Seconds to wait, after undrain, for a new connection to reach the origin |
| `compare` | `--baseline`, `--candidate` | required | JSON reports |
| `compare`, `gate` | `--latency-tolerance` | 0 (not gated) | Relative p95 and req/s tolerance, same machine only |
| `compare` | `--allow-partial` | false | Accept reports whose probe or level sets differ |
| `compare` | `--force-latency` | false | Gate latency across machines (not recommended) |
| `gate` | `--update` | false | Write new baselines instead of comparing |
| `gate` | `--no-hook-arm` | true | After the server's pass, run the same probes through the benchmark host with no hook assigned (`--hooks none`) against the same baselines; never writes a baseline |

## Scripts

Every script has a `.sh` (macOS and Linux, Bash 3.2) and a `.bat` (Windows) twin that behave the same. They
build, then call the harness. `BENCH_CONFIGURATION` overrides the build configuration (default `Release`).

| Script | Does |
|---|---|
| `ci-gate.sh` / `.bat` | Builds, runs `gate`. Arguments go to the harness (`--update`, `--latency-tolerance 0.2`). Deletes the previous gate outputs from `results/` first |
| `run-baseline.sh` / `.bat <label>` | Builds, then runs `routing`, `load` (shipped listener settings), `load --keepalive`, `connect`, and `failover --keepalive`, then the TCP round: `routing`, `load`, `connect`, and `failover` with `--protocol tcp`, and `drain`. Further arguments go to every command |
| `repeat-until-failure.sh` / `.bat [runs] [label]` | Builds, then runs `load --modes open --rates 10000 --direct false` (label `<label>-<n>`, default 20 runs, label `repeat`) on a fresh stack each time, until a run exits non-zero; then prints the report and the evidence folder. Further arguments go to every run and override those defaults. About 20 s per run |
| `run-hook-overhead.sh` / `.bat <label>` | Builds, then runs every hook arm next to the arm it is compared with (labels `<label>-<shape>-<arm>`): HTTP GET (`off`, `none`, `decision`, `completion`), HTTP POST 4 KiB (`none`, `body-transform`, `decision`, `body-filter`), HTTP POST 16 MiB (`decision`, `body-filter`, closed 1 and 4), WebSocket (`none`, `websocket`), TCP load and TCP `connect` (`off`, `none`, `tcp-handler`, `completion`, and `inbound` for `--inbound-proxy-v2 true`). `BENCH_HOOK_ORDER=reverse` reverses the arms of each group; alternate it between rounds. About 13 minutes. Further arguments go to every run |
| `run-analytics-overhead.sh` / `.bat <label>` | Builds, then runs `load` closed loop at 64 workers with keep-alive, HTTP and TCP, each with analytics on and off, and compares each pair. Further arguments go to every run. The budget is in [`BENCHMARKING.md`](../docs/BENCHMARKING.md#analytics-overhead-budget) |

There is no `start-bench-server` script: every command starts its own Switchboard with a generated settings file
and stops it afterwards. To poke at the stack by hand, run `stub` and start `Switchboard.Server` with a copy of
`benchmarks/.run/server/sb.json` from a previous run.

## The CI gate

`ci-gate` runs `routing` (about 400 probe executions in two arms, under 5 seconds once built) and compares it with
`benchmarks/baselines/routing-multilistener.json`, then `routing --protocol tcp` (about 160 executions, including
the 64 MiB echoes) against `benchmarks/baselines/routing-multilistener-tcp.json`. Then the no-hook arm runs both
again through the benchmark host with no hook assigned (`--hooks none`: the daemon embedded with `AutoStart` false
and started with `StartAsync`), against the same two baselines, so neither the embedded start path nor the 7.1.0
hook checks on the request path can change a routed byte. The whole gate takes about 15 seconds on the maintainer's
machine, build included. Both are committed reports written
by `ci-gate --update` with the machine name scrubbed; `--tcp-listeners 0` skips the TCP part. Every probe is deterministic, so any probe that fails is a regression; probe sets that
differ from the baseline fail too. `.github/workflows/tests.yaml` runs it on every push and pull request
(`bench-gate` job, `ubuntu-latest`) and uploads `benchmarks/results/` even when it fails.

Update the baseline only on purpose (new probes, a new topology), and say why in the commit message.

Latency is never gated in CI: a shared runner's numbers mean nothing next to a baseline from another machine. On
your own machine, `ci-gate --update --latency-tolerance 0.2` writes a load baseline to
`benchmarks/.run/baselines/` (git-ignored, this machine only), and later runs of `ci-gate --latency-tolerance 0.2`
compare p95 latency and requests per second against it. `compare` refuses to gate latency when the two reports
carry different machine fingerprints.

The gate's stack runs on `ubuntu-latest` and needs nothing else, so no part of it is excluded from CI. The
`load`, `connect`, `failover`, and `drain` commands are not in CI because their results depend on the machine; they run by
hand with `run-baseline` on the maintainer's machine before a release and after any change to the proxy path.

## Release baselines

`baselines/` also holds the reference runs of a release, one folder per version, for work that must not regress
it. `ci-gate` reads only the two `routing-multilistener*` files at the top of `baselines/`, so these folders
change nothing in CI.

- `baselines/v7.0.1/`: the baseline of the 7.1.0 work (E0.1 in
  [`archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md`](../archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md)). Every report of
  `run-baseline.sh v7.0.1 --scrub` (HTTP and TCP), the TCP `load` rerun (`v7.0.1-rerun`), and the Touchstone
  results of the full test suite on SQLite (`tests-sqlite.json`) and PostgreSQL (`tests-postgresql.json`). The
  numbers and what failed are in [`RESULTS.md`](RESULTS.md#v701-baseline-v701-2026-12-09-utc). Compare a later
  run with `compare --baseline benchmarks/baselines/v7.0.1/<report>.json --candidate <new>.json`, on the same machine
  only.

## Reports

Every run writes `benchmarks/results/<yyyyMMdd-HHmmss UTC>-<kind>-multilistener[-<label>].json` and `.md`.
`results/` is git-ignored except for `.gitkeep` and `results/hook-overhead/`, which keeps the scrubbed reports of the
7.1.0 hook overhead rounds that [`RESULTS.md`](RESULTS.md#hook-overhead-710) summarizes. The Markdown opens with the provenance table: product commit
(with `-dirty` and the dirty paths when the tree has any change, untracked files included), the SHA-256 of the
`Switchboard.Server.dll` and `Switchboard.Core.dll` that ran, harness version and commit, machine, OS, CPU, runtime,
topology hash, HTTP client settings, the command line, and every option value. The JSON adds every probe outcome
or every load level, so runs can be compared and re-analyzed offline. To discard a run, rename its files with a
`-void` suffix and add a line at the top of the Markdown saying why.

### Evidence of a failed level

With `--diagnostics` (the default for HTTP `load`), every level, warmup included, is watched second by second:

- **Client:** sends (open loop), successes, failures by kind, requests in flight, the slowest request.
- **Gateway:** `GET /_sb/health` on the first listener every 250 ms; `GET /_sb/v1.0/analytics/live` (`ActiveRequests`,
  `OpenConnections`) and `GET /_sb/v1.0/origins/health` (which origins are unhealthy, and every health check result
  with the time the gateway recorded it) every second. Each on its own HTTP client, so the load's connection pool
  cannot delay them. The Switchboard process's CPU and threads.
- **Stubs:** requests and the slowest handler per second per origin, and every health check request as it arrived
  with its handling time.
- **Harness:** garbage collection pause time per second (`GC.GetTotalPauseDuration`), generation 2 collections, the
  thread pool queue length, how late a 100 ms tick ran (a stalled harness shows here), and CPU.

Each health check result the gateway recorded is matched to the stub arrival it belongs to. That gives a probe
latency per origin per second (stub arrival to the gateway recording the result), and the failed checks whose probe
never reached a stub. A stall can then be told apart:

| Seen | Points at |
|---|---|
| Tick late, GC pause, or thread pool queue in the harness | The harness, which hosts the stubs: probes are answered late and time out |
| Health checks stop arriving at the stubs while the harness ticks on time; liveness slow; server CPU near 0 | The gateway (its health check loop or thread pool stalled, or the process was not scheduled) |
| Probes arrive and are answered within 50 ms, but the gateway records them hundreds of ms later | The way back (loopback) or the gateway's continuation |

A level with any error keeps its evidence in `results/<report base name>/failed-<arm>-<mode>-<level>/`:

- `timeline.md`: what the timeline points at (`[harness]`, `[gateway]`, `[gateway or network]`), then every second
  of the level;
- `timeline.json`: the same, plus health checks per origin per second, every arrival, and every recorded result;
- `server/`: a copy of the server's working directory, taken right after the level: `sb.json`, the SQLite database
  (request history, analytics), `logs/`, `server-output.log`;
- `pmset-log.txt` (macOS): the sleep and wake lines of `pmset -g log`.

The report itself gets a "Timeline around the failure" table, from 10 s before the first error to 5 s after the
last. The pollers add about six small requests per second to the gateway; `--diagnostics false` turns all of this
off. A smoke test stopping the harness (`kill -STOP`) for 2.5 s pointed at the harness. Stopping the server for
2.5 s pointed at the gateway. Both produced the round 2 shape: every origin unhealthy at once, then thousands of
`502`. The harness pause is below the 3 s freeze threshold of the sleep watch, so only the timeline shows it.

## Reading the results

- **Correct-route rate and integrity rate** must be 1.0000 through Switchboard. Anything less is a bug, not noise:
  look at the Failures table, which names the probe, the status, the stub that answered, and the reason.
- **The direct arm** is the floor. Through-proxy latency minus direct latency is what Switchboard adds per request;
  direct throughput is a ceiling set by the harness and the stubs on this machine, not by Switchboard.
- **Closed versus open loop.** Closed-loop numbers find the throughput ceiling but hide stalls. Use the open-loop
  percentiles for latency claims: they are measured from the scheduled send time, so a stall shows up.
- **Errors** are counted, never folded into throughput. `dropped-outstanding-cap` in open loop means the offered
  rate exceeded what the server could absorb; `transport` errors with "Can't assign requested address" mean the
  client ran out of ephemeral ports (see the keep-alive finding in `IMPROVEMENTS.md`).
- **Memory** is the Switchboard process's resident set, sampled every 200 ms. Per-connection memory is indicative:
  the .NET heap does not grow linearly.
- **Indicative** marks breakdown rows with fewer than 20 executions.
- **Same machine only.** Absolute latency is a property of the hardware. Compare latency only between runs on one
  machine, with nothing else running; record anything else on the machine with `--environment-note`.

## Reset

`rm -rf benchmarks/.run benchmarks/results/*` removes every server folder, local baseline, and report; then
`git checkout benchmarks/results` restores `.gitkeep` and the committed `results/hook-overhead/`.
