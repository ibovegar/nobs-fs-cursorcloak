import { readFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

/** Repository root. */
export const ROOT = resolve(import.meta.dirname, '..', '..')

/** The app's file name, also what the installer and the uninstaller look for. */
export const APP_EXE = 'Nobs CursorCloak.exe'

/** The OpenXR layer (layer/): its DLL and manifest, next to the app's exe. */
export const LAYER_DLL = 'nobs-cursorcloak-layer.dll'
export const LAYER_MANIFEST = 'nobs-cursorcloak-layer.json'

export const PATHS = {
  src: join(ROOT, 'src'),
  layer: join(ROOT, 'layer'),
  /** Generated sources (BuildInfo.cs). */
  obj: join(ROOT, 'dist', 'obj'),
  /** The built app: the exe, its config and icons. What the installer installs. */
  distApp: join(ROOT, 'dist', 'app'),
  distInstaller: join(ROOT, 'dist', 'installer'),
  installerScript: join(ROOT, 'installer', 'nobs-fs-cursorcloak.nsi'),
  icon: join(ROOT, 'installer', 'assets', 'icon.ico'),
  /** The mouse alone: the window's title bar and taskbar button (generate-icons.ps1). */
  mouseIcon: join(ROOT, 'installer', 'assets', 'mouse.ico'),
  /** The mouse alone, a little bigger: the tray (generate-icons.ps1). */
  trayIcon: join(ROOT, 'installer', 'assets', 'tray.ico'),
} as const

/** The product version: package.json is the single source of truth. */
export function readVersion(): string {
  const pkg = JSON.parse(readFileSync(join(ROOT, 'package.json'), 'utf8')) as { version: string }
  return pkg.version
}
