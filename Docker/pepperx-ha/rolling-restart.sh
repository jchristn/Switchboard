#!/usr/bin/env bash
#
# Rolling restart of the PepperX nodes through Switchboard's drain API (docs/LOAD_BALANCING.md, "Rolling restart").
# The nodes are replicas of the compose service "node", and every origin expands the host name "node" into one
# instance per node (Connection.ExpandAddresses). For each running replica the script drains its REST instance,
# pepperx-rest@<address>; the node's other instances (S3, WebSockets, MCP over HTTP and TCP, RESP) are paired
# with it by address through HealthFrom and drain with it.
#
#   ./rolling-restart.sh                      # defaults: management on localhost:9000, compose project pepperx-ha
#   SB=http://localhost:19000 PROJECT=d1 ./rolling-restart.sh
#
# Waits until no HTTP request or WebSocket is in flight and affinity pins have moved (or MAX_WAIT seconds), then
# restarts the container. Long-lived TCP connections (RESP subscribers, BLPOP, MCP over TCP) are cut by the
# restart and reconnect to another node; set MAX_WAIT to the endpoints' DrainTimeoutMs to wait for them instead.
# An instance drain is held by this Switchboard instance only (instances are never stored), so with several
# Switchboard instances run the drain against each of them.
#
set -euo pipefail
SB="${SB:-http://localhost:9000}/_sb/v1.0"
AUTH="Authorization: Bearer ${SB_TOKEN:-sbadmin}"
PROJECT="${PROJECT:-pepperx-ha}"
MAX_WAIT="${MAX_WAIT:-120}"

address_of() {
  docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$1"
}

containers=$(docker ps --filter "label=com.docker.compose.project=$PROJECT" --filter "label=com.docker.compose.service=node" \
  --format '{{.Names}}' | sort)
[ -n "$containers" ] || { echo "no running node containers in compose project $PROJECT" >&2; exit 1; }

for container in $containers; do
  address=$(address_of "$container")
  instance="pepperx-rest@${address}"
  encoded="pepperx-rest%40${address}"
  curl -fsS -X POST -H "$AUTH" "$SB/origins/$encoded/drain" > /dev/null
  echo "$(date +%T) $instance ($container): draining"

  for _ in $(seq 1 "$MAX_WAIT"); do
    status=$(curl -fsS -H "$AUTH" "$SB/origins/$encoded/drain")
    idle=$(echo "$status" | jq -r '.Idle')
    inflight=$(echo "$status" | jq -r '.InFlightRequests')
    pins=$(echo "$status" | jq -r '.AffinityPinsUntilUtc // empty')
    [ "$idle" = "true" ] && break
    # TCP connections alone do not hold the restart back: their clients reconnect.
    if [ "$inflight" = "0" ] && { [ -z "$pins" ] || [ "$(date -u +%Y-%m-%dT%H:%M:%S)" \> "${pins:0:19}" ]; }; then break; fi
    sleep 1
  done
  echo "$(date +%T) $instance: $(curl -fsS -H "$AUTH" "$SB/origins/$encoded/drain" | jq -c '{InFlightRequests, TcpConnections, Followers, Idle}')"

  docker restart "$container" > /dev/null
  echo "$(date +%T) $container: restarted"

  # A fast restart can finish between two health checks, so IsHealthy alone may still describe the old process:
  # wait for the node's own healthcheck, then for a Switchboard check made after it that passed.
  until [ "$(docker inspect -f '{{.State.Health.Status}}' "$container")" = "healthy" ]; do sleep 1; done
  since=$(date -u +%Y-%m-%dT%H:%M:%S)
  # A restarted container usually keeps its address; if it got a new one, the old instance leaves DNS and is
  # removed, and the new instance joins (unhealthy until its checks pass), never drained.
  new_address=$(address_of "$container")
  new_encoded="pepperx-rest%40${new_address}"
  until curl -fsS -H "$AUTH" "$SB/origins/$new_encoded/health" 2> /dev/null \
      | jq -e --arg since "$since" '.IsHealthy and (.LastCheckUtc[0:19] > $since)' > /dev/null; do sleep 1; done
  echo "$(date +%T) pepperx-rest@${new_address}: healthy"

  if [ "$new_address" = "$address" ]; then
    curl -fsS -X POST -H "$AUTH" "$SB/origins/$encoded/undrain" > /dev/null
  else
    echo "$(date +%T) $container moved from $address to $new_address; the new instance was never drained"
  fi
  echo "$(date +%T) $container: back in rotation"
done
