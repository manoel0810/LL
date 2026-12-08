# LL — Larp Launcher

**Modern, cross-platform `.NET` launcher, smart configurator, and dual updater for the `larp` Xbox Series X|S compatibility layer ([iceboerg00/larp-amd](https://github.com/iceboerg00/larp-amd)).**

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![CI](https://github.com/manoel0810/LL/actions/workflows/ci.yml/badge.svg)](https://github.com/manoel0810/LL/actions/workflows/ci.yml)
[![Platform](https://img.shields.io/badge/.NET-10%20LTS%20%7C%20Win%20%E2%80%A2%20macOS%20%E2%80%A2%20Linux-7a5cff)](#architecture--tech-stack)
[![UI Framework](https://img.shields.io/badge/UI-Avalonia%2011-ff2e7e)](#visual-design-system)
[![Target Runtime](https://img.shields.io/badge/Target-iceboerg00%2Flarp--amd-ff8a3d)](https://github.com/iceboerg00/larp-amd)

> **Bring Your Own Files (BYOF) Notice**
> **LL (Larp Launcher)** contains **no game files, firmware, decryption keys, or copyrighted assets**. You must supply your own locally unpacked title files. LL is an independent open-source project and is not affiliated with or endorsed by any game developer, publisher, or console manufacturer.

---

## Overview

Running and keeping `larp-amd` up to date involves managing versioned builds, preserving `data/` saves across updates, tuning `options.ini` / `controls.ini` / `LARP_*` environment variables for your specific GPU (AMD RDNA 2/3/4, NVIDIA RTX, Intel Arc), and diagnosing shader or VRAM issues.

**LL** replaces manual folder juggling and ad-hoc scripts with a clean, telemetry-driven desktop application inspired visually by **[4lwayz/portwatch-vi](https://github.com/4lwayz/portwatch-vi)**.

---

## Key Features

- **Smart Hardware Presets**: Probes GPU vendor/architecture, VRAM, RAM, and page file headroom to automatically recommend `Series X` (12 GB+ VRAM) or `Series S` (8–10 GB VRAM) profiles, Anti-Lag 2 / XeSS / FSR defaults, and proactive low-memory warnings.
- **Larp Runtime Updater & Rollback**: Fetches releases from `iceboerg00/larp-amd`, renders Markdown changelogs with **Shader Recompile** and workaround deprecation badges, verifies SHA-256 digests, installs into isolated `runtimes/larp/<tag>/` directories, and preserves your `data/` saves with 1-click rollback.
- **Launcher Self-Updater**: Checks `manoel0810/LL` GitHub Releases for cross-platform launcher updates with changelog previews and verified atomic updates.
- **Visual Configurator (`options.ini`, `bindings.ini`, `LARP_*`)**: Clean UI controls with plain-language descriptions, hidden unsupported vendor options, and live CLI preview.
- **Crash Advisor & Sanitized Log Bundler**: Maps common exit codes (such as `-2005270523` device removed or `-1073741819` shader build faults) to actionable fixes and generates username-stripped bug-report `.zip` archives.
- **Extensible Multi-Language Support (i18n)**: Launches initially in **Português - Brasil (`pt-BR`)** and loads external UTF-8 `locales/<bcp47>.json` catalogs dynamically at startup with deterministic fallback and instant live switching—new or partial translations can be added gradually without modifying or recompiling source code.
- **Cross-Platform Desktop Build**: Compiles and runs natively on **Windows**, **macOS**, and **Linux** via `.NET 10` and **Avalonia UI 11**.

---

## Visual Design System

Inspired by **[4lwayz/portwatch-vi](https://github.com/4lwayz/portwatch-vi)**, LL pairs clean, high-contrast surfaces with a signature **Vice / Sunset** accent gradient (`#7A5CFF` → `#FF2E7E` → `#FF8A3D`), `22px` card radii, `14px` controls, `Inter Tight` / `Inter` / `JetBrains Mono` typography (`tabular-nums`), and instant **Dark / Light / System** theme switching.

Full token definitions live in [`docs/DESIGN_SYSTEM.md`](docs/DESIGN_SYSTEM.md).

---

## Architecture & Tech Stack

LL follows a concise, strictly layered **Clean Modular Architecture** designed for effortless maintenance:

```text
LL.App (Avalonia UI 11 + CommunityToolkit.Mvvm + DI)
  ├──▶ LL.Infrastructure (GitHub Releases, SHA-256, OS Hardware Probes, Process/Log Runner)
  └──▶ LL.Core (Pure Domain, Result<T>, SmartPresetEngine, Ini/Changelog Parsers, Contracts)
```

- **Runtime**: `.NET 10` (`net10.0`)
- **UI**: `Avalonia UI 11.x` + `CommunityToolkit.Mvvm`
- **Testing**: `xUnit` + `NSubstitute` (`tests/LL.Tests`)

### Canonical Documentation

| Document | Purpose |
|---|---|
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | 3-layer solution design, dependency rules, cross-platform strategy, ADRs |
| [`docs/DESIGN_SYSTEM.md`](docs/DESIGN_SYSTEM.md) | PortWatch VI color tokens, Dark/Light themes, typography, screen anatomy |
| [`docs/FEATURES_AND_ROADMAP.md`](docs/FEATURES_AND_ROADMAP.md) | Feature specifications and phased implementation roadmap |
| [`docs/LARP_INTEGRATION.md`](docs/LARP_INTEGRATION.md) | `iceboerg00/larp-amd` CLI, `LARP_*` env vars, INI schema, `data/` preservation |
| [`docs/LOCALIZATION.md`](docs/LOCALIZATION.md) | Zero-code-change JSON i18n schema, fallback chain, and translator workflow |
| [`docs/CODING_STANDARDS.md`](docs/CODING_STANDARDS.md) | C#/.NET conventions, MVVM rules, `Result<T>`, testing & Git rules |
| [`docs/CI_CD.md`](docs/CI_CD.md) | Cross-platform GitHub Actions PR build/lint pipeline and release packaging |

---

## AI-First Governance & Rules

To guarantee every human contributor and AI coding assistant adheres strictly to the project's architecture, palette, and safety invariants, explicit rules are maintained across all major AI tools:

- [`AGENTS.md`](AGENTS.md) — Canonical AI engineering handbook
- [`CLAUDE.md`](CLAUDE.md) — Rules for Claude / Claude Code
- [`.antigravity/rules/ll-standards.md`](.antigravity/rules/ll-standards.md) — Antigravity workspace rules
- [`.cursor/rules/ll-standards.mdc`](.cursor/rules/ll-standards.mdc) — Cursor always-apply rules
- [`.github/copilot-instructions.md`](.github/copilot-instructions.md) — GitHub Copilot instructions

---

## Planned Cross-Platform Build Commands

Once the Phase 1–3 `.NET` projects are scaffolded under `src/` and `tests/`:

```bash
# Restore, build, and run deterministic unit tests (Windows, macOS, Linux)
dotnet test

# Run the desktop launcher
dotnet run --project src/LL.App

# Publish self-contained builds per OS
dotnet publish src/LL.App -c Release -r win-x64 --self-contained
dotnet publish src/LL.App -c Release -r osx-arm64 --self-contained
dotnet publish src/LL.App -c Release -r linux-x64 --self-contained
```

---

## Credits

- **[iceboerg00/larp-amd](https://github.com/iceboerg00/larp-amd)** — Upstream compatibility layer and AMD/NVIDIA/Intel fixes (`GPL-3.0-or-later`).
- **[4lwayz/portwatch-vi](https://github.com/4lwayz/portwatch-vi)** — Visual design inspiration and modern telemetry UI aesthetic.
- **larp** & **VIctory** contributors — Foundational Xbox Series compatibility layer work.

---

## License

Licensed under the **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)**. See [`LICENSE`](LICENSE) for the full license text.
