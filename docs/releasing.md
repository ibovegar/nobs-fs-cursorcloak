# Releasing a new version

A release is cut by pushing a version tag. GitHub Actions
([`.github/workflows/release.yml`](../.github/workflows/release.yml)) checks, builds and
publishes the installer. Release artifacts are never built locally.

1. **Pick the version** ([semver](https://semver.org)): `0.2.0` → `0.2.1` for fixes only,
   `0.3.0` for new features. A suffix (`0.3.0-beta.1`) publishes a prerelease.
2. **Update `CHANGELOG.md`:** rename `## [Unreleased]` to `## [<version>] - <YYYY-MM-DD>` and
   add a new, empty `## [Unreleased]` above it. That section becomes the release notes.
3. **Bump `version`** in `package.json` (stamped into the app's About and the installer).
4. **Check locally:** `pnpm release:check; pnpm lint; pnpm typecheck; pnpm build`.
5. **Commit, tag and push:**

   ```powershell
   git commit -am "Release v0.3.0"
   git tag v0.3.0
   git push origin main
   git push origin v0.3.0
   ```

6. **Watch the run:** GitHub → *Actions → Release*. The release *Nobs CursorCloak v0.3.0* gets
   `nobs-fs-cursorcloak_v0.3.0_setup.exe` and the changelog section as its description.

If a check fails in CI: fix on `main`, delete the tag (`git tag -d v0.3.0;
git push origin :refs/tags/v0.3.0`) and tag again. If only the workflow was broken: fix it on
`main`, then *Actions → Release → Run workflow* with the existing tag.

The installer is unsigned, so Windows SmartScreen warns on first run (*More info → Run anyway*).
