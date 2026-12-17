# LL (Larp Launcher) — `larp-amd` Integration Reference

This document specifies how **LL** interfaces with **[iceboerg00/larp-amd](https://github.com/iceboerg00/larp-amd)** safely, accurately, and without bundling any proprietary assets.

---

## 1. Strict Legal & BYOF Boundary

- **Zero Game Files**: LL never ships, downloads, indexes, links to, or caches any game files, console firmware, encryption keys, or copyrighted assets.
- **Bring Your Own Files (BYOF)**: Users must supply their own locally unpacked game directory (`LARP_GAME_DIR` / browsed folder).
- **Official Source Only**: By default, LL fetches `larp` runtime releases exclusively from the official GitHub Releases API for `iceboerg00/larp-amd` (or an explicitly user-configured repository URL in Settings).
- **Malware Protection**: LL never executes remote PowerShell/bash scripts from issue threads or unverified URLs, and displays a clear notice warning users against `irm` / `iex` scam snippets.

---

## 2. Managed Directory Layout

Instead of asking users to manually extract zip archives and copy `data/` every update, LL maintains a clean, isolated layout under its app data directory (or user-selected library root):

```text
<LL_Workspace>/
├── runtimes-catalog/              # Optional user runtime manifests (forks); override bundled ones by id
├── runtimes/
│   ├── larp/                      # Legacy installs (all larp-amd), still listed and launchable
│   │   ├── v2026.12.06-amd-4.6/   # Extracted release (bin/, locales/, etc.)
│   │   └── v2026.12.06-amd-4.5/   # Previous version kept for 1-click rollback
│   ├── larp-amd/amd-4.6.1/        # Single-channel runtime: runtimes/<runtime>/<tag>/ + ll-runtime.json
│   └── larpcity/windows-amd/v1.3.0/  # Multi-channel runtime: runtimes/<runtime>/<channel>/<tag>/
├── cache/
│   ├── larp-amd/                  # Used only when the legacy data/cache does not exist
│   └── larpcity/                  # LARP_CACHE_DIR for managed LarpCity installs
├── data/                          # Persistent user saves & settings (legacy larp-amd shader cache in data/cache)
│   ├── options.ini
│   ├── controls.ini
│   ├── bindings.ini
│   └── settings.ini
└── logs/                          # Sanitized launcher & runtime crash bundles
```

### Non-Destructive Update & Rollback Flow
1. Download the selected release `.zip` from GitHub Releases into a staging temp folder.
2. Verify the SHA-256 digest. LL reads GitHub's own per-asset `digest` (`sha256:…`, present on every current asset), a `SHA256SUMS` / `SHA256SUMS.txt` / `<asset>.sha256` file, and checksum tables in the release notes (`<hash>  <file>` or `<file>   <HASH>`, as LarpCity publishes them). The legacy tag-only flow verifies when a digest exists; the runtime-aware flow (below) **requires** one and refuses the install when published sources disagree.
3. Extract into `runtimes/larp/<tag>/` (legacy) or `runtimes/<runtime>/[<channel>/]<tag>/` (multi-runtime).
4. Ensure `data/` resides outside the versioned folder (pointed via `LARP_DATA_DIR` or junction/symlinked cleanly into the active runtime directory) so **user saves and `.ini` settings are never overwritten or deleted**. Configuration files are kept per installation in `config/` (see *Configuration per Installation*).
5. Update `active-runtime.json` pointer to `<tag>`. Rollback simply switches this pointer back to a previously installed `<tag>`.

### Multi-Runtime Installs (FULL and UPDATE)
`ILarpUpdateService.InstallReleaseAsync(RuntimeInstallRequest)` installs any catalog runtime (see [`MULTI_RUNTIME_EVOLUTION_PLAN.md`](MULTI_RUNTIME_EVOLUTION_PLAN.md)):
- The runtime's adapter picks exactly one FULL or UPDATE asset for the chosen channel (`runtime.asset_not_found` / `runtime.asset_ambiguous` / `runtime.update_not_offered` otherwise). The SHA-256 is settled **before** downloading: no published digest → `runtime.checksum_missing`; disagreeing sources → `runtime.checksum_conflict`.
- Archives are extracted with the Zip-Slip guard; the package root is the first level (up to two wrapping folders, e.g. LarpCity's `Larp/`) holding a layout executable (`runtime.package_invalid` otherwise).
- **FULL**: the package becomes `runtimes/<runtime>/[<channel>/]<tag>/` (the channel level only for multi-channel runtimes) with an `ll-runtime.json` marker (`runtimeId`, `channelId`, `tag`, `installMode`, package name and SHA-256). Reinstalling the same tag swaps the folder and moves the user files of the old one across.
- **UPDATE** needs a base installation of the same runtime and channel (`runtime.update_base_required` / `_not_found` / `_mismatch`). A managed base is copied to a new versioned folder and the UPDATE laid over it, so the base stays for rollback. A local folder is updated **in place** only with explicit consent (`AllowInPlaceUpdate`, else `runtime.update_in_place_not_confirmed`); every replaced file is backed up first and restored, with added files removed, if anything fails (`runtime.update_in_place_failed`). LL writes no marker into folders it does not own.
- Never overwritten by an UPDATE when they already exist (`RuntimeUpdatePolicy`): `data/`, `cache/`, `mods/`, `mfg/`, `bin/streamline/`, `user.ps1`, `user.env` and the manifest's `userOverrideFile`. Upstream LarpCity replaces `bin/launch.ps1` on update, and LL does the same.
- The new installation is activated; its id (`larpcity/windows-amd/v1.3.0`, `larp-amd/amd-4.6.1`) is what `active-runtime.json` stores. Ids are validated segment by segment, so they cannot leave `runtimes/` or alias the legacy `runtimes/larp/`.

### Shader Cache per Runtime
### Configuration per Installation (`config/`)
Each runtime, and each version of one, may write and read its configuration files its own way, so **only the saves are shared**; configuration belongs to one installation (runtime + version) and is never edited by another (`RuntimeConfigIsolation`, `RuntimeConfigStore`):
- **Folder**: `config/<runtime>/[<channel>/]<tag>/` mirrors the managed installation's folder under `runtimes/` (legacy `config/larp/<tag>/`); a local folder gets `config/local/<folder>-<8 hex of its path>/`. Each holds `installation.json` (id, runtime).
- **`options.ini`, `controls.ini`, `launcher.ini`** of a managed installation live in its config folder (`LocalLarpInstallation.OptionsIniPath`). A local folder keeps them in its own root, as its package does.
- **Title files below `LARP_DATA_DIR`** (`7952987A/settings.ini` — the in-game F10 menu — and `7952987A/title-values.ini`) cannot move, since larp reads them only beside the saves. The installation's copy is put in `data/` right before each session and the file the game left is taken back right after it, whatever the outcome (`SwapInAsync` / `SwapOutAsync` around the process). `data/.ll-config-owner.json` records whose copy is there and each file's SHA-256 as last synced, so a session that never gave its file back (LL closed while the game ran) is taken back before the next session, and an edit made on *Opções do runtime* since is never overwritten by the unchanged file. An installation with no copy of its own starts the session without the file (the runtime's own defaults).
- **New version / first use**: a missing file starts as a copy of the newest one of the **same runtime** (never of another runtime), so updating keeps the user's settings while each version keeps its own copy from then on. A runtime's first `options.ini` is its **package's own** file with the values of the once-shared `data/options.ini` for the keys the package declares (`RuntimeConfigIsolation.SeedOptions`; larp-amd's keys never reach LarpCity); without a package file only larp-amd takes the shared `options.ini` / `launcher.ini`, while `controls.ini` (the same keys in every larp) is taken by any runtime. The first time ever, the shared title files of `data/` become the installation's in use and are kept once, untouched, in `config/_before-isolation/`. Nothing is deleted: removing an installation leaves its `config/` folder.
- The log bundle includes `config/**/*.ini`.

Managed installations share the workspace `data/` (saves) but each runtime gets its own `cache/<runtime>/` (`LARP_CACHE_DIR`), so switching runtimes never invalidates another runtime's shaders. `larp-amd` keeps using the legacy `data/cache/` while that folder exists, so existing users do not recompile. Local folders keep their own `cache/` as before.

### Pre-Configured Local Installation Import
Users who already maintain an unpacked `larp` folder (for example `larp-amd-fix-4.2`) can register its root path directly via `RegisterExternalInstallationAsync`:
- **Runtime detection**: the folder is matched to a catalog runtime and channel (`ll-runtime.json` → `BUILD.txt` patterns → marker files by priority → `larp-amd`) and both are stored in `external-runtimes.json`. Records written before multi-runtime (no runtime) are detected again whenever they are listed.
- **Package validation** (`LarpRuntimeManager.ValidateExternalPackage`): the root must contain the detected runtime's `executableRelativePaths` (default `bin/larp.exe`; VODKA `vodka.exe`; MiniXS `MiniXS.exe`) (`runtime.package_missing_exe`), plus the detected runtime's `requiredDirectories` and one of its `metadataFilesAny` — for `larp-amd`, `bin/shader-replace/` and `BUILD.txt` or `options.ini`; LarpCity also accepts `settings.ini`; a catalog with an empty `metadataFilesAny` (MiniXS) needs none (`runtime.package_incomplete`). Picking the package's `bin/` folder is normalized to its parent; re-registering the same root reuses the existing record.
- Detects `BUILD.txt`, `game-dir.txt`, `launcher.ini`, and `options.ini` at the installation root.
- Hydrates LL's `LaunchProfile` from the existing `options.ini`. When launched from LL, a local folder keeps its own `options.ini`, `cache/` and `logs/`, but `LARP_DATA_DIR` is the shared workspace `data/` so saves follow the user across runtimes. While the shared folder has no saves, LL copies the newest local folder `data/` (without `cache/`) into it once; the local folder itself is never changed.

### Startup Installation Integrity Check
On every launch, before the library and installation list load, LL calls `ILarpRuntimeManager.PruneMissingInstallationsAsync`:
- External local folders whose root no longer exists (`NotFound`) or that are no longer a valid package (`InvalidPackage`, e.g. a stale `bin\` registration) are unregistered from `external-runtimes` records.
- An `active-runtime.json` pointer targeting a runtime that no longer exists (e.g., a managed `runtimes/larp/<tag>/` folder deleted by hand) is cleared.
- Each removed entry is surfaced as a Home warning notification (`home.notif_installation_missing_local` / `home.notif_installation_invalid_local` / `home.notif_installation_missing_managed`).
- The check **never deletes files**: user `data/` saves, `options.ini`, and shader `cache/` stay untouched.

### Deleting an Installation
`ILarpRuntimeManager.DeleteInstallationAsync(id, deleteData)` backs the trash button next to the installation picker. A confirmation dialog always asks whether `data/` (saves + settings) should go too (unchecked by default):
- **Managed** (`runtimes/larp/<tag>/` or `runtimes/<runtime>/[<channel>/]<tag>/`): the runtime folder is deleted (guarded to stay under `runtimes/`), and channel/runtime folders left empty go with it. With `deleteData`, the shared workspace `data/` is deleted as well — it is shared by every managed version.
- **Local folder**: LL does not own it, so it is only unregistered; the program files stay. With `deleteData`, only `<root>/data/` is deleted.
- On Windows, deleted folders go to the **Recycle Bin** (recoverable); elsewhere they are removed. The active pointer is cleared if it targeted the deleted installation.

### Closing the Game ("Fechar jogo")
While a session runs, the hero **Jogar** button becomes **Fechar jogo** (`ILarpProcessRunner.RequestCloseAsync`):
1. **Graceful first** — on Windows LL sends the larp window a normal close (`CloseMainWindow`, i.e. `WM_CLOSE`, same as clicking X); on macOS/Linux it sends `SIGTERM` to the wrapper. Nothing is killed, so the title can shut down and save normally.
2. If larp is still running after 15 s, or there is no window to close, the button turns into **Forçar fechamento**, which cancels the run and kills the process tree.
3. A session closed on the user's request is reported as *Jogo fechado pelo usuário (código N)* and never produces crash advice, whatever exit code the title returns on shutdown.
When the session ends the button returns to **Jogar** (re-enabled; previously it stayed disabled).

### Save Backup & Restore
larp keeps each title's state under `LARP_DATA_DIR` as `data/<TitleId>/` (`saves/`, `storage/`, `settings.ini`, `crashes.log`). The Play **Saves do jogo** card (`ISaveBackupService` → `ZipSaveBackupService`) works on the active installation's data folder:
- **Backup**: zips every `data/<TitleId>/` folder, leaving out `data/cache/` (shader cache) and `<TitleId>/temp/` (`SaveBackupPolicy`), into `<workspace>/backups/saves/saves-<installation>-<timestamp>.zip` with an `ll-save-backup.json` manifest.
- **Restore** (confirmation required, disabled while the game runs): first takes an automatic *before restore* backup of the current saves, then extracts the archive to a hidden staging folder (zip-slip and unexpected entries rejected before anything changes), replaces the title folders, and keeps `data/cache/`.
- **Delete** removes a backup after confirmation. Only zips inside `backups/saves/` can be restored or deleted.

### Title Executable Authenticity (SHA-256)
LL knows exactly one authentic title executable: SHA-256 `e95020b2fa4a721db3df59fdecf75621730ac559d8835252f6c3b658d5a08993` (`TitleExecutableIntegrity.KnownSha256`). Any other digest is an **unknown source** — LL cannot tell whether it is safe, so the user decides.
- The resolved `<game_exe>` is hashed (`IFileHasher` → `Sha256FileHasher`, streamed) whenever the path changes and **again right before every launch**.
- Match: green *Executável autêntico* banner. Mismatch: red *Executável de fonte desconhecida* banner with expected vs. found digest, plus a Home warning notification.
- Launching an unknown-source file opens a confirmation dialog (*Não confio, cancelar* is the primary action). Trusting launches once; ticking *Lembrar minha decisão* (unchecked by default) stores the digest in `UserSettings.TrustedTitleSha256`, so later launches of the **same bytes** skip the dialog. A trusted file is still labelled unknown source (warning palette); any change to the file changes its digest and asks again.

### Launch Parity with `bin/launch.ps1`
`LarpProcessRunner` reproduces what the upstream `series-x.cmd` / `series-s.cmd` → `launch.ps1` scripts do, because `larp.exe` itself never reads `options.ini`:
- `<game_exe>` is always the title executable: a game folder (as stored in `game-dir.txt`) resolves to `<folder>\game_scarlett_master.exe` (`LarpConfigMapper.ResolveTitleExecutable`). Passing the folder itself made `larp` fail with exit code `1` ("Access denied (os error 5)"). On Windows LL refuses to start when that file is missing (`runner.title_not_found`).
- **Runtimes started by their own script** (`packageLayout.launch`; VIctory Bogdy): LL runs `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/PLAY_AMD.ps1 -GameDirectory <game> -DataDirectory <data/> -CacheDirectory <cache/victory-bogdy> -LogDirectory <logs/> -NoConsole` with the installation as working folder. The script sets the engine's own `BOGDY_*` / `VICTORY_*` switches for the card and runs `victory-amd.exe run <title> --execute …`; none of the `LARP_*` below reach it (the in-game F10 menu holds its settings, kept per installation like any `settings.ini`). Needs PowerShell 7 and Windows.
- Inherited `LARP_*` variables are cleared; `options.ini` is translated into `LARP_*` **as the runtime family's own start script does** (`RuntimeOptionsEnvironment`): LarpCity, Neo and MiniXS use `LarpCityOptionsEnvironmentMapper` (LarpCity's `launch.ps1`: `frame_rate`, 60 when left out, and `fsr_fg_version`; Neo's launcher adds `graphics_mode`, `preload_threads`, `pipeline_misses` on its NVIDIA package and `heap_first_lane` / `coherent_views` / `no_live_quads` (`on` → `all`) / `cores` on its AMD one; only keys the file names count), a catalog-only fork follows larp-amd's script only when it ships an `options.ini` (VODKA ships none), and larp-amd uses `LarpOptionsEnvironmentMapper` ( same defaults and mappings as the script since 4.6.1 — `fg_proxy = off`, `xess_fg = off`, `game_taa = auto` — including `LARP_DLSS_PATH` / `LARP_FSR_PATH`, XeSS only when its SDK DLLs exist, and an empty `bin/shader-replace-none` when `shader_replace = off`); `LARP_DATA_DIR` / `LARP_CACHE_DIR` are set last.
- The 4.7 keys `fg_record` (→ `LARP_FG_RECORD` = `logs/fg-record`), `fg_car_fix`, `fg_edge_fix`, `record_priority` and `join_wake` are translated as `launch2.ps1` does, but only when `options.ini` names them, so older runtimes start exactly as before.
- **Runtimes that declare their launcher's options** (`bin/launcher-options.json`, see below) also get the start script's own switches from `launcher.ini` beside `options.ini` (`RuntimeLauncherSwitches`, after the `options.ini` translation as upstream: `perf_overlay` → `LARP_PERF_OVERLAY` `1`/`mini`, `defer_lists` → `LARP_DEFER_LISTS=1` **on by default**, `list_priority` → `LARP_THIN_PRIORITY`, `unpack_threads` → `LARP_DSTORAGE_WORKERS`, `advanced` → `NAME=value;...` pairs, never `LARP_DATA_DIR` / `LARP_CACHE_DIR`) and `LARP_CONTROLS_INI` pointing at the `controls.ini` beside `options.ini` when it exists.
- Runtimes that declare `supportsUserEnvFile` (LarpCity) also read the installation's `user.env` (`KEY=VALUE`, `#` comments; only `LARP_*` names, never `LARP_DATA_DIR` / `LARP_CACHE_DIR`; up to 64 KB). Precedence: LL profile → `options.ini` → `user.env` → the folders LL manages. Ignored lines are reported in the Play output.
- The title executable is the argument after `run`, so global options such as `--lang` may come first.
- Working directory is the package root; stdout/stderr are written to `logs/play.log`. A non-zero exit returns a `LarpRunOutcome` whose last error line and log path are shown in the Play status.
- The CLI preview on Play shows the exact command line and has a **Copy** button.
- While larp runs, Play shows a green *Em execução* tag with its **PID** and streams stdout/stderr (ANSI colours stripped via `ConsoleText.StripAnsi`) into a collapsible output box holding the last 2000 lines; the complete output is always in `logs/play.log`.

### Runtime Options Declared by the Runtime (`launcher-options.json`)
larp-amd 4.7 ships its own launcher (`launcher.cmd` → `bin/launcher2.ps1`) whose ~165 options are described in `bin/launcher-options.json` (tabs → sections → rows: `k` key, `src` source, `l` label, `a` text, `c` choices, `names`, `free`, `restart`, `rec`, `dflt`, `card`, `cardChoices`, `needs {id, on|off, why}`, `custom {pattern, ph}`, `slider`, `ph`). LL reads that file for **any** installation that ships it beside its executable (`RuntimeOptionsManifestParser`; hidden tabs, `soon` rows, unknown sources and unsafe keys are left out) and shows the options on **Opções do runtime**. Each source is written where the runtime reads it, keeping every other line (`RuntimeOptionsStore`):
- `settings` → the installation's own copy of the title's `settings.ini` (`config/<installation>/7952987A/settings.ini`, put in `<LARP_DATA_DIR>/7952987A/` for its sessions, see *Configuration per Installation*; the in-game F10 menu writes the same file). A key is replaced where it stands, a new one goes under `[picture]`. `default` is shown as the game's own value from the installation's `title-values.ini`, which larp writes at each start.
- `options` → the installation's `options.ini`.
- `controls` → `controls.ini` beside `options.ini` (the keys of mouse and keyboard; passed as `LARP_CONTROLS_INI`).
- `launcher` → `launcher.ini` beside `options.ini` (console on its first line, as upstream), translated at launch as above.
Rows are offered only on their card (`card`, `cardChoices`), shown idle with the runtime's reason while a `needs` condition is not met, and validated (choices, the row's pattern, free text without `;`, `#` or control characters). Options LL already sets on its own pages are left out (`RuntimeOptionOverrides`): the `options.ini` keys LL writes from its profile plus `prompts`, and the `settings.ini` keys whose `LARP_*` (named in that file: `LARP_EXPOSURE`, `LARP_RESOLUTION`, `LARP_UPSCALER`, ...) LL passes at launch, which win over the file.

### Launching per Runtime
The invocation comes from the active installation's runtime adapter (`IRuntimeAdapter.BuildInvocationPlan`):
- **`larp-amd`** and catalog forks of it: exactly the plan above (`LarpConfigMapper`), plus any flag the manifest's capabilities declare.
- **LarpCity**: same command line as its `series-x.cmd` / `series-s.cmd`. LarpCity reads every `LARP_*` as an override of the in-game **F10** menu (`settings.ini`), so LL sets only `LARP_DISPLAY_MODE` (as every LarpCity launcher does) and what the user changed from the default: input, HDR, exposure, light-bar colour, mods, Anti-Lag 2, MFG Unlocker, plus the LarpCity-only `LARP_UPSCALER` (DLSS / FSR / DittoSR / off; XeSS and *Auto* leave it unset), `LARP_UPSCALER_SCALE`, `LARP_FRAME_GENERATION` (`2x`–`6x`) with `LARP_FRAME_GENERATOR`, `LARP_REFLEX`, `LARP_RESOLUTION`, `LARP_DS_TOUCHPAD` / `LARP_DS_HAPTICS` / `LARP_DS_TRIGGER_STRENGTH`. Into `options.ini` it writes only `stream_budget`, the one key LarpCity documents there. Values it would not read (`config.invalid_resolution`, `config.invalid_upscaler_scale`, ...) stop the launch with the reason.
- **Writing `options.ini`** (Graphics, Controls, the setup wizard's *Aplicar e concluir*, each launch: `LauncherStateStore.SaveOptionsIniAsync` → `OptionsIniUpdate`): every other line and comment stays, and only keys the installation's file already declares are set, because larp-amd's `launch2.ps1` stops at a key it does not know (`not an option`) and validates each value. Nothing is written when no value changes. A file LL cannot parse is never replaced (`options.unreadable`). Without a file only larp-amd gets one (LL's keys); LarpCity, Neo, MiniXS and catalog-only forks get none, so no translation starts for keys they never read.
- **What a runtime does not read** (`unreadEnvironment` in its catalog file, checked against its source at the release tag): LL does not pass those variables and hides the settings that only set them. VODKA lists exposure, Anti-Lag 2, HUD-less frames, AMD leave-out, dark title and the mouse/camera variables (it reads the mouse from `bindings.ini`); MiniXS lists `LARP_ANTILAG2`. `LARP_DISPLAY_REFRESH` and `LARP_BYTE_VIEWS` are no longer passed at all (no runtime reads them); the DualSense light bar passes nothing for *Segue o jogo* and `off` for *Desligada* on every family.
- **Capabilities**: `--card-budget <MB>` (before the `--` that starts the title's arguments), `--lang <tag>` (global, before `run`; a fixed tag or LL's own language mapped to LarpCity's 11 languages) and the manifest's `extraOptions` (only declared `LARP_*` keys, typed values, filtered by the host's OS and GPU vendor).
- **Presets** (`RecommendProfile`): LarpCity follows its own VRAM table (Series X from 16 GB, DLSS on RTX else FSR, Reflex on for NVIDIA); `larp-amd` keeps `SmartPresetEngine`.
- **Crash advice** (`AnalyzeCrash`): LarpCity's troubleshooting guide — device removed/hung → `larp.exe nv-profile --mb 2048` as administrator; `no host copy` / abort → High performance GPU, Series S, `stream_budget = 2000`; `amdxc64.dll` → newest AMD package and a clean cache; breakpoint → `crashes.log` (missing `ttdb_graphics.ttpf` or a custom `resolution`); exit `78` → GPU without ray tracing.
- LarpCity honours `LARP_DATA_DIR` / `LARP_CACHE_DIR` (its own launchers set them), so managed LarpCity installs keep saves in the workspace `data/` like `larp-amd`.

---

## 3. CLI Subcommands (`larp.exe`)

| Operation in LL | Invoked Command | Notes |
|---|---|---|
| **Launch Title** | `larp.exe run "<dir>\game_scarlett_master.exe" --execute [--console series-s] [--stream-budget <MB>] -- -skipToIIS` | Same shape as `launch.ps1` (Series X is larp's default, so no flag). `LARP_*` env vars from `options.ini` applied. |
| **Inspect Config Paths** | `larp.exe config` | Queries active `LARP_GAME_DIR`, `LARP_CACHE_DIR`, and `LARP_DATA_DIR`. |
| **NVIDIA Shader Heap Inspect** | `larp.exe nv-profile` | Non-admin check of driver setting `0x001ABC0F` for `larp.exe`. |
| **NVIDIA Shader Heap Apply/Remove** | `larp.exe nv-profile --mb 2048` / `--remove` | Requires UAC elevation on Windows; LL explicitly prompts before elevating. |
| **Bundle Sanitized Logs** | `larp.exe zip-logs` | Creates `logs/larp-logs-<timestamp>.zip` with Windows username stripped. |

---

## 4. Environment Variables (`LARP_*`) Managed by LL

LL exposes typed ViewModel properties that serialize cleanly into process `EnvironmentVariables` and `.ini` files:

### Input, Mouse & DualSense
- `LARP_CONTROLS`: `auto` | `mnk` | `pad`
- `LARP_MOUSE_SENS`: float multiplier (default `1.0`)
- `LARP_MOUSE_INVERT_Y`: `0` | `1`
- `LARP_WHEEL_SCROLL_INVERT`: `0` | `1`
- `LARP_VEHICLE_AUTO_CENTER`: `0` | `1`
- `LARP_PROMPTS`: `auto` | `playstation` | `keys` | `xbox`
- `LARP_DS_TRIGGERS`: `0` | `1`
- `LARP_DS_TRIGGER_RUMBLE`: `0` | `1`
- `LARP_DS_LIGHTBAR`: `RRGGBB` hex or `off`

### Display, HDR, Upscaling & Frame Generation
- `LARP_DISPLAY_MODE`: `windowed` | `borderless` | `fullscreen`
- `LARP_DISPLAY_REFRESH`: `24..500` Hz
- `LARP_DARK_TITLE`: `auto` | `1` | `0`
- `LARP_EXPOSURE`: `-2.0` .. `+2.0`
- `LARP_HDR`: `0` | `1`
- `LARP_HDR_MAX_NITS`: `200..10000`
- `LARP_HDR_PAPER_WHITE`: `80..500`
- `LARP_MFG_UNLOCKER`: `0` | `1` (or `true`, `on`)
- `LARP_MFG_UNLOCKER_DLL`: path to external `winmm.dll` / `MFGUnlocker.dll`

### Mods, AMD Workarounds & Diagnostics
- `LARP_NO_MODS`: `0` | `1`
- `LARP_TRAINER`: `0` | `1`
- `LARP_AMD_GLASS_PREPASS`: `0` | `1`
- `LARP_LEAVE_OUT`: comma-separated 16-hex-char shader hashes
- `LARP_AMD_LEAVE_OUT`: `default` | `off` | `on` | `default,<hash>,...`
- `LARP_PRELOAD_THREADS`: `low` | `medium` | `high` | `max` | `1`–`32` (from `compile_threads`; `default` exports nothing)

### `options.ini` Keys Surfaced in UI
- `stream_budget` (`default` or MB)
- `wave_lanes` (`default` or `32`)
- `compile_threads` (`max` or fewer)
- `fg_hudless` (`on` | `off`)
- `fg_proxy`, `pipeline_hold`, `antilag2` (`menu` | `on` | `off`), `xess_fg`
- `no_live_quads`, `amd_leave_out`, `defer_discards`

---

## 5. Changelog Intelligence & Known Symptom Mapping

When `ILarpUpdateService` fetches a release body from GitHub:
1. **Shader Recompile Detection**: Scans release notes for `"Shader recompile: yes"` (or similar marker) and displays an amber warning card explaining that the first launch will take 10–30 minutes while shaders compile.
2. **Workaround Deprecation Hints**: Parses advice such as *"set `wave_lanes = 32` back to `default`"* in `4.6` and offers a 1-click **"Apply Recommended Post-Update Reset"** button.
3. **Crash Advisor Mapping**:

| Exit Code / Symptom | Root Cause Hint | Automated Recommendation |
|---|---|---|
| `-2005270523` (`DXGI_ERROR_DEVICE_REMOVED`) | GPU hang / shader fault | Enable GPU crash data collection; verify `amd_leave_out = default` |
| `-1073741819` (`amdxc64.dll` during shader build) | Old build RX 9000 compiler crash | Update to `amd-4.6+` (or temporarily set `wave_lanes = 32` on older builds) |
| Blue map / pause screen on 8 GB card | Texture pool starvation | Switch console to `series-s` or set `stream_budget = default` |
| Memory allocation failed | Low RAM + Windows page file | Alert user to enable System-Managed Page File (`>= 11 GB` headroom) |
| FSR Frame Gen flicker / stutter | Driver Anti-Lag conflict | Switch FG pacing to `larp` and recommend disabling driver global Anti-Lag |
