#!/usr/bin/env bash
# Builds Argus for Linux (agent + server) and the mobile PWA.
#   ./build.sh                 builds for this machine
#   ./build.sh --target linux-arm64
#   ./build.sh --target mac-arm64      (best effort, see README)
#   ./build.sh --target android|ios    (prints how to deploy the mobile app)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TARGET="$(uname -s | tr '[:upper:]' '[:lower:]')-$(uname -m)"
if [[ "$TARGET" == linux-x86_64 ]]; then TARGET=linux-x64; fi
if [[ "$TARGET" == linux-aarch64 ]]; then TARGET=linux-arm64; fi
# 32-bit Raspberry Pi OS (armv6/armv7): .NET 8 still ships a linux-arm runtime.
if [[ "$TARGET" == linux-armv7l || "$TARGET" == linux-armv6l ]]; then TARGET=linux-arm; fi
if [[ "$TARGET" == darwin-x86_64 ]]; then TARGET=osx-x64; fi
if [[ "$TARGET" == darwin-arm64 ]]; then TARGET=osx-arm64; fi

while [[ $# -gt 0 ]]; do
  case "$1" in
    --target) TARGET="$2"; shift 2 ;;
    *) echo "Unknown option: $1"; exit 1 ;;
  esac
done

case "$TARGET" in
  android|ios|apple)
    cat <<EOF
The mobile app does not run an agent - phones cannot be administered this way.
The mobile version is the installable web dashboard (PWA) in mobile/:
  - serve it from the Argus server, or any static host (see mobile/README.md)
  - open it on the phone and "Add to Home Screen"
Build the server for your machine with --target linux-x64 / linux-arm64 / linux-arm.
EOF
    exit 0
    ;;
  linux-x64|linux-arm64|linux-arm|osx-x64|osx-arm64) ;;
  *) echo "Unsupported target: $TARGET"; exit 1 ;;
esac

echo "== Building Argus for $TARGET =="
dotnet publish "$ROOT/src/RemoteAdmin.Agent.Linux" -c Release -r "$TARGET" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$ROOT/dist/agent-$TARGET"

# The server UI is browser based: any runtime that can run Kestrel works.
dotnet publish "$ROOT/src/RemoteAdmin.Server.Linux" -c Release -r "$TARGET" --self-contained true \
  -o "$ROOT/dist/server-$TARGET"

cp -r "$ROOT/packaging" "$ROOT/dist/server-$TARGET/packaging"
cp -r "$ROOT/../mobile" "$ROOT/dist/server-$TARGET/mobile" 2>/dev/null || true

echo
echo "Output:"
echo "  $ROOT/dist/agent-$TARGET/argus-agent"
echo "  $ROOT/dist/server-$TARGET/argus-server"
echo "Install with packaging/install-agent.sh and packaging/install-server.sh."
