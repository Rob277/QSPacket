#!/usr/bin/env bash
# ---------------------------------------------------------------------------
#  QSPacket build script (Linux / macOS)
#
#  QSPacket targets .NET 10 (LTS). This script locates a .NET 10 SDK
#  deliberately rather than trusting whatever `dotnet` resolves to.
#
#  Usage:  ./build.sh [Debug|Release] [extra dotnet arguments...]
#
#  Arguments after the configuration go to both the build and the
#  publish commands. A checkout without models/ publishes without the
#  assistant's weights, which is the normal case: Setup -> Models
#  downloads a model on request.
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CONFIG="${1:-Release}"
[[ $# -gt 0 ]] && shift

find_dotnet() {
    local candidates=(
        "${DOTNET_ROOT:-}/dotnet"
        "$HOME/.dotnet/dotnet"
        "/usr/share/dotnet/dotnet"
        "/usr/lib/dotnet/dotnet"
        "/usr/local/share/dotnet/dotnet"
        "/opt/homebrew/share/dotnet/dotnet"
    )

    for candidate in "${candidates[@]}"; do
        [[ -z "$candidate" || "$candidate" == "/dotnet" ]] && continue
        [[ -x "$candidate" ]] || continue
        local version
        version="$("$candidate" --version 2>/dev/null || true)"
        if [[ "$version" == 10.* ]]; then
            echo "$candidate"
            return 0
        fi
    done

    if command -v dotnet >/dev/null 2>&1; then
        local version
        version="$(dotnet --version 2>/dev/null || true)"
        if [[ "$version" == 10.* ]]; then
            echo "dotnet"
            return 0
        fi
    fi

    return 1
}

if ! DOTNET_EXE="$(find_dotnet)"; then
    echo "ERROR: no .NET 10 SDK found." >&2
    echo "Install it from https://dotnet.microsoft.com/download or with:" >&2
    echo "  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0" >&2
    exit 1
fi

echo "Using SDK: $DOTNET_EXE"
"$DOTNET_EXE" --version

echo
echo "=== restore ==="
"$DOTNET_EXE" restore "$SCRIPT_DIR/QSPacket.sln"

echo
echo "=== build ($CONFIG) ==="
"$DOTNET_EXE" build "$SCRIPT_DIR/QSPacket.sln" -c "$CONFIG" --no-restore "$@"

echo
echo "=== test ($CONFIG) ==="
"$DOTNET_EXE" test "$SCRIPT_DIR/QSPacket.sln" -c "$CONFIG" --no-build --nologo

echo
echo "=== publish ($CONFIG) ==="
for RID in win-x64 linux-x64 linux-arm64; do
  echo "  -- $RID"
  "$DOTNET_EXE" publish "$SCRIPT_DIR/src/QSPacket.App/QSPacket.App.csproj" -c "$CONFIG" -o "$SCRIPT_DIR/out/$RID" -r "$RID" --self-contained true "$@"
done

echo
echo "Build complete."
