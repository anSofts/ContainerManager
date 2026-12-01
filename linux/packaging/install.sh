#!/bin/sh
# Installs ContainerManager for the current user (default ~/.local) or, with
# PREFIX=/usr/local and sudo, for every user. Uninstall with: ./install.sh --uninstall
set -eu

PREFIX="${PREFIX:-$HOME/.local}"
APP_ID="it.ansofts.ContainerManager"
HERE="$(cd "$(dirname "$0")" && pwd)"
LIB="$PREFIX/lib/containermanager"
SHARE="$PREFIX/share"

refresh() {
    command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$SHARE/applications" || true
    command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$SHARE/icons/hicolor" || true
}

if [ "${1:-}" = "--uninstall" ]; then
    rm -rf "$LIB"
    rm -f "$PREFIX/bin/containermanager" "$SHARE/applications/$APP_ID.desktop" "$SHARE/metainfo/$APP_ID.metainfo.xml"
    for size in 128 256 512; do rm -f "$SHARE/icons/hicolor/${size}x${size}/apps/$APP_ID.png"; done
    refresh
    echo "ContainerManager rimosso da $PREFIX"
    exit 0
fi

mkdir -p "$LIB" "$PREFIX/bin" "$SHARE/applications" "$SHARE/metainfo"
install -m 0755 "$HERE/containermanager" "$LIB/containermanager"
ln -sf "$LIB/containermanager" "$PREFIX/bin/containermanager"
install -m 0644 "$HERE/$APP_ID.desktop" "$SHARE/applications/$APP_ID.desktop"
install -m 0644 "$HERE/$APP_ID.metainfo.xml" "$SHARE/metainfo/$APP_ID.metainfo.xml"
for size in 128 256 512; do
    mkdir -p "$SHARE/icons/hicolor/${size}x${size}/apps"
    install -m 0644 "$HERE/icons/${size}.png" "$SHARE/icons/hicolor/${size}x${size}/apps/$APP_ID.png"
done
refresh
echo "ContainerManager installato in $PREFIX"
case ":$PATH:" in *":$PREFIX/bin:"*) ;; *) echo "Nota: aggiungi $PREFIX/bin al PATH per avviarlo da terminale." ;; esac
