#!/bin/sh

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Creates the user and group LuxDSP runs as and its data folder, before the files that belong to the group are
# unpacked. An existing user, group or folder stays as it is.
set -eu

if ! pw groupshow luxdsp >/dev/null 2>&1; then
  pw groupadd luxdsp
fi
if ! pw usershow luxdsp >/dev/null 2>&1; then
  pw useradd luxdsp -g luxdsp -d /var/db/luxdsp -s /usr/sbin/nologin -c "LuxDSP server"
fi
if [ ! -d /var/db/luxdsp ]; then
  install -d -o luxdsp -g luxdsp -m 0750 /var/db/luxdsp
fi
