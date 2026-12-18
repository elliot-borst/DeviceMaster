#!/bin/bash
# DeviceMaster self-heal restart helper (#177) for Linux hosts. The fleet hub found this host's DeviceMaster
# agent or hub frozen (silent for 3+ minutes while the host still answers) and wrote <power dir>/restart-request,
# directly or through a process beside it. This restarts the agent and the hub on this host - only those that are
# running, so a service stopped on purpose stays stopped - and nothing else. Started by devicemaster-restart.path
# (systemd hosts) or unraid-shutdown-watch.sh (Unraid). It can also be run by hand:
#   devicemaster-restart.sh /etc/devicemaster/update.conf [power dir]
#
# Config: the update helper's update.conf (MODE, POWER_DIR, and AGENT_SERVICE / HUB_COMPOSE_DIR + HUB_SERVICE
# for containers, whose container names are their compose service names; UNITS for a native install).
# At most one restart per 5 minutes, and never while the update helper runs (it restarts everything itself).
set -u
CONF="${1:?usage: devicemaster-restart.sh <update.conf> [power dir]}"
# shellcheck source=/dev/null
. "$CONF"
POWER_DIR="${2:-${POWER_DIR:-}}"

log() { logger -t devicemaster-restart -- "$*"; echo "$(date '+%F %T') $*"; }

WHY=""
if [ -n "$POWER_DIR" ] && [ -f "$POWER_DIR/restart-request" ]; then
  WHY=$(head -c 300 "$POWER_DIR/restart-request" 2>/dev/null | tr -d '\r\n')
  rm -f "$POWER_DIR/restart-request"
fi

exec 9>/run/devicemaster-restart.lock
flock -n 9 || { log "a restart is already running"; exit 0; }
if [ -e /run/devicemaster-update.lock ] && ! flock -n /run/devicemaster-update.lock true; then
  log "an update is running (it restarts DeviceMaster itself) - restart skipped (${WHY:-no reason given})"
  exit 0
fi

STAMP=/run/devicemaster-restart.last
if [ -f "$STAMP" ] && [ $(( $(date +%s) - $(stat -c %Y "$STAMP") )) -lt 300 ]; then
  log "restarted less than 5 minutes ago - skipped (${WHY:-no reason given})"
  exit 0
fi
touch "$STAMP"
log "restarting DeviceMaster (${WHY:-no reason given})"

case "${MODE:-}" in
container)
  for c in "${AGENT_SERVICE:-}" "$([ -n "${HUB_COMPOSE_DIR:-}" ] && echo "${HUB_SERVICE:-}")"; do
    [ -n "$c" ] || continue
    if [ "$(docker inspect -f '{{.State.Running}}' "$c" 2>/dev/null)" = true ]; then
      # SIGTERM first (the agent hands the fans back to the hardware); a frozen one is killed after 20 s
      if docker restart -t 20 "$c" >/dev/null 2>&1; then log "restarted container $c"; else log "could not restart container $c"; fi
    else
      log "container $c is not running - left alone"
    fi
  done
  ;;
native)
  # try-restart: only units that are running (a frozen process still counts as running)
  # shellcheck disable=SC2086
  if systemctl try-restart ${UNITS:-devicemaster}; then log "restarted (if running): ${UNITS:-devicemaster}"; else log "systemctl try-restart failed for ${UNITS:-devicemaster}"; fi
  ;;
*)
  log "MODE must be container or native (got '${MODE:-}')"
  exit 1
  ;;
esac
