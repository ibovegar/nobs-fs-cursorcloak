# Changelog

All notable changes to Nobs CursorCloak. Format: [Keep a Changelog](https://keepachangelog.com/).

## [Unreleased]

### Added

- The deadzone now works inside MSFS in VR: a small OpenXR layer holds back the rig's vibration
  before the sim reads the mouse (MSFS reads the mouse's raw input, which the filter couldn't
  reach before). On by default (*Filter inside MSFS (VR)*); the diagram and Calibrate show what
  the sim receives.
- Turn the mouse off: MSFS wakes its cursor on any movement the mouse reports, even movement
  the filter holds back, so the mouse on the rig can now be turned off altogether while MSFS is
  in front. Choose *By the button* (a button on your HOTAS or yoke turns it off and on) or
  *When idle* (off by itself after a few seconds without a deliberate move; the button turns it
  back on). Pick the button in the window: press *Pick*, then the button.
- It takes admin rights to turn a mouse off: a one-time setup in the window (one UAC prompt)
  installs a small helper, and the app itself still runs without admin rights. The mouse always
  comes back on when MSFS leaves the front, the app exits or crashes, or the PC restarts.
- The SimTools Mouse page shows it too: the mode, the wake button, and *Turn the mouse on / off*.

### Changed

- The window is wider: a second column for turning the mouse off and the app's own settings.
- The window's top is one line, what the filter is doing now; the logo and the title are gone
  (the title bar has the name).

### Fixed

- With a large deadzone, its size ("50 px") was cut off under the diagram: it now moves inside
  the ring.

## [0.2.0] - 2026-12-11

### Changed

- Wider window: the circle diagram fills the left and grows with the window, the settings sit
  in a column at the right.
- New logo: the app, its tray icon, its window and the installer.
- When the mouse moves past the ring, the dot stays on the ring's edge (the ring is dragged
  along), so a small move back brings it inside again instead of a long way back.

### Fixed

- The vibration peak (dashed ring) no longer jumps to the deadzone ring whenever you move the
  mouse on purpose: the start of a deliberate move doesn't count as vibration.

## [0.1.0] - 2026-12-11

### Added

- Holds the mouse cursor still against a motion rig's vibration while MSFS is in front; moving
  the mouse on purpose moves the cursor as usual.
- A circle diagram of the mouse's movement with the deadzone as a ring: drag it, turn the wheel
  or use −/+ to set its radius; the vibration peak is shown as a dashed ring.
- Calibrate: measures the vibration for 5 s and sets the ring just outside it.
- Settings: hold again after, re-centre time, pass while a button is held, only while MSFS is
  in front, start with Windows.
- Tray icon (open, filter on/off, exit) and a Windows installer.
- A local API for the Mouse page in Nobs SimTools.
