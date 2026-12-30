# Design

DeviceMaster follows the shared design guide in [DesignMaster](https://github.com/elliot-borst/DesignMaster/blob/main/DESIGN.md)
(private). Read that first.

## Differences for DeviceMaster

Only what DeviceMaster does differently, each with its reason; everything else lives in DesignMaster.

- **The web pages run in a browser.** The fleet dashboard (`HubDashboardPage`) is used on a phone in portrait, on wall
  displays and inside the Windows app's Fleet page; the Screens page and each machine's own page (`AgentDashboardPage`)
  open from it. So they have no title bar and no Ctrl+number shortcuts, every control is at least 44 px for a finger,
  and the dashboard's type and tiles scale with the screen (`clamp()` and container units) so it fits a phone and a
  wall display without scrolling. The pages behind its buttons may scroll.
- **Light, dark or following the device, per browser.** The web pages follow the device's setting; Fleet status →
  Theme picks Light or Dark for that browser (kept in its localStorage, the only thing the pages keep there).
- **Plain symbols for icons on the web pages** (⏻ ↻ ⇪ ✓ ⚠): Segoe Fluent Icons exists only on Windows and can't be
  shipped with the pages.
- **Lighting swatches and effect previews show the real LED colours**, not theme colours, because they stand for what
  the LEDs will do.
- **A fifth state colour, violet, for a frozen machine** (self-heal is restarting it), always with the word "Frozen":
  it is neither running nor off.
- **The installer is Inno Setup's standard wizard**, which can't be themed.
- **The fan curve is a control, not a data series.** On the Cooling page and the web page it is drawn in the accent
  gradient with accent handles, because it is the thing you drag; the CPU and GPU markers on it are chart 1 and 2,
  as in the temperature history.
- **The Turzx screen's sparklines keep the brand gradient, with no axes or tooltip.** They sit under the big FPS or
  tokens-per-second number on a small display read at a glance across the desk, where nothing can point or tap; the
  number is the value.
- **On the fleet dashboard the banner floats over the top of the screen** instead of pushing the page down: the wall
  display fits without scrolling, and the same banner (hub not answering, a change that didn't go through) has to
  show on every view of the page.
