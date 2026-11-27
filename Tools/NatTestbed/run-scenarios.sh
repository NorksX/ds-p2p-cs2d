#!/bin/sh
# Runs every NAT combination and prints the per-pair results.
# Usage: ./run-scenarios.sh [scenario-name ...]
cd "$(dirname "$0")" || exit 1
COMPOSE_PROFILES="split" docker compose build -q || exit 1

run() { # name NAT_A NAT_B NAT_C same_nat_for_carol
  name=$1
  export NAT_A=$2 NAT_B=$3 NAT_C=$4 INPUT_POLICY=${INPUT_POLICY:-drop}
  if [ "$5" = same ]; then export COMPOSE_PROFILES=same; carol=nattestbed-carol-same-nat-1
  else export COMPOSE_PROFILES=split; carol=nattestbed-carol-1; fi
  echo "=== $name  (Alice/host: $2, Bob: $3, Carol: $4${5:+, Carol behind the same NAT as Bob})"
  docker compose up -d --force-recreate >/dev/null 2>&1
  docker wait nattestbed-alice-1 nattestbed-bob-1 $carol >/dev/null
  docker compose logs --no-color --no-log-prefix > "logs-$name.txt" 2>&1
  docker compose logs --no-color rendezvous > "logs-$name-server.txt" 2>&1
  grep '^RESULT' "logs-$name.txt"
  if ! grep -q '^RESULT' "logs-$name.txt" || grep -q '^RESULT.* FAIL$' "logs-$name.txt"; then FAILED="$FAILED $name"; fi
  docker compose --profile split --profile same down -t 1 >/dev/null 2>&1
}

want() { [ -z "$ARGS" ] && return 0; for s in $ARGS; do [ "$s" = "$1" ] && return 0; done; return 1; }
ARGS="$*"
FAILED=""
want all-cone          && run all-cone          cone      cone      cone
want joiner-symmetric  && run joiner-symmetric  cone      symmetric cone
want host-symmetric    && run host-symmetric    symmetric cone      cone
want all-symmetric     && run all-symmetric     symmetric symmetric symmetric
want same-nat          && run same-nat          cone      cone      cone same
# Routers that accept unsolicited packets to themselves: conntrack clashes make punching fail
# even between cone NATs. Shows the automatic fallback rescuing a case nobody predicted.
want leaky-routers     && INPUT_POLICY=accept run leaky-routers cone cone cone
if [ -n "$FAILED" ]; then echo "FAILED scenarios:$FAILED"; exit 1; fi
echo "All scenarios passed."
