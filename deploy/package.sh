#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the release files of LuxDSP in <release>:
#   luxdsp-<platform>.zip   for each runtime identifier given, the server published self-contained with the version,
#                           sox_ng2 of the same platform next to it, on FreeBSD the SQLite and libunwind libraries,
#                           and doc/ with the man page, its PDF and the licenses of LuxDSP, .NET, sox_ng2, the
#                           Geist fonts, the Lucide icons and, on FreeBSD, libunwind;
#   luxdsp-lms-plugin.zip   the LMS plugin of deploy/lms, with the version in its install.xml;
#   repo.xml                the LMS repository file, pointing to the plugin zip of the release <version>;
#   SHA256SUMS              the checksums of every other file in <release>.
#
# A platform publishes where its SDK runs: freebsd.15-x64 on FreeBSD with the SDK of the ports, the others with
# the Microsoft SDK on any host. Every file of <release>, the ones built elsewhere and copied there included, enters
# SHA256SUMS: a last run without runtime identifiers writes the plugin, repo.xml and SHA256SUMS only.
#
# Usage: deploy/package.sh <sources> <work> <release> <version> [rid...]
#   sources  the folder with the clones of luxdsp, luxprotocol, luxapi, luxslimproto, luxroonbroker and luxdesign side
#            by side
#   work     the folder of the builds and the downloads
#   release  the folder of the release files
#   version  the release version, N.N.N, which is also its tag
#   rid      linux-x64 linux-arm64 osx-x64 osx-arm64 win-x64 win-arm64 freebsd.15-x64
# Environment:
#   SOX_NG2_VERSION  the sox_ng2 release, the latest one published on Codeberg by default
#   RELEASE_URL      where the releases are downloaded, https://github.com/LuxHPA/luxdsp/releases/download by default
set -euo pipefail

