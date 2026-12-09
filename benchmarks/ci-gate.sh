#!/usr/bin/env bash
#
# Switchboard benchmark CI gate (../docs/BENCHMARKING.md, "CI gate").
#
# Builds Switchboard.Server, the benchmark host, and the harness, then runs the deterministic subset: correct routes across every HTTP
# listener and payload integrity (buffered and streamed bodies, both directions), then the same for every TCP
# listener (greeting route, PROXY v2 header, echo, upload, and download), each compared against its committed
# baseline in benchmarks/baselines/. Then the no-hook arm: the same probes through Switchboard.BenchmarkHost (the
# daemon embedded with AutoStart false and no hook assigned, --hooks none) against the same baselines
# (--no-hook-arm false skips it). Any failed probe fails the gate.
#
# Usage:
#   benchmarks/ci-gate.sh                              compare against the committed baseline
#   benchmarks/ci-gate.sh --update                     write a new committed baseline (commit it with a reason)
#   benchmarks/ci-gate.sh --latency-tolerance 0.2      also gate p95 latency and req/s (20%) against a baseline
#                                                      from this machine in benchmarks/.run/baselines/ (never committed)
#   benchmarks/ci-gate.sh --update --latency-tolerance 0.2   write both baselines
#
# Environment: BENCH_CONFIGURATION (default Release).
# Exit codes: 0 passed, 1 failed or regressed, 2 usage, 3 incomplete run.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CONFIGURATION="${BENCH_CONFIGURATION:-Release}"

dotnet build "$ROOT/src/Switchboard.Server/Switchboard.Server.csproj" -c "$CONFIGURATION" --nologo -v q
dotnet build "$ROOT/src/Test.BenchmarkHost/Test.BenchmarkHost.csproj" -c "$CONFIGURATION" --nologo -v q
dotnet build "$ROOT/src/Test.Benchmark/Test.Benchmark.csproj" -c "$CONFIGURATION" --nologo -v q

dotnet "$ROOT/src/Test.Benchmark/bin/$CONFIGURATION/net10.0/Switchboard.Benchmark.dll" gate --configuration "$CONFIGURATION" "$@"
