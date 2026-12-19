#!/usr/bin/env bash
# Starts the Argus agent. ARGUS_SERVER=host:port and ARGUS_PSK tune the connection.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SERVER="${ARGUS_SERVER:-127.0.0.1:4444}"
PSK="${ARGUS_PSK:-}"

ARGS=(--server "$SERVER")
[[ -n "$PSK" ]] && ARGS+=(--psk "$PSK")

if [[ -x "/opt/argus/agent/argus-agent" ]]; then
  exec /opt/argus/agent/argus-agent "${ARGS[@]}"
fi

dotnet run --project "$HERE/../src/RemoteAdmin.Agent.Linux" -c Release -- "${ARGS[@]}"
