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

## 3. Planned Release Pipeline (`release.yml` — Phase 4)

On version tags (`v*.*.*`), a dedicated release workflow will:
1. Run full `build-and-test` across Windows, macOS, and Linux.
2. Publish self-contained binaries for `win-x64`, `win-arm64`, `osx-arm64`, `osx-x64`, `linux-x64`, and `linux-arm64` with native platform icons:
   - **Windows**: `Assets/ll-icon.ico` embedded directly in `LL.App.exe` via `<ApplicationIcon>`.
   - **macOS**: Assembled `LL.app` bundle containing `Packaging/macos/Info.plist` and `Assets/ll-icon.icns` in `Contents/Resources/`, plus runtime Dock icon via Avalonia.
   - **Linux**: Runtime XDG window icon via Avalonia plus `Packaging/linux/ll.desktop`, `install-desktop.sh`, and `Assets/ll-icon-512.png` for desktop launcher integration.
3. Generate `.sha256` checksum files alongside each archive so LL's **Self-Updater** (`ISelfUpdateService`) can verify integrity before applying updates.
