#!/bin/sh
# NAT router. MODE=cone: keeps the port (port-restricted cone). MODE=symmetric: new port per
# destination (strict CGNAT). Unsolicited inbound is dropped; no hairpinning, like many CGNATs.
set -e
WAN=$(ip -o -4 addr show | awk '/198\.51\.100\./{print $2; exit}')
WAN_IP=$(ip -o -4 addr show dev "$WAN" | awk '{print $4}' | cut -d/ -f1)
sysctl -w net.ipv4.ip_forward=1 >/dev/null 2>&1 || true
if [ "$MODE" = "symmetric" ]; then
  iptables -t nat -A POSTROUTING -o "$WAN" -j MASQUERADE --random-fully
else
  iptables -t nat -A POSTROUTING -o "$WAN" -j MASQUERADE
fi
iptables -A FORWARD -i "$WAN" -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT
iptables -A FORWARD -i "$WAN" -j DROP
# Drop unsolicited packets to the router: an accepted one leaves a conntrack entry that gives the
# client's later packet a different port, so cone acts symmetric (INPUT_POLICY=accept shows it).
if [ "$INPUT_POLICY" != "accept" ]; then
  iptables -A INPUT -i "$WAN" -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT
  iptables -A INPUT -i "$WAN" -j DROP
fi
echo "router $(hostname) WAN $WAN_IP mode $MODE"
exec sleep infinity
