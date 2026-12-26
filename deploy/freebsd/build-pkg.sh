#!/usr/bin/env bash

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Builds the FreeBSD package of LuxDSP, luxdsp-freebsd-x86_64.pkg, from luxdsp-freebsd-x86_64.zip of deploy/package.sh
# in <release>, with packaging/freebsd/build-pkg.sh of luxdesign, and writes it there. Runs on FreeBSD 15.
#
# Usage: deploy/freebsd/build-pkg.sh <sources> <work> <release> <version>
#   sources  the folder with the clones of luxdsp and luxdesign
#   work     the folder of the package tree
#   release  the folder of the release files
#   version  the release version, N.N.N
set -euo pipefail

exec bash "$1/luxdesign/packaging/freebsd/build-pkg.sh" luxdsp "$@"
