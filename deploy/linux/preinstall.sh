#!/bin/sh

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Creates the system user and group LuxDSP runs as, before the files that belong to its group are unpacked.
set -eu

if ! getent passwd luxdsp >/dev/null; then
  useradd --system --user-group --home-dir /var/lib/luxdsp --no-create-home --shell /usr/sbin/nologin \
    --comment "LuxDSP server" luxdsp
fi
