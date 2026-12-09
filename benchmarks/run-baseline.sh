#!/usr/bin/env bash
#
# Switchboard benchmark standard suite (../docs/BENCHMARKING.md, "run-baseline").
#
# Usage: benchmarks/run-baseline.sh <round-label> [harness options forwarded to every command]
#
# Runs, in order:
#   routing   correct routes and payload integrity, through Switchboard and direct
#   load      closed and open loop with the shipped listener settings (keep-alive off)
#   load      the same with listener keep-alive on (label suffix -keepalive)
#   connect   connection setup, connections per second, memory per held connection
#   failover  origin stopped and restarted mid-run, with and without retries (keep-alive on)
#   then the TCP round: routing, load, connect, and failover with --protocol tcp, and drain
#
# Reports go to benchmarks/results/. Environment: BENCH_CONFIGURATION (default Release).
# Do not run anything else on the machine while this runs; latency numbers are only comparable on one machine.

set -euo pipefail

if [ $# -lt 1 ]; then
  echo "Usage: benchmarks/run-baseline.sh <round-label> [harness options]" >&2
  exit 2
fi
LABEL="$1"
shift

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CONFIGURATION="${BENCH_CONFIGURATION:-Release}"

dotnet build "$ROOT/src/Switchboard.Server/Switchboard.Server.csproj" -c "$CONFIGURATION" --nologo -v q
dotnet build "$ROOT/src/Test.BenchmarkHost/Test.BenchmarkHost.csproj" -c "$CONFIGURATION" --nologo -v q
dotnet build "$ROOT/src/Test.Benchmark/Test.Benchmark.csproj" -c "$CONFIGURATION" --nologo -v q
BENCH="$ROOT/src/Test.Benchmark/bin/$CONFIGURATION/net10.0/Switchboard.Benchmark.dll"

STATUS=0
dotnet "$BENCH" routing --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" load --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" load --configuration "$CONFIGURATION" --label "$LABEL-keepalive" --keepalive "$@" || STATUS=$?
dotnet "$BENCH" connect --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" failover --configuration "$CONFIGURATION" --label "$LABEL-keepalive" --keepalive "$@" || STATUS=$?
dotnet "$BENCH" routing --protocol tcp --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" load --protocol tcp --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" connect --protocol tcp --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" failover --protocol tcp --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?
dotnet "$BENCH" drain --configuration "$CONFIGURATION" --label "$LABEL" "$@" || STATUS=$?

echo "run-baseline finished with status $STATUS; reports in benchmarks/results/"
exit $STATUS
