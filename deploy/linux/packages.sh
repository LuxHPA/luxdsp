#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the deb and rpm packages of LuxDSP with nFPM from the two Linux archives of deploy/package.sh in <release>,
# and writes them there: luxdsp-amd64.deb, luxdsp-arm64.deb, luxdsp-x86_64.rpm, luxdsp-aarch64.rpm.
#
# Usage: deploy/linux/packages.sh <sources> <work> <release> <version>
#   sources  the folder with the clone of luxdsp
#   work     the folder of the extracted archives
#   release  the folder of the release files
#   version  the release version, N.N.N
set -euo pipefail

if [ $# -ne 4 ]; then
  echo "usage: $0 <sources> <work> <release> <version>" >&2
  exit 2
fi

for tool in nfpm unzip gzip envsubst; do
  command -v "$tool" >/dev/null || { echo "missing: $tool" >&2; exit 1; }
done

sources=$(cd "$1" && pwd)
mkdir -p "$2"
work=$(cd "$2" && pwd)
release=$(cd "$3" && pwd)
export PACKAGE_VERSION=$4 PACKAGE_SOURCES="$sources/luxdsp"

# One archive per architecture: its platform name, the nFPM architecture, and the deb and rpm names of the
# architecture.
for arch in "linux-x86_64 amd64 amd64 x86_64" "linux-arm64 arm64 arm64 aarch64"; do
  read -r platform nfpm_arch deb_arch rpm_arch <<<"$arch"
  archive="$release/luxdsp-$platform.zip"
  [ -f "$archive" ] || { echo "missing $archive" >&2; exit 1; }

  export PACKAGE_WORK="$work/$platform" PACKAGE_ARCH=$nfpm_arch
  export PACKAGE_ROOT="$PACKAGE_WORK/luxdsp"
  rm -rf "$PACKAGE_WORK"
  mkdir -p "$PACKAGE_ROOT"
  unzip -q "$archive" -d "$PACKAGE_ROOT"
  # The manual pages of a package are compressed, with no name or time in the header.
  gzip -9n < "$PACKAGE_ROOT/doc/luxdsp.8" > "$PACKAGE_WORK/luxdsp.8.gz"

  # nFPM reads the paths of the files as written: the variables are filled in a copy of the configuration.
  envsubst '${PACKAGE_ARCH} ${PACKAGE_VERSION} ${PACKAGE_SOURCES} ${PACKAGE_WORK} ${PACKAGE_ROOT}' \
    < "$PACKAGE_SOURCES/deploy/linux/nfpm.yaml" > "$PACKAGE_WORK/nfpm.yaml"
  nfpm package --config "$PACKAGE_WORK/nfpm.yaml" --packager deb --target "$release/luxdsp-$deb_arch.deb"
  nfpm package --config "$PACKAGE_WORK/nfpm.yaml" --packager rpm --target "$release/luxdsp-$rpm_arch.rpm"
done
