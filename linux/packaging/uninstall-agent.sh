#!/usr/bin/env bash
# Removes the Argus agent service and files.
set -euo pipefail
if [[ $EUID -ne 0 ]]; then echo "Run as root: sudo $0"; exit 1; fi
systemctl disable --now argus-agent.service 2>/dev/null || true
rm -f /etc/systemd/system/argus-agent.service
systemctl daemon-reload
rm -rf /opt/argus/agent
echo "Argus agent removed."
