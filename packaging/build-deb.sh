#!/usr/bin/env bash
# ---------------------------------------------------------------------------
#  Builds a QSPacket .deb package for linux-{x64,arm64}.
#
#  Prerequisites:
#    - .NET 10 SDK
#    - dpkg-deb and fakeroot (Debian packaging tools)
#    - libgomp1: the LLamaSharp CPU backend links libgomp.so.1, and the test
#      step below runs the assistant's prompt tests, which load it. Without it
#      two tests fail with "native library cannot be correctly loaded" and the
#      build stops before packaging.
#    - direwolf runtime dependency (not needed to build). The control file
#      asks for direwolf with no version floor on purpose: the node runs it as
#      a subprocess by path and uses no version-specific flag, while Ubuntu
#      24.04 (noble) ships 1.7, so `direwolf (>= 1.8)` made the package
#      uninstallable on the distribution it is built on.
#
#  Both architectures build from an x86_64 host: the arm64 runtime packs are
#  ordinary NuGet packages, so no cross-compiler is involved. The restore,
#  build and test step above still runs the host's amd64 binaries, so an arm64
#  package is cross-packaged and has never been executed on ARM hardware.
#
#  The build tree must be on a filesystem that stores Unix permissions.
#  dpkg-deb refuses a control directory it cannot read as 0755-0775, and a
#  WSL /mnt/<drive> (drvfs) checkout always reports 0777 because Windows
#  has no mode bits to map. Run the script from a copy in the Linux
#  filesystem (~/qspacket-export) when the repository lives on a Windows
#  drive; the packaging itself is unchanged either way.
#
#  Usage:
#    ./packaging/build-deb.sh [linux-x64|linux-arm64] [version]
#
#  Examples:
#    ./packaging/build-deb.sh linux-x64 0.1.0
#    ./packaging/build-deb.sh linux-arm64 0.1.0-rc1
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_DIR="$(dirname "$SCRIPT_DIR")"
RID="${1:-linux-x64}"
VERSION="${2:-0.1.0-dev}"
ARCH="amd64"

case "$RID" in
    linux-x64)   ARCH="amd64" ;;
    linux-arm64) ARCH="arm64" ;;
    *) echo "Unsupported RID: $RID"; exit 1 ;;
esac

BUILD_DIR="$REPO_DIR/out/deb-build-$ARCH"
DEB_DIR="$BUILD_DIR/debian"
OUTPUT="$REPO_DIR/out/qspacket_${VERSION}_${ARCH}.deb"
MODEL_FILE="$REPO_DIR/models/qwen2.5-1.5b-instruct-q4_k_m.gguf"

echo "=== Building QSPacket .deb ==="
echo "  RID:      $RID"
echo "  Version:  $VERSION"
echo "  Arch:     $ARCH"
echo ""

# Locate a .NET 10 SDK. DOTNET_ROOT is honoured when it is set, but it is not
# set by a plain unpacked SDK, an apt install or a CI image, so the usual
# locations and then PATH are tried before giving up. Using "$DOTNET_ROOT/dotnet"
# directly builds "/dotnet" and fails whenever the variable is unset.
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

# 1. Restore, build and test the solution.
#
#    `set -e` above is the point: a failing build or test stops the package
#    here. It must not be masked with `|| true`, which would publish whatever
#    binaries happened to be left in out/ from an earlier run and ship them.
echo
echo "=== restore ==="
"$DOTNET_EXE" restore "$REPO_DIR/QSPacket.sln"

echo
echo "=== build (Release) ==="
"$DOTNET_EXE" build "$REPO_DIR/QSPacket.sln" -c Release --no-restore

echo
echo "=== test (Release) ==="
"$DOTNET_EXE" test "$REPO_DIR/QSPacket.sln" -c Release --no-build --nologo

# 2. Publish self-contained binaries.
echo
echo "=== Publishing $RID ==="
if [[ ! -f "$MODEL_FILE" ]]; then
    echo "NOTE: no models/qwen2.5-1.5b-instruct-q4_k_m.gguf, so this package"
    echo "      carries no assistant weights. That is the normal case: the node"
    echo "      installs and runs without them, and Setup -> Models downloads a"
    echo "      pinned model on request. Put a GGUF in models/ before building to"
    echo "      produce an offline installer instead."
fi

"$DOTNET_EXE" publish "$REPO_DIR/src/QSPacket.App/QSPacket.App.csproj" \
    -c Release \
    -o "$BUILD_DIR/app" \
    -r "$RID" \
    --self-contained true

# 3. Assemble Debian package structure.
rm -rf "$DEB_DIR"
mkdir -p "$DEB_DIR/DEBIAN"
mkdir -p "$DEB_DIR/usr/share/qspacket"
mkdir -p "$DEB_DIR/usr/share/applications"
mkdir -p "$DEB_DIR/usr/share/icons/hicolor/256x256/apps"
mkdir -p "$DEB_DIR/usr/bin"

# Control file with correct version and architecture.
sed "s/Version: 0.1.0/Version: $VERSION/; s/Architecture: amd64/Architecture: $ARCH/" \
    "$SCRIPT_DIR/debian/DEBIAN/control" > "$DEB_DIR/DEBIAN/control"

cp "$SCRIPT_DIR/debian/DEBIAN/postinst" "$DEB_DIR/DEBIAN/postinst"
chmod 755 "$DEB_DIR/DEBIAN/postinst"

# 4. Copy binaries.
#
#    Only debug symbols are dropped. QSPacket.runtimeconfig.json must stay: the
#    apphost reads it to start the runtime, and without it the installed
#    /usr/share/qspacket/QSPacket exits at startup with a hostfxr error. The
#    same applies to QSPacket.deps.json.
cp -r "$BUILD_DIR/app/"* "$DEB_DIR/usr/share/qspacket/"
rm -f "$DEB_DIR/usr/share/qspacket/"*.pdb

# 5. Desktop entry and the command every document assumes exists.
#
#    A small launcher rather than a symlink: the apphost finds its own files
#    through /proc/self/exe, so a symlink works, but a script states the path
#    once and keeps working if the install directory ever moves. Arguments are
#    passed through, so `/usr/bin/qspacket --version` answers like the binary.
cp "$SCRIPT_DIR/debian/usr/share/applications/qspacket.desktop" \
   "$DEB_DIR/usr/share/applications/"

#    The entry says Icon=qspacket, so an icon by that name must be installed in
#    the size the theme looks in, or the launcher shows a blank tile.
cp "$SCRIPT_DIR/debian/usr/share/icons/hicolor/256x256/apps/qspacket.png" \
   "$DEB_DIR/usr/share/icons/hicolor/256x256/apps/"

cat > "$DEB_DIR/usr/bin/qspacket" <<'LAUNCHER'
#!/bin/sh
# Starts the QSPacket node. Kept tiny on purpose: the real binary lives in
# /usr/share/qspacket so the files the apphost needs stay together.
exec /usr/share/qspacket/QSPacket "$@"
LAUNCHER
chmod 755 "$DEB_DIR/usr/bin/qspacket"

# 6. Build .deb.
echo ""
echo "=== Building .deb ==="
fakeroot dpkg-deb --build "$DEB_DIR" "$OUTPUT"

echo ""
echo "=== Done ==="
ls -lh "$OUTPUT"
echo ""
echo "Install with: sudo dpkg -i $OUTPUT"
echo "Then:         sudo apt-get install -f    (to pull in dependencies)"
