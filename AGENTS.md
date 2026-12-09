# AGENTS.md — Canonical AI Engineering Rules for LL (Larp Launcher)

This file is the authoritative instruction handbook for **all AI coding agents** (Antigravity, Claude / Claude Code, Cursor, GitHub Copilot, Codex, Gemini) working in this repository.

---

## 1. Mandatory Reading Order Before Any Code Change

Before creating or modifying code in `LL`, read the relevant canonical docs:
1. `docs/ARCHITECTURE.md` — Layer boundaries, project layout, ADRs, cross-platform rules.
2. `docs/DESIGN_SYSTEM.md` — Exact PortWatch VI-inspired color tokens, typography, radii, and XAML rules.
3. `docs/CODING_STANDARDS.md` — C#/.NET conventions, `Result<T>`, async rules, testing rules.
4. `docs/LARP_INTEGRATION.md` — `iceboerg00/larp-amd` CLI, `LARP_*` env vars, INI keys, safe `data/` updates, BYOF legal rules.
5. `docs/LOCALIZATION.md` — External UTF-8 JSON `locales/<bcp47>.json` schema, fallback rules, and zero-code-change i18n rules.

---

## 2. Non-Negotiable Architectural Invariants

1. **Strict 3-Layer Dependency Graph**:
   - `LL.Core` has **zero** dependencies on Avalonia, `HttpClient`, `System.Diagnostics.Process`, OS APIs, or filesystem I/O.
   - `LL.Infrastructure` implements `LL.Core` interfaces and never references `LL.App`.
   - `LL.App` (Avalonia UI + ViewModels + DI root) consumes `LL.Core` and `LL.Infrastructure`.
2. **Keep It Concise & Simple**:
   - Do **not** add MediatR, AutoMapper, dynamic reflection IoC magic, ORMs, or plugin engines.
   - Prefer explicit constructor injection, small `sealed` classes, immutable `record` models, and `Result<T>` for expected failures.
3. **Cross-Platform Compilation Guarantee**:
   - Every change **must** compile cleanly on `net10.0` across Windows, macOS, and Linux.
   - Never call Windows-only APIs unconditionally outside `OperatingSystem.IsWindows()` guards inside `LL.Infrastructure`.
   - Non-Windows hosts must never crash at startup or during hardware/update checks.

---

## 3. Non-Negotiable Visual & Design System Invariants

1. **Zero Hardcoded Colors or Radii in Views**:
   - All colors live exclusively in `LL.App/Styles/Tokens.axaml` under `Dark` and `Light` `ThemeDictionaries`.
   - Every View and Control must reference `{DynamicResource Ll...}` tokens.
2. **PortWatch VI Aesthetic Fidelity**:
   - Dark canvas `#0B0C12` / surface `#12131C`; Light canvas `#FFFFFF` / soft `#F6F7FA`.
   - Vice/Sunset gradient `#7A5CFF` → `#FF2E7E` → `#FF8A3D` for primary CTAs and progress bars.
   - Card radius `22px`, control radius `14px`, `Inter Tight` headings, `Inter` body, `JetBrains Mono` telemetry/logs with `tabular-nums`.
3. **Zero Hardcoded UI Strings (Extensible i18n)**:
   - Never hardcode user-facing text in Views or ViewModels; every visible string must use a localization key from `locales/pt-BR.json` (the initial supported baseline language) with named placeholders (`{version}`, `{vramGb}` — never `{0}`).
   - New languages must be discoverable purely by adding `locales/<bcp47>.json` files without modifying or recompiling existing C#/AXAML files, and missing keys must gracefully fall back to `pt-BR`.

---

## 4. Larp Runtime & Legal Safety Invariants

1. **Zero Game Assets (BYOF)**: Never commit, fetch, download, or bundle any copyrighted game files, firmware, decryption keys, or proprietary assets.
2. **Non-Destructive Updates**: Never delete or overwrite the user's `data/` directory during `larp` runtime updates or rollbacks. Always install `larp` builds into versioned folders (`runtimes/larp/<tag>/` legacy, `runtimes/<runtime>/[<channel>/]<tag>/` multi-runtime) and verify SHA-256 checksums (required for runtime-aware installs). UPDATE packages never overwrite existing user files (`RuntimeUpdatePolicy`).
3. **No Arbitrary Script Execution**: Never execute remote shell/PowerShell snippets from release comments or issues.

---

## 5. Verification & Doc-Sync Protocol

Before declaring any task finished:
1. Run `dotnet build` and `dotnet test` (when solution files exist) and ensure zero warnings/errors.
2. Verify all new or modified `LL.Core` logic has deterministic unit tests in `tests/LL.Tests`.
3. If you changed architecture, tokens, `LARP_*` mappings, or features, update the corresponding `docs/*.md` file in the same change.
