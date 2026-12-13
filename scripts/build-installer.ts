// Builds the Windows installer (NSIS) from dist/app (scripts/build-app.ts). Run through
// `pnpm installer`, which builds the app first.
//
//   → dist/installer/nobs-fs-cursorcloak_<version>_setup.exe
//
// Needs NSIS 3: `winget install NSIS.NSIS` (or set MAKENSIS to makensis.exe).
import { spawnSync } from 'node:child_process'
import { existsSync, mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { APP_EXE, PATHS, readVersion } from './lib/project.ts'

function fail(message: string): never {
  console.error(`✖ ${message}`)
  process.exit(1)
}

function findMakensis(): string | undefined {
  const candidates = [
    process.env.MAKENSIS,
    'C:\\Program Files (x86)\\NSIS\\makensis.exe',
    'C:\\Program Files\\NSIS\\makensis.exe',
  ].filter((p): p is string => Boolean(p))
  const onDisk = candidates.find((p) => existsSync(p))
  if (onDisk) return onDisk
  const probe = spawnSync('makensis', ['/VERSION'], { stdio: 'ignore', shell: true })
  return probe.status === 0 ? 'makensis' : undefined
}

for (const file of [APP_EXE, `${APP_EXE}.config`, 'icon.ico', 'mouse.ico', 'tray.ico']) {
  if (!existsSync(join(PATHS.distApp, file))) {
    fail(`${join(PATHS.distApp, file)} missing: run pnpm build.`)
  }
}

const makensis = findMakensis()
if (!makensis) fail('NSIS not found: `winget install NSIS.NSIS`, or set MAKENSIS.')

const version = readVersion()
mkdirSync(PATHS.distInstaller, { recursive: true })
const outFile = join(PATHS.distInstaller, `nobs-fs-cursorcloak_${version}_setup.exe`)
const result = spawnSync(
  makensis,
  [
    '/V2',
    `/DVERSION=${version}`,
    // Windows file versions are numbers only: 0.2.0-beta.1 → 0.2.0
    `/DVERSION_NUMERIC=${version.split('-')[0]}`,
    `/DAPP_DIR=${PATHS.distApp}`,
    `/DOUT_FILE=${outFile}`,
    PATHS.installerScript,
  ],
  { stdio: 'inherit', shell: makensis === 'makensis' },
)
if (result.status !== 0) fail(`makensis failed (exit ${result.status}).`)

console.log(`✔ Installer: ${outFile}`)