if [ $# -lt 4 ]; then
  echo "usage: $0 <sources> <work> <release> <version> [rid...]" >&2
  exit 2
fi

for tool in dotnet curl bsdtar md5sum sha1sum sha256sum; do
  command -v "$tool" >/dev/null || { echo "missing: $tool" >&2; exit 1; }
done

sources=$(cd "$1" && pwd)
mkdir -p "$2" "$3"
work=$(cd "$2" && pwd)
release=$(cd "$3" && pwd)
version=$4
shift 4
repo="$sources/luxdsp"

[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "version must be N.N.N: $version" >&2; exit 2; }
for library in luxdsp/LuxDsp.slnx luxprotocol/LuxProtocol.slnx luxapi/LuxApi.slnx luxslimproto/LuxSlimProto.slnx \
  luxroonbroker/LuxRoonBroker.slnx luxdesign/LuxDesign.slnx; do
  [ -f "$sources/$library" ] || { echo "missing repository in $sources: $(dirname "$library")" >&2; exit 1; }
done
# The PDF of the man page is rendered by docs/build.sh and kept in the repository.
for document in docs/luxdsp.8 docs/luxdsp.pdf LICENSE; do
  [ -f "$repo/$document" ] || { echo "missing: $repo/$document" >&2; exit 1; }
done

sox_version=${SOX_NG2_VERSION:-$(curl -fsSL https://codeberg.org/api/v1/repos/sox_ng/sox_ng2/releases/latest |
  sed -n 's/.*"tag_name": *"sox_ng2-\([^"]*\)".*/\1/p')}
[ -n "$sox_version" ] || { echo "missing: the latest sox_ng2 release on Codeberg" >&2; exit 1; }
echo "sox_ng2 $sox_version"
sox_release="https://codeberg.org/sox_ng/sox_ng2/releases/download/sox_ng2-$sox_version"
release_url=${RELEASE_URL:-https://github.com/LuxHPA/luxdsp/releases/download}

# SQLitePCLRaw ships no SQLite library for FreeBSD: it is built there from the SQLite release that
# SQLitePCLRaw.lib.e_sqlite3 2.1.13 carries for the other platforms, 3.53.3, with the stub functions and the compile
# options of that build, as its own sqlite3_compileoption_get lists them.
sqlite_url=https://www.sqlite.org/2026/sqlite-amalgamation-3530300.zip
sqlite_sha256=646421e12aac110282ef8cc68f1a62d4bb15fc7b8f09da0b53e29ee690500431
stubs_url=https://raw.githubusercontent.com/ericsink/cb/cd2922b886/stubs/stubs.c
stubs_sha256=8124ddae5e650078019fcf113c23c7ed6e1c8f7037b1a0e3c1e12e796e7f737e

# The license and the notices of .NET: LICENSE.txt and ThirdPartyNotices.txt in the Microsoft SDK, LICENSE.TXT and
# THIRD-PARTY-NOTICES.TXT in the SDK built from source, as the FreeBSD ports build it.
dotnet_root=$(dirname "$(readlink -f "$(command -v dotnet)")")
dotnet_license=$(find "$dotnet_root" -maxdepth 1 -iname LICENSE.txt | head -n 1)
dotnet_notices=$(find "$dotnet_root" -maxdepth 1 \( -iname ThirdPartyNotices.txt -o -iname THIRD-PARTY-NOTICES.TXT \) | head -n 1)
[ -n "$dotnet_license" ] && [ -n "$dotnet_notices" ] || { echo "missing: the license and notices of .NET in $dotnet_root" >&2; exit 1; }
mkdir -p "$work/sox"
if [ $# -gt 0 ]; then
  curl -fsSL -o "$work/sox/md5sum" "$sox_release/md5sum"
fi

for rid in "$@"; do
  # The zip carries the platform name the LMS plugin asks for; the sox_ng2 asset has its own.
  case "$rid" in
    linux-x64)      platform=linux-x86_64;   sox=linux-x64 ;;
    linux-arm64)    platform=linux-arm64;    sox=linux-arm64 ;;
    osx-x64)        platform=macos-x86_64;   sox=macos-x64 ;;
    osx-arm64)      platform=macos-arm64;    sox=macos-arm64 ;;
    win-x64)        platform=windows-x86_64; sox=windows-x64 ;;
    win-arm64)      platform=windows-arm64;  sox=windows-arm64 ;;
    freebsd.15-x64) platform=freebsd-x86_64; sox=freebsd-x64 ;;
    *) echo "unknown runtime identifier: $rid" >&2; exit 2 ;;
  esac
  case "$sox" in
    windows-*) asset="sox_ng2-$sox_version-$sox.zip"; exe=sox_ng2.exe; server=luxdsp.exe ;;
    *)         asset="sox_ng2-$sox_version-$sox.tar.gz"; exe=sox_ng2; server=luxdsp ;;
  esac

  # The symbols go inside the assemblies of every project, so the executable keeps the line numbers of its
  # stack traces and no symbol file sits next to it.
  publish="$work/publish/$rid"
  rm -rf "$publish"
  # The .NET host of the FreeBSD ports links libunwind.so.11 of devel/libunwind-devel, which the quarterly packages
  # lack: the publish bundles the server into a copy of the single-file host with RUNPATH $ORIGIN, set by patchelf,
  # and the two libraries of the build host go next to the executable.
  host=()
  if [ "$rid" = freebsd.15-x64 ]; then
    command -v patchelf >/dev/null || { echo "missing: patchelf" >&2; exit 1; }
    templates=("$dotnet_root/packs/Microsoft.NETCore.App.Host.$rid"/*/runtimes/$rid/native/singlefilehost)
    [ ${#templates[@]} -eq 1 ] && [ -f "${templates[0]}" ] || { echo "expected one single-file host: ${templates[*]}" >&2; exit 1; }
    mkdir -p "$work/host"
    cp "${templates[0]}" "$work/host/singlefilehost"
    patchelf --set-rpath '$ORIGIN' "$work/host/singlefilehost"
    host=(-p:SingleFileHostSourcePath="$work/host/singlefilehost")
  fi
  dotnet publish "$repo/LuxDsp.Server/LuxDsp.Server.csproj" -c Release -r "$rid" --self-contained \
    -p:Version="$version" -p:DebugType=embedded ${host[@]+"${host[@]}"} --artifacts-path "$work/artifacts" -o "$publish"

  # sox_ng2 goes next to the server, its licenses and the address of its sources into doc/licenses/sox_ng2.
  (
    cd "$work/sox"
    [ -f "$asset" ] || curl -fsSLO "$sox_release/$asset"
    grep " $asset\$" md5sum | md5sum -c -
    rm -rf "$sox"
    mkdir "$sox"
    bsdtar -xf "$asset" -C "$sox" --strip-components 1 "sox_ng2-$sox_version-$sox/bin/$exe" \
      "sox_ng2-$sox_version-$sox/doc/COPYING" "sox_ng2-$sox_version-$sox/doc/COPYING.LESSER" \
      "sox_ng2-$sox_version-$sox/doc/copyright"
  )
  cp "$work/sox/$sox/bin/$exe" "$publish/$exe"
  # The .NET runtime inside the executable comes with its license and notices, the fonts and the icons of the
  # interface with theirs.
  mkdir -p "$publish/doc/licenses/luxdsp" "$publish/doc/licenses/dotnet" "$publish/doc/licenses/sox_ng2" \
    "$publish/doc/licenses/geist" "$publish/doc/licenses/lucide"
  cp "$repo/docs/luxdsp.8" "$repo/docs/luxdsp.pdf" "$publish/doc/"
  cp "$repo/LICENSE" "$publish/doc/licenses/luxdsp/"
  cp "$dotnet_license" "$publish/doc/licenses/dotnet/LICENSE.txt"
  cp "$dotnet_notices" "$publish/doc/licenses/dotnet/ThirdPartyNotices.txt"
  cp "$sources/luxdesign/LuxHPA.Design/Fonts/OFL.txt" "$publish/doc/licenses/geist/"
  cp "$sources/luxdesign/LuxHPA.Design/Icons/lucide/LICENSE" "$publish/doc/licenses/lucide/"
  cp "$work/sox/$sox/doc/COPYING" "$work/sox/$sox/doc/COPYING.LESSER" "$work/sox/$sox/doc/copyright" \
    "$publish/doc/licenses/sox_ng2/"

  # On FreeBSD the SQLite library goes next to the executable, where .NET finds it, and so do the two libunwind
  # libraries of the build host, with their license, where the RUNPATH of the executable finds them.
  if [ "$rid" = freebsd.15-x64 ]; then
    cp -L /usr/local/lib/libunwind.so.11 /usr/local/lib/libunwind-x86_64.so.11 "$publish/"
    mkdir -p "$publish/doc/licenses/libunwind"
    cp "/usr/local/share/licenses/libunwind-devel-$(pkg query %v libunwind-devel)/MIT" \
      "$publish/doc/licenses/libunwind/LICENSE"
    (
      mkdir -p "$work/sqlite"
      cd "$work/sqlite"
      [ -f sqlite.zip ] || curl -fsSL -o sqlite.zip "$sqlite_url"
      [ -f stubs.c ] || curl -fsSL -o stubs.c "$stubs_url"
      printf '%s  sqlite.zip\n%s  stubs.c\n' "$sqlite_sha256" "$stubs_sha256" | sha256sum -c -
      bsdtar -xf sqlite.zip --strip-components 1 '*/sqlite3.c' '*/sqlite3.h'
      cc -m64 -msse4.2 -maes -shared -fPIC -O \
        -DSQLITE_DEFAULT_FOREIGN_KEYS=1 -DSQLITE_DQS=0 -DSQLITE_ENABLE_COLUMN_METADATA \
        -DSQLITE_ENABLE_FTS3_PARENTHESIS -DSQLITE_ENABLE_FTS4 -DSQLITE_ENABLE_FTS5 -DSQLITE_ENABLE_GEOPOLY \
        -DSQLITE_ENABLE_JSON1 -DSQLITE_ENABLE_MATH_FUNCTIONS -DSQLITE_ENABLE_PREUPDATE_HOOK -DSQLITE_ENABLE_RTREE \
        -DSQLITE_ENABLE_SESSION -DSQLITE_ENABLE_SNAPSHOT -DSQLITE_LIKE_DOESNT_MATCH_BLOBS -DSQLITE_OS_UNIX -DNDEBUG \
        -o libe_sqlite3.so sqlite3.c stubs.c -lm -lpthread
    )
    cp "$work/sqlite/libe_sqlite3.so" "$publish/libe_sqlite3.so"
  fi

  # Files 0644 and folders 0755, whatever the packages of the interface carried; the executables 0755.
  find "$publish" -type d -exec chmod 0755 {} +
  find "$publish" -type f -exec chmod 0644 {} +
  chmod 0755 "$publish/$server" "$publish/$exe"

  rm -f "$release/luxdsp-$platform.zip"
  (cd "$publish" && bsdtar --format zip -cf "$release/luxdsp-$platform.zip" -- *)
