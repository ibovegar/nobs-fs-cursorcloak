# Nobs CursorCloak

Keeps a motion rig's vibration from waking the mouse cursor in **Microsoft Flight Simulator
2024**, so the cursor stays out of your view in VR.

A 3-DOF rig with engine vibration shakes the mouse just enough for MSFS to see movement, and
the cursor pops up in the middle of your view again and again. CursorCloak holds small movements
back. Move the mouse on purpose and the cursor follows as usual; stop, and it is held still again.

- Runs in the tray, starts with Windows (optional), and filters only while MSFS is the window in
  front. Elsewhere the mouse is untouched.
- Clicks, the wheel and drags always pass (drags: unless you turn that off).
- Can also turn the mouse off altogether while MSFS is in front, with a button on your HOTAS or
  yoke to turn it back on (see *Turning the mouse off*).
- Tiny: a 100 KB exe on the .NET Framework built into Windows. The mouse hook is only installed
  while MSFS is in front, and its decision takes microseconds.
- Works on its own. With **Nobs SimTools** you can also see and tune it from inside the sim (its
  Mouse page shows whether CursorCloak is running).

## Tuning: the circle diagram

![The window](docs/window.png)

The diagram shows your mouse's movement around the deadzone's centre, to scale (the edge is
50 px of movement):

- **Pink ring: the deadzone.** Movement that stays inside it is held back. Drag the ring, turn
  the mouse wheel over it, or use −/+ to change its radius.
- **Dashed amber ring: the vibration peak**, the largest shake of the last couple of seconds.
  Keep the pink ring just outside it.
- **Dots: the last 0.7 s of movement.** Grey dots were held back; pink ones moved the cursor.
- **Calibrate**: with the rig running, take your hand off the mouse and press it. Five seconds
  later the ring is set just outside the vibration it measured.

While the CursorCloak window is in front it filters there too, so you can tune it at the desk
with the rig running.

Other settings: *Hold again after* (how long the cursor keeps following after you stop),
*Re-centre time* (how quickly the deadzone catches up with a slow drift, such as the rig tilting
the desk), *Let everything through while a button is held*, *Only while MSFS is in front*,
*Start with Windows*.

## In VR: the filter inside MSFS

MSFS 2024 doesn't use the Windows cursor's movement: it reads the mouse's raw input, which
arrives whatever a mouse hook decides. So CursorCloak also filters inside the sim, with an
**OpenXR API layer** (like OpenXR Motion Compensation or OpenKneeboard): a small DLL that MSFS's
OpenXR loader loads when the sim starts VR. It changes nothing in OpenXR; it holds back the
movement inside the ring before MSFS reads it, with the same filter and settings as the window,
and the diagram and Calibrate then show what the sim receives.

- *Filter inside MSFS (VR)* turns it on and off (on by default; restart MSFS after changing it).
- It is registered for your Windows user only (no admin rights) and works with other layers.
- It filters only while CursorCloak runs; without the app, MSFS gets every movement, as before.
- If MSFS runs as administrator, OpenXR ignores per-user layers: run the sim normally.

## Turning the mouse off

MSFS 2024 wakes its cursor on any movement the mouse reports, even movement the filter holds
back: it reads the mouse's raw input, which arrives whatever the filter decides. So a mouse on
the rig can also be turned off altogether while MSFS is in front (as Device Manager's *Disable*
does), and a button on a game controller (HOTAS, yoke, button box) turns it back on.

- **Turn it off**: *Never* (the default), *By the button* (the wake button turns it off and on),
  or *When idle* (off by itself after *Idle for* seconds without a deliberate move; the button
  turns it on, or off sooner).
- **Wake button**: press *Pick*, then the button on your controller.
- **Admin helper**: turning a device off needs admin rights. *Set up* asks once (a UAC prompt)
  and installs a small helper: a copy of the app in `%ProgramFiles%\Nobs CursorCloak Helper`
  (where only admins can change it) and a scheduled task, *Nobs CursorCloak Helper*, that runs
  it with your admin rights when the app asks. The app itself still runs without admin rights.
  *Remove*, or uninstalling the app, takes it away again.

