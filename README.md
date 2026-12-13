# Nobs CursorCloak

Keeps a motion rig's vibration from waking the mouse cursor in **Microsoft Flight Simulator
2024**, so the cursor stays out of your view in VR.

A 3-DOF rig with engine vibration shakes the mouse just enough for MSFS to see movement, and
the cursor pops up in the middle of your view again and again. CursorCloak holds small movements
back. Move the mouse on purpose and the cursor follows as usual; stop, and it is held still again.

- Works **only inside MSFS, in VR**: a small OpenXR layer holds the shake back inside the sim,
  where it reads the mouse. On the desktop, in other apps and in MSFS on a monitor, the mouse is
  never touched.
- Clicks, the wheel and drags always pass (drags: unless you turn that off).
- Tiny: a 100 KB app in the tray, on the .NET Framework built into Windows, and a 140 KB DLL in
  the sim whose decision per mouse packet takes well under a microsecond.
- Works on its own. With **Nobs SimTools** you can also see and tune it from inside the sim (its
  Mouse page shows whether CursorCloak is running).

## Tuning: the circle diagram

![The window](docs/window.png)

The diagram shows the mouse's movement as MSFS receives it in VR, around the deadzone's
centre, to scale (the edge is 50 px of movement). Outside VR it shows only a calibration.

- **Pink ring: the deadzone.** Movement that stays inside it is held back. Drag the ring, turn
  the mouse wheel over it, or use −/+ to change its radius.
- **Dashed amber ring: the vibration peak**, the largest shake of the last couple of seconds.
  Keep the pink ring just outside it.
- **Dots: the last 0.7 s of movement.** Grey dots were held back; pink ones moved the cursor.
- **Calibrate**: with the rig running, take your hand off the mouse and press it (in the window
  or on SimTools' Mouse page). Five seconds later the ring is set just outside the vibration it
  measured. With MSFS in VR it measures what the sim receives; at the desk it reads the mouse's
  raw input for those 5 s (the same counts MSFS reads; it only reads, nothing is held back).

- **Grow the ring in turbulence** (on): while the rig shakes harder, the ring widens to just
  outside the shake, the same way Calibrate sets it, and goes back to your set size about 4 s
  after it calms. The diagram then shows a second, lighter ring and "12 → 22 px". Only shake
  counts: the start of a deliberate move, a move that goes somewhere, and anything while a button
  is held never grow it, so it doesn't creep up with use.
- **Steady aim** (30 %): while the cursor follows your hand, its movement is smoothed with a 1€
  filter: slow, careful aiming a lot (so turbulence doesn't throw it off), fast moves little (so
  they stay quick). Every count still arrives. 0 % sends the movement as it came.

Other settings: *Filter on* (takes effect at once, also mid-flight), *Hold again after* (how
long the cursor keeps following after you stop), *Re-centre time* (how quickly the deadzone
catches up with a slow drift, such as the rig tilting the desk), *Let everything through while a
button is held*, *Start with Windows*.

## How it works

MSFS 2024 doesn't use the Windows cursor's movement: it reads the mouse's raw input
(`GetRawInputData`), which arrives whatever an app outside the sim does. So the filter runs
inside the sim, as an **OpenXR API layer** (like OpenXR Motion Compensation or OpenKneeboard): a
small DLL that MSFS's OpenXR loader loads when the sim starts VR.

- It changes nothing in OpenXR. It notes when MSFS's VR session starts and ends, and only then
  filters the mouse packets MSFS reads (its own call to `GetRawInputData`, in its own process).
- It is registered for your Windows user only (no admin rights) and works with other layers.
  Other OpenXR apps load it too (Pimax Home, for one); it does nothing there.
- It filters only while CursorCloak runs, which gives it the settings and shows what it sees;
  without the app, MSFS gets every movement, as before.
- If MSFS runs as administrator, OpenXR ignores per-user layers: run the sim normally.

Each movement moves a "hand" point. An anchor follows the hand slowly, so slow drift never adds
up. The hand's offset from the anchor is the dot in the diagram:

- **Holding**: while the dot stays inside the ring, the movement reaches MSFS as nothing.
- **Following**: once the dot leaves the ring, movements pass. The dot stays on the ring's
  edge: pushing past it drags the ring along, so a small move the other way brings it back
  inside. Slow, careful aiming keeps pushing on the edge, so the cursor keeps moving. After
  *Hold again after* without a push past the edge, it holds again.
- **Aiming**: small moves that go somewhere (the hand averaged over 150 ms moving 2 counts in
  0.4 s) keep it following, even inside the ring, so it doesn't freeze while you aim at a
  switch. Shake (back and forth) doesn't: in turbulence it still holds again.
- **Just after use** (3 s, while MSFS still shows its cursor anyway): a small, sustained nudge
  wakes it again, without having to leave the ring. Shake doesn't (the nudge must be bigger
  than half the shake).

