# Switchboard benchmarks: operator guide

This folder holds the scripts, baselines, and results of the Switchboard benchmark suite. The harness is
`src/Test.Benchmark` (process and assembly name `Switchboard.Benchmark`). The plan, hypotheses, and status are in
[`BENCHMARKING.md`](../BENCHMARKING.md) at the repository root, the numbers in [`RESULTS.md`](RESULTS.md), and the
changes they point to in [`IMPROVEMENTS.md`](../IMPROVEMENTS.md).

## What runs where

The suite needs nothing but the .NET 10 SDK. There is no Docker stack, because Switchboard has no dependency
worth isolating for these measurements: it runs with a fresh SQLite file, and the origins are stubs.

- **Switchboard** runs as a child process from the working tree's build (`src/Switchboard.Server/bin/<configuration>/net10.0`),
  in `benchmarks/.run/server/`, with an `sb.json` the harness writes on every start. The folder is deleted first,
  so no settings or database survive between runs.
- **Stub origins** are Kestrel servers inside the harness process, two per group. They answer any path and tag
  every response with `X-Stub-Id` and `X-Stub-Group`.
- **The reference arm** sends the same requests straight to the stubs, so the difference between the arms is
  what the proxy costs.

Everything binds to `127.0.0.1`. The port block starts at 26000 (`--port-base`):

| Ports | Use |
|---|---|
| 26000 to 26003 | Switchboard HTTP listeners `rest`, `s3`, `ws`, `mcp` |
| 26090 | Switchboard management API |
| 26100 to 26109 | Stub origins (`rest-a`, `rest-b`, ..., `shared-a`, `shared-b`) |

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
| `compare` | Paired comparison of two reports of the same kind | 0, 1 on regression |
| `gate` | What `ci-gate` runs | 0, 1, 3 |
| `stub` | The stub origins alone, until Ctrl+C | 0 |

Every command exits 2 on bad usage (including an unknown option) and 130 on Ctrl+C. Exit 3 means the stack did not
come up (a listener never answered `/_sb/ready`, or an origin was never reached through Switchboard); the report
says so in a banner and its numbers are not comparable.

### Examples

