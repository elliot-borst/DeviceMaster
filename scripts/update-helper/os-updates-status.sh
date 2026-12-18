#!/bin/bash
# DeviceMaster OS-update report (#129): writes <out file> (JSON) with the host's pending OS updates, for
# the agent to show on the fleet page. Read-only: it never installs anything. Runs on the HOST (the agent
# container can't see the host's packages), as root, every few hours: devicemaster-os-check.timer on
# systemd hosts, unraid-shutdown-watch.sh on Unraid. Point it at the agent's shared folder:
#   os-updates-status.sh /srv/devicemaster/power/os-updates.json
# Fields: os, version, pending, security, available, rebootRequired, lastUpdated, checkedAt, error, canInstall
# (#193: true where os-update-install.sh can install the updates, i.e. pacman/apt hosts with it installed).
set -u
OUT="${1:?usage: os-updates-status.sh <out file>}"
now=$(date -u +%FT%TZ)
os=""; version=""; can=false; pending=null; security=null; available=null; reboot=false; last=null; error=null

iso() { date -u -d "$1" +%FT%TZ 2>/dev/null; }
q() { printf '"%s"' "$(printf %s "$1" | sed 's/["\\]/\\&/g')"; }

if [ -f /etc/unraid-version ]; then
  # Unraid: the OS is one image; its own scheduled update check leaves the newest release in result.json
  os="Unraid"
  version=$(sed -n 's/^version="\(.*\)"/\1/p' /etc/unraid-version)
  r=/tmp/unraidcheck/result.json
  if [ -f "$r" ] && grep -q '"isNewer": *true' "$r"; then
    available=$(q "$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' "$r" | head -1)")
  fi
  # an update applied but not booted yet: the flash's release notes name a newer version than the running one
  staged=$(sed -n '1s/^# Version \([^ ]*\).*/\1/p' /boot/changes.txt 2>/dev/null)
  [ -n "$staged" ] && [ "$staged" != "$version" ] && reboot=true
  [ -f /boot/bzimage ] && last=$(q "$(date -u -d "@$(stat -c %Y /boot/bzimage)" +%FT%TZ)")
elif command -v pacman >/dev/null; then
  # Arch / CachyOS: checkupdates syncs a private copy of the package databases, so it is safe to run
  os=$( . /etc/os-release; echo "${PRETTY_NAME:-${NAME:-Arch Linux}}")
  [ -x /usr/local/sbin/os-update-install.sh ] && systemctl is-enabled -q devicemaster-os-update.path 2>/dev/null && can=true
  if list=$(checkupdates 2>/dev/null) || [ $? -eq 2 ]; then   # exit 2 = nothing to update
    pending=$(printf '%s' "$list" | grep -c .)
  else
    error=$(q "checkupdates failed")
  fi
  l=$(grep 'starting full system upgrade' /var/log/pacman.log 2>/dev/null | tail -1 | sed -n 's/^\[\([^]]*\)\].*/\1/p')
  [ -n "$l" ] && last=$(q "$(iso "$l")")
  # the running kernel's modules are gone once a newer kernel is installed
  [ -d "/usr/lib/modules/$(uname -r)" ] || reboot=true
elif command -v apt-get >/dev/null; then
  # Debian / Ubuntu: a dry-run upgrade against the lists the system's apt-daily timer keeps fresh
  os=$( . /etc/os-release; echo "${PRETTY_NAME:-${NAME:-Debian}}")
  [ -x /usr/local/sbin/os-update-install.sh ] && systemctl is-enabled -q devicemaster-os-update.path 2>/dev/null && can=true
  if sim=$(apt-get -s -o Debug::NoLocking=1 dist-upgrade 2>/dev/null); then
    pending=$(printf '%s\n' "$sim" | grep -c '^Inst ')
    security=$(printf '%s\n' "$sim" | grep '^Inst ' | grep -c -- '-security')
  else
    error=$(q "apt-get simulation failed")
  fi
  [ -f /var/run/reboot-required ] && reboot=true
  # the last apt run that upgraded packages
  l=$(awk '/^Start-Date:/{d=$2" "$3} /^Upgrade:/{u=d} END{print u}' /var/log/apt/history.log 2>/dev/null)
  [ -n "$l" ] && last=$(q "$(iso "$l")")
else
  os=$( . /etc/os-release 2>/dev/null; echo "${PRETTY_NAME:-$(uname -s)}")
  error=$(q "no supported package manager")
fi

tmp=$(mktemp "$(dirname "$OUT")/.os-updates.XXXXXX") || exit 1  # never a planted link: the folder is the agent's
chmod 644 "$tmp"
printf '{"os":%s,"version":%s,"pending":%s,"security":%s,"available":%s,"rebootRequired":%s,"lastUpdated":%s,"checkedAt":"%s","error":%s,"canInstall":%s}\n' \
  "$(q "$os")" "$([ -n "$version" ] && q "$version" || echo null)" "$pending" "$security" "$available" "$reboot" "$last" "$now" "$error" "$can" > "$tmp" \
  && mv -f "$tmp" "$OUT"
