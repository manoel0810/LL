# LL (Larp Launcher) — Features & Roadmap

## 1. Core Feature Matrix

### A. Smart Hardware Preset Engine
- Probes GPU vendor/architecture (`AMD RX 6000 / 7000 / 9000`, `NVIDIA RTX 2000–5000`, `Intel Arc`), VRAM capacity, system RAM, Windows page file size, and OS platform.
- Automatically selects optimal baseline settings:
  - **12 GB+ VRAM** → `Xbox Series X` profile (full texture streaming budget).
  - **8–10 GB VRAM** → `Xbox Series S` profile (lower stream budget, prevents blue-screen map/pause stalls).
  - **RAM + Page File < 11 GB** → Proactive preflight warning before launch to avoid `"memory allocation failed"` crashes.
  - **Unsupported GPUs** (e.g., RX 5000 / Vega / GTX 10-series lacking mesh shaders) → Clear preflight blocker explaining the hardware requirement.
  - **Vendor-aware defaults**: Enables `Anti-Lag 2` options for AMD, `nv-profile` shader heap helper for NVIDIA, `XeSS` defaults, and hides options irrelevant to the user's GPU.

### B. Dual Updater with Changelogs & Safe `data/` Preservation
- **Larp Runtime Updater** (`iceboerg00/larp-amd` releases, plus configurable custom/fork channel):
  - Fetches GitHub Release notes, asset sizes, and release dates.
  - Renders structured **Changelogs** with highlighted badges for **"Shader Recompile Required"**, **"Breaking Config Change"**, and **"AMD / NVIDIA Fix"**.
  - Downloads `.zip` archives with streaming progress (MB/s, ETA) and verifies integrity via SHA-256 when provided.
  - Installs into isolated `runtimes/larp/<tag>/` folders and safely preserves/migrates user `data/` (saves and settings) without overwriting user files.
  - Keeps previous installed versions available for **1-Click Rollback**.
- **Launcher Self-Updater** (`manoel0810/LL` releases):
  - Checks for new LL releases asynchronously on startup (or manually), displays release changelog, downloads the OS-specific package (`win-x64`, `osx-arm64`, `linux-x64`, etc.), verifies checksum, and performs an atomic swap + restart.

### C. Visual Configurator & Environment Orchestration
- Typed UI editors backed by `options.ini`, `controls.ini` / `bindings.ini`, `settings.ini`, and `LARP_*` environment variables.
- Live command-line preview showing the exact `larp.exe run ...` invocation and environment variables that will be passed at launch.
- Profile presets (e.g., *Recommended*, *Maximum Quality*, *8 GB VRAM Safe*, *Low Latency*) with 1-click **Reset to Defaults**.

### D. Diagnostics, Crash Advisor & Log Bundler
- Automatic post-exit inspection when `larp.exe` returns a non-zero exit code:
  - `-2005270523` (`DXGI_ERROR_DEVICE_REMOVED`) → Suggests enabling GPU crash data collection and inspecting recent shader overrides.
  - `-1073741819` (`ACCESS_VIOLATION` in `amdxc64.dll` on older builds) → Advises updating `larp-amd` or setting wave width / compile threads.
- **One-Click Sanitized Log Zip**: Runs `larp.exe zip-logs` (or replicates username/home-path redaction for launcher logs) and packages `logs/`, `crashes.log`, and `.ini` files for easy bug reporting.
- **Built-in Security Warning**: Alerts users never to run unverified PowerShell/shell snippets (`irm`/`iex`) posted in third-party comments.

### E. Cross-Platform Experience
- Compiles and runs natively on Windows, macOS, and Linux.
- On macOS and Linux, all UI, changelog browsing, config editing, hardware inspection, and update management work natively; launching `larp.exe` can target a user-configured Wine/Proton/CrossOver executable or run in Config-Only preparation mode.

### F. Extensible Multi-Language Support (i18n)
- Ships with **Português - Brasil (`pt-BR`)** as the initial supported baseline language (`locales/pt-BR.json`).
- Discovers `locales/<bcp47>.json` files dynamically at startup from both bundled and user-override directories, enabling new languages to be added gradually **without modifying or recompiling source code**.
- Supports partial translations via deterministic fallback (`exact -> prefix -> pt-BR`) and instant live language switching in Settings. See [`docs/LOCALIZATION.md`](LOCALIZATION.md).

---

## 2. Development Roadmap

