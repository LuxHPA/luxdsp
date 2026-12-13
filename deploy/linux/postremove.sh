#!/bin/sh
# Makes systemd forget the removed unit. The data in /var/lib/luxdsp and the luxdsp user stay.
set -eu

if [ -d /run/systemd/system ]; then
  systemctl daemon-reload
fi
