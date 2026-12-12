# Threat model: DeviceMaster
<!-- threat-model-format: 1 -->

## System
DeviceMaster is a custom replacement for Corsair iCUE / Lian Li L-Connect / Turzx vendor software:
fan control, RGB and an LCD dashboard driven over raw HID/WinUSB/serial, plus CPU/GPU/board sensor
reading. It runs as a Windows desktop/tray app (`net9.0-windows`) and as a headless Linux agent, and a
**Hub** coordinates a small fleet of machines over HTTP (status, RGB/fan commands, reboot/shutdown,
self-update). It installs per-user on Windows (no admin) and checks for and installs its own updates.
Draft prepared by an agent, 2026-12-12; lines marked `(assumed)` are inferences the owner should confirm.
Not shipped: `tests/`, `docs/`, `scripts/*-release/` build tooling, `local/`.

Deployment facts (confirmed by owner, 2026-12-12): the Hub and Agent HTTP listeners are reachable only
on the owner's private tailnet/LAN — never exposed publicly, no port-forward, no Funnel. PCs are
single-user. So S4's remote principals (P2/P3) are parties already on the tailnet, and an S5 local
escalation (P5) assumes code already running as the single user.

## Principals
- P1 Malicious or malformed device: a USB/HID/serial device (or one impersonating a known VID/PID) on
  the machine. Controls: every byte it returns to discovery, telemetry and LCD code. Trusted for: nothing.
- P2 Unauthenticated network party: anyone who can reach a Hub or Agent HTTP listener over the
  LAN/tailnet. Controls: request path, headers, body. Trusted for: nothing (an agent with no token
  configured serves no API at all).
- P3 Bearer-token holder: a party presenting an agent, automation or failover token. Controls:
  authenticated requests. Trusted for: only the fleet actions that token is meant to grant.