Movement made by software (another tool, a VR controller laser) always passes.

The in-sim page of Nobs SimTools talks to the app over `http://127.0.0.1:47815` (see
`src/ApiServer.cs`). It listens on this PC only, and refuses web pages.

## Install

Download `nobs-fs-cursorcloak_v<version>_setup.exe` from the latest
[GitHub release](https://github.com/ibovegar/nobs-fs-cursorcloak/releases/latest) and run it. It
installs for your user only (no admin rights), in `%LOCALAPPDATA%\Programs\Nobs CursorCloak`,
with Start menu and desktop shortcuts and an uninstaller in Settings > Apps. Settings are kept
in `%LOCALAPPDATA%\Nobs CursorCloak`. The installer is unsigned, so Windows SmartScreen may warn
on first run: *More info → Run anyway*.

## Development

Needs Node ≥ 22.18 and pnpm. The app needs no SDK: it is built with the C# compiler that ships
with Windows' .NET Framework 4.8 (C# 5). The VR layer (`layer/`, C) needs Visual Studio Build
Tools 2022 with the C++ build tools (`winget install Microsoft.VisualStudio.2022.BuildTools`,
workload *Desktop development with C++*).

```powershell
pnpm install
pnpm build        # dist/app/Nobs CursorCloak.exe, then runs its --self-test
pnpm installer    # + dist/installer/nobs-fs-cursorcloak_<version>_setup.exe (needs NSIS)
pnpm lint; pnpm typecheck
pnpm release:check # before tagging a release (docs/releasing.md)
pnpm icons        # after changing installer/assets/logo/*.png: icon.png, icon.ico, installer bitmaps
```

`"dist/app/Nobs CursorCloak.exe" --snapshot window.png` renders the window off-screen (with a
made-up trail), to check the look. Set `NOBS_CURSORCLOAK_DATA` to use another data folder.

```
src/
  Program.cs        entry point: single instance, tray icon, --self-test, --snapshot
  CloakFilter.cs    the filter model (pure logic): the reference the layer's C port is checked against
  FilterHost.cs     the app's side of the filter: the layer's state, the diagram's trail, Calibrate
  LayerLink.cs      the VR layer: its registration and the memory it shares with the app
  ApiServer.cs      the localhost API for Nobs SimTools
  Settings.cs       settings + limits, saved as JSON
  AppPaths.cs       data folder, log, Start with Windows
  SelfTest.cs       the filter's checks, run by the build
  Ui/               the window: Theme (Nobs colours), Controls, DeadzoneView (the diagram), MainForm
layer/              the VR layer (C): OpenXR API layer, the filter in C, a test harness
                    (pnpm build compares its filter with the C# one, and tests reloading)
installer/          NSIS installer; assets/logo/ (the logo: logo-master.png, and PNGs for 16-48 and 256 px)
                    → generate-icons.ps1 → the images
scripts/            build-app.ts (csc + self-test), build-layer.ts (cl + layer tests),
                    build-installer.ts, release-check.ts
```
