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
├── runtimes/
│   └── larp/
│       ├── v2026.12.06-amd-4.6/   # Extracted release (bin/, locales/, etc.)
│       └── v2026.12.06-amd-4.5/   # Previous version kept for 1-click rollback
├── data/                          # Persistent user saves, shader caches & settings
│   ├── options.ini
│   ├── controls.ini
│   ├── bindings.ini
│   └── settings.ini
└── logs/                          # Sanitized launcher & runtime crash bundles
```

### Non-Destructive Update & Rollback Flow
1. Download the selected release `.zip` from GitHub Releases into a staging temp folder.
2. Verify file size and SHA-256 digest (when published in release assets/notes).
3. Extract into `runtimes/larp/<tag>/`.
4. Ensure `data/` resides outside the versioned folder (pointed via `LARP_DATA_DIR` or junction/symlinked cleanly into the active runtime directory) so **user saves and `.ini` settings are never overwritten or deleted**.
5. Update `active-runtime.json` pointer to `<tag>`. Rollback simply switches this pointer back to a previously installed `<tag>`.

### Pre-Configured Local Installation Import
Users who already maintain an unpacked `larp` folder (for example `larp-amd-fix-4.2`) can register its root path directly via `RegisterExternalInstallationAsync`:
- Detects `bin/larp.exe` (or `larp.exe`), `BUILD.txt`, `game-dir.txt`, `launcher.ini`, and `options.ini` at the installation root.
- Hydrates LL's `LaunchProfile` from the existing `options.ini` without altering or copying over the installation's `data/` saves or `cache/` compiled shaders (`LARP_DATA_DIR` and `LARP_CACHE_DIR` continue pointing to that installation's native folders when active).

### Startup Installation Integrity Check
On every launch, before the library and installation list load, LL calls `ILarpRuntimeManager.PruneMissingInstallationsAsync`:
- External local folders whose root or `larp.exe` no longer exist are unregistered from `external-runtimes` records.
- An `active-runtime.json` pointer targeting a runtime that no longer exists (e.g., a managed `runtimes/larp/<tag>/` folder deleted by hand) is cleared.
- Each removed entry is surfaced as a Home warning notification (`home.notif_installation_missing_local` / `home.notif_installation_missing_managed`).
- The check **never deletes files**: user `data/` saves, `options.ini`, and shader `cache/` stay untouched.

---

## 3. CLI Subcommands (`larp.exe`)

| Operation in LL | Invoked Command | Notes |
|---|---|---|
| **Launch Title** | `larp.exe run "<game_exe>" --execute [--console series-x\|series-s] [--stream-budget <MB>]` | Core execution call with `LARP_*` env vars applied. |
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
- `LARP_PRELOAD_THREADS`: `low` | `medium` | etc. (aligned with `compile_threads` in `options.ini`)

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
