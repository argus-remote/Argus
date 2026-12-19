#!/usr/bin/env bash
# Installs the Argus agent as a systemd service.
#   sudo ./install-agent.sh [server-host:port] [--psk KEY] [--name TAG] [--root]
set -euo pipefail

SERVER="${1:-127.0.0.1:4444}"
PSK=""
NAME=""
RUN_AS_ROOT=0
shift || true
while [[ $# -gt 0 ]]; do
  case "$1" in
    --psk) PSK="$2"; shift 2 ;;
    --name) NAME="$2"; shift 2 ;;
    --root) RUN_AS_ROOT=1; shift ;;
    *) echo "Unknown option: $1"; exit 1 ;;
  esac
done

if [[ $EUID -ne 0 ]]; then
  echo "Run as root: sudo $0 $SERVER"
  exit 1
fi

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
AGENT_SOURCE="$(ls "$HERE"/argus-agent "$HERE"/../agent-*/argus-agent 2>/dev/null | head -n1 || true)"
if [[ -z "$AGENT_SOURCE" ]]; then
  echo "argus-agent not found next to this script. Build it first: ./build.sh"
  exit 1
fi

echo "== Installing Argus agent to /opt/argus/agent =="
mkdir -p /opt/argus/agent
install -m 755 "$AGENT_SOURCE" /opt/argus/agent/argus-agent

FINGERPRINT=""
if [[ -f /var/lib/argus/server.pfx ]]; then
  echo "Server certificate found in /var/lib/argus - the agent pins it on first use."
fi

cat > /opt/argus/agent/client.json <<EOF
{
  "hosts": ["$SERVER"],
  "reconnectDelayMs": 5000,
  "name": "${NAME:-$(hostname)}",
  "psk": "$PSK",
  "logToFile": true
}
EOF
chmod 600 /opt/argus/agent/client.json
echo "client.json written (server: $SERVER$( [[ -n $PSK ]] && echo ', PSK set' ))."

install -m 644 "$HERE/argus-agent.service" /etc/systemd/system/argus-agent.service
if [[ $RUN_AS_ROOT -eq 0 ]]; then
  # Keep the default system service but run it as the installing user when possible.
  true
fi
systemctl daemon-reload
systemctl enable --now argus-agent.service

echo
echo "Agent installed and started:"
systemctl status argus-agent.service --no-pager | head -n 8
echo
echo "Logs: journalctl -u argus-agent -f"
echo "Remove: sudo ./uninstall-agent.sh"
