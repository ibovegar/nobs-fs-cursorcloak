# nobs-fs-cursorcloak

Nobs CursorCloak: a Windows tray app that holds the mouse cursor still against the small
movements a motion rig shakes into the mouse, so MSFS 2024 doesn't wake its cursor in VR.
Read `README.md` for what it does and the layout.

## Non-negotiables

- **Only MSFS in VR.** The filter works only inside MSFS during its VR session (the layer, below).
  No mouse hook, nothing on the desktop, in other apps or in MSFS on a monitor.
- **No noticeable effect on the sim.** The pilot flies in VR. The layer runs inside MSFS: it
  allocates nothing per mouse packet and never blocks. The app polls nothing: the window refreshes
  only while shown, SimTools only while its page is open. Say so when a change has a cost.
- **Standalone.** The app works without Nobs SimTools. SimTools' Mouse page is optional and
  only reads and changes settings through the API (`src/ApiServer.cs`). Keep the API backward
  compatible, or bump both together.
- **Never trap the pilot's mouse.** Clicks, the wheel and software-injected movement always pass.
  The filter only ever swallows physical movement inside the deadzone.
- **The app never runs elevated.** It needs no admin rights: the VR layer is registered per user.
- **Lightweight, no dependencies.** .NET Framework 4.8 (built into Windows) and the C# 5 compiler
  that comes with it (`csc.exe`): C# 5 only (no `$""`, `?.`, `nameof`, expression bodies or
  auto-property initialisers). No NuGet packages. The one exception is the VR layer (`layer/`):
  plain C (C11), built with Visual Studio Build Tools' compiler, static C runtime, depends only on
  kernel32. Its OpenXR headers are vendored in `layer/include`.

## The VR layer (`layer/`)

MSFS reads the mouse with raw input (`GetRawInputData`), which no app outside the sim can hold
back. An implicit OpenXR API layer, registered per user (HKCU), is loaded into MSFS when it starts
VR (and into every other OpenXR app, where it does nothing). It wraps only `xrBeginSession` /
`xrEndSession` / `xrDestroySession` (to filter only during the VR session), patches only MSFS's
import of `GetRawInputData`, and runs the filter (`layer/src/filter.c`, a line-for-line port of
`CloakFilter.OnMove`). It filters only while the app runs (shared memory, `layer/src/shared.h` ↔
`src/LayerLink.cs`, the same layout by offsets). Never let it crash the sim: no allocations per
packet, no blocking, everything passes when in doubt. The OpenXR loader loads, unloads and
reloads layers: the layer pins itself and must never take its own hook for the real function.
`pnpm build` tests all of this in `layer/test/harness.c`: the C filter against the C# one, the
reload, and the session wrappers.

## The filter model (the diagram draws exactly this)

The hand point moves with every movement. The anchor follows it with time constant `RecentreMs`
(×4 while following). The offset (hand − anchor) is the diagram's dot, and the deadzone is a
circle of `RadiusPx` around the anchor. Holding: the dot is inside, so the movement is
swallowed. Following: it left, so movements pass; the dot is kept on the ring's
edge (a push past it drags the anchor along), until `HideAfterMs` pass without a push past
the edge. The ring in use grows with turbulence (`Adaptive`: only shake counts, never a
deliberate move, or the ring creeps up with use: `SelfTest` checks both), and what passes is
smoothed by a 1€ filter (`SmoothingPct`). Aiming (small moves that go somewhere) keeps it
following; just after use a small nudge wakes it (`Nudged`): never let the pilot fight a freeze
mid-aim. Change the model in `CloakFilter.cs`, its C port (`layer/src/filter.c`), its checks in
`SelfTest.cs`, and both diagrams (`src/Ui/DeadzoneView.cs`, and SimTools' `pages/Mouse`)
together.

## Workflow

Solo developer: commit on `main`. **Push only when the user asks.** Before finishing:
`pnpm build` (compiles with warnings as errors, then runs `--self-test`), `pnpm lint`,
`pnpm typecheck`. A visible change: check it with `--snapshot`. Update `CHANGELOG.md` for
changes a pilot would notice.

Releases: bump `package.json`, date the CHANGELOG section, tag `v<version>` and push; CI builds
and publishes the installer (`docs/releasing.md`, `pnpm release:check`).

Installer tests: only a separate test install (`setup.exe /S /APPDIR=<temp>`, then its
`uninstall.exe /S _?=<temp>`). It has its own registry key, no shortcuts and no autostart. A plain
`/S` is the real install.

Style: 4-space C#, braces on new lines (Allman); scripts like the other Nobs projects (Biome:
single quotes, no semicolons, 2 spaces, 100 columns).

## Related

- `../nobs-fs-simtools`: the in-sim Mouse page (`app/src/pages/Mouse`) talks to this app's
  API. No code is shared between the projects.
- `../nobs-ui`: the Nobs look. `src/Ui/Theme.cs` mirrors its plum palette.
