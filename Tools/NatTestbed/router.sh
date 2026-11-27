#!/bin/sh
# A home/carrier NAT router. MODE:
#   cone       - Linux MASQUERADE, keeps the source port when it can: endpoint-independent
#                mapping, address+port-dependent filtering ("port-restricted cone").
#   symmetric  - MASQUERADE --random-fully: a fresh random public port for every destination
#                ("symmetric" / endpoint-dependent mapping, typical of strict CGNATs).
# Both behave like a stateful firewall: unsolicited inbound traffic is dropped
# (INPUT_POLICY=accept reproduces a misconfigured router that breaks punching - see below).
# Linux does not hairpin by default, so two clients behind the same router cannot reach each
# other via its public address - like many real CGNATs.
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
# Like every real home router: drop unsolicited packets addressed to the router itself.
# This matters for hole punching, not just security. If such a packet were ACCEPTED, conntrack
# would confirm an entry (peer -> wan:port) for it, and the LAN client's own later packet to that
# peer would then clash with it and be SNATed to a DIFFERENT public port - turning a cone NAT
# into a symmetric one for that peer. A dropped packet's entry is never confirmed.
if [ "$INPUT_POLICY" != "accept" ]; then
  iptables -A INPUT -i "$WAN" -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT
  iptables -A INPUT -i "$WAN" -j DROP
fi
echo "router $(hostname) WAN $WAN_IP mode $MODE"
exec sleep infinity