### Phase 0 — Foundation, Standards & Governance *(Completed)*
- [x] Define 3-layer clean modular architecture (`docs/ARCHITECTURE.md`)
- [x] Define PortWatch VI-inspired Design System & exact color tokens (`docs/DESIGN_SYSTEM.md`)
- [x] Document `iceboerg00/larp-amd` CLI, INI, and `LARP_*` integration (`docs/LARP_INTEGRATION.md`)
- [x] Establish coding standards (`docs/CODING_STANDARDS.md`) and explicit AI rules (`AGENTS.md`, `CLAUDE.md`, `.antigravity/`, `.cursor/`, `.github/`)
- [x] Configure automated cross-platform PR CI workflow (`.github/workflows/ci.yml`, `docs/CI_CD.md`)
- [x] Initialize public GitHub repository `manoel0810/LL` under `GPL-3.0-or-later`

### Phase 1 — Solution Scaffold & Core Domain (`LL.Core` + `LL.Tests`) *(Completed)*
- [x] Create `LL.slnx`, `Directory.Build.props`, `Directory.Packages.props` (`net10.0`)
- [x] Ship initial supported language baseline `locales/pt-BR.json` (`Português - Brasil`)
- [x] Implement `Result<T>`, `HardwareProfile`, `LaunchProfile`, `LarpReleaseInfo`
- [x] Implement `IniParser` (comment-preserving), `LarpConfigMapper`, `ChangelogParser`, `SmartPresetEngine`, `CrashAdvisor`, and `LocalizationResolver` (`ILocalizationService`)
- [x] Achieve 90%+ unit test coverage on `LL.Core` with `xUnit` (32/32 tests passing, 91.61% line coverage)

### Phase 2 — Infrastructure & Dual Updater (`LL.Infrastructure`) *(Completed)*
- [x] Implement cross-platform `HardwareDetector` (Windows CIM/Registry VRAM, macOS `system_profiler`, Linux `lspci`/sysfs/`/proc/meminfo`)
- [x] Implement `GitHubReleaseClient` + `Sha256Verifier` + `LarpRuntimeManager` (versioned installs + isolated `data/` preservation + 1-click rollback)
- [x] Implement `SelfUpdateService` (platform asset matching + SHA-256 verification + atomic staging)
- [x] Apply staged self-updates: "Reiniciar e instalar" hands off to a detached helper that swaps files after LL exits and relaunches it
- [x] Implement `LarpProcessRunner`, `LogBundler` (username/path redaction), `FileConfigSerializer`, `PlatformShell`, and `JsonLocaleLoader`

### Phase 3 — Avalonia UI & Design System (`LL.App`) *(Completed)*
- [x] Implement `Tokens.axaml` (Dark/Light `ThemeDictionaries`), bundled `Inter` font stack, and shared control styles (including styled expanded `ComboBox` popups)
- [x] Implement reactive `{loc:Tr ...}` / `Loc` localization binding over the bundled `locales/pt-BR.json` baseline (and any additional community `locales/<bcp47>.json` catalogs)
- [x] Build collapsible SPA Navigation Shell + **Play** (title hero with one readiness state and one Play button, optional *Seus títulos* cover strip, setup card for runtime / title / recommended profile, compact "Seu PC" card, collapsible output, saves and advanced command line), **Graphics**, **Controls**, **Updates & Changelogs** (auto-fetch + native Markdown block renderer), **Diagnostics**, and **Settings** views
- [x] Add header `v0.1.0` launcher version badge, instant Dark/Light theme switcher, clickable Notifications drawer, persisted user preferences (`UserSettings`), and custom geometric multi-platform `.ico`/`.png`/`.icns` icon
- [x] Wire `CommunityToolkit.Mvvm` ViewModels with reactive preflight checks and live command preview
- [x] Optional first-run setup wizard (`FirstRunWizardViewModel` + `FirstRunWizardPolicy`): game folder → `larp` release (latest stable suggested, installed ones just activated) → hardware-based recommended settings; dismissible at any step and reopenable from Settings

### Phase 4 — Cross-Platform CI/CD & Packaging *(Completed)*
- [x] Add automated PR build & governance workflow across `windows-latest`, `macos-latest`, and `ubuntu-latest` (`.github/workflows/ci.yml`, [`docs/CI_CD.md`](CI_CD.md))
- [x] Add `release` branch workflow (`release.yml`) with a version gate (blocks unchanged `<Version>`), self-contained builds for `win-x64`/`win-arm64`/`linux-x64`/`linux-arm64` (macOS publishing disabled) with `.sha256` manifests for LL self-updates, and an auto-generated Conventional-Commit changelog on the GitHub Release

