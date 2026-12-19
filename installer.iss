; DeviceMaster — Inno Setup installer script.
; Produces DeviceMaster-Setup.exe (setup wizard with Start-menu shortcut, optional
; desktop/startup shortcuts, and an uninstaller). Built by build-installer.ps1, which
; passes the whole-number version via /DMyAppVersion.
;
; Manual build: install Inno Setup (https://jrsoftware.org/isdl.php), publish the UI
; (dotnet publish src/DeviceMaster.Ui -c Release -r win-x64 --self-contained
;  -p:PublishSingleFile=true -o dist/ui) then compile this script.

#ifndef MyAppVersion
  #define MyAppVersion "0"
#endif
#define MyAppName "DeviceMaster"
#define MyAppExe "DeviceMaster.exe"
#define MyAppPublisher "Elliot Borst"

[Setup]
AppId={{B7E2D9A4-3C61-4E8F-A52B-90D417C6E8AB}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
; The updater binds a downloaded setup to its release (#161): after the signature check it requires this
; (signed) version info to say DeviceMaster and the exact release number, newer than the running build.
VersionInfoVersion={#MyAppVersion}.0.0.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}.0.0.0
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/elliot-borst/DeviceMaster
; Per-machine install under Program Files (#156): an admin-only location that no user-level
; process can write to. The app runs elevated (/RL HIGHEST logon task), so the elevated image
; must live where a same-privilege attacker can't swap it out. {autopf} is the 64-bit Program
; Files because the arch directives below put the installer in 64-bit mode.
DefaultDirName={autopf}\DeviceMaster
DefaultGroupName=DeviceMaster
; Near-zero-question install (one UAC consent, since it is now per-machine): no task/dir/ready
; pages. Startup-with-Windows is ON by default and controlled from inside the app (scheduled
; task), not by the installer.
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
; Admin so setup can write to Program Files. Auto-updates launched by the already-elevated app
; inherit that token and stay silent; a non-elevated (degraded) app triggers one UAC consent.
PrivilegesRequired=admin
; Self-contained payload is win-x64: install in 64-bit mode so {autopf} is Program Files, not
; Program Files (x86). Requires Inno Setup 6.3+ (x64compatible); on older 6.x use x64.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=dist
OutputBaseFilename=DeviceMaster-Setup
Compression=lzma
SolidCompression=yes
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
WizardStyle=modern
SetupIconFile=src\DeviceMaster.Ui\DeviceMaster.ico
; The in-app updater downloads this installer and runs it silently while DeviceMaster is
; open; close the running copy so files can be replaced (no forced reboot).
CloseApplications=force
RestartApplications=no
; Code signing (#123): build-installer.ps1 defines SignTool (and passes /S<name>=<command>)
; when a signing certificate is available; ISCC then signs the setup and its uninstaller.
#ifdef SignTool
SignTool={#SignTool}
SignedUninstaller=yes
#endif

[Files]
; the whole publish folder: DeviceMaster.exe plus the native DLLs single-file can't bundle, among them
; WebView2Loader.dll for the Fleet page (#201; the Evergreen WebView2 runtime itself comes with Windows 11)
Source: "dist\ui\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
; IconFilename named explicitly: a shortcut whose icon is only implied ("",0) keeps Windows'
; cached copy of an old icon after an in-place update, and the taskbar shows it
Name: "{group}\DeviceMaster"; Filename: "{app}\{#MyAppExe}"; IconFilename: "{app}\{#MyAppExe}"; IconIndex: 0
Name: "{group}\Uninstall DeviceMaster"; Filename: "{uninstallexe}"

[Run]
; Always relaunch (also on silent auto-updates). --minimized keeps updates invisible in the
; tray; the app shows its window anyway on a true first run (no config yet).
Filename: "{app}\{#MyAppExe}"; Parameters: "--minimized"; Flags: nowait

[UninstallRun]
; The app registers highest-run-level scheduled tasks for silent elevation and autostart
; (elevated apps can't launch from shell:startup); clean both up on uninstall. Launch schtasks by
; its absolute System32 path ({sys}), never a bare name, so the search order can't be hijacked (#156).
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""DeviceMaster"" /F"; Flags: runhidden; RunOnceId: "RemoveRunTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""DeviceMaster Startup"" /F"; Flags: runhidden; RunOnceId: "RemoveStartupTask"
; The self-heal watchdog (#177): every 5 minutes as SYSTEM it restarts a missing or frozen DeviceMaster.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""DeviceMaster Watchdog"" /F"; Flags: runhidden; RunOnceId: "RemoveWatchdogTask"

[UninstallDelete]
; the watchdog's script, heartbeat and markers (#177), written by the app, not installed
Type: filesandordirs; Name: "{app}\watchdog"
