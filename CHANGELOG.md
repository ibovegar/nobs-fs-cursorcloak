# Changelog

All notable changes to Nobs CursorCloak. Format: [Keep a Changelog](https://keepachangelog.com/).

## [Unreleased]

## [0.5.1] - 2026-12-13

### Changed

- A new logo. In the tray, the title bar and on the taskbar, the mouse alone, as big as the
  other icons there.

### Fixed

- After an update, the shortcuts and the taskbar showed the old logo until Windows was restarted.

## [0.5.0] - 2026-12-13

### Added

- **Grow the ring in turbulence** (on by default): when the rig shakes harder, the ring widens
  to just outside the shake, and goes back to your size a few seconds after it calms. No more
  setting the deadzone to the maximum before turbulent air. Your own moves never grow it.
- **Steady aim** (30 % by default): while the cursor follows your hand, its movement is smoothed,
  slow careful aiming most, so turbulence doesn't throw your aim off cockpit controls; fast moves
  stay quick, and every count still arrives.
- The diagram shows the grown ring too ("12 → 22 px").

### Fixed

- The cursor no longer freezes while you aim: fine moves towards a switch keep it following,
  even inside the ring. And just after you used it (about 3 s), a small nudge wakes it again,
  instead of a big move that threw the cursor off the switch.

## [0.4.1] - 2026-12-12

### Changed

- The settings' labels ("Filter on", "Radius" …) are semibold, so they stand out from their hints.

### Fixed

- Calibrate works in the app again without MSFS: at the desk it reads the mouse for the 5 s (it
  only reads it) and sets the ring just outside the vibration. In VR it still measures in MSFS.

## [0.4.0] - 2026-12-12

### Changed

- CursorCloak now works **only inside MSFS, in VR**. The mouse hook is gone: on the desktop, in
  other apps, in CursorCloak's own window and in MSFS on a monitor, the mouse is never touched.
  The VR layer filters only while MSFS runs its VR session.
- *Filter on* switches the VR filter itself, at once (no MSFS restart).
- The diagram and Calibrate work with MSFS in VR (there is no tuning at the desk any more).

### Removed

- *Only while MSFS is in front* and *Filter inside MSFS (VR)*: the filter is only ever inside
  MSFS in VR now.

## [0.3.1] - 2026-12-12

### Fixed

- The installer no longer stops with "Error opening file for writing" when another VR app (Pimax
  Home, for one) has the VR layer loaded: every OpenXR app loads it, and it does nothing there.

## [0.3.0] - 2026-12-12

### Added

- **The deadzone now works inside MSFS in VR.** MSFS reads the mouse's raw input, which the
  filter couldn't reach, so the rig's vibration still woke the cursor. A small OpenXR layer (like
  OpenXR Motion Compensation) now holds the vibration back inside the sim, before it reads the
  mouse. On by default: *Filter inside MSFS (VR)*. With MSFS in VR, the diagram and Calibrate show
  what the sim receives. No admin rights needed; it works alongside other OpenXR layers.
- The installer asks you to close MSFS first (it uses the VR layer while it runs).

### Changed

- The window's top is one line, what the filter is doing now; the logo and the title are gone
  (the title bar has the name). Each column has a heading; the version and SimTools' connection
  sit in the bottom-right corner.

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
