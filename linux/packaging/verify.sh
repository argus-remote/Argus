#!/usr/bin/env bash
# One-command check: builds the solution and runs the self-tests.
# Usage: ./packaging/verify.sh [--publish linux-x64]
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

echo "== Build =="
dotnet build "$ROOT/RemoteAdmin.Linux.sln" -c Release --nologo

echo
echo "== Self-tests =="
dotnet run --project "$ROOT/src/RemoteAdmin.SelfTest" -c Release --no-build

if [[ "${1:-}" == "--publish" ]]; then
  TARGET="${2:-linux-x64}"
  echo
  echo "== Publish $TARGET =="
  dotnet publish "$ROOT/src/RemoteAdmin.Agent.Linux" -c Release -r "$TARGET" --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$ROOT/dist/agent-$TARGET"
  dotnet publish "$ROOT/src/RemoteAdmin.Server.Linux" -c Release -r "$TARGET" --self-contained true \
    -o "$ROOT/dist/server-$TARGET"
  echo "Outputs in $ROOT/dist"
fi

echo
echo "All checks passed."
