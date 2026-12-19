#!/usr/bin/env bash
# Installs the Argus server (web dashboard + agent listener) as a systemd service.
#   sudo ./install-server.sh [--port 4444] [--web-port 8080] [--bind any|localhost] [--psk KEY]
set -euo pipefail

PORT=4444
WEB_PORT=8080
BIND=any
PSK=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --port) PORT="$2"; shift 2 ;;
    --web-port) WEB_PORT="$2"; shift 2 ;;
    --bind) BIND="$2"; shift 2 ;;
    --psk) PSK="$2"; shift 2 ;;
    *) echo "Unknown option: $1"; exit 1 ;;
  esac
done

if [[ $EUID -ne 0 ]]; then
  echo "Run as root: sudo $0"
  exit 1
fi

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SERVER_SOURCE="$(ls "$HERE"/argus-server "$HERE"/../server-*/argus-server 2>/dev/null | head -n1 || true)"
if [[ -z "$SERVER_SOURCE" ]]; then
  echo "argus-server not found next to this script. Build it first: ./build.sh"
  exit 1
fi

echo "== Installing Argus server to /opt/argus/server =="
id -u argus >/dev/null 2>&1 || useradd --system --home /var/lib/argus --shell /usr/sbin/nologin argus
mkdir -p /opt/argus/server /var/lib/argus
cp -r "$(dirname "$SERVER_SOURCE")"/. /opt/argus/server/
if [[ -d "$HERE/mobile" ]]; then cp -r "$HERE/mobile" /opt/argus/server/; fi
chmod 755 /opt/argus/server/argus-server
chown -R argus:argus /var/lib/argus /opt/argus/server

cat > /var/lib/argus/server.json <<EOF
{
  "port": $PORT,
  "webPort": $WEB_PORT,
  "webBind": "$BIND",
  "autoStart": true,
  "psk": "$PSK"
}
EOF
chown argus:argus /var/lib/argus/server.json
chmod 600 /var/lib/argus/server.json

install -m 644 "$HERE/argus-server.service" /etc/systemd/system/argus-server.service
systemctl daemon-reload
systemctl enable --now argus-server.service

echo
echo "Server installed. The dashboard access key is printed in the journal on first start:"
echo "  journalctl -u argus-server --no-pager | grep -A2 'access key'"
echo
echo "Dashboard: http://$(hostname -I 2>/dev/null | awk '{print $1}'):$WEB_PORT/"
echo "Remove: sudo ./uninstall-server.sh"
