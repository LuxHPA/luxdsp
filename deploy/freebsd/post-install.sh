#!/bin/sh

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Makes the environment of the service from its sample when it does not exist, keeping owner, group and mode.
set -eu

env_file="${PKG_PREFIX}/etc/luxdsp.env"
if [ ! -e "$env_file" ]; then
  cp -p "$env_file.sample" "$env_file"
fi
