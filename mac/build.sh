#!/bin/bash
# Builds the Mac app with Apple's own tools only (swiftc, lipo, codesign, ditto, hdiutil): no Xcode project, no packages.
#   mac/build.sh            developer build (no self-updater), then the tests
#   mac/build.sh --release  self-updater on, arm64 + x86_64, tests, then dist/G80MapTrimmer-macOS.zip (the name the updater asks for) and .dmg
#   mac/build.sh --no-test
#   mac/build.sh --disk-image   the tests also write to a FAT32 disk image and eject it
set -euo pipefail
cd "$(dirname "$0")/.."
RELEASE=0; TEST=1; MORE=()
for a in "$@"; do case "$a" in --release) RELEASE=1 ;; --no-test) TEST=0 ;; --disk-image) MORE+=(--disk-image) ;; *) echo "usage: mac/build.sh [--release] [--no-test] [--disk-image]" >&2; exit 2 ;; esac; done
VERSION=$(tr -d '[:space:]' < VERSION); MIN=11.0; OUT=build/mac; APP="$OUT/G80 Map Trimmer.app"
FLAGS=(-swift-version 5 -O -wmo -module-name G80MapTrimmer); ARCHS=("$(uname -m)")
if [ "$RELEASE" = 1 ]; then FLAGS+=(-D ENABLE_AUTO_UPDATE); ARCHS=(arm64 x86_64); fi
echo "== G80 Map Trimmer for macOS $VERSION (${ARCHS[*]})"
rm -rf "$APP"; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
CORE=(); for f in mac/Core/*.swift; do [ "$f" = mac/Core/Cli.swift ] || CORE+=("$f"); done
pids=(); bins=()
for a in "${ARCHS[@]}"; do swiftc "${FLAGS[@]}" -target "$a-apple-macos$MIN" "${CORE[@]}" mac/App/*.swift -o "$OUT/bin-$a" & pids+=($!); bins+=("$OUT/bin-$a"); done
if [ "$TEST" = 1 ]; then swiftc -swift-version 5 -O -wmo -module-name Tests -target "$(uname -m)-apple-macos$MIN" mac/Core/*.swift mac/Tests/*.swift -o "$OUT/tests" & pids+=($!); fi
for p in "${pids[@]}"; do wait "$p"; done
lipo -create "${bins[@]}" -output "$APP/Contents/MacOS/G80 Map Trimmer"; rm -f "${bins[@]}"
cp shared/catalog.json shared/geo.json mac/Resources/AppIcon.icns "$APP/Contents/Resources/"
sed -e "s/@VERSION@/$VERSION/g" -e "s/@MIN_OS@/$MIN/g" mac/Resources/Info.plist.in > "$APP/Contents/Info.plist"
plutil -lint "$APP/Contents/Info.plist" >/dev/null
# signed "ad hoc": Apple Silicon runs nothing unsigned, and there is no paid certificate
codesign --force --sign - --timestamp=none "$APP"; codesign --verify --strict "$APP"
echo "built $APP ($(lipo -archs "$APP/Contents/MacOS/G80 Map Trimmer"))"
if [ "$TEST" = 1 ]; then "$OUT/tests" --repo "$PWD" --app "$APP" ${MORE[@]+"${MORE[@]}"}; fi
if [ "$RELEASE" = 1 ]; then
    mkdir -p dist; rm -f dist/*.zip dist/*.dmg
    ditto -c -k --keepParent "$APP" dist/G80MapTrimmer-macOS.zip
    stage=$(mktemp -d "${TMPDIR:-/tmp}/g80dmg.XXXXXX"); trap 'rm -rf "$stage"' EXIT
    ditto "$APP" "$stage/G80 Map Trimmer.app"; ln -s /Applications "$stage/Applications"
    hdiutil create -quiet -volname "G80 Map Trimmer" -srcfolder "$stage" -ov -format UDZO "dist/G80MapTrimmer-$VERSION.dmg"
    shasum -a 256 dist/*
fi
