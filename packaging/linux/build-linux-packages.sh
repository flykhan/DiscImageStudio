#!/usr/bin/env bash
# Build Linux packages for the disc-image-studio CLI.
#
#   packaging/linux/build-linux-packages.sh [--arch linux-x64] [--arch linux-arm64] [--version X.Y.Z]
#
# Produces in dist/:
#   DiscImageStudio-CLI-<ver>-<rid>.tar.gz      upstream-parity flat tarball
#   disc-image-studio-linux-<ver>-<rid>.tar.gz  FHS tarball (+ install.sh, + web UI)
#   disc-image-studio_<ver>-1_<debarch>.deb     via mkdeb.py (no dpkg needed)
#   sha256sums.txt
# The man page and shell completions are generated from `disc-image-studio describe`.
set -euo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
ROOT=$(cd "$HERE/../.." && pwd)
cd "$ROOT"

ARCHES=()
VERSION=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --arch) ARCHES+=("$2"); shift 2 ;;
        --version) VERSION=$2; shift 2 ;;
        -h|--help) sed -n '2,12p' "$0"; exit 0 ;;
        *) echo "unknown option: $1" >&2; exit 2 ;;
    esac
done
if [[ ${#ARCHES[@]} -eq 0 ]]; then
    case $(uname -m) in
        x86_64) ARCHES=(linux-x64) ;;
        aarch64) ARCHES=(linux-arm64) ;;
        *) echo "unknown host arch; pass --arch" >&2; exit 1 ;;
    esac
fi
if [[ -z $VERSION ]]; then
    VERSION=$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' Directory.Build.props | head -1)
fi
[[ -n $VERSION ]] || { echo "could not determine version" >&2; exit 1; }

command -v dotnet >/dev/null 2>&1 || { echo "dotnet SDK 10 required (https://dot.net)"; exit 1; }
DIST="$ROOT/dist"
STAGE="$DIST/stage"
rm -rf "$STAGE"
mkdir -p "$DIST"

echo "== publishing disc-image-studio $VERSION for: ${ARCHES[*]}"
for rid in "${ARCHES[@]}"; do
    dotnet publish src/DiscImageStudio.Cli/DiscImageStudio.Cli.csproj \
        -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:VersionPrefix="$VERSION" \
        -o "$DIST/publish/$rid" -v quiet
    dotnet publish src/DiscImageStudio.Web/DiscImageStudio.Web.csproj \
        -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:VersionPrefix="$VERSION" \
        -o "$DIST/publish-web/$rid" -v quiet
done

# host-runnable binary for describe/man/completion generation
HOST_RID=""
case $(uname -m) in
    x86_64) HOST_RID=linux-x64 ;;
    aarch64) HOST_RID=linux-arm64 ;;
esac
CATALYST_BIN=""
for rid in "${ARCHES[@]}"; do
    if [[ -x "$DIST/publish/$rid/disc-image-studio" && -z $CATALYST_BIN ]]; then
        if [[ -z $HOST_RID || $rid == $HOST_RID ]] || "$DIST/publish/$rid/disc-image-studio" version >/dev/null 2>&1; then
            CATALYST_BIN="$DIST/publish/$rid/disc-image-studio"
        fi
    fi
done
[[ -n $CATALYST_BIN ]] || { echo "no runnable CLI on this host to generate metadata"; exit 1; }
"$CATALYST_BIN" describe > "$DIST/catalog.json"
python3 "$HERE/gen-man.py" "$DIST/catalog.json" > "$DIST/disc-image-studio.1"
python3 "$HERE/gen-completions.py" "$DIST/catalog.json" bash > "$DIST/disc-image-studio.bash"
python3 "$HERE/gen-completions.py" "$DIST/catalog.json" zsh > "$DIST/_disc-image-studio"
gzip -kf9 "$DIST/disc-image-studio.1"
echo "== metadata: $(python3 - <<EOF
import json;c=json.load(open("$DIST/catalog.json"));print(f"{len(c['Modules'])} modules, {sum(len(m['Commands']) for m in c['Modules'])} commands")
EOF
)"

deb_arch() { case $1 in linux-x64) echo amd64 ;; linux-arm64) echo arm64 ;; *) echo "$1" ;; esac; }

