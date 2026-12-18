#!/bin/sh

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Removes the environment of the service when it still matches its sample, so that a changed environment stays
# across upgrades and removals. On removal it also stops the running server. An upgrade leaves it running: pkg ends
# every process its scripts start, so the server restarts with the new version at the next service restart. The data
# in /var/db/luxdsp and the luxdsp user stay.
set -eu

env_file="${PKG_PREFIX}/etc/luxdsp.env"
if cmp -s "$env_file.sample" "$env_file"; then
  rm -f "$env_file"
fi
if [ "${PKG_UPGRADE:-}" != true ] && service luxdsp onestatus >/dev/null 2>&1; then
  service luxdsp onestop
fi
