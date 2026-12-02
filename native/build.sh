#!/bin/bash
# Compila ContainerManager e crea build/<nome>.app
#
#   ./build.sh                 build release per l'architettura di questo Mac
#   ./build.sh --test          prima esegue i test unitari (XCTest: serve Xcode in /Applications)
#   ./build.sh Nome            nome alternativo del bundle (es. per una milestone)
set -euo pipefail
cd "$(dirname "$0")"

NAME="ContainerManager"
RUN_TESTS=0
for arg in "$@"; do
    case "$arg" in
        --test) RUN_TESTS=1 ;;
        -*) echo "Opzione sconosciuta: $arg" >&2; exit 2 ;;
        *) NAME="$arg" ;;
    esac
done

# Xcode installato ma strumenti da riga di comando selezionati: XCTest e actool
# stanno solo in Xcode, quindi lo usiamo per questo processo senza cambiare xcode-select.
XCODE_DEV="/Applications/Xcode.app/Contents/Developer"
if [[ -d "$XCODE_DEV" && "$(xcode-select -p 2>/dev/null)" != "$XCODE_DEV" ]]; then
    TOOLS_ENV=(env "DEVELOPER_DIR=$XCODE_DEV")
else
    TOOLS_ENV=(env)
fi

if [[ "$RUN_TESTS" == "1" ]]; then
    echo "> Test unitari"
    "${TOOLS_ENV[@]}" swift test
fi

echo "> Compilazione (release)"
swift build -c release
BIN="$(swift build -c release --show-bin-path)/ContainerManager"

APP="build/${NAME}.app"
dest="$APP/Contents"
rm -rf "$APP"
mkdir -p "$dest/MacOS" "$dest/Resources"
cp "$BIN" "$dest/MacOS/"
cp Info.plist "$dest/"
# Translations: English is the development language, the other languages are .lproj folders.
for lproj in Resources/*.lproj; do
    [[ -d "$lproj" ]] && cp -R "$lproj" "$dest/Resources/"
done

if [[ -d Resources/AppIcon.iconset ]]; then
    iconutil -c icns Resources/AppIcon.iconset -o "$dest/Resources/AppIcon.icns"
fi

# Icona per macOS 26: Resources/AppIcon.icon compilata in Assets.car con actool (Xcode).
# Senza Assets.car + CFBundleIconName, macOS 26 mostra l'icona dentro un riquadro grigio.
ACTOOL="$("${TOOLS_ENV[@]}" xcrun --find actool 2>/dev/null || true)"
if [[ -d Resources/AppIcon.icon && -n "$ACTOOL" ]]; then
    CARDIR="$(mktemp -d)"
    if "${TOOLS_ENV[@]}" "$ACTOOL" Resources/AppIcon.icon --compile "$CARDIR" --platform macosx \
        --minimum-deployment-target 14.0 --app-icon AppIcon \
        --output-partial-info-plist "$CARDIR/partial.plist" >/dev/null 2>"$CARDIR/actool.log" \
        && [[ -f "$CARDIR/Assets.car" ]]; then
        cp "$CARDIR/Assets.car" "$dest/Resources/Assets.car"
        /usr/libexec/PlistBuddy -c "Add :CFBundleIconName string AppIcon" "$dest/Info.plist" 2>/dev/null \
            || /usr/libexec/PlistBuddy -c "Set :CFBundleIconName AppIcon" "$dest/Info.plist"
        echo "> Icona macOS 26 compilata in Assets.car"
    else
        echo "> Attenzione: actool non ha compilato l'icona:" >&2
        cat "$CARDIR/actool.log" >&2
    fi
    rm -rf "$CARDIR"
else
    echo "> Nota: senza Xcode l'icona usa solo AppIcon.icns (su macOS 26 appare in un riquadro grigio)."
fi

codesign --force --sign - "$APP"
echo "OK: $APP   (apri con: open \"$APP\")"
