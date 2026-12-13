#!/usr/bin/env bash
#
# Switchboard hook overhead (../docs/BENCHMARKING.md, "Hook overhead (7.1.0)"; archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md E12).
#
# Usage: benchmarks/run-hook-overhead.sh <round-label> [harness options forwarded to every command]
#
# Runs every hook arm (--hooks) next to the arm it is compared with, each as its own server process, reference
# arms excluded (--direct false, --proxy-v2 false):
#   HTTP GET 1 KiB      load closed 1,64 and open 1000,10000      off, none, decision, completion
#   HTTP POST 4 KiB     load --method POST --size 4096, closed 1,64 and open 1000      none, body-transform, decision, body-filter
#   HTTP POST 16 MiB    load --method POST --size 16777216, closed 1,4                 decision, body-filter
#   WebSocket 1 KiB     load --protocol websocket, closed 1,16    none, websocket
#   TCP echo 1 KiB      load --protocol tcp, closed 1,64          off, none, tcp-handler, completion, inbound
#   TCP connections     connect --protocol tcp --hold 0           off, none, tcp-handler, completion, inbound
# where inbound is --hooks off --inbound-proxy-v2 true. Labels are <round>-<shape>-<arm>. With BENCH_HOOK_ORDER=reverse
# each group runs its arms in the opposite order; alternate the order between rounds, since run-to-run noise on one
# machine is a few percent. About 14 minutes per round.
#
# Reports go to benchmarks/results/. Environment: BENCH_CONFIGURATION (default Release), BENCH_HOOK_ORDER.
# Do not run anything else on the machine while this runs; latency numbers are only comparable on one machine.

set -euo pipefail

if [ $# -lt 1 ]; then
  echo "Usage: benchmarks/run-hook-overhead.sh <round-label> [harness options]" >&2
  exit 2
fi
LABEL="$1"
shift

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CONFIGURATION="${BENCH_CONFIGURATION:-Release}"
ORDER="${BENCH_HOOK_ORDER:-forward}"

dotnet build "$ROOT/src/Switchboard.Server/Switchboard.Server.csproj" -c "$CONFIGURATION" --nologo -v q
dotnet build "$ROOT/src/Test.BenchmarkHost/Test.BenchmarkHost.csproj" -c "$CONFIGURATION" --nologo -v q
dotnet build "$ROOT/src/Test.Benchmark/Test.Benchmark.csproj" -c "$CONFIGURATION" --nologo -v q
BENCH="$ROOT/src/Test.Benchmark/bin/$CONFIGURATION/net10.0/Switchboard.Benchmark.dll"

STATUS=0

# arm_args <arm>: the harness options of an arm.
arm_args() {
  if [ "$1" = "inbound" ]; then
    echo "--hooks off --inbound-proxy-v2 true"
  else
    echo "--hooks $1"
  fi
}

# run_group <shape> "<command and options>" "<arms>" [forwarded harness options]
run_group() {
  SHAPE="$1"
  COMMAND="$2"
  ARMS="$3"
  shift 3
  if [ "$ORDER" = "reverse" ]; then
    REVERSED=""
    for ARM in $ARMS; do REVERSED="$ARM $REVERSED"; done
    ARMS="$REVERSED"
  fi
  for ARM in $ARMS; do
    # shellcheck disable=SC2046,SC2086
    dotnet "$BENCH" $COMMAND --configuration "$CONFIGURATION" --label "$LABEL-$SHAPE-$ARM" $(arm_args "$ARM") "$@" || STATUS=$?
  done
}

run_group http "load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false" "off none decision completion" "$@"
run_group post4k "load --method POST --size 4096 --modes closed,open --concurrency 1,64 --rates 1000 --direct false" "none body-transform decision body-filter" "$@"
run_group post16m "load --method POST --size 16777216 --modes closed --concurrency 1,4 --direct false" "decision body-filter" "$@"
run_group ws "load --protocol websocket --concurrency 1,16 --direct false" "none websocket" "$@"
run_group tcp "load --protocol tcp --modes closed --concurrency 1,64 --direct false --proxy-v2 false" "off none tcp-handler completion inbound" "$@"
run_group tcpconnect "connect --protocol tcp --hold 0 --direct false --proxy-v2 false" "off none tcp-handler completion inbound" "$@"

echo "run-hook-overhead finished with status $STATUS; reports in benchmarks/results/ (labels $LABEL-<shape>-<arm>)"
exit $STATUS