### Phase 5 — Multi-Runtime Support (`larpcity/larp` & Extensible Runtime Catalog) *(Completed)*
See [`docs/MULTI_RUNTIME_EVOLUTION_PLAN.md`](MULTI_RUNTIME_EVOLUTION_PLAN.md) for the full backend and frontend design specification:
- [x] **M1** — Introduce declarative `runtimes-catalog/<id>.json` manifests (bundled `larp-amd` + `larpcity`), `RuntimeCatalog` (user override merge, hardware-based channel recommendation, local folder detection), family-based `IRuntimeAdapter` abstractions, tri-state changelog analysis and backward-compatible model evolution in `LL.Core`
- [x] **M2** — Load the catalog from disk (bundled + `<Workspace>/runtimes-catalog/`), per-runtime install folders and shader caches, mandatory cross-checked SHA-256 (GitHub digest, `SHA256SUMS.txt`, release-notes tables), FULL and UPDATE installs that keep user files, runtime detection when importing local folders
- [x] **M3** — Launch through each runtime's adapter: `larp-amd` unchanged, LarpCity passes only what the user changed (its `LARP_*` override the in-game F10 menu), `--card-budget` / `--lang`, `user.env`, LarpCity presets (Series X from 16 GB) and crash advice from its troubleshooting guide
- [x] **M4** — Multi-runtime screens: runtime/channel/RC pickers with FULL/UPDATE and tri-state cache notices in Updates, runtime/channel pills on installations, capability-gated Graphics/Controls with manifest `extraOptions`, one profile per runtime, hardware × runtime warning, wizard runtime recommendation, Settings runtime catalog card, translated combo labels
- [x] Add first-class support for [`larpcity/larp`](https://git.larpcity.xyz/larpcity/larp) (its own Forgejo server since 2026-12-10) channels (`windows-nvidia`, `windows-amd`, `windows-arc`, `linux-proton`), `FULL` vs incremental `UPDATE` packages, `SHA256SUMS.txt` verification, and tri-state (`NONE`/`PARTIAL`/`FULL`) shader cache notices
- [x] Isolate `cache/<runtimeId>/` per runtime while preserving shared `data/` saves and migrating legacy `runtimes/larp/<tag>/` installs seamlessly
- [x] Add multi-runtime selectors, channel/RC filters, capability-gated graphics/controls, and declarative `extraOptions[]` rendering in `LL.App` without hardcoding fork logic into views
- [x] **LarpCity Neo (experimental)** — `larpcity-neo` runtime from `git.larpcity.xyz/larpcity/larpcity-neo` (Windows NVIDIA/AMD, FULL only), marked *Experimental* and never recommended
- [x] **VODKA (experimental)**: the `vodka` runtime from `github.com/skuza-oss/vodka` (Windows NVIDIA, `vodka-win64.zip` + `SHA256SUMS.txt`). Its own `scripts/get-runtimes.ps1` finishes the install (Agility SDK, DLSS, FSR, XeSS, SDL3), and the MFG Unlocker is passed as a DLL path.
- [x] **Runtime options (larp-amd 4.7+)** — the options a runtime's own launcher declares (`launcher-options.json`: game settings, `options.ini`, mouse/keyboard keys, start switches; 164 in 4.7) on their own page, for the GPU they are for, with search, idle reasons and autosave to the files the runtime reads; options LL already has are not repeated. Also: `options.ini` translation updated to 4.6.1/4.7 defaults and keys
- [x] **Anonymous error reports** — opt-in Sentry reports (asked once, Settings → Privacy switch and "what is sent" preview): LL's unhandled errors and runtime crashes with exit code and diagnosis, sanitized of user names, paths and e-mails; off stops sending and deletes the queue
- [x] **VIctory Bogdy (experimental)**: the `victory-bogdy` runtime from `git.victorybogdy.com/victory-bogdy/victory-bogdy` (Forgejo, Windows AMD and NVIDIA, engine tags `vX.Y.Z` only). Its zip comes in numbered parts that LL joins and verifies against `SHA256SUMS.txt`, and it starts through its own `scripts/PLAY_AMD.ps1` in PowerShell 7 with LL's game, saves, cache and log folders.
- [x] **MiniXS (experimental)**: the `minixs` runtime from `github.com/Androtim/MiniXS` (LarpCity family, Windows NVIDIA and AMD, a bare `MiniXS.exe` + `MiniXS.exe.sha256`). LL installs the program itself and runs its own `get-d3d12` for the Agility SDK.
- [x] **Shared saves** — every runtime and local folder plays with the same `data/` (local saves copied in once); shader caches stay per runtime (runtimes can't reuse each other's); installation pickers show disk usage instead of paths: the runtime and, beside it, the shader cache it plays with
- [x] **M1.5** — Ship English as the second official language (`locales/en-US.json` with 100% key parity to `pt-BR`, enforced by a governance test)
- [x] **M5** — Visual validation across Dark/Light themes and multi-runtime screens (`Play`, `Updates`, `Graphics`, `Controls` with DualSense trigger strength, `Settings` catalog), fix startup-order option cache invalidation in ViewModels, disable macOS release publishing, and final doc-sync
