#!/usr/bin/env bash
# Starts the Argus server on Linux. Configuration: /opt/argus/server or this repo.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PORT="${ARGUS_PORT:-4444}"
WEB_PORT="${ARGUS_WEB_PORT:-8080}"
PSK="${ARGUS_PSK:-}"
ACCESS_KEY="${ARGUS_ACCESS_KEY:-}"

ARGS=(--port "$PORT" --web-port "$WEB_PORT")
[[ -n "$PSK" ]] && ARGS+=(--psk "$PSK")
[[ -n "$ACCESS_KEY" ]] && ARGS+=(--access-key "$ACCESS_KEY")

if [[ -x "/opt/argus/server/argus-server" ]]; then
  exec /opt/argus/server/argus-server "${ARGS[@]}"
fi

dotnet run --project "$HERE/../src/RemoteAdmin.Server.Linux" -c Release -- "${ARGS[@]}"
