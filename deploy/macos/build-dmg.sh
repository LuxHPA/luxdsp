#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the macOS disk images of LuxDSP, luxdsp-macos-<arch>.dmg, in <release>, with packaging/macos/build-dmg.sh of
# luxdesign.
#
# Usage: deploy/macos/build-dmg.sh <sources> <work> <release> <version> <rid>...
#   sources  the folder with the clones of luxdsp and luxdesign
#   work     the folder of the publish of the app and of its bundle
#   release  the folder of the release files, which holds the server zips
#   version  the release version, N.N.N
#   rid      osx-arm64 osx-x64
set -euo pipefail

exec bash "$1/luxdesign/packaging/macos/build-dmg.sh" luxdsp "$@"
