#!/usr/bin/env bash
#
# Switchboard analytics overhead budget (../docs/BENCHMARKING.md, "Analytics overhead budget"; ../archive/V7_ANALYTICS_PLAN.md F9.3).
#
# Usage: benchmarks/run-analytics-overhead.sh <round-label> [harness options forwarded to every command]
#
# Runs, in order, closed loop at 64 workers with listener keep-alive on:
#   load                  HTTP, analytics on  (label <round>-analytics-on)
#   load                  HTTP, analytics off (label <round>-analytics-off)
#   load --protocol tcp   TCP relay, analytics on
#   load --protocol tcp   TCP relay, analytics off
# then compares each pair (analytics off is the baseline). The budget: with analytics on, HTTP requests per second
# at 64 workers at most 3% lower and p99 at most 5% higher; TCP round trips per second at most 2% lower.
#
# Reports go to benchmarks/results/. Environment: BENCH_CONFIGURATION (default Release).
# Do not run anything else on the machine while this runs; latency numbers are only comparable on one machine.

set -euo pipefail

if [ $# -lt 1 ]; then
  echo "Usage: benchmarks/run-analytics-overhead.sh <round-label> [harness options]" >&2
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
COMMON=(--configuration "$CONFIGURATION" --keepalive --modes closed --concurrency 64 --direct false)

STATUS=0
dotnet "$BENCH" load "${COMMON[@]}" --label "$LABEL-analytics-on" --analytics true "$@" || STATUS=$?
dotnet "$BENCH" load "${COMMON[@]}" --label "$LABEL-analytics-off" --analytics false "$@" || STATUS=$?
dotnet "$BENCH" load --protocol tcp "${COMMON[@]}" --proxy-v2 false --label "$LABEL-analytics-on" --analytics true "$@" || STATUS=$?
dotnet "$BENCH" load --protocol tcp "${COMMON[@]}" --proxy-v2 false --label "$LABEL-analytics-off" --analytics false "$@" || STATUS=$?

# The newest report of each dataset and label; the harness names reports <utc>-<kind>-<dataset>-<label>.json.
newest() {
  ls -t "$ROOT"/benchmarks/results/*-load-"$1"-"$2".json 2>/dev/null | head -n 1
}
for KIND in multilistener multilistener-tcp; do
  OFF="$(newest "$KIND" "$LABEL-analytics-off")"
  ON="$(newest "$KIND" "$LABEL-analytics-on")"
  if [ -n "$OFF" ] && [ -n "$ON" ]; then
    dotnet "$BENCH" compare --baseline "$OFF" --candidate "$ON" || true
  else
    echo "No $KIND report pair found for $LABEL; compare them by hand." >&2
  fi
done

echo "run-analytics-overhead finished with status $STATUS; reports in benchmarks/results/"
exit $STATUS