Off, the mouse's own buttons and wheel are off too. It only stays off while MSFS is the window in
front, the helper runs and the wake button's controller is connected; it comes back on as soon as
one of these stops (Alt+Tab out of MSFS brings it back), when the app exits or crashes, and at a
restart. The SimTools Mouse page can also turn it on and off (with the VR controllers).

The cost while it is on: the controllers' button reports are read while MSFS is in front (a
report from another controller is dropped at once), and in *When idle* a timer checks 4 times a
second.

## Install

Download `nobs-fs-cursorcloak_v<version>_setup.exe` from the latest
[GitHub release](https://github.com/ibovegar/nobs-fs-cursorcloak/releases/latest) and run it. It
installs for your user only (no admin rights), in `%LOCALAPPDATA%\Programs\Nobs CursorCloak`,
with Start menu and desktop shortcuts and an uninstaller in Settings > Apps. Settings are kept
in `%LOCALAPPDATA%\Nobs CursorCloak`. The installer is unsigned, so Windows SmartScreen may warn
on first run: *More info → Run anyway*.

## How it works

A low-level mouse hook (`WH_MOUSE_LL`) on its own high-priority thread sees every mouse
movement before Windows moves the cursor. The movement moves a "hand" point. An anchor follows
the hand slowly, so slow drift never adds up. The hand's offset from the anchor is the dot in
the diagram:

- **Holding**: while the dot stays inside the ring, the movement is swallowed. The cursor
  doesn't move, and MSFS sees nothing.
- **Following**: once the dot leaves the ring, movements pass. The dot stays on the ring's
  edge: pushing past it drags the ring along, so a small move the other way brings it back
  inside. Slow, careful aiming keeps pushing on the edge, so the cursor keeps moving. After
  *Hold again after* without a push past the edge, it holds again.

Movement made by software (another tool, a VR controller laser) always passes.

The in-sim page of Nobs SimTools talks to the app over `http://127.0.0.1:47815` (see
`src/ApiServer.cs`). It listens on this PC only, and refuses web pages.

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
pnpm icons        # after changing installer/assets/logo.svg: icon.png, icon.ico, installer bitmaps
```

`"dist/app/Nobs CursorCloak.exe" --snapshot window.png` renders the window off-screen (with a
made-up trail), to check the look. Set `NOBS_CURSORCLOAK_DATA` to use another data folder.

```
src/
  Program.cs        entry point: single instance, tray icon, --self-test, --snapshot
  CloakFilter.cs    the filter's decision (pure logic; what the diagram draws)
  FilterHost.cs     the hook thread: mouse hook, foreground events, calibration, mouse off/on
  MouseOffRule.cs   when the mouse is turned off (pure logic)
  Helper.cs         the admin helper: its setup (task), the elevated side, the app's client
  MouseDevices.cs   the mice as devices: list, turn off, turn on
  ControllerButtons.cs  the wake button: raw input from game controllers, picking a button
  LayerLink.cs      the VR layer: its registration and the memory it shares with the app
layer/              the VR layer (C): OpenXR API layer, the filter in C, a test harness
                    (pnpm build compares its filter with the C# one, move for move)
  ApiServer.cs      the localhost API for Nobs SimTools
  Settings.cs       settings + limits, saved as JSON
  AppPaths.cs       data folder, log, Start with Windows
  Native.cs         Win32 interop
  SelfTest.cs       the filter's checks, run by the build
  Ui/               the window: Theme (Nobs colours), Controls, DeadzoneView (the diagram), MainForm
installer/          NSIS installer; assets/logo.svg (the logo) → generate-icons.ps1 → the images
scripts/            build-app.ts (csc + self-test), build-installer.ts, release-check.ts
```
