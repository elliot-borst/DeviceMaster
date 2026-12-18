#!/bin/bash
# DeviceMaster OS-update install (#193): the fleet's "Install OS updates" makes the agent write
# <power dir>/os-update-request; devicemaster-os-update.path starts this (as root, on the HOST). It installs
# every waiting package update with the host's package manager, records its progress and result in
# <power dir>/os-update-install.json for the fleet page, then refreshes os-updates.json.
# It NEVER restarts the machine: a restart the updates need shows as "restart pending" until the owner
# presses Reboot. Unraid is not handled here (update Unraid in its own web UI).
#   os-update-install.sh /srv/devicemaster/power
set -u
DIR="${1:?usage: os-update-install.sh <power dir>}"
REQ="$DIR/os-update-request"
OUT="$DIR/os-update-install.json"
LOG=/var/log/devicemaster-os-update.log
HERE=$(dirname "$(readlink -f "$0")")

rm -f "$REQ"   # consume the request first: the path unit must not start us again in a loop

exec 9>/run/devicemaster-os-update.lock
flock -n 9 || { echo "an OS update install is already running"; exit 0; }

q() { printf '"%s"' "$(printf %s "$1" | tr '\n' ' ' | sed 's/["\\]/\\&/g')"; }
started=$(date -u +%FT%TZ)
write() { # state, message, finished
  local tmp
  tmp=$(mktemp "$DIR/.os-update-install.XXXXXX") || return  # new file, never a planted link (the folder is the agent's)
  chmod 644 "$tmp"
  printf '{"installState":"%s","installStartedAt":"%s","installFinishedAt":%s,"installMessage":%s}\n' \
    "$1" "$started" "$([ -n "$3" ] && q "$3" || echo null)" "$([ -n "$2" ] && q "$2" || echo null)" > "$tmp" && mv -f "$tmp" "$OUT"
}

if [ -f /etc/unraid-version ]; then
  write failed "Unraid updates itself from its web UI" "$(date -u +%FT%TZ)"
  exit 1
fi

write running "" ""
echo "=== $(date -u +%FT%TZ) OS update requested by the DeviceMaster fleet" >> "$LOG"

if command -v pacman >/dev/null; then
  pacman -Sy >> "$LOG" 2>&1
  before=$(pacman -Qu 2>/dev/null | grep -c .)
  pacman -Su --noconfirm >> "$LOG" 2>&1; rc=$?
elif command -v apt-get >/dev/null; then
  export DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l   # needrestart: list only, restart nothing
  apt-get update >> "$LOG" 2>&1
  before=$(apt-get -s dist-upgrade 2>/dev/null | grep -c '^Inst ')
  apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold full-upgrade >> "$LOG" 2>&1; rc=$?
else
  write failed "no supported package manager" "$(date -u +%FT%TZ)"
  exit 1
fi

if [ "$rc" -eq 0 ]; then
  write done "${before:-0} package$([ "${before:-0}" = 1 ] || echo s) updated" "$(date -u +%FT%TZ)"
else
  write failed "package manager exit $rc: $(grep -iE 'error|fail' "$LOG" | tail -1 | cut -c1-160)" "$(date -u +%FT%TZ)"
fi
echo "=== $(date -u +%FT%TZ) finished, exit $rc" >> "$LOG"

# the fresh picture: what's left, and whether a restart is now pending
status="$HERE/os-updates-status.sh"
[ -x "$status" ] || status=/usr/local/sbin/os-updates-status.sh
[ -x "$status" ] && "$status" "$DIR/os-updates.json"
exit "$rc"
