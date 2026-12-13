#!/bin/sh
# Creates the data folder, then enables and starts the service, or restarts it after an upgrade. Without systemd
# running, as in a container, the service is left to the next boot.
set -eu

install -d -o luxdsp -g luxdsp -m 0750 /var/lib/luxdsp

if [ -d /run/systemd/system ]; then
  systemctl daemon-reload
  systemctl enable luxdsp.service
  systemctl restart luxdsp.service
fi
