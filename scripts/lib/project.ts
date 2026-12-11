import { readFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

/** Repository root. */
export const ROOT = resolve(import.meta.dirname, '..', '..')

/** The app's file name, also what the installer and the uninstaller look for. */
export const APP_EXE = 'Nobs CursorCloak.exe'

export const PATHS = {
  src: join(ROOT, 'src'),
  /** Generated sources (BuildInfo.cs). */
  obj: join(ROOT, 'dist', 'obj'),
  /** The built app: the exe, its config and icon. What the installer installs. */
  distApp: join(ROOT, 'dist', 'app'),
  distInstaller: join(ROOT, 'dist', 'installer'),
  installerScript: join(ROOT, 'installer', 'nobs-fs-cursorcloak.nsi'),
  icon: join(ROOT, 'installer', 'assets', 'icon.ico'),
} as const

/** The product version: package.json is the single source of truth. */
export function readVersion(): string {
  const pkg = JSON.parse(readFileSync(join(ROOT, 'package.json'), 'utf8')) as { version: string }
  return pkg.version
}
