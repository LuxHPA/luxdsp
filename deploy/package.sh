#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the release files of LuxDSP in <release>:
#   luxdsp-<platform>.zip   for each runtime identifier given, with packaging/archives.sh of luxdesign: the server, what
#                           deploy/extras.sh adds to it, sox_ng2 of the same platform and on FreeBSD the SQLite library,
#                           and doc/ with the man page, its PDF and the licenses;
#   luxdsp-lms-plugin.zip   the LMS plugin of deploy/lms, with the version in its install.xml;
#   repo.xml                the LMS repository file, pointing to the plugin zip of the release <version>;
#   SHA256SUMS              the checksums of every other file in <release>.
#
# A platform builds on a host of that platform, whose C compiler builds the Lua library of luxroonbroker: Linux in the
# dotnet-c stage of packaging/linux/Dockerfile of luxdesign, so the library asks for the glibc of bullseye, both macOS
# platforms on any Mac, Windows in the MSYS2 bash of a Visual Studio developer shell of its processor, freebsd.15-x64
# with the SDK of the ports. Every file of <release>, the ones built elsewhere and copied there included, enters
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

packaging="$1/luxdesign/packaging"
bash "$packaging/archives.sh" luxdsp "$@"

sources=$(cd "$1" && pwd)
work=$(cd "$2" && pwd)
release=$(cd "$3" && pwd)
version=$4
release_url=${RELEASE_URL:-https://github.com/LuxHPA/luxdsp/releases/download}

# The plugin carries the release version in its install.xml; LMS installs the plugin whose version repo.xml
# announces, after checking the zip against its SHA-1.
plugin="$work/lms"
rm -rf "${work:?}/lms"
cp -R "$sources/luxdsp/deploy/lms" "$plugin"
sed -i.orig "s:<version>.*</version>:<version>$version</version>:" "$plugin/install.xml"
rm "$plugin/install.xml.orig"
rm -f "${release:?}/luxdsp-lms-plugin.zip"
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

bash "$packaging/checksums.sh" "$release"
