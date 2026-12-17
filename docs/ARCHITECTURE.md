# LL (Larp Launcher) — Architecture Specification

## 1. High-Level Goals

**LL (Larp Launcher)** is a cross-platform .NET desktop launcher, smart configurator, and dual updater for the **`larp` Xbox Series X|S compatibility layer** ([iceboerg00/larp-amd](https://github.com/iceboerg00/larp-amd)).

Its architecture prioritizes four non-negotiable properties:

1. **Simple Maintenance**: A clean, shallow 3-layer modular solution (`LL.Core`, `LL.Infrastructure`, `LL.App`) with zero hidden magic, zero reflection-heavy frameworks, and zero circular dependencies.
2. **Strict Layer Boundaries**: Business rules, smart preset heuristics, INI parsing, and update manifests live exclusively in `LL.Core` with zero UI, OS, or HTTP framework dependencies.
3. **True Cross-Platform Compilation**: Built on **.NET 10 LTS** (`net10.0`) and **Avalonia UI 11.x**, compiling and running natively on **Windows (`win-x64`, `win-arm64`)**, **macOS (`osx-arm64`, `osx-x64`)**, and **Linux (`linux-x64`, `linux-arm64`)**.
4. **Non-Destructive Runtime Management**: Versioned runtime folders (legacy `runtimes/larp/<tag>/`, multi-runtime `runtimes/<runtime>/[<channel>/]<tag>/`) keep user saves and settings (`data/`) isolated so updates and 1-click rollbacks never clobber user state; shader caches are per runtime (`cache/<runtime>/`).

---

## 2. Solution & Project Layout

```text
LL/
├── LL.slnx                          # Solution file
├── Directory.Build.props            # Shared TFM (net10.0), Nullable, ImplicitUsings, Analyzers
├── Directory.Packages.props         # Central Package Management (CPM)
├── src/
│   ├── LL.Core/                     # Pure domain models, Result<T>, presets, INI/changelog parsers, interfaces
│   ├── LL.Infrastructure/           # GitHub Releases API, SHA-256 downloads, OS hardware detection, process/shell adapters
│   └── LL.App/                      # Avalonia UI views, ViewModels, DI composition root, Design System theme tokens
├── tests/
│   └── LL.Tests/                    # xUnit + NSubstitute unit and integration tests
├── locales/                         # External UTF-8 JSON language catalogs (pt-BR.json baseline + en-US.json, both complete)
├── runtimes-catalog/                # Bundled runtime manifests (larp-amd.json, larpcity.json); users add forks in <Workspace>/runtimes-catalog/
├── docs/                            # Canonical documentation (this directory)
├── AGENTS.md                        # Canonical AI agent handbook
├── CLAUDE.md                        # Claude / Claude Code rules
├── .antigravity/rules/              # Antigravity workspace rules
├── .cursor/rules/                   # Cursor workspace rules
└── .github/copilot-instructions.md  # GitHub Copilot workspace instructions
```

---

## 3. Dependency Rules & Layer Diagram

Dependencies strictly flow downward toward `LL.Core`. Reverse references are forbidden.

```mermaid
flowchart TD
    App["LL.App (Avalonia UI + ViewModels + DI)"] --> Infra["LL.Infrastructure (OS, HTTP, IO, Process)"]
    App --> Core["LL.Core (Models, Presets, Parsers, Contracts)"]
    Infra --> Core
    Tests["LL.Tests (xUnit + NSubstitute)"] --> Core
    Tests --> Infra
    Tests --> App
```

### Layer Responsibilities

| Layer | Allowed Dependencies | Responsibilities | Forbidden |
|---|---|---|---|
| `LL.Core` | .NET BCL only (no NuGet UI/HTTP/OS packages) | Domain entities, `Result<T>`, `HardwareProfile`, `SmartPresetEngine`, `FirstRunWizardPolicy`, runtime catalog (`RuntimeManifestParser`, `RuntimeCatalog`, `RuntimeChangelogAnalyzer`, `IRuntimeAdapter` family adapters — see [`MULTI_RUNTIME_EVOLUTION_PLAN.md`](MULTI_RUNTIME_EVOLUTION_PLAN.md)), `LarpConfigMapper`, `IniParser`, `ChangelogParser`, `CrashAdvisor`, `LocalizationResolver`, service interfaces | `Avalonia`, `HttpClient`, `System.Diagnostics.Process`, `Microsoft.Win32`, `File.*` direct I/O |
| `LL.Infrastructure` | `LL.Core`, `System.Net.Http`, OS-specific APIs behind `#if` or runtime OS guards | GitHub Releases client, streaming download + SHA-256 verifier, atomic file swaps, hardware detection (`DXGI`/`WMI` on Win, `system_profiler` on macOS, `lspci`/`vulkaninfo`/`/proc/meminfo` on Linux), process runner, zip bundler | Direct references to Avalonia controls or ViewModels |
| `LL.App` | `LL.Core`, `LL.Infrastructure`, `Avalonia`, `CommunityToolkit.Mvvm`, `Microsoft.Extensions.DependencyInjection` | Views (`.axaml`), ViewModels, navigation shell, theme switcher, localized strings, DI registration | Business rules in code-behind, hardcoded hex colors, direct `HttpClient` or raw OS calls in ViewModels |

---

## 4. Core Service Abstractions (`LL.Core.Abstractions`)

All cross-boundary capabilities are modeled as small, single-purpose interfaces in `LL.Core`:

| Interface | Responsibility |
|---|---|
| `IHardwareDetector` | Probes host OS, CPU, system RAM, page/swap size, and GPU vendor/model/VRAM/PCI ID/driver version. |
| `ISmartPresetEngine` | Maps a `HardwareProfile` + target title capabilities to a recommended `LaunchProfile` (Series X vs. Series S, stream budget, upscaler, frame generation, Anti-Lag 2, AMD workarounds). |
| `IConfigSerializer` | Reads and writes `options.ini`, `controls.ini` / `bindings.ini`, and `settings.ini` cleanly while preserving unknown keys and comments. |
| `IUserSettingsStore` | Persists user launcher preferences (`ThemeModePreference`, `LocaleCode`, `GameExecutablePath`, `CompatibilityWrapperPath`, `LaunchProfile`) across restarts. |
| `ILarpRuntimeManager` | Manages versioned runtime directories (`runtimes/larp/<tag>/` and `runtimes/<runtime>/[<channel>/]<tag>/` with `ll-runtime.json`), user-selected external folders (runtime detected on import), active version pointer, `data/` symlink/copy preservation, 1-click rollback, the startup prune of vanished/invalid installations (`PruneMissingInstallationsAsync`), and deletion with optional `data/` removal (`DeleteInstallationAsync`, Recycle Bin on Windows). |
| `ILarpUpdateService` | Queries GitHub Releases for `iceboerg00/larp-amd` (legacy tag-only overloads) or any catalog runtime's repository, parses changelogs and shader-recompile notices, verifies SHA-256 checksums (GitHub asset digest, `SHA256SUMS[.txt]`, release-notes tables; mandatory and cross-checked for runtime-aware installs), and installs FULL packages or UPDATE packages over a base installation. |
| `IRuntimeAdapter` | One per runtime family (`LarpAmdRuntimeAdapter`, `LarpCityRuntimeAdapter`, `GenericLarpRuntimeAdapter`, chosen by `RuntimeAdapterRegistry`): picks release assets, reads changelogs, builds the `larp.exe` invocation (`RuntimeLaunchPlanner`, capability-gated `--card-budget` / `--lang` / manifest `extraOptions`), recommends a hardware preset and explains crashes (`LarpCityGuidance` for LarpCity). Pure `LL.Core`; `LauncherStateStore` resolves the active installation's runtime and asks its adapter. |
| Multi-runtime UI (M4) | `LauncherStateStore` keeps one `LaunchProfile` per runtime (`UserSettings.ProfilesByRuntime`), the catalog snapshot and per-runtime Updates choices (channel, RC). View models read capabilities from the active runtime's manifest: `UpdatesViewModel` (runtime → channel → release, FULL/UPDATE, tri-state cache), `GraphicsViewModel` / `ControlsViewModel` (capability-gated fields, rows hidden for variables in manifest `unreadEnvironment` via `RuntimeManifest.Reads`, `ExtraOptionItem` for manifest `extraOptions`), `SettingsViewModel` (catalog card), `FirstRunWizardViewModel` (`RuntimeCatalog.RecommendRuntimes`). Shared UI records live in `ViewModels/RuntimeChoices.cs` and `RuntimeOptionItems.cs`. |
| Experimental runtimes & shared saves | Manifest `"experimental": true` (LarpCity Neo) puts a runtime last in `RuntimeCatalog`, keeps it out of `DefaultRuntime` and never highlights it in `RecommendRuntimes`. Saves are shared by every installation: managed runtimes and local folders all get `WorkspacePaths.DataDirectory` as `LARP_DATA_DIR` (a local folder keeps its own `options.ini`, `cache/` and `logs/`). While that folder has no saves, `ILarpRuntimeManager.AdoptLocalSavesAsync` (Play startup and every launch) copies the newest local folder `data/` (minus `cache/`) into it through a `data.adopting` staging folder; local folders are never modified. The shader cache stays per runtime (`cache/<runtime>/`, or a local folder's own `cache/`): an option to share it was removed because larp-amd, LarpCity and Neo translate shaders differently, and LarpCity empties a DirectStorage store written by another runtime (`dstorage store: new (another decoder, format or none before) … emptied_mb`). `GetInstallationDiskUsageAsync` measures each installation for the pickers as `InstallationDiskUsage`: the program and the shader cache it plays with. A managed installation counts its runtime's shared `cache/<runtime>/` (the same value on every version of that runtime); a local folder counts its own `cache/`, left out of the program size. Play and Updates show both (`runtime.shader_cache_size`, hidden while the cache is empty). |
| Startup splash | `App.OnFrameworkInitializationCompleted` builds the service provider. `App.PrepareSplashAsync` then loads `locales/*.json` and applies the saved language and theme, so the splash never shows `[missing:…]` keys, and `Views/SplashWindow` (`SplashViewModel`: version tag) opens as the first main window. Then, at `DispatcherPriority.Background` (after the splash has painted), it builds `MainWindow` and runs `MainWindowViewModel.InitializeAsync`. The main window replaces the splash when that finishes or after 6 s, whichever comes first, so theme, language and installations are ready when it appears and a slow news feed never holds the splash. |
| Configuration per installation | `Core/Runtimes/RuntimeConfigIsolation.cs` (title files, option files, owner marker `RuntimeConfigOwner`, `NeedsTakingBack`) and `Infrastructure/Runtimes/RuntimeConfigStore` (`IRuntimeConfigStore`): `WorkspacePaths.GetInstallationConfigDirectory` gives `config/<runtime>/[<channel>/]<tag>/` (local folders `config/local/<folder>-<hash>/`); managed `OptionsIniPath` points there. `EnsureAsync` (on `ApplyInstallationAsync`, the options page and each launch) seeds a missing file from the newest copy of the same runtime, the first time from the shared `data/` (kept in `config/_before-isolation/`). `LarpProcessRunner` calls `SwapInAsync` before the process and `SwapOutAsync` after it (in `finally`) so `data/7952987A/settings.ini` / `title-values.ini` are the running installation's; SHA-256 hashes in `data/.ll-config-owner.json` take back a session LL never saw end and never overwrite an edit made in LL. All calls are serialized by one gate. |
| Runtime-declared options | `Core/Runtimes/RuntimeOptionsManifest.cs`: `RuntimeOptionsManifestParser` (the runtime's `bin/launcher-options.json`, larp-amd 4.7+), `RuntimeOptionRules` (defaults, validation, `needs`, card filters), `RuntimeOptionFiles` (key replaced where it stands, new `settings.ini` keys under `[picture]`, `launcher.ini` with its console line), `RuntimeLauncherSwitches` (`launcher.ini` → `LARP_*` as `launch2.ps1`), `RuntimeOptionOverrides` (what LL already sets). `Infrastructure/Runtimes/RuntimeOptionsStore` (`IRuntimeOptionsStore`) reads and writes the installation's own `7952987A/settings.ini`, `options.ini`, and `controls.ini` / `launcher.ini` beside it; `LarpProcessRunner` applies `launcher.ini` and `LARP_CONTROLS_INI` for runtimes that declare them. `App/ViewModels/RuntimeOptionsViewModel` (page *Opções do runtime*, `LauncherSection.RuntimeOptions`): tabs, search across tabs, one row item per option shared by the tabs it sits on, autosave after 350 ms, files read again each time the page opens (F10 writes `settings.ini` while the game runs); state events are marshalled to the UI thread and loads are serialized. |
| Anonymous error reports | `Core/Diagnostics/ErrorReporting.cs`: `IErrorReporter`, `ErrorReportContext` (`From` builds it from the hardware and the active installation; a local folder's version is only `local`), `RuntimeExitReport`, `ErrorReportSanitizer` (home → `<HOME>`, user name → `<USER>`, other absolute paths → `<PATH>/file`, quoted paths with spaces whole, e-mails → `<EMAIL>`) and `ErrorReportPreview`. `Infrastructure/Diagnostics/SentryErrorReporter` (package `Sentry`, Infrastructure only) starts the SDK only once enabled: `SendDefaultPii` off, no sessions, no breadcrumbs, empty server name, offline queue in `<workspace>/error-reports/`; `Scrub` runs in `BeforeSend` (no server/device/user, sanitized message, exception values and frame paths) and drops every event while disabled. Turning reports off closes the SDK and deletes the queue. `App/Services/ErrorReportingCoordinator` follows `LauncherStateStore.ErrorReportsEnabled` (`UserSettings.ErrorReportsEnabled`, null until answered, nothing sent before), updates the context on installation/hardware changes and reports `LastCrashAdvice` as a runtime exit (exit code + advice code, fingerprinted by runtime/advice/code). `App` reports `Dispatcher.UIThread.UnhandledException`; the SDK catches other threads and unobserved tasks. The one-time question is `MainWindowViewModel.ShowErrorReportsPrompt` (after settings load, never over the wizard). Tests never start the SDK. |
| Package executables & setup step | `LarpRuntimeManager` finds a package's program from `bin/larp.exe` plus every catalog `packageLayout.executableRelativePaths` (VODKA: `vodka.exe` at the root; MiniXS: `MiniXS.exe`, its whole package), refreshed from the catalog at each async entry point. `packageLayout.setup` (`RuntimeSetupStep`: a `.ps1` inside the package or one of the layout's own `executableRelativePaths`, plain-token arguments where exactly `{installDir}` becomes the installation folder, `completedWhenFilesExist`) is run by `Infrastructure/Updates/RuntimePackageSetup` with the installation as working folder: a script in Windows PowerShell, a program directly (`RunsProgram`; MiniXS: `MiniXS.exe get-d3d12`). It runs after a managed install, before activation; a failure deletes the new folder (`runtime.setup_failed`). It runs again before a launch while a completion file is missing. The script's output lines become the Updates status (`RuntimeInstallRequest.SetupOutput`, key `updates.status_setup`), and a failure reports PowerShell's first error line (a program's last one). A package asset may be a `.zip` or a bare `.exe` (`LarpUpdateService.UnpackPackage`: a plain file name, laid out as the folder's one file after its SHA-256 is verified). Capability `mfgUnlockerTakesDllPath` makes `RuntimeLaunchPlanner.ApplyMfgUnlockerPath` turn LL's `LARP_MFG_UNLOCKER=0/1` into the DLL path (`mfg/MFGUnlocker.dll` or the user's own) or drop it. |
| Split packages & start scripts | A channel whose `fullAssetPattern` matches a first part (`<name>.001`) gets every numbered part of `<name>` (`SplitArchiveParts`, `.001` up without a gap): `RuntimeAssetSelection.Package` describes the joined file (name, total size) and `Parts` lists the downloads in order. `LarpUpdateService` downloads each part, appends it to the joined file (progress weighted by size) and verifies the joined file's SHA-256 (VIctory Bogdy: `SHA256SUMS.txt` names the joined zip). `packageLayout.launch` (`RuntimeLaunchScript`: a `.ps1` inside the package, `shell` `pwsh` (default) or `powershell`, plain-token arguments where `{gameDir}`, `{dataDir}`, `{cacheDir}`, `{logsDir}` and `{installDir}` become LL's folders) makes `LarpProcessRunner` start the package's own script instead of its program: `PowerShellLocator` finds `pwsh.exe` (PATH, `%ProgramFiles%\PowerShell\7`, the Store alias; `runner.pwsh_missing` → `play.status_pwsh_missing`), `RuntimeScriptLaunchPlanner` builds `-NoProfile -ExecutionPolicy Bypass -File <script> …`, and the installation is the working folder. Windows only (`runner.script_launch_unsupported`). Such a runtime reads none of LL's `LARP_*` settings, so `RuntimeBadge.UsesOwnSettings` shows `settings_context.own_settings_note` on Graphics and Controls. |
| `IRuntimeCatalogService` | `JsonRuntimeCatalogService`: loads `<AppDir>/runtimes-catalog/*.json` merged with `<Workspace>/runtimes-catalog/*.json` (same id replaces), caches it, reports skipped files (`RuntimeCatalogIssue`) and reloads on demand. |
| `IGitHubReleaseClient` | `GitHubReleaseClient` (singleton): anonymous GitHub REST calls (60 per hour per IP). Successful release lists are cached per repository for 10 minutes, shared by Play, Updates and the self-updater. When `/releases` answers `[]` (seen on `larpcity/larp` while its releases still resolve one by one), it reads `/tags` and `/releases/tags/{tag}` for the newest 24 tags plus `/releases/latest`, skipping tags without a release. A spent quota is reported as `github.rate_limited`, which the UI translates. `FetchForgejoReleasesAsync` reads a Forgejo/Gitea server (`<baseUrl>/api/v1/repos/<owner>/<repo>/releases`, 50 per page, up to 2 pages, same cache); `LarpUpdateService` picks it when the runtime's manifest says `"source": { "kind": "forgejo", "baseUrl": "https://…" }` (LarpCity: `git.larpcity.xyz`). |
| `ISelfUpdateService` | Queries GitHub Releases for `manoel0810/LL`; `StageUpdateAsync` downloads the platform zip, requires and verifies its SHA-256, and unpacks it under `staging/self-update/<tag>/`; `LaunchInstaller` checks the payload contains the running executable and the install folder is writable, then starts a detached helper (`apply-update.ps1` via robocopy on Windows, `apply-update.sh` elsewhere) that waits for LL's PID to exit, copies the build over the install folder, logs to `logs/self-update.log`, and relaunches LL. The app then shuts down through `IAppShutdown`. Only a published (self-contained) LL updates itself: `EnsurePublishedBuild` refuses with `self_update.dev_build` (shown as `updates.self_dev_build`) when the install folder's `LL.App.runtimeconfig.json` lacks `includedFrameworks`, i.e. a `dotnet build` output. Copying a self-contained release over it left `hostfxr.dll`/`coreclr.dll` beside a framework-dependent build, and the apphost then asked to install .NET. |
| `IWorkspaceResetService` | *Settings → Redefinir o LL*: backs the saves up (`SaveBackupKind.BeforeReset`, `-auto.zip`), writes `.ll-reset-pending.json` (requesting process id) in the workspace, starts a new LL and shuts down (`Program.Main` then calls `Environment.Exit`, so no background thread keeps the old process and its files alive). The new LL runs `WorkspaceResetService.RunPending` on the splash (`App.StartAsync`, `Task.Run`, `IProgress<WorkspaceResetProgress>`) before any service but localization and user settings is resolved: it waits for the old process (only if that id is still an LL), moves what goes into `.ll-reset-trash/` (one rename per folder) and empties it one syscall per entry with progress every 100 ms (about 10 s for 90 000 files), then opens the main window. The marker stays until the end, so a reset cut short finishes at the next start. It removes everything that `LL.Core.Maintenance.WorkspaceReset.Decide` does not keep (kept: `backups/`, and `saves/` + `storage/` of each title folder in `data/` and the legacy `data-runtimes/<runtime>/`), never follows links, refuses a drive root or a folder holding LL itself, deletes the marker even on partial failure (no reset loop) and writes `logs/reset.log`. Local runtime folders outside the workspace are never touched. |
| `ISaveBackupService` | Zips / restores the game saves under `LARP_DATA_DIR` (`ZipSaveBackupService`, manifest + staged extraction; selection rules in `LL.Core.Saves.SaveBackupPolicy`). |
| `IFileHasher` | Streams a file through SHA-256 (`Sha256FileHasher`); Play uses it to compare the title executable against `TitleExecutableIntegrity.KnownSha256` (pure rule in `LL.Core.Security`). |
| `ILarpProcessRunner` | Resolves CLI flags and `LARP_*` environment variables, launches `larp.exe` like upstream `launch.ps1` (native on Windows, optional Wine/Proton/CrossOver wrapper on Linux/macOS), writes `logs/play.log`, reports the PID (`processStarted`) and live output lines (`outputLog`), offers a graceful close (`RequestCloseAsync`: `WM_CLOSE` / `SIGTERM`), and returns a `LarpRunOutcome` (exit code, log path, last error line). |
| `ICrashAdvisor` | Inspects `crashes.log`, runtime logs, and exit codes (e.g., `-2005270523`, `-1073741819`) to surface actionable, one-click remediations. |
| `ILogBundler` | Aggregates sanitized logs and `.ini` files (stripping host usernames and home directory paths) into a shareable `.zip` report. |
| `IPlatformShell` | Abstracts file/folder pickers, opening URLs, revealing paths in Explorer/Finder/xdg-open, and reading/setting OS theme preference. |
| `ILocaleLoader` | Discovers and parses bundled and user-override `locales/*.json` catalogs without code changes. |
| `ILocalizationService` | Resolves localized strings with deterministic fallback (`exact -> prefix -> pt-BR`) and notifies UI bindings on live language switches. |

---

## 5. Cross-Platform Execution Strategy

`larp.exe` itself targets Windows D3D12 (`win-x64`). **LL** is designed so the full launcher codebase compiles, runs tests, and presents a native desktop experience on **Windows, macOS, and Linux**:

| Capability | Windows (`win-x64`/`arm64`) | macOS (`osx-arm64`/`x64`) | Linux (`linux-x64`/`arm64`) |
|---|---|---|---|
| **Launcher UI & Navigation** | Native Avalonia | Native Avalonia | Native Avalonia |
| **Hardware Detection** | DXGI / WMI (`GPU`, `VRAM`, `Driver`, `RAM`, `Pagefile`) | `system_profiler` / `sysctl` | `vulkaninfo` / `lspci` / `/sys/class/drm` / `/proc/meminfo` |
| **Larp & Self Updates + Changelogs** | Full | Full | Full |
| **Config & Smart Preset Editing** | Full | Full | Full |
| **Game Execution (`larp.exe`)** | Native execution | Optional external compatibility wrapper (CrossOver/Whisky/Wine) or Config-Only mode with clear status badge | Optional Wine/Proton runner path or Config-Only mode with clear status badge |

Non-Windows hosts **must never** throw `PlatformNotSupportedException` during UI startup, hardware probing, or update checks. Platform differences are isolated inside `LL.Infrastructure` behind `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()` checks and explicit fallback models.

---

## 6. Architecture Decision Records (ADRs)

| ID | Decision | Rationale |
|---|---|---|
| **ADR-001** | **Avalonia UI 11.x** over MAUI / WPF / Electron | Single C# + AXAML codebase compiling natively on Windows, macOS, and Linux without shipping Chromium; fine-grained control over custom gradients, `22px` card radii, and `ThemeDictionaries`. |
| **ADR-002** | **.NET 10 LTS (`net10.0`)** | Long-Term Support target compatible with modern .NET SDKs (10/11+), native AOT/single-file publish readiness, and modern C# language features. |
| **ADR-003** | **3-Layer Clean Modular Architecture** | Keeps `LL.Core` small, fast to test without mocking UI/OS, and trivially understandable for both human contributors and AI coding agents. |
| **ADR-004** | **Versioned Runtimes + Isolated `data/`** | Mirrors `larp-amd`'s update recommendation ("unpack into a new folder and copy `data/` over") automatically, eliminating manual user error and enabling instant rollback. |
| **ADR-005** | **GPL-3.0-or-later License** | Aligns cleanly with `iceboerg00/larp-amd` (`GPL-3.0-or-later`) and preserves open community contributions. |
| **ADR-006** | **Data-Driven External JSON Localization** | External `locales/<bcp47>.json` catalogs (starting with `pt-BR` as initial baseline) allow gradual, partial community translations and zero-code-change language additions with instant live switching and deterministic fallback. |

### UI Framework Evaluation (Why Avalonia UI 11 Beats WPF, .NET MAUI & Electron)

Choosing the right UI framework directly governs LL's performance, cross-platform reach, and visual fidelity to the PortWatch VI aesthetic:

| Criterion | **Avalonia UI 11.x (Selected)** | **WPF (.NET 10)** | **.NET MAUI** | **Electron** |
|---|---|---|---|---|
| **Cross-Platform Desktop** | **Windows, macOS, Linux** (1st-class native support) | Windows only (`net10.0-windows`) | Windows & macOS only (**no official Linux desktop**) | Windows, macOS, Linux |
| **Runtime Memory & Startup** | ~40–70 MB RAM, instant native startup, Native AOT / single-file ready | ~40–60 MB RAM (Windows-only) | Moderate overhead + platform bridge layers | **180–350+ MB idle RAM** (bundled Chromium + Node) |
| **Rendering & Layout Fluidity** | **GPU-accelerated Skia engine**: pixel-identical gradients, `22px` radii, 60/120fps animations on all OSes | DirectX (Windows-only; legacy styling boilerplate for modern rounded cards/blur) | Wraps disparate native widgets (WinUI 3 / Mac Catalyst), causing cross-OS styling drift | Chromium DOM (heavy GPU/memory tax alongside running a D3D12 game) |
| **Maintenance & XAML Ergonomics** | Modern WPF-inspired AXAML + `ThemeDictionaries` + `CommunityToolkit.Mvvm` | Mature XAML, but locked to Windows and legacy `ControlTemplate` verbosity | Dual handler abstraction (WinUI/AppKit) + mobile-first lifecycle complexity | Separate JS/TS + IPC stack disconnected from `.NET` core |

**Verdict**: **Electron** is explicitly rejected for excessive RAM/CPU overhead. **WPF** cannot compile or run on macOS or Linux. **.NET MAUI** lacks official Linux support and introduces inconsistent cross-desktop styling through native wrapper handlers. **Avalonia UI 11.x** gives LL modern WPF-grade XAML/MVVM maintainability, native `.NET 10` performance, and exact PortWatch VI design parity across Windows, macOS, and Linux.
