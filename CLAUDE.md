# DeviceMaster

Custom Windows app replacing Corsair iCUE, Lian Li L-Connect, and Turzx software — raw
HID/WinUSB/serial to the hardware. C#/.NET (`net10.0-windows`), Serilog, HidSharp, LHM.

## Non-negotiable safety rules

- Air cooling only: pump, coolant and pump/fan LCD support were removed (#96). Never drive a
  pump — liquid-cooling Link devices stay out of `LinkDeviceCatalog` (an unknown chain device
  makes the whole hub do-not-write) and a Lian Li wireless AIO never gets a PWM.
- Sensor read failure or implausible value (≤ 0 °C, > 115 °C) ⇒ fans to 100%; any error ⇒ 100%.
- Never write to a device unless `KnownDeviceRegistry.IsWriteAllowed(vid:pid)`. The registry
  in `DeviceMaster.Core` is the single source of truth for identification.
- Verify hub keepalive/hardware-fallback semantics before shipping any speed control.

## Stage discipline

Work proceeds in stages 0–6 (docs/PLAN.md). A stage must build, pass tests, and be exercised
on the real hardware before the next begins. Stage 0 complete 2026-07-06.

## Workflow

Every piece of work gets a GitHub issue (`gh issue create`) before or alongside the work
itself — features, fixes, chores, all of it. Reference the issue number in the commit(s).

## Layout

- `src/DeviceMaster.Core` — abstractions, discovery, safety, device registry. No protocol code.
- `src/DeviceMaster.Sensors` — LibreHardwareMonitor wrapper.
- `src/DeviceMaster.Devices.{CorsairLink,LianLi,Turzx}` — one project per protocol family.
- `src/DeviceMaster.App` — composition root (console commands now, tray app later).
- `tests/` — xunit. Protocol packet builders must be pure static functions with tests.

## Licence

DeviceMaster is GPL-3.0 (`LICENSE`, owner decision 2026-11-26; it also qualifies the project for the
open-source code-signing certificate). Every public repo of the owner carries GPL-3.0. Never copy code from a
project whose licence is incompatible with GPL-3.0; protocol facts are fine (see docs/REFERENCES.md).

## Hardware truth

Keep the repo generic — other people will install this. Supported hardware and protocol
facts live in docs/SUPPORTED-DEVICES.md. Machine-specific inventory (serials, MACs, chain
maps of the dev rig) goes ONLY in local/MACHINE-NOTES.md, which is git-ignored — never
commit rig-specific identifiers or name the owner's hardware in code, docs, or commits.
docs/REFERENCES.md maps each device family to the open-source implementation we port from.

## Commands

- Build/test: `dotnet build` / `dotnet test` (repo root)
- Discovery: `dotnet run --project src/DeviceMaster.App -- discover`
- Sensors:  `dotnet run --project src/DeviceMaster.App -- monitor --seconds 2 --count 5`
  (CPU temps require an elevated terminal)
- Fan control CLI: `... -- link status|set`, `... -- slv3 status|set`

## Releasing (whole-number versions: 1, 2, 3, …)

1. Bump `<Version>` major in `Directory.Build.props` (single source for every build — Windows app,
   Linux agents and hub all report it;
   the UI shows it and the updater compares against the release tag) and update
   `MainWindow.VersionDate`.
2. `.\build-installer.ps1` → `dist\DeviceMaster-Setup.exe` (Inno Setup 6 required). It signs the app, setup and
   uninstaller (Authenticode, SHA-256, Certum timestamp, #123) when the code-signing certificate named by
   `DEVICEMASTER_SIGN_THUMBPRINT` is usable: on the release PC that is the owner's Certum cloud certificate, so the
   owner must be logged in to SimplySign Desktop. Not logged in ⇒ the build warns and stays unsigned; pass
   `-RequireSigning` to stop instead. The certificate expires every year (renew in the Certum shop).
3. Commit + push (plain messages, authored as the repo owner — never AI attribution).
4. Linux build for the hosts' update helper, on a Linux box with Docker (not the Unraid host). For a
   **shippable** release use the signing builder (#143): `scripts/linux-release/build-release-linux.sh
   <commit> <dir> --require-signing` → `DeviceMaster-linux-x64.tar.gz` + `.sha256` + **`.tar.gz.sig`**
   (a detached CMS signature from the Certum cert — the SimplySign token must be reachable, as in step 7).
   The update helper installs as root and now REFUSES any tarball without a valid owner signature, so a
   build with no `.sig` (e.g. the dev-only `scripts/update-helper/build-linux-release.sh`) won't install.
5. `gh release create v<N> dist\DeviceMaster-Setup.exe <dir>/DeviceMaster-linux-x64.tar.gz <dir>/DeviceMaster-linux-x64.tar.gz.sha256 <dir>/DeviceMaster-linux-x64.tar.gz.sig --title "DeviceMaster <N>" --notes ...`
   The Windows asset MUST be the setup exe (the in-app updater looks for an .exe asset with
   "setup" in the name); the Linux asset names are fixed (the update helper downloads them by name), and
   the `.sig` MUST be present or updated Linux hosts will refuse the release.
   One-time per host when rolling this out: deploy `scripts/update-helper/verify-signature.sh` and
   `certum-codesign-ca.pem` next to `devicemaster-update.sh` (the helper refuses to run without them).
6. Update the fleet: the hub's ⇪ Update per machine (or `POST /api/fleet/machines/{name}/update`).
7. **Second release location (#128), when the Windows PC is off:** a Linux desktop machine with SimplySign Desktop
   logged in builds the whole release (both assets, signed): `git -C ~/GitHub/DeviceMaster pull &&
   scripts/linux-release/build-release-linux.sh <commit> <dir> --require-signing`. It cross-compiles the Windows app
   (.NET 9 SDK), packages it with Inno Setup under Wine and signs the app, setup and uninstaller through PKCS#11
   (osslsigncode); setup instructions in the script header. Then step 5 as usual.
## GitHub issues: assign the owner

Every issue created on this repo is **assigned to the owner, `elliot-borst`, the moment it is created**
(owner rule, 2026-11-13), by every agent and every scheduled run: `gh issue create --assignee elliot-borst …`,
or with the plain API put `"assignees":["elliot-borst"]` in the create body. If you pick up or reopen an
issue that has no assignee, add it (`gh issue edit <n> --add-assignee elliot-borst`). A 10-minute sweep
(ServerStack `tools/assign-issues-to-owner.sh`) catches any that slip through; don't rely on it.

## Git workflow: feature branches and pull requests (owner standard, 2026-11-25)

Every change goes through a **feature branch and a pull request**. Nobody (person or agent) commits to `main`.
1. Start from fresh `main`: `git switch main && git pull`, then `git switch -c <type>/<short-name>`
   (`feat/`, `fix/`, `docs/`, `chore/`).
2. Commit on the branch, push it (`git push -u origin <branch>`) and open a PR assigned to the owner:
   `gh pr create --assignee elliot-borst --fill` (link the issue: `Closes #n`), or run **`/ship`**, which opens the PR,
   reviews it and keeps fixing checks and review comments (Claude Code 2.1.330+).
3. Get it reviewed (`/ship` or `/code-review`), fix the findings and failing checks.
4. **The agent merges its own PR once the review is clean and checks are green** (owner decision 2026-11-25):
   `gh pr merge --squash --delete-branch`, then `git switch main && git pull`. The owner gets the PR link and can
   review or veto any time; a PR the owner comments on waits for them.
5. **Exception: unattended scheduled jobs** (nightly compose-git-sync, Watches runs, generated pages) keep pushing
   straight to `main`. Everything a person or chat agent does goes through a PR.

## Design

Before changing how this project looks (an app UI, a web page, a report, a dashboard, styled CLI output), read
`DESIGN.md` in the shared private repo [DesignMaster](https://github.com/elliot-borst/DesignMaster) first, then this
repo's own [`DESIGN.md`](DESIGN.md) for anything specific to this project. This holds even if the project has no UI
today: the day it gets one, it follows DesignMaster.
