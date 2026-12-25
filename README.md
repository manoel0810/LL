# LL — Larp Launcher

**A desktop launcher, configurator and updater for the `larp` family of Xbox Series X|S compatibility layers: [larp-amd](https://github.com/iceboerg00/larp-amd), [LarpCity](https://git.larpcity.xyz/larpcity/larp), and the experimental [LarpCity Neo](https://git.larpcity.xyz/larpcity/larpcity-neo), [MiniXS](https://github.com/Androtim/MiniXS), [VIctory Bogdy](https://git.victorybogdy.com/victory-bogdy/victory-bogdy) and [VODKA](https://github.com/skuza-oss/vodka).**

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![CI](https://github.com/manoel0810/LL/actions/workflows/ci.yml/badge.svg)](https://github.com/manoel0810/LL/actions/workflows/ci.yml)
[![Platform](https://img.shields.io/badge/.NET%2010-Windows%20%E2%80%A2%20Linux-7a5cff)](#download)
[![UI Framework](https://img.shields.io/badge/UI-Avalonia%2011-ff2e7e)](docs/DESIGN_SYSTEM.md)

> **Bring Your Own Files (BYOF)**
> LL contains **no game files, firmware, decryption keys or copyrighted assets**, and never downloads any. You point it at your own locally unpacked title. LL is an independent open-source project, not affiliated with or endorsed by any game developer, publisher or console manufacturer.

> **Transition to Beyound Larp (v2)**
> The data-driven successor to LL — **Beyound Larp** (Tauri v2: Rust + TypeScript / Svelte 5) — is being prepared in [`beyound-larp/`](beyound-larp/README.md) alongside the new declarative [`catalog/v2/`](catalog/v2/) format (see [`LL_MIGRATE_ESPEC.md`](LL_MIGRATE_ESPEC.md)). LL v1 remains fully functional during the beta period, and Beyound Larp includes a non-destructive migration assistant in **Save Vault** that imports your game folder, saves, and detected local installations without modifying LL v1.

---

## What it does

Running a `larp` build by hand means picking the right package for your GPU, verifying it, keeping your saves safe across updates, and tuning `options.ini`, `controls.ini` and `LARP_*` variables. LL does that from one window:

- **Several runtimes, one launcher.** Install, switch between and launch builds of different `larp` forks side by side. Each installation lives in its own folder, and each runtime has its own shader cache and its own settings profile.
- **Verified installs and updates.** Lists the releases of each runtime and channel (stable, or with release candidates). Every package is checked against a SHA-256 before anything is installed: the server's digest, `SHA256SUMS.txt` / `sha256.txt`, or the checksum table in the release notes. LarpCity's incremental `UPDATE` packages keep your files.
- **Changelogs that tell you what matters.** Release notes are rendered in the app, with a notice when an update invalidates the shader cache (none, partial or full).
- **Saves that follow you.** Every runtime and every local folder uses the same `data/` folder, so switching runtimes or updating never loses your progress. The first time, LL copies the newest saves from your local folders into it (they are left untouched). Save backups are built in, and LL takes one automatically before every restore.
- **Settings without editing files.** Graphics, controls and DualSense options, shown only when the selected runtime supports them, with a live preview of the command LL will run.
- **Hardware-aware defaults.** Detects your GPU, VRAM and RAM, recommends a runtime and channel, and suggests Series X or Series S presets.
- **Diagnostics.** Explains common crash codes and builds a log bundle with your user name and paths removed.
- **Self-update.** LL updates itself from its GitHub Releases, verified by SHA-256 (release packages only; a build made with `dotnet build` is updated through git).
- **Languages.** Portuguese (Brazil) and English, from plain JSON files in `locales/`. New translations need no code changes.

## Supported runtimes

| Runtime | Source | Channels | Notes |
|---|---|---|---|
| **larp-amd** *DOWN - 404* | [iceboerg00/larp-amd](https://github.com/iceboerg00/larp-amd) (GitHub) | Windows | The original runtime and LL's default. |
| **LarpCity** | [larpcity/larp](https://git.larpcity.xyz/larpcity/larp) (Forgejo) | Windows NVIDIA, Windows AMD, Windows Arc, Linux (Proton) | `FULL` and incremental `UPDATE` packages; Arc is release-candidate only for now. |
| **LarpCity Neo** *(Experimental)* | [larpcity/larpcity-neo](https://git.larpcity.xyz/larpcity/larpcity-neo) (Forgejo) | Windows NVIDIA, Windows AMD | Test builds of a rewrite: `FULL` only, English only, fewer options. Never recommended by default. |
| **MiniXS** *(Experimental)* *DOWN - 404* | [Androtim/MiniXS](https://github.com/Androtim/MiniXS) (GitHub) | Windows NVIDIA and AMD | A LarpCity fork tuned for low RAM/VRAM, published as a single `MiniXS.exe` (checked against its `MiniXS.exe.sha256`). After installing, LL runs `MiniXS.exe get-d3d12`, which downloads the Direct3D 12 Agility SDK from NuGet and checks its SHA-256. Never recommended by default. |
| **VIctory Bogdy** *(Experimental)* | [victory-bogdy/victory-bogdy](https://git.victorybogdy.com/victory-bogdy/victory-bogdy) (Forgejo; formerly `git.gtahub.st/ByBogdy`) | Windows AMD and NVIDIA | A VODKA/larp fork focused on AMD Radeon. Its zip is published in numbered parts (`.zip.001`, `.002`, ...): LL downloads every part, joins them and checks the joined zip against `SHA256SUMS.txt`. It is started by the package's own `scripts/PLAY_AMD.ps1`, which needs [PowerShell 7](https://aka.ms/powershell-release?tag=stable) and sets the engine's own switches; the game's F10 menu holds its settings, so LL's Graphics and Controls pages do not apply to it. Never recommended by default. |
| **VODKA** *(Experimental)* | [skuza-oss/vodka](https://github.com/skuza-oss/vodka) (GitHub) | Windows NVIDIA | NVIDIA RTX and an AVX2 CPU only. Its zip leaves out the Direct3D 12 Agility SDK, DLSS, Streamline, FSR, XeSS and SDL3, so LL runs the package's own `scripts/get-runtimes.ps1` after installing (and before a launch if they are missing). That script downloads them from Microsoft, NVIDIA, AMD, Intel and SDL and checks each file's SHA-256 and signature. Never recommended by default. |

Runtimes are described by JSON manifests in [`runtimes-catalog/`](runtimes-catalog/). Drop your own manifest in `<workspace>/runtimes-catalog/` to add a fork or override a bundled one, without rebuilding LL. The format is documented in [`docs/MULTI_RUNTIME_EVOLUTION_PLAN.md`](docs/MULTI_RUNTIME_EVOLUTION_PLAN.md).

### Experimental runtimes

A runtime marked experimental (currently LarpCity Neo, MiniXS and VIctory Bogdy) shows an **Experimental** badge everywhere it appears and a warning in Updates. It installs into its own folder and never changes your other installations, but it plays with the same saves as everything else, so back up your saves (Play → save backups) before trying it.

## Download

Get the latest build from [GitHub Releases](https://github.com/manoel0810/LL/releases). Each release has self-contained zips for **`win-x64`**, **`win-arm64`**, **`linux-x64`** and **`linux-arm64`**, each with a `.sha256` file. No .NET install is needed. macOS builds are paused.

Unzip anywhere and run `LL.App` (`LL.App.exe` on Windows). Each installation in the picker shows how much disk space its folder takes. The first-run wizard asks for your game folder, suggests a runtime for your hardware and applies recommended settings. You can skip it and reopen it from Settings.

### Where LL keeps its files

Everything lives in the workspace folder, outside the app folder, so updating LL never touches it: `%LOCALAPPDATA%\LL` on Windows, `~/.local/share/LL` on Linux.

| Folder | Contents |
|---|---|
| `runtimes/<runtime>/<channel>/<tag>/` | Installed runtime builds (legacy larp-amd installs stay in `runtimes/larp/<tag>/`) |
| `data/` | Saves, shared by every runtime and local folder (plus `options.ini` of downloaded runtimes) |
| `cache/<runtime>/` | Shader cache, one per runtime (runtimes can't reuse each other's cache; local folders keep their own `cache/`) |
| `backups/saves/` | Save backups |
| `logs/` | Game output logs |
| `error-reports/` | Anonymous error reports waiting to be sent (only while they are allowed; deleted when you turn them off) |
| `runtimes-catalog/`, `locales/` | Your own runtime manifests and translations |

To start over, **Settings → Storage → Reset LL** deletes everything in the workspace except saves (`saves/` and `storage/` of each title) and `backups/`. It backs the saves up first, then LL closes and reopens by itself, showing progress on the splash.

### Runtime options

Runtimes that ship their own list of options (`bin/launcher-options.json`, larp-amd from 4.7 on) get them on **Runtime options**: the game's graphics settings (the same as the in-game F10 menu), display, upscaling and frames, mouse and keyboard keys and the maintenance switches, only those for your GPU. Each change is saved at once in the file the runtime reads (`settings.ini`, `options.ini`, `controls.ini`, `launcher.ini`), kept for that runtime and version only: each installation has its own configuration in `%LOCALAPPDATA%\LL\config\` (a new version starts from the previous one's), and only the saves are shared. Options LL already has on Graphics and Controls are not repeated there.

### Anonymous error reports

LL can send anonymous error reports to its [Sentry](https://sentry.io) project, and only after you allow it: on first start it asks once, and **Settings → Privacy** turns it on or off at any time (off stops sending at once and deletes queued reports). Nothing is sent before you answer.

A report carries LL's version, the OS, the GPU vendor and model, the active runtime with its version and channel, and either the error's type and stack trace or, when the game closes with an error, its exit code and LL's diagnosis. User names, paths and e-mail addresses are removed before it leaves; the computer name, logs, saves, settings and game files are never sent. **Settings → Privacy → What is sent** shows the exact values for your computer.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build LL.slnx
dotnet test
dotnet run --project src/LL.App

# Self-contained build for one platform
dotnet publish src/LL.App -c Release -r win-x64 --self-contained
```

The solution has three layers: `LL.Core` (pure .NET domain logic, no I/O), `LL.Infrastructure` (releases, downloads, verification, hardware probes, process launching) and `LL.App` (Avalonia 11 + CommunityToolkit.Mvvm), plus `LL.Tests` (xUnit, NSubstitute and headless UI tests).

## Documentation

| Document | Purpose |
|---|---|
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | Layers, dependency rules, cross-platform strategy, design decisions |
| [`docs/MULTI_RUNTIME_EVOLUTION_PLAN.md`](docs/MULTI_RUNTIME_EVOLUTION_PLAN.md) | Runtime catalog, manifest format, install and verification rules |
| [`docs/LARP_INTEGRATION.md`](docs/LARP_INTEGRATION.md) | `larp` CLI, `LARP_*` variables, INI files, save preservation |
| [`docs/DESIGN_SYSTEM.md`](docs/DESIGN_SYSTEM.md) | Colors, themes, typography and screen anatomy |
| [`docs/LOCALIZATION.md`](docs/LOCALIZATION.md) | Translation file format, fallback and translator workflow |
| [`docs/FEATURES_AND_ROADMAP.md`](docs/FEATURES_AND_ROADMAP.md) | Features and roadmap |
| [`docs/CODING_STANDARDS.md`](docs/CODING_STANDARDS.md) | C#/.NET conventions, MVVM rules, testing and Git |
| [`docs/CI_CD.md`](docs/CI_CD.md) | PR checks and release packaging |

Contributor and AI-assistant rules are in [`AGENTS.md`](AGENTS.md), [`CLAUDE.md`](CLAUDE.md), [`.cursor/rules/`](.cursor/rules/), [`.antigravity/rules/`](.antigravity/rules/) and [`.github/copilot-instructions.md`](.github/copilot-instructions.md).

## Credits

- **[iceboerg00/larp-amd](https://github.com/iceboerg00/larp-amd)**: compatibility layer with AMD/NVIDIA/Intel fixes (`GPL-3.0-or-later`).
- **[LarpCity](https://git.larpcity.xyz/larpcity)**: the LarpCity and LarpCity Neo runtimes.
- **[Androtim/MiniXS](https://github.com/Androtim/MiniXS)**: the MiniXS runtime (`GPL-3.0-or-later`).
- **[victory-bogdy/victory-bogdy](https://git.victorybogdy.com/victory-bogdy/victory-bogdy)**: the VIctory Bogdy runtime (`GPL-3.0`).
- **[skuza-oss/vodka](https://github.com/skuza-oss/vodka)**: the VODKA runtime (`GPL-3.0`).
- **larp** and **VIctory** contributors: the original Xbox Series compatibility layer work.
- **[4lwayz/portwatch-vi](https://github.com/4lwayz/portwatch-vi)**: visual design inspiration.

## License

Licensed under the **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)**. See [`LICENSE`](LICENSE).
