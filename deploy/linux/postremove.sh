#!/bin/sh

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# Makes systemd forget the removed unit. The data in /var/lib/luxdsp and the luxdsp user stay.
set -eu

if [ -d /run/systemd/system ]; then
  systemctl daemon-reload
fi
