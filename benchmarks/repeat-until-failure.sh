#!/usr/bin/env bash
#
# Repeat the HTTP open loop at 10,000 requests per second until a run fails (../docs/BENCHMARKING.md, "Open 10,000/s
# failure"; V7_PLAN.md B1).
#
# Usage: benchmarks/repeat-until-failure.sh [runs (default 20)] [label (default repeat)] [harness options]
#
# Each run is a fresh stack (`load --modes open --rates 10000 --direct false`, label <label>-<n>), with diagnostics
# on: a level with errors keeps the server's data and logs, the per-second timeline (client, gateway, stubs, harness),
# and every health check in benchmarks/results/<report>/failed-switchboard-open-10000/. The script stops at the first
# run that does not exit 0 and prints where the evidence is. Harness options after the label go to every run and win
# over the defaults above, for example `--duration 60`, or `--modes closed,open --concurrency 1,16,64 --rates
# 1000,5000,10000` to repeat the whole sequence the failure happened in.
#
# Environment: BENCH_CONFIGURATION (default Release). Do not run anything else on the machine while this runs.

set -uo pipefail

RUNS="${1:-20}"
LABEL="${2:-repeat}"
if [ $# -gt 0 ]; then shift; fi
if [ $# -gt 0 ]; then shift; fi
case "$RUNS" in
  ''|*[!0-9]*) echo "Usage: benchmarks/repeat-until-failure.sh [runs] [label] [harness options]" >&2; exit 2 ;;
esac

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CONFIGURATION="${BENCH_CONFIGURATION:-Release}"

dotnet build "$ROOT/src/Switchboard.Server/Switchboard.Server.csproj" -c "$CONFIGURATION" --nologo -v q || exit 1
dotnet build "$ROOT/src/Test.BenchmarkHost/Test.BenchmarkHost.csproj" -c "$CONFIGURATION" --nologo -v q || exit 1
dotnet build "$ROOT/src/Test.Benchmark/Test.Benchmark.csproj" -c "$CONFIGURATION" --nologo -v q || exit 1
BENCH="$ROOT/src/Test.Benchmark/bin/$CONFIGURATION/net10.0/Switchboard.Benchmark.dll"

START=$(date +%s)
i=1
while [ "$i" -le "$RUNS" ]; do
  RUN_LABEL="$LABEL-$i"
  echo "=== run $i of $RUNS ($RUN_LABEL), $(date -u +%H:%M:%S) UTC ==="
  dotnet "$BENCH" load --configuration "$CONFIGURATION" --label "$RUN_LABEL" --modes open --rates 10000 --direct false "$@"
  STATUS=$?
  if [ "$STATUS" -ne 0 ]; then
    REPORT="$(ls -t "$ROOT"/benchmarks/results/*-load-multilistener-"$RUN_LABEL".md 2>/dev/null | head -n 1)"
    echo
    echo "Run $i of $RUNS failed with exit code $STATUS after $(( $(date +%s) - START )) s."
    if [ -n "$REPORT" ]; then
      echo "Report:   ${REPORT#$ROOT/}"
      FOUND=0
      for DIR in "${REPORT%.md}"/failed-*; do
        if [ -d "$DIR" ]; then
          echo "Evidence: ${DIR#$ROOT/}/ (timeline.md first, then server/logs and timeline.json)"
          FOUND=1
        fi
      done
      if [ "$FOUND" -eq 0 ]; then echo "No evidence folder: the stack did not come up or the host slept (exit 3); the report says which."; fi
    fi
    exit "$STATUS"
  fi
  i=$((i + 1))
done

echo "All $RUNS runs clean in $(( $(date +%s) - START )) s; reports in benchmarks/results/ (label $LABEL-<n>)."
exit 0
