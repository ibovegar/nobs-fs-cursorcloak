# Changelog

All notable changes to Nobs CursorCloak. Format: [Keep a Changelog](https://keepachangelog.com/).

## [Unreleased]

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
