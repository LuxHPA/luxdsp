#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the macOS disk images of LuxDSP, luxdsp-macos-<arch>.dmg, in <release>: LuxDSP.app and a link to
# Applications. The app holds the tray app in Contents/MacOS, the server of luxdsp-macos-<arch>.zip from <release>
# in Contents/MacOS/server, and its doc/ in Contents/Resources/doc. Neither the app nor the image is signed: the
# executables keep the ad hoc signature of their build.
#
# Runs on macOS, where hdiutil and iconutil are.
#
# Usage: deploy/macos/build-dmg.sh <sources> <work> <release> <version> <rid>...
#   sources  the folder with the clone of luxdsp
#   work     the folder of the tray publish and of the app
#   release  the folder of the release files, which holds the server zips
#   version  the release version, N.N.N
#   rid      osx-arm64 osx-x64
set -euo pipefail

if [ $# -lt 5 ]; then
  echo "usage: $0 <sources> <work> <release> <version> <rid>..." >&2
  exit 2
fi

for tool in dotnet bsdtar hdiutil plutil; do
  command -v "$tool" >/dev/null || { echo "missing: $tool" >&2; exit 1; }
done

sources=$(cd "$1" && pwd)
mkdir -p "$2"
work=$(cd "$2" && pwd)
release=$(cd "$3" && pwd)
version=$4
shift 4
repo="$sources/luxdsp"

for rid in "$@"; do
  case "$rid" in
    osx-arm64) platform=macos-arm64 ;;
    osx-x64)   platform=macos-x86_64 ;;
    *) echo "unknown runtime identifier: $rid" >&2; exit 2 ;;
  esac
  archive="$release/luxdsp-$platform.zip"
  [ -f "$archive" ] || { echo "missing $archive" >&2; exit 1; }

  # The tray app, self-contained and trimmed.
  tray="$work/tray/$rid"
  rm -rf "$tray"
  dotnet publish "$repo/LuxDsp.Tray/LuxDsp.Tray.csproj" -c Release -r "$rid" -p:Version="$version" \
    --artifacts-path "$work/artifacts" -o "$tray"

  # The bundle: the tray app as its executable, the server next to it, the documents in the resources.
  stage="$work/dmg/$rid"
  app="$stage/LuxDSP.app"
  rm -rf "$stage"
  mkdir -p "$app/Contents/MacOS/server" "$app/Contents/Resources"
  cp -R "$tray/." "$app/Contents/MacOS/"
  bsdtar -xf "$archive" -C "$app/Contents/MacOS/server"
  mv "$app/Contents/MacOS/server/doc" "$app/Contents/Resources/doc"
  cp "$repo/deploy/macos/LuxDSP.icns" "$app/Contents/Resources/"
  sed "s/@VERSION@/$version/g" "$repo/deploy/macos/Info.plist" > "$app/Contents/Info.plist"
  plutil -lint "$app/Contents/Info.plist" >/dev/null
  ln -s /Applications "$stage/Applications"

  rm -f "$release/luxdsp-$platform.dmg"
  hdiutil create -volname LuxDSP -srcfolder "$stage" -fs HFS+ -format UDZO -ov "$release/luxdsp-$platform.dmg"
done
