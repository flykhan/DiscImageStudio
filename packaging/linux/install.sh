#!/usr/bin/env bash
# Install / uninstall disc-image-studio from a Linux packaging tarball.
#   sudo ./install.sh                    -> /usr/local
#   ./install.sh --prefix ~/.local       -> per-user
#   sudo ./install.sh --uninstall
set -euo pipefail

PROG=$(basename "$0")
PREFIX=/usr/local
ACTION=install
SRC=""

usage() {
    cat <<EOF
$PROG — install the disc-image-studio Linux package

USAGE
    $PROG [--prefix DIR] [--tar FILE] [--uninstall]

    --prefix DIR   install root (default /usr/local; bin/, share/ beneath it)
    --tar FILE     packaging tarball (default: the disc-image-studio-linux-*.tar.gz
                   next to this script, or ./usr if run from an unpacked tree)
    --uninstall    remove files installed by this script (via install.log)

Installs: disc-image-studio, disc-burn, man page, bash/zsh completions,
LICENSE + notices. Open a fresh shell to pick up PATH changes.
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --prefix) PREFIX=$2; shift 2 ;;
        --tar) SRC=$2; shift 2 ;;
        --uninstall) ACTION=uninstall; shift ;;
        -h|--help) usage; exit 0 ;;
        *) echo "$PROG: unknown option: $1" >&2; usage; exit 2 ;;
    esac
done
PREFIX=$(readlink -m "$PREFIX")
LOG="$PREFIX/share/doc/disc-image-studio/install.log"

if [[ $ACTION == uninstall ]]; then
    [[ -f $LOG ]] || { echo "$PROG: no install log at $LOG — nothing to undo" >&2; exit 1; }
    while IFS= read -r f; do
        [[ -e $f || -L $f ]] && rm -v "$f" || true
    done < "$LOG"
    rmdir -p --ignore-fail-on-non-empty \
        "$PREFIX/share/doc/disc-image-studio" \
        "$PREFIX/share/man/man1" \
        "$PREFIX/share/bash-completion/completions" \
        "$PREFIX/share/zsh/site-functions" \
        "$PREFIX/bin" 2>/dev/null || true
    command -v mandb >/dev/null 2>&1 && mandb -q >/dev/null 2>&1 || true
    echo "$PROG: removed (kept $LOG)"
    exit 0
fi

# locate payload: a tarball, or an already-extracted ./usr tree
stage=$(mktemp -d "${TMPDIR:-/tmp}/dis-install.XXXXXX")
trap 'rm -rf "$stage"' EXIT
if [[ -z $SRC ]]; then
    shopt -s nullglob
    cands=("$PWD"/disc-image-studio-linux-*.tar.gz "$(dirname "$0")"/disc-image-studio-linux-*.tar.gz)
    shopt -u nullglob
    [[ ${#cands[@]} -gt 0 ]] && SRC=${cands[0]}
    if [[ -z $SRC && -f $PWD/usr/bin/disc-image-studio ]]; then
        SRC=$PWD/usr
    fi
fi
if [[ $SRC == *.tar.gz ]]; then
    [[ -f $SRC ]] || { echo "$PROG: tarball not found: $SRC" >&2; exit 1; }
    echo "$PROG: unpacking $SRC"
    tar -xzf "$SRC" -C "$stage"
    payload=$stage/usr
elif [[ -n $SRC && -d $SRC ]]; then
    payload=$SRC
else
    echo "$PROG: no disc-image-studio-linux-*.tar.gz next to $PROG and no ./usr tree here — see $PROG --help" >&2
    exit 1
fi
[[ -f $payload/bin/disc-image-studio ]] || { echo "$PROG: payload missing bin/disc-image-studio" >&2; exit 1; }

echo "$PROG: installing to $PREFIX"
installed=$stage/files.installed
: > "$installed"
(
    cd "$payload"
    find . -type f -printf "%m %p\n" | while IFS=' ' read -r mode rel; do
        mkdir -p "$PREFIX/${rel%/*}"
        install -m "$mode" "$rel" "$PREFIX/$rel"
        printf '%s/%s\n' "$PREFIX" "${rel#./}" >> "$installed"
    done
)
mkdir -p "$(dirname "$LOG")"
cp "$installed" "$LOG"
command -v mandb >/dev/null 2>&1 && mandb -q >/dev/null 2>&1 || true

echo
echo "$PROG: installed ${installed:+$(wc -l < "$installed")} files:"
sed 's/^/  /' "$installed"
case ":$PATH:" in
    *":$PREFIX/bin:"*) ;;
    *) echo; echo "NOTE: $PREFIX/bin is not in PATH — add it:"; echo "  export PATH=\"$PREFIX/bin:\$PATH\"" ;;
esac
echo
echo "Next:  disc-image-studio help    |    man disc-image-studio"
