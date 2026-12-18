#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the FreeBSD package of LuxDSP, luxdsp-freebsd-x86_64.pkg, with pkg create from luxdsp-freebsd-x86_64.zip
# of deploy/package.sh in <release>, and writes it there. Runs on FreeBSD 15 with the dependencies of the package
# installed, whose versions go into the manifest.
#
# Usage: deploy/freebsd/build-pkg.sh <sources> <work> <release> <version>
#   sources  the folder with the clone of luxdsp
#   work     the folder of the package tree
#   release  the folder of the release files
#   version  the release version, N.N.N
set -euo pipefail

if [ $# -ne 4 ]; then
  echo "usage: $0 <sources> <work> <release> <version>" >&2
  exit 2
fi

for tool in pkg bsdtar gzip; do
  command -v "$tool" >/dev/null || { echo "missing: $tool" >&2; exit 1; }
done

deploy="$(cd "$1" && pwd)/luxdsp/deploy/freebsd"
mkdir -p "$2"
work=$(cd "$2" && pwd)
release=$(cd "$3" && pwd)
version=$4
archive="$release/luxdsp-freebsd-x86_64.zip"
[ -f "$archive" ] || { echo "missing $archive" >&2; exit 1; }

# The package tree under the prefix /usr/local: the content of the zip in luxdsp/, its doc/ in share/doc/luxdsp
# and share/man, the rc.d script and the sample of the environment in etc/.
root="$work/root"
prefix="$root/usr/local"
rm -rf "$root" "$work/meta" "$work/out"
mkdir -p "$prefix/luxdsp" "$prefix/etc/rc.d" "$prefix/share/doc" "$prefix/share/man/man8" "$work/meta" "$work/out"
bsdtar -xf "$archive" -C "$prefix/luxdsp"
mv "$prefix/luxdsp/doc" "$prefix/share/doc/luxdsp"
# The manual pages of a package are compressed, with no name or time in the header.
gzip -9n < "$prefix/share/doc/luxdsp/luxdsp.8" > "$prefix/share/man/man8/luxdsp.8.gz"
rm "$prefix/share/doc/luxdsp/luxdsp.8"
cp "$deploy/luxdsp" "$prefix/etc/rc.d/luxdsp"
cp "$deploy/luxdsp.env" "$prefix/etc/luxdsp.env.sample"

# Every file with its path under the prefix; the executables, the rc.d script and the environment readable by the
# luxdsp group alone carry their owner, group and mode.
(
  cd "$prefix"
  find . -type f ! -path ./luxdsp/luxdsp ! -path ./luxdsp/sox_ng2 ! -path ./etc/rc.d/luxdsp \
    ! -path ./etc/luxdsp.env.sample | sed 's:^\./::' | LC_ALL=C sort
  echo "@(root,wheel,0755) luxdsp/luxdsp"
  echo "@(root,wheel,0755) luxdsp/sox_ng2"
  echo "@(root,wheel,0555) etc/rc.d/luxdsp"
  echo "@(root,luxdsp,0640) etc/luxdsp.env.sample"
) > "$work/plist"

# The dependencies with the origin and the version installed on this host.
deps=$(pkg query '  "%n": { origin: "%o", version: "%v" }' icu krb5 libinotify vulkan-loader)
[ "$(echo "$deps" | wc -l)" -eq 4 ] || { echo "missing dependencies on this host: $deps" >&2; exit 1; }
VERSION=$version DEPS=$deps awk '{ gsub(/@VERSION@/, ENVIRON["VERSION"]) } /^@DEPS@$/ { print ENVIRON["DEPS"]; next } { print }' \
  "$deploy/manifest.ucl" > "$work/meta/+MANIFEST"
cp "$deploy/luxdsp.display" "$work/meta/+DISPLAY"
cp "$deploy/pre-install.sh" "$work/meta/+PRE_INSTALL"
cp "$deploy/post-install.sh" "$work/meta/+POST_INSTALL"
cp "$deploy/pre-deinstall.sh" "$work/meta/+PRE_DEINSTALL"

pkg create -f tzst -m "$work/meta" -r "$root" -p "$work/plist" -o "$work/out"
mv "$work/out/luxdsp-$version.pkg" "$release/luxdsp-freebsd-x86_64.pkg"