for rid in "${ARCHES[@]}"; do
    BIN="$DIST/publish/$rid/disc-image-studio"
    [[ -f $BIN ]] || { echo "missing $BIN" >&2; exit 1; }

    # 1) upstream-parity flat tarball
    FLAT="$STAGE/flat-$rid"
    mkdir -p "$FLAT"
    cp "$BIN" "$FLAT/disc-image-studio"
    cp LICENSE.txt "$FLAT/" 2>/dev/null || cp LICENSE "$FLAT/" 2>/dev/null || true
    [[ -f THIRD-PARTY-NOTICES.txt ]] && cp THIRD-PARTY-NOTICES.txt "$FLAT/" || true
    tar -czf "$DIST/DiscImageStudio-CLI-$VERSION-$rid.tar.gz" -C "$FLAT" .

    # 2) FHS tarball with man/completions/disc-burn
    FHS="$STAGE/fhs-$rid"
    rm -rf "$FHS"
    mkdir -p "$FHS/usr/bin" "$FHS/usr/share/man/man1" \
             "$FHS/usr/share/bash-completion/completions" \
             "$FHS/usr/share/zsh/site-functions" \
             "$FHS/usr/share/doc/disc-image-studio"
    install -m 0755 "$BIN" "$FHS/usr/bin/disc-image-studio"
    WEB_BIN="$DIST/publish-web/$rid/disc-image-studio-web"
    [[ -f $WEB_BIN ]] && install -m 0755 "$WEB_BIN" "$FHS/usr/bin/disc-image-studio-web"
    install -m 0755 "$HERE/disc-burn" "$FHS/usr/bin/disc-burn"
    install -m 0644 "$DIST/disc-image-studio.1.gz" "$FHS/usr/share/man/man1/disc-image-studio.1.gz"
    install -m 0644 "$DIST/disc-image-studio.bash" "$FHS/usr/share/bash-completion/completions/disc-image-studio"
    install -m 0644 "$DIST/_disc-image-studio" "$FHS/usr/share/zsh/site-functions/_disc-image-studio"
    for f in LICENSE.txt LICENSE THIRD-PARTY-NOTICES.txt; do
        [[ -f $f ]] && install -m 0644 "$f" "$FHS/usr/share/doc/disc-image-studio/$f"
    done
    install -m 0644 "$HERE/README.md" "$FHS/usr/share/doc/disc-image-studio/README-linux.md"
    cp "$HERE/install.sh" "$STAGE/install.sh"
    chmod +x "$STAGE/install.sh"
    ( cd "$STAGE" && tar -czf "$DIST/disc-image-studio-linux-$VERSION-$rid.tar.gz" install.sh -C "$FHS" usr )
    rm -f "$STAGE/install.sh"

    # 3) .deb (pure python builder — no dpkg required)
    python3 "$HERE/mkdeb.py" --root "$FHS" \
        --output "$DIST/disc-image-studio_${VERSION}-1_$(deb_arch "$rid").deb" \
        --package disc-image-studio \
        --version "$VERSION" --revision 1 \
        --architecture "$(deb_arch "$rid")" \
        --homepage "https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio" \
        --description "Generate optically visible images (engravings) for CD/DVD/Blu-ray discs.

Offline image generator (WAV/CUE, RAW, ISO, sector-accurate images) plus the
disc-burn wrapper for wodim/cdrdao/growisofs. The upstream project targets
Windows; this package adapts the experimental Linux CLI for FHS installs." \
        --recommends "wodim | cdrecord, cdrdao, growisofs, mkisofs"

    # smoke test the freshly built binary (skip foreign-arch binaries)
    if "$BIN" version >/dev/null 2>&1; then
        "$BIN" help cd-generate >/dev/null
        "$WEB_BIN" --help >/dev/null && echo "web smoke OK ($rid)"
        python3 tests/test_cli_package.py "$BIN" >/dev/null && echo "smoke OK ($rid)"
    else
        echo "smoke skipped for $rid (not executable on $(uname -m))"
    fi
done

rm -f "$DIST"/sha256sums.txt
( cd "$DIST" && sha256sum DiscImageStudio-CLI-*.tar.gz disc-image-studio-linux-*.tar.gz *.deb > sha256sums.txt )
echo
echo "== artifacts in $DIST:"
ls -lh "$DIST"/*.tar.gz "$DIST"/*.deb "$DIST"/sha256sums.txt | awk '{print "  "$5"  "$9}'
