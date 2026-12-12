// Builds the OpenXR layer: layer/src/*.c → dist/app/nobs-cursorcloak-layer.dll (+ its manifest),
// with Visual Studio's C compiler (the Build Tools' "C++ build tools" workload, found with
// vswhere). The C runtime is linked in (/MT), so the DLL needs no redistributable.
//
//   pnpm build   → runs this after the app (scripts/build-app.ts)
import { spawnSync } from 'node:child_process'
import { copyFileSync, existsSync, mkdirSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { APP_EXE, LAYER_DLL, LAYER_MANIFEST, PATHS } from './lib/project.ts'

function fail(message: string): never {
  console.error(`✖ ${message}`)
  process.exit(1)
}

const vswhere = join(
  process.env['ProgramFiles(x86)'] ?? 'C:\\Program Files (x86)',
  'Microsoft Visual Studio',
  'Installer',
  'vswhere.exe',
)
if (!existsSync(vswhere))
  fail('Visual Studio (Build Tools) not found: install its C++ build tools.')
const found = spawnSync(
  vswhere,
  [
    '-latest',
    '-products',
    '*',
    '-requires',
    'Microsoft.VisualStudio.Component.VC.Tools.x86.x64',
    '-property',
    'installationPath',
  ],
  { encoding: 'utf8' },
)
const vsPath = (found.stdout ?? '').trim().split(/\r?\n/)[0]
if (!vsPath)
  fail('Visual Studio has no C++ build tools: add the "Desktop development with C++" workload.')
const vcvars = join(vsPath, 'VC', 'Auxiliary', 'Build', 'vcvars64.bat')
if (!existsSync(vcvars)) fail(`${vcvars} not found.`)

const include = `/I"${join(PATHS.layer, 'include')}"`
const common = ['cl', '/nologo', '/std:c11', '/O2', '/W4', '/WX', '/MT', '/DNDEBUG', include]

/** Runs cl in `dir` with Visual Studio's environment (vcvars, for this one command line). */
function compile(dir: string, args: string[], what: string): void {
  mkdirSync(dir, { recursive: true })
  const line = [...common, ...args].join(' ')
  const result = spawnSync(
    'cmd.exe',
    ['/d', '/s', '/c', `"call "${vcvars}" >nul 2>nul && cd /d "${dir}" && ${line}"`],
    {
      encoding: 'utf8',
      windowsVerbatimArguments: true,
    },
  )
  // cl echoes each source file's name: only show the rest (warnings, errors).
  const output = `${result.stdout ?? ''}${result.stderr ?? ''}`
    .split(/\r?\n/)
    .filter((l) => l.trim() && !/^\w+\.c$/.test(l.trim()) && !l.includes('Creating library'))
    .join('\n')
  if (output) console.log(output)
  if (result.status !== 0) fail(`${what} did not build (exit ${result.status}).`)
}

const src = join(PATHS.layer, 'src')
const quoted = (dir: string, file: string) => `"${join(dir, file)}"`
const layerSources = readdirSync(src)
  .filter((f) => f.endsWith('.c'))
  .map((f) => quoted(src, f))
mkdirSync(PATHS.distApp, { recursive: true })

// The layer: the DLL, and its manifest next to it.
const obj = join(PATHS.obj, 'layer')
const dll = join(PATHS.distApp, LAYER_DLL)
compile(
  obj,
  [
    '/LD',
    ...layerSources,
    '/link',
    '/NOLOGO',
    `/OUT:"${dll}"`,
    `/IMPLIB:"${join(obj, 'layer.lib')}"`,
  ],
  'The layer',
)
copyFileSync(join(PATHS.layer, LAYER_MANIFEST), join(PATHS.distApp, LAYER_MANIFEST))

// Its test harness (not shipped), named as the sim: the layer only hooks a process of that name.
const testDir = join(PATHS.obj, 'layer-test')
const harness = join(testDir, 'FlightSimulator2024.exe')
compile(
  testDir,
  [
    quoted(join(PATHS.layer, 'test'), 'harness.c'),
    quoted(src, 'filter.c'),
    '/link',
    '/NOLOGO',
    `/OUT:"${harness}"`,
    'user32.lib',
  ],
  'The layer test harness',
)

// The C filter (in MSFS) must decide as the C# one (the window's diagram, and outside VR):
// the same scripted motion through both, move for move.
const app = join(PATHS.distApp, APP_EXE)
const cTrace = spawnSync(harness, ['--trace'], { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 })
const csTrace = spawnSync(app, ['--filter-trace'], {
  encoding: 'utf8',
  maxBuffer: 16 * 1024 * 1024,
})
if (cTrace.status !== 0 || csTrace.status !== 0) fail('The filter traces did not run.')
const cLines = cTrace.stdout.trim().split(/\r?\n/)
const csLines = csTrace.stdout.trim().split(/\r?\n/)
if (cLines.length !== csLines.length || cLines.length < 1000) {
  fail(`The filter traces differ in length: C ${cLines.length}, C# ${csLines.length} moves.`)
}
// Each line: move, passed, the dot (thousandths of a px), the deltas sent, the ring in use. The
// moves pass and the ring grow alike; the dot may differ in the maths libraries' last bit, and a
// smoothed delta by one count now and then (rounding at .5), made up on the next move.
let worst = 0
let sentOff = 0
for (let i = 0; i < cLines.length; i++) {
  const [ci, cPass, cx, cy, cox, coy, cr] = (cLines[i] ?? '').split(' ').map(Number)
  const [si, sPass, sx, sy, sox, soy, sr] = (csLines[i] ?? '').split(' ').map(Number)
  if (ci !== si || cPass !== sPass || cr !== sr) {
    fail(`The C and C# filters decide differently at move ${ci}: ${cLines[i]} / ${csLines[i]}`)
  }
  worst = Math.max(worst, Math.abs((cx ?? 0) - (sx ?? 0)), Math.abs((cy ?? 0) - (sy ?? 0)))
  sentOff = Math.max(sentOff, Math.abs((cox ?? 0) - (sox ?? 0)), Math.abs((coy ?? 0) - (soy ?? 0)))
}
if (worst > 2) fail(`The C and C# filters' dots differ by up to ${worst / 1000} px.`)
if (sentOff > 1) fail(`The C and C# filters send deltas that differ by up to ${sentOff} counts.`)
console.log(
  `  ok    the C filter (VR layer) decides as the C# one: ${cLines.length} moves, the same (ring grown, aim smoothed too)`,
)

// MSFS's OpenXR loader loads and unloads a layer more than once. The layer must survive that:
// on 12 Dec it crashed the sim (a stack overflow) when a second copy took the first copy's hook
// for Windows' function. The harness reloads it as the loader does, then calls through the hook.
const reload = spawnSync(harness, ['--reload', dll], { encoding: 'utf8', timeout: 30_000 })
if (reload.status !== 0 || !(reload.stdout ?? '').includes('survived')) {
  console.log((reload.stdout ?? '').trim())
  fail(
    `The layer does not survive being loaded again (exit ${reload.status}): it would crash MSFS.`,
  )
}
console.log(
  '  ok    the layer survives being loaded, unloaded and loaded again (as the OpenXR loader does)',
)

// It filters only during MSFS's VR session: it wraps the session's start and end (and nothing
// else), passing each call on. The harness plays the loader with a fake runtime under the layer.
const session = spawnSync(harness, ['--session', dll], { encoding: 'utf8', timeout: 30_000 })
if (session.status !== 0) {
  console.log((session.stdout ?? '').trim())
  fail(`The layer's VR session wrappers don't work (exit ${session.status}).`)
}
console.log(
  '  ok    the layer follows the VR session (start and end wrapped, everything else untouched)',
)
console.log(`✔ ${dll}`)
