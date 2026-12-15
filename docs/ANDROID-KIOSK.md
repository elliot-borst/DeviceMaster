# Android kiosk displays (#160)

DeviceMaster can turn a spare Android tablet into a wall display: a small kiosk app shows one web
page full-screen, starts at boot, keeps the screen on, and takes commands from the hub over the
tailnet (page, brightness, screen on and off, Blackout). The source is in `android/` (Kotlin, no
third-party dependencies).

## What the app does

- **One full-screen page** in a WebView: no browser bars, Back does nothing, a page that fails to
  load is retried after 5 s, doubling up to 2 min, and a crashed renderer gets a fresh WebView.
- **Device owner**, so it can:
  - be the home screen and run in lock-task (kiosk) mode, with the status bar and lock screen off;
  - set brightness and switch the screen off and on itself;
  - keep the screen awake on charge (`STAY_ON_WHILE_PLUGGED_IN`).
- **API on port 27004**, the same shape as the fleet agent API: `/api/v1/`, `Authorization: Bearer <token>`.
  Only loopback and tailnet addresses (100.64.0.0/10, fd7a:115c:a1e0::/48) are served; anything else
  gets 403.

| Route | |
|---|---|
| `GET /api/v1/info` | name (Android's device name), platform `android-kiosk`, version, model, device owner, capabilities |
| `GET /api/v1/status` | display state plus battery percentage, charging, screen awake |
| `GET /api/v1/display` | `{url, brightness, screenOn, blackout, lit, orientation}` |
| `PUT /api/v1/display` | partial update of `url` (http/https), `brightness` (0–100), `screenOn`, `blackout`, `orientation` (`portrait`, the default; `landscape`; or `auto` to follow the tablet's sensor) |
| `POST /api/v1/display/reload` | reload the page |

`lit` is `screenOn && !blackout`. When it turns false the app switches the screen off. When it turns
true again the app switches the screen back on. The settings survive reboots.

## Preparing a tablet

1. Update Android as far as it goes.
2. Remove every account (Settings → Accounts and backup → Manage accounts). Android won't accept a
   device owner while any account is signed in. Remove accounts properly rather than uninstalling
   the account apps underneath, so the vendor's and Google's anti-theft locks are released.
3. Turn on Developer options and USB debugging, and authorise the computer.
4. Optional: debloat with `pm uninstall --user 0 <package>`. This is reversible with
   `cmd package install-existing <package>` or a factory reset. Leave the core Android packages,
   Settings, the launcher, the keyboard, WebView, Google Play services and the vendor's Knox/core
   packages.
5. Install Tailscale (the F-Droid build needs no Google account), log in, and make it the always-on VPN:
   `settings put secure always_on_vpn_app com.tailscale.ipn`.
6. Set the device name; the hub shows it: `settings put global device_name <Name>`.

## Building

Needs JDK 17+ and the Android SDK (platform 36). From `android/`:

```
./gradlew test assembleRelease -PkioskSigning=<signing.properties>
```

The APK is `android/app/build/outputs/apk/release/app-release.apk`. Its version is the major of
`<Version>` in `Directory.Build.props`, the same number as the rest of DeviceMaster.

**Signing key:** Android only updates a device-owner app with the key it was first installed with,
so every build that goes onto a tablet must use the same release key. The key is never committed.
`signing.properties` holds `storeFile` (relative to that file), `storePassword`, `keyAlias` and
`keyPassword`. You can also point `DEVICEMASTER_KIOSK_SIGNING` at it. Back the key up; losing it
means a factory reset of every tablet to change apps. Authenticode doesn't apply to APKs.

## Provisioning

```
scripts/android-kiosk/provision.sh <adb-serial> <url> [apk]
```

The script:
1. installs the app;
2. sets the page;
3. grants the `TURN_SCREEN_ON` app-op, which Android 14 requires before an app can wake the screen;
4. makes the app the device owner;
5. starts it.

When the app becomes device owner it also grants itself `POST_NOTIFICATIONS`. Samsung's One UI
refuses to wake the screen for an app whose notifications are off; its log reads "Screen on NOT
allowed for notification blocked apps".

## Maintenance over adb

These broadcasts need `android.permission.DUMP`. The adb shell holds it and ordinary apps can't
get it.

```
pkg=io.github.elliotborst.devicemaster.kiosk
adb shell am broadcast -n $pkg/.ShellReceiver -a $pkg.SHOW_TOKEN                   # API token, for the hub
adb shell am broadcast -n $pkg/.ShellReceiver -a $pkg.SET_URL --es url https://…  # change the page
adb shell am broadcast -n $pkg/.ShellReceiver -a $pkg.RELEASE                      # lift the kiosk lock (survives reboots)
adb shell am broadcast -n $pkg/.ShellReceiver -a $pkg.LOCK                         # put it back
adb shell am broadcast -n $pkg/.ShellReceiver -a $pkg.RELEASE --ez removeOwner true  # decommission
```

A device-owner app can't be force-stopped. Updating it with `adb install -r` (same key) restarts it,
and the app brings the kiosk back on screen afterwards (unless it was released).

## On the fleet hub

Add each tablet to `hub.json` (the same list on every hub):

```json
"Displays": [
  { "Name": "Tablet1", "Url": "http://100.x.y.z:27004", "TokenFile": "/tokens/display-tablet1" }
]
```

`TokenFile` holds the tablet's API token (`SHOW_TOKEN` above); the hub never logs it. Use an absolute
path; only the Windows app resolves a relative one against the folder of `hub.json`. Use the tablet's tailnet IP if the hub can't resolve MagicDNS names (a Docker
container usually can't).

The hub polls each tablet every few seconds and shows it under **Displays** on the fleet page:
screen on/off, brightness, page and orientation. Changes are audited like every other fleet write
(`GET /api/fleet/displays`, `PUT /api/fleet/displays/<name>` with `url`, `brightness`, `screenOn` or `orientation`).

**Blackout:** while the fleet manages Lighting, the active hub copies the fleet's Blackout onto each
tablet, so the screens go dark with the lights. Set `"FollowBlackout": false` on a display to opt it
out. A standby hub never writes to a tablet.
