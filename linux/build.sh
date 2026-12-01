#!/bin/sh
# Builds ContainerManager for Linux into build/:
#   build/containermanager                          self-contained executable
#   build/ContainerManager-<version>-<rid>.tar.gz   archive with install.sh, desktop file and icons
# Usage: ./build.sh [--test] [--runtime linux-x64|linux-arm64]
set -eu
cd "$(dirname "$0")"

RUNTIME=linux-x64
TEST=0
while [ $# -gt 0 ]; do
    case "$1" in
        --test) TEST=1 ;;
        --runtime) RUNTIME="$2"; shift ;;
        *) echo "Opzione sconosciuta: $1" >&2; exit 2 ;;
    esac
    shift
done

if [ "$TEST" = 1 ]; then
    dotnet test ../core/tests/ManagerCore.Tests -c Release
fi

VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' ../Directory.Build.props)
OUT=build
STAGE="$OUT/ContainerManager-$VERSION-$RUNTIME"
rm -rf "$OUT"
# GTK4 and libadwaita come from the distribution; .NET is bundled, so nothing else is needed.
dotnet publish src/ContainerManager/ContainerManager.csproj -c Release -r "$RUNTIME" -o "$OUT/publish" \
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true -p:DebugType=none

mkdir -p "$STAGE/icons"
install -m 0755 "$OUT/publish/containermanager" "$STAGE/containermanager"
install -m 0755 packaging/install.sh "$STAGE/install.sh"
install -m 0644 packaging/it.ansofts.ContainerManager.desktop packaging/it.ansofts.ContainerManager.metainfo.xml "$STAGE/"
install -m 0644 ../native/Resources/AppIcon.iconset/icon_128x128.png "$STAGE/icons/128.png"
install -m 0644 ../native/Resources/AppIcon.iconset/icon_256x256.png "$STAGE/icons/256.png"
install -m 0644 ../native/Resources/AppIcon.iconset/icon_512x512.png "$STAGE/icons/512.png"
install -m 0644 ../LICENSE "$STAGE/LICENSE"
cp "$OUT/publish/containermanager" "$OUT/containermanager"
tar -czf "$STAGE.tar.gz" -C "$OUT" "$(basename "$STAGE")"
echo "Creato $STAGE.tar.gz"
