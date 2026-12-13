#!/bin/sh
# Stops and disables the service when the package is removed; an upgrade restarts it in postinstall instead.
# The argument is "remove" for dpkg and 0 for rpm.
set -eu

case "$1" in
  remove|0)
    if [ -d /run/systemd/system ]; then
      systemctl disable --now luxdsp.service
    fi
    ;;
esac
