# LL (Larp Launcher) — CI/CD & PR Automation

LL uses **GitHub Actions** to enforce compilation, deterministic tests, Design System rules, and localization integrity on every Pull Request and push to `main`.

---

## 1. Automated PR & Main Build Workflow (`.github/workflows/ci.yml`)

Every `pull_request` targeting `main` and every `push` to `main` runs two stages automatically, cancelling outdated runs on new pushes to the same PR branch:

```mermaid
flowchart LR
    Trigger["PR / Push to main"] --> Gov["Job 1: governance-and-lint (ubuntu-latest)"]
    Trigger --> Win["Job 2: build-and-test (windows-latest)"]
    Trigger --> Mac["Job 2: build-and-test (macos-latest)"]
    Trigger --> Lin["Job 2: build-and-test (ubuntu-latest)"]
```

### Job 1: `governance-and-lint` (`ubuntu-latest`)
Fast (~15s) policy and static validation gate:
1. **Canonical Docs & AI Rules Integrity**: Ensures `AGENTS.md`, `CLAUDE.md`, `.antigravity/rules/ll-standards.md`, `.cursor/rules/ll-standards.mdc`, `.github/copilot-instructions.md`, and all `docs/*.md` files remain intact.
2. **Localization Catalog Validation**: Parses every `locales/*.json` file as strict UTF-8 JSON and verifies required `_meta` keys (`code`, `nativeName`).
3. **Design Token Guardrail**: Scans `src/LL.App/Views/**/*.axaml` (whenever present) and fails if any hardcoded hex color (`#[0-9A-Fa-f]{6,8}`) appears outside `Tokens.axaml`.

### Job 2: `build-and-test` (Cross-Platform Matrix)
Runs concurrently on **`windows-latest`**, **`macos-latest`**, and **`ubuntu-latest`** using `.NET 10 SDK` (`10.0.x`) and cross-platform `pwsh`:
1. `dotnet restore`
2. `dotnet build -c Release --no-restore -warnaserror` (zero-warning guarantee across all 3 operating systems)
3. `dotnet test -c Release --no-build --logger trx --results-directory TestResults`
4. Uploads `.trx` test reports as workflow artifacts whenever any test fails.

> **Phase 0 Behavior**: While the repository is in Phase 0 (documentation & architecture stage before `LL.slnx` is added in Phase 1), `build-and-test` logs a clear `::notice::` and succeeds cleanly across all 3 OS runners. The moment `LL.slnx` is introduced in a PR, full 3-OS build + test enforcement activates automatically without changing the workflow file.

---

## 2. Recommended Branch Protection Rules (`main`)

In GitHub repository **Settings → Branches → Branch protection rules** for `main`:
- Enable **Require a pull request before merging**.
- Enable **Require status checks to pass before merging** and require:
  - `governance-and-lint`
  - `build-and-test (windows-latest)`
  - `build-and-test (macos-latest)`
  - `build-and-test (ubuntu-latest)`
- Enable **Require branches to be up to date before merging**.

---

## 3. Release Pipeline (`.github/workflows/release.yml`)

Publishing is driven by the **`release` branch**. `<Version>` in `Directory.Build.props` is the single source of truth for the app version, the Git tag (`v<Version>`), and the package names.

```mermaid
flowchart LR
    Push["Push / merge to release"] --> Gate["version-gate"]
    Gate --> CI["ci (reuses ci.yml: governance + 3-OS build/test)"]
    CI --> Pub["publish x6 RIDs (self-contained)"]
    Pub --> Rel["github-release (changelog + assets)"]
```

| Trigger | Jobs that run |
|---|---|
| `pull_request` → `release` | `version-gate` + `ci` only (blocks an unchanged version before merge) |
| `push` → `release` / `workflow_dispatch` | All jobs: gate, CI, publish, GitHub Release |

### Job 1: `version-gate` (`.github/scripts/Get-ReleaseVersion.ps1`)
- Reads `<Version>` (must be valid SemVer, e.g. `0.2.0` or `0.2.0-beta.1`).
- **Fails the pipeline** if tag `v<Version>` already exists or if the version is not strictly greater than the highest published `v*` tag. Every release therefore ships with a bumped version.
- Exposes `version`, `tag`, `previous_tag`, and `prerelease` (SemVer pre-release label present) to later jobs. The gate runs again right before the release is created to guard against races.

### Job 2: `ci`
Calls `ci.yml` via `workflow_call`, so releases get exactly the same governance, `-warnaserror` build, and tests on Windows, macOS, and Linux.

### Job 3: `publish` (`.github/scripts/Publish-LL.ps1`, matrix of 6 RIDs)
`dotnet publish -c Release -r <rid> --self-contained true` (no `.pdb`), packaged as `LL-<version>-<rid>.zip` plus `LL-<version>-<rid>.zip.sha256` (`<sha256>  <file>`). Asset names contain the RID token and a sibling `.sha256`, which is exactly what `SelfUpdateService.MatchPlatformAsset` and its checksum lookup expect.

| RID | Runner | Package contents |
|---|---|---|
| `win-x64`, `win-arm64` | `windows-latest` | `LL-<version>-<rid>/` folder; icon embedded in `LL.App.exe` via `<ApplicationIcon>` |
| `osx-arm64`, `osx-x64` | `macos-latest` | `LL.app` bundle: `Info.plist` stamped with the version (`CFBundleShortVersionString` / `CFBundleVersion`), `ll-icon.icns`, ad-hoc `codesign` (not notarized), zipped with `ditto` |
| `linux-x64`, `linux-arm64` | `ubuntu-latest` | `LL-<version>-<rid>/` folder zipped with `zip -y` (keeps the executable bit) incl. `Packaging/linux/install-desktop.sh` |

### Job 4: `github-release` (`contents: write`)
1. Downloads the 12 assets (6 zips + 6 `.sha256`) and fails if any is missing.
2. Builds the changelog with `.github/scripts/New-ReleaseNotes.ps1`: Conventional Commits since `previous_tag` grouped into *Novidades*, *Correções*, *Desempenho*, *Refatorações*, *Documentação*, *Testes*, and *Manutenção*, with commit links, a downloads section, and a compare link. The body only uses headings, bullets, bold, inline code, and links so LL's in-app Markdown renderer displays it cleanly.
3. `gh release create v<Version> --target <sha>` with the notes and assets; marked `--prerelease` for SemVer pre-release versions, otherwise `--latest`.

### How to Publish a Release
1. Bump `<Version>` in `Directory.Build.props` on `main` (e.g. `0.1.0` → `0.2.0`) and merge it.
2. Open a PR from `main` into `release` (the gate + CI validate it) and merge, or push `main` to `release` directly.
3. The pipeline tags `v<Version>`, uploads the packages, and publishes the release.

To try the scripts locally: `pwsh .github/scripts/Get-ReleaseVersion.ps1`, `pwsh .github/scripts/New-ReleaseNotes.ps1 -Version 0.2.0 -PreviousTag v0.1.0`, `pwsh .github/scripts/Publish-LL.ps1 -Rid win-x64 -Version 0.2.0`.

### Recommended Branch Protection (`release`)
- Require a pull request and the status checks `version-gate`, `ci / governance-and-lint`, and `ci / build-and-test (*)`.
- Restrict who can push to `release`.
