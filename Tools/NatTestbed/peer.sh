#!/bin/sh
# Route everything through this LAN's NAT router instead of Docker's bridge gateway.
set -e
ip route replace default via "$GATEWAY"
sleep "${START_DELAY:-0}"
exec dotnet /app/peer/Peer.dll --server 198.51.100.10:7000 --role "$ROLE" --name "$NAME" --seconds "${SECONDS_TO_RUN:-25}"