done

# The plugin carries the release version in its install.xml; LMS installs the plugin whose version repo.xml
# announces, after checking the zip against its SHA-1.
plugin="$work/lms"
rm -rf "$plugin"
cp -R "$repo/deploy/lms" "$plugin"
sed -i.orig "s:<version>.*</version>:<version>$version</version>:" "$plugin/install.xml"
rm "$plugin/install.xml.orig"
rm -f "$release/luxdsp-lms-plugin.zip"
(cd "$plugin" && bsdtar --format zip --exclude .DS_Store -cf "$release/luxdsp-lms-plugin.zip" -- *)
sha1=$(sha1sum "$release/luxdsp-lms-plugin.zip" | cut -d ' ' -f 1)
cat > "$release/repo.xml" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<extensions>
	<details>
		<title lang="EN">Lux High Precision Audio</title>
	</details>
	<plugins>
		<plugin name="LuxDSP" version="$version" minTarget="9.0" maxTarget="*">
			<title lang="EN">LuxDSP</title>
			<desc lang="EN">Conversion rules for LuxPlayer, and LuxDSP running alongside LMS.</desc>
			<creator>Lux High Precision Audio</creator>
			<link>https://github.com/LuxHPA/luxdsp</link>
			<url>$release_url/$version/luxdsp-lms-plugin.zip</url>
			<sha>$sha1</sha>
		</plugin>
	</plugins>
</extensions>
EOF

(
  cd "$release"
  find . -maxdepth 1 -type f ! -name SHA256SUMS | sed 's:^\./::' | LC_ALL=C sort | xargs sha256sum -- > "$work/SHA256SUMS"
)
mv "$work/SHA256SUMS" "$release/SHA256SUMS"
