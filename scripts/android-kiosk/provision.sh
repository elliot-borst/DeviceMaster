#!/usr/bin/env bash
# Turns a debloated Android tablet into a DeviceMaster kiosk display (#160).
#
#   scripts/android-kiosk/provision.sh <adb-serial> <url> [apk]
#
# Needs: adb, USB debugging authorised, and NO accounts on the tablet (Android refuses a device
# owner while any account is signed in). Installs the kiosk app, sets the page, grants the
# screen-on app-op, makes the app the device owner (kiosk lock, brightness, screen power) and
# starts it. Prints where to find the API token; the token itself is never printed.
#
# Undo: adb shell am broadcast -n <pkg>/.ShellReceiver -a <pkg>.RELEASE --ez removeOwner true
set -euo pipefail

serial=${1:?usage: provision.sh <adb-serial> <url> [apk]}
url=${2:?usage: provision.sh <adb-serial> <url> [apk]}
here=$(cd "$(dirname "$0")" && pwd)
apk=${3:-$here/../../android/app/build/outputs/apk/release/app-release.apk}
pkg=io.github.elliotborst.devicemaster.kiosk
adb=${ADB:-adb}
a() { "$adb" -s "$serial" "$@"; }

[[ -f $apk ]] || { echo "No APK at $apk: build it first (see docs/ANDROID-KIOSK.md)." >&2; exit 1; }

accounts=$(a shell dumpsys account | grep -c 'Account {' || true)
if [[ $accounts -ne 0 ]]; then
    echo "The tablet still has $accounts account(s) signed in; remove them in Settings first." >&2
    exit 1
fi

echo "Installing $(basename "$apk")…"
a install -r "$apk" >/dev/null

echo "Setting the page…"
# adb shell re-parses the command on the tablet: single-quote the URL, escaping any ' inside it.
quoted=${url//\'/\'\\\'\'}
a shell am broadcast -n "$pkg/.ShellReceiver" -a "$pkg.SET_URL" --es url "'$quoted'" | grep -q 'result=1' \
    || { echo "The app refused the URL (it must be an absolute http or https URL)." >&2; exit 1; }

echo "Allowing the app to turn the screen on…"
a shell appops set "$pkg" TURN_SCREEN_ON allow

if a shell dpm list-owners 2>/dev/null | grep -q "$pkg"; then
    echo "Already the device owner."
else
    echo "Making the app the device owner…"
    a shell dpm set-device-owner "$pkg/.AdminReceiver"
fi

a shell am start -n "$pkg/.MainActivity" >/dev/null
echo "Done. The kiosk is running."
echo "API token (for the hub): adb -s $serial shell am broadcast -n $pkg/.ShellReceiver -a $pkg.SHOW_TOKEN"