```bash
$BENCH routing --label round1
$BENCH load --label round1 --concurrency 1,16,64 --rates 1000,5000,10000 --duration 10 --warmup 5
$BENCH load --label round1-keepalive --keepalive
$BENCH load --label history-off --history false --modes closed --concurrency 64
$BENCH connect --label round1 --connections 500 --hold 1000
$BENCH failover --label round1 --keepalive
$BENCH compare --baseline benchmarks/results/A.json --candidate benchmarks/results/B.json --latency-tolerance 0.2
benchmarks/run-baseline.sh round1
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
| `--server` | the working tree's build | Path of `Switchboard.Server.dll` |
| `--listeners` | 4 | HTTP listeners (1 to 16) |
| `--origins-per-group` | 2 | Stub origins per group |
| `--port-base` | 26000 | First port of the block |
| `--keepalive` | true | `IO.EnableKeepAlive` on the gateway listeners (shipped default true since v7; `--keepalive false` measures v6's `Connection: close`) |
| `--history` | true | Request history (shipped default true) |
| `--max-parallel` | 1024 | Origin `MaxParallelRequests` (shipped default 10) |
| `--rate-limit-threshold` | 100000 | Origin `RateLimitRequestsThreshold` (shipped default 30) |
| `--max-retries` | 1 | Endpoint `MaxRetries` on the main routes |
| `--startup-timeout` | 60 | Seconds to wait for readiness and every origin |
| `--scrub` | false | Replace the machine name in the report (for anything committed) |
| `--environment-note` | none | Anything else running on the machine, recorded in the report |
| `--repo-root` | found | Repository root, when it cannot be found from the executable |

Command options:

| Command | Option | Default | Meaning |
|---|---|---|---|
| `routing`, `gate` | `--repeat` | 2 | Runs per probe per arm (2 reaches both origins of a group) |
| `routing`, `load`, `connect` | `--direct` | true | Also run the reference arm |
| `load` | `--concurrency` | `1,16,64` | Closed-loop worker counts |
| `load` | `--rates` | `1000,5000,10000` | Open-loop arrival rates per second |
| `load` | `--modes` | `closed,open` | Which loops to run |
| `load` | `--size` | 1024 | Response body bytes |
| `load` | `--duration`, `--warmup` | 10, 5 | Seconds per level, measured and untimed |
| `load` | `--connections` | 1024 | HTTP client connection limit per host |
| `load` | `--max-outstanding` | 10000 | Open-loop in-flight cap; sends past it count as errors |
| `connect` | `--connections` | 500 | Sequential new connections |
| `connect` | `--connect-concurrency`, `--duration` | 16, 3 | Workers and seconds for the parallel connection rate |
| `connect` | `--hold` | 1000 | Keep-alive connections held open for the memory measurement (0 skips) |
| `failover` | `--concurrency` | 8 | Closed-loop workers |
| `failover` | `--steady`, `--stopped` | 3, 8 | Seconds before the stop, and with the origin stopped |
| `failover` | `--recovery-timeout` | 60 | Seconds to wait for the restarted origin to serve again |
| `failover` | `--scenarios` | `retry,noretry` | Which routes to run |
| `compare` | `--baseline`, `--candidate` | required | JSON reports |
| `compare`, `gate` | `--latency-tolerance` | 0 (not gated) | Relative p95 and req/s tolerance, same machine only |
| `compare` | `--allow-partial` | false | Accept reports whose probe or level sets differ |
| `compare` | `--force-latency` | false | Gate latency across machines (not recommended) |
| `gate` | `--update` | false | Write new baselines instead of comparing |

## Scripts

Every script has a `.sh` (macOS and Linux, Bash 3.2) and a `.bat` (Windows) twin that behave the same. They
build, then call the harness. `BENCH_CONFIGURATION` overrides the build configuration (default `Release`).

| Script | Does |
|---|---|
| `ci-gate.sh` / `.bat` | Builds, runs `gate`. Arguments go to the harness (`--update`, `--latency-tolerance 0.2`). Deletes the previous gate outputs from `results/` first |
| `run-baseline.sh` / `.bat <label>` | Builds, then runs `routing`, `load` (shipped listener settings), `load --keepalive`, `connect`, and `failover --keepalive`. Further arguments go to every command |

There is no `start-bench-server` script: every command starts its own Switchboard with a generated settings file
and stops it afterwards. To poke at the stack by hand, run `stub` and start `Switchboard.Server` with a copy of
`benchmarks/.run/server/sb.json` from a previous run.

## The CI gate

`ci-gate` runs `routing` (about 400 probe executions in two arms, under 5 seconds once built) and compares it with
`benchmarks/baselines/routing-multilistener.json`, a committed report written by `ci-gate --update` with the
machine name scrubbed. Every probe is deterministic, so any probe that fails is a regression; probe sets that
differ from the baseline fail too. `.github/workflows/tests.yaml` runs it on every push and pull request
(`bench-gate` job, `ubuntu-latest`) and uploads `benchmarks/results/` even when it fails.

Update the baseline only on purpose (new probes, a new topology), and say why in the commit message.

Latency is never gated in CI: a shared runner's numbers mean nothing next to a baseline from another machine. On
your own machine, `ci-gate --update --latency-tolerance 0.2` writes a load baseline to
`benchmarks/.run/baselines/` (git-ignored, this machine only), and later runs of `ci-gate --latency-tolerance 0.2`
compare p95 latency and requests per second against it. `compare` refuses to gate latency when the two reports
carry different machine fingerprints.

The gate's stack runs on `ubuntu-latest` and needs nothing else, so no part of it is excluded from CI. The
`load`, `connect`, and `failover` commands are not in CI because their results depend on the machine; they run by
hand with `run-baseline` on the maintainer's machine before a release and after any change to the proxy path.

## Reports

Every run writes `benchmarks/results/<yyyyMMdd-HHmmss UTC>-<kind>-multilistener[-<label>].json` and `.md`.
`results/` is git-ignored except for `.gitkeep`. The Markdown opens with the provenance table: product commit
(with `-dirty` and the dirty paths when the tree has any change, untracked files included), the SHA-256 of the
`Switchboard.Server.dll` and `Switchboard.Core.dll` that ran, harness version and commit, machine, OS, CPU, runtime,
topology hash, HTTP client settings, the command line, and every option value. The JSON adds every probe outcome
or every load level, so runs can be compared and re-analyzed offline. To discard a run, rename its files with a
`-void` suffix and add a line at the top of the Markdown saying why.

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

`rm -rf benchmarks/.run benchmarks/results/*` (keep `results/.gitkeep`) removes every server folder, local
baseline, and report.
