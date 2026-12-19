#!/usr/bin/env bash
# Removes the Argus server service. Configuration in /var/lib/argus is kept unless --purge is given.
set -euo pipefail
if [[ $EUID -ne 0 ]]; then echo "Run as root: sudo $0 [--purge]"; exit 1; fi
systemctl disable --now argus-server.service 2>/dev/null || true
rm -f /etc/systemd/system/argus-server.service
systemctl daemon-reload
rm -rf /opt/argus/server
if [[ "${1:-}" == "--purge" ]]; then
  rm -rf /var/lib/argus
  userdel argus 2>/dev/null || true
  echo "Argus server and configuration removed."
else
  echo "Argus server removed (configuration kept in /var/lib/argus)."
fi