- P4 Update attacker: a party who can publish a GitHub release (e.g. a stolen GitHub token) or tamper
  with the update download in transit. Controls: the release assets and their `.sha256`, and the Windows
  setup `.exe` (which must still carry the owner's Authenticode signature). Trusted for: nothing.
- P5 Local unprivileged process: code running as the logged-in user on the same PC. Controls: files it
  can write — the per-user install dir, `%TEMP%`, downloaded-update staging. Trusted for: nothing beyond
  that user's own privileges.
- P6 Operator: the person running the app/CLI on their own machine. Controls: CLI args, fan curves,
  local config. Trusted for: driving their own hardware (same-principal).

## Assets
- A1 Code execution on a user's PC — through the updater, the elevated install task, or device/response parsing.
- A2 Thermal safety — fans driven correctly, the 100% fail-safe intact, and a pump/liquid device never driven.
- A3 Fleet control — the Hub can reboot, shut down, update and re-colour fleet machines.
- A4 Secrets — agent/automation/failover tokens and any referenced key files (e.g. a SABnzbd API-key file).

## Wanted
- W1 Remote code execution or command/argument injection via either update path (a release, response or
  staged file that runs attacker code). Where: S2, S3. Why: it reaches every installed user.
- W2 Auth bypass or token forgery on the Hub/Agent/failover/automation API: an unauthenticated write, a
  non-constant-time or type-confused token compare, or an endpoint missing its authorization. Where: S4.
- W3 Local privilege escalation: an unprivileged local process getting the elevated install/update task
  to run code it controls (install-dir or `%TEMP%` it can write, unquoted/searched paths). Where: S5. (assumed)
- W4 Malicious-device input that crashes the app or defeats the thermal fail-safe (forces a low duty, or
  stops the 100%-on-error path), or writes to a device that is not write-allowed. Where: S1, S6.
- W5 Server-side request forgery, path traversal or response injection where the Hub fetches from or
  proxies to another service, or builds a path/URL from request data. Where: S4. (assumed)
- W6 Token or key-file material written world-readable, logged, or returned over the API. Where: S4, S7.

## Not wanted
- N1 Vulnerabilities in the hardware vendors' own firmware or software (Corsair, Lian Li, Turzx).
  Reason: not our code; report to the vendor. Source: SECURITY.md "Out of scope".
- N2 Any issue that needs the attacker to already hold admin/root on the machine. Reason: accepted —
  an admin already owns the box. Source: SECURITY.md "Out of scope". (W3 is in scope because it is about
  *gaining* privilege from an unprivileged start, not starting with it.)
- N3 Self-impact by the operator on their own machine (a bad fan curve, a deliberately wrong CLI arg).
  Reason: same-principal; P6 already controls their own hardware. Source: design.

## Validation
- V1 A finding names the principal (P1–P5), the exact input (bytes, request, file), and the code path to the sink.
- V2 A device-parsing finding shows the input bytes and the missing length/bounds/type check they pass.
- V3 An update finding shows how attacker code runs despite the integrity check, naming the check it
  evades — WinVerifyTrust + owner-identity pin (S2) or the `sha256sum -c` of a same-release checksum (S3).
- V4 An API finding names the request, the token state (none / invalid / valid-but-other-scope), and the handler.
- V5 A denial-of-service counts only if one unauthenticated request, or one device, stops a shared service
  or defeats the thermal fail-safe.

## Surfaces
### S1 Device discovery and protocol I/O
- paths: `src/DeviceMaster.Devices.*/**`, `src/DeviceMaster.Core/**`, `src/DeviceMaster.Lcd.Skia/**`
- reached by: P1
- input: raw HID/WinUSB/serial bytes returned by a device during discovery, telemetry and LCD rendering
- invariants:
  - I1 Nothing is written to a device unless its VID/PID is write-allowed. Enforced: `src/DeviceMaster.Core` `KnownDeviceRegistry.IsWriteAllowed`.
  - I2 A sensor read failure or implausible temperature (≤ 0 °C or > 115 °C), and any error state, drives every fan to 100%. Enforced: `src/DeviceMaster.Core` safety path.
  - I3 A pump / liquid-cooling device is never driven: an unknown chain device makes the whole hub do-not-write, and a Lian Li wireless AIO is never sent a duty. Enforced: `src/DeviceMaster.Core` Link catalog.
- sinks: buffer copies/parsers over device bytes; duty/RGB/LCD writes back to the device.

### S2 Windows in-app auto-updater
- paths: `src/DeviceMaster.Core/Updating/**`, `src/DeviceMaster.Ui/Updater.cs`, `src/DeviceMaster.Ui/MainWindow.cs`
- reached by: P4 (and P5 for the staged file on disk)
- input: the GitHub "latest release" metadata and the downloaded setup `.exe`
- invariants:
  - I4 A downloaded setup is run only if Windows accepts its Authenticode signature AND the signer is the owner's identity (CN/O/L/S/C, each exactly once) issued by a Certum CA. Enforced: `src/DeviceMaster.Core/Updating/Signing.cs`.
  - I5 The signature is re-checked immediately before the setup is executed, off the UI thread. Enforced: `src/DeviceMaster.Ui/MainWindow.cs` update path.
  - I6 Only a strictly newer whole-number version is offered/installed (no downgrade). Enforced: `src/DeviceMaster.Ui/Updater.cs` version compare.
- sinks: process launch of the downloaded `.exe`.
- note: accepted residual — if Certum's revocation server is unreachable the file is re-checked WITHOUT revocation (`Signing.cs`). The owner accepts this.

### S3 Linux update helper and systemd units
- paths: `scripts/update-helper/**`
- reached by: P4
- input: the GitHub release `DeviceMaster-linux-x64.tar.gz`, its `.sha256`, and the `/status` JSON it polls
- invariants:
  - I7 The downloaded tarball matches the downloaded `.sha256` before it is installed. Enforced: `scripts/update-helper/devicemaster-update.sh` (`sha256sum -c`).
- sinks: tar extraction and install of a self-contained executable run by a systemd unit.
- note: the `.sha256` comes from the same release as the tarball, so this check proves integrity of the
  download, not authenticity of the publisher — unlike S2 there is no signature pinned to the owner. A
  reviewer should decide whether W1 holds for P4 here. Also check curl/URL/version-string handling and
  the `.path`/`.timer`/`.service` unit definitions for injection or an over-broad trigger.

### S4 Hub web server, Agent API, failover and automations
- paths: `src/DeviceMaster.Hub/**`, `src/DeviceMaster.Control/**`
- reached by: P2, P3
- input: HTTP requests (path, `Authorization` header, body) to the Hub and Agent listeners
- invariants:
  - I8 An agent with no token configured serves no API. Enforced: `src/DeviceMaster.Control/AgentApi.cs`.
  - I9 A write/command request is accepted only with a valid bearer token, compared in constant time. Enforced: `src/DeviceMaster.Control/HubAutomations.cs`, `AgentApi.cs`, `HubFailover.cs`.
- sinks: fan/RGB writes, reboot/shutdown/update commands, outbound requests to other services (e.g. SABnzbd), page rendering.

### S5 Installer, uninstaller and local elevation
- paths: `installer.iss`, `build-installer.ps1`, `src/DeviceMaster.Ui/**` (elevation/scheduled-task code)
- reached by: P5
- input: the contents of the per-user install directory and update-staging directory, and what the
  elevated task launches
- invariants: (none asserted — see note)
- sinks: execution of the main `.exe` by an elevated (no-UAC) scheduled task; files run from writable locations.
- note: the intended control — the elevated task runs only files an unprivileged user cannot replace
  (e.g. an admin-only path) — may not yet hold (SecurityStack #41 tracks this). A reviewer should test W3:
  can P5 swap the exe or a DLL/`%TEMP%` input that the elevated task then runs?

### S6 Sensor reading (LibreHardwareMonitor)
- paths: `src/DeviceMaster.Sensors/**`, `src/DeviceMaster.Sensors.Linux/**`, `src/DeviceMaster.Platform.Linux/**`
- reached by: P1 (hardware values), P6
- input: sensor values and hardware/driver responses; runs elevated for CPU temperatures
- invariants:
  - I10 An implausible or failed sensor read feeds the I2 fail-safe rather than a low duty. Enforced: `src/DeviceMaster.Core` safety path (shared with S1).
- sinks: the fan-curve input that decides duty; any elevated driver access.

### S7 Configuration, settings and token storage
- paths: `src/DeviceMaster.App/**`, `src/DeviceMaster.App.Headless/**`, `src/DeviceMaster.Control/**` (config/token loading)
- reached by: P5 (files on disk), P6
- input: saved fan curves, app settings, and token/key-file paths read from disk
- invariants:
  - I11 Token and key-file material is read from owner-controlled files and never logged or returned to a caller. Enforced: `src/DeviceMaster.Control` (to be confirmed by review).
- sinks: deserialization of settings; file reads of secret material.

## Global invariants
- G1 Every byte from a device or a network peer is untrusted and length/bounds/type checked before use. Enforced across S1, S3, S4.
- G2 Code that DeviceMaster downloads and runs is verified before execution: by owner signature on Windows (I4), and — intended — by publisher authenticity, not only transport, on Linux (S3 note).
