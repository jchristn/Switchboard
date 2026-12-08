#!/usr/bin/env bash
#
# Rolling restart of the PepperX nodes through Switchboard's drain API (LOAD_BALANCING.md, "Rolling restart").
# Draining pepperxN-rest drains its HealthFrom followers too (S3, WebSockets, MCP over HTTP and TCP, RESP).
#
#   ./rolling-restart.sh                      # defaults: management on localhost:9000, containers pepperx-ha-node1/2
#   SB=http://localhost:11900 PREFIX=r3 ./rolling-restart.sh
#
# Waits until no HTTP request or WebSocket is in flight and affinity pins have moved (or MAX_WAIT seconds), then
# restarts the container. Long-lived TCP connections (RESP subscribers, BLPOP, MCP over TCP) are cut by the
# restart and reconnect to the other node; set MAX_WAIT to the endpoints' DrainTimeoutMs to wait for them instead.
#
set -euo pipefail
SB="${SB:-http://localhost:9000}/_sb/v1.0"
AUTH="Authorization: Bearer ${SB_TOKEN:-sbadmin}"
PREFIX="${PREFIX:-pepperx-ha}"
MAX_WAIT="${MAX_WAIT:-120}"

for n in 1 2; do
  origin="pepperx${n}-rest"
  container="${PREFIX}-node${n}"
  curl -fsS -X POST -H "$AUTH" "$SB/origins/$origin/drain" > /dev/null
  echo "$(date +%T) $origin: draining"

  for _ in $(seq 1 "$MAX_WAIT"); do
    status=$(curl -fsS -H "$AUTH" "$SB/origins/$origin/drain")
    idle=$(echo "$status" | jq -r '.Idle')
    inflight=$(echo "$status" | jq -r '.InFlightRequests')
    pins=$(echo "$status" | jq -r '.AffinityPinsUntilUtc // empty')
    [ "$idle" = "true" ] && break
    # TCP connections alone do not hold the restart back: their clients reconnect.
    if [ "$inflight" = "0" ] && { [ -z "$pins" ] || [ "$(date -u +%Y-%m-%dT%H:%M:%S)" \> "${pins:0:19}" ]; }; then break; fi
    sleep 1
  done
  echo "$(date +%T) $origin: $(curl -fsS -H "$AUTH" "$SB/origins/$origin/drain" | jq -c '{InFlightRequests, TcpConnections, Idle}')"

  docker restart "$container" > /dev/null
  echo "$(date +%T) $container: restarted"

  # A fast restart can finish between two health checks, so IsHealthy alone may still describe the old process:
  # wait for the node's own healthcheck, then for a Switchboard check made after it that passed.
  until [ "$(docker inspect -f '{{.State.Health.Status}}' "$container")" = "healthy" ]; do sleep 1; done
  since=$(date -u +%Y-%m-%dT%H:%M:%S)
  until curl -fsS -H "$AUTH" "$SB/origins/$origin/health" \
      | jq -e --arg since "$since" '.IsHealthy and (.LastCheckUtc[0:19] > $since)' > /dev/null; do sleep 1; done
  echo "$(date +%T) $origin: healthy"

  curl -fsS -X POST -H "$AUTH" "$SB/origins/$origin/undrain" > /dev/null
  echo "$(date +%T) $origin: back in rotation"
done
