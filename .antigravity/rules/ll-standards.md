# Antigravity Workspace Rules — LL (Larp Launcher)

Always follow `AGENTS.md` and the canonical documentation in `docs/` (`ARCHITECTURE.md`, `DESIGN_SYSTEM.md`, `CODING_STANDARDS.md`, `LARP_INTEGRATION.md`, `LOCALIZATION.md`, `FEATURES_AND_ROADMAP.md`).

## Mandatory Invariants

1. **Cross-Platform .NET 10 + Avalonia UI**:
   - Every file must compile cleanly across Windows, macOS, and Linux (`net10.0`).
   - Isolate OS-specific hardware probing, process launching, and file-system/shell calls inside `LL.Infrastructure` with `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()` guards and safe fallbacks.
2. **Strict 3-Layer Boundaries**:
   - `LL.Core`: Pure domain logic, `Result<T>`, parsers, smart preset engine, crash advisor, interfaces. Zero NuGet UI/HTTP/OS dependencies.
   - `LL.Infrastructure`: GitHub Releases updater, SHA-256 verifier, runtime manager, hardware probe, process runner, log redactor/bundler.
   - `LL.App`: Avalonia views, `CommunityToolkit.Mvvm` ViewModels, DI root, theme tokens. Zero business logic in `.axaml.cs`.
3. **Design System Fidelity**:
   - Never hardcode hex colors, corner radii, or font sizes in View `.axaml` files. Use `{DynamicResource Ll...}` tokens defined in `LL.App/Styles/Tokens.axaml` (inspired by `4lwayz/portwatch-vi`).
   - Keep Dark (`#0B0C12`) and Light (`#FFFFFF`) themes fully supported, with Vice/Sunset gradient (`#7A5CFF` → `#FF2E7E` → `#FF8A3D`) and `tabular-nums` on telemetry/versions.
4. **C# Discipline**:
   - File-scoped namespaces, `sealed` classes by default, `record` for immutable data, `Result<T>` for operational errors, `CancellationToken` on all async methods, zero `.Result`/`.Wait()` or `async void`.
5. **Extensible Multi-Language Support (`docs/LOCALIZATION.md`)**:
   - Never hardcode user-facing strings in `.axaml` or C# files; bind all UI text to keys in `locales/pt-BR.json` (initial baseline) using named `{placeholders}` (never `{0}`).
   - New or partial translations must load automatically from external `locales/<bcp47>.json` files with `pt-BR` fallback and live switching—never requiring source code edits or recompilation.
6. **Safe Runtime Updates & BYOF Legal Boundary**:
   - Never include, fetch, or link to game files, encryption keys, or copyrighted assets.
   - Never overwrite user `data/` during `larp` runtime updates; install to versioned `runtimes/larp/<tag>/` folders with rollback support.
7. **Doc-Sync & Tests**:
   - Any `LL.Core` change requires unit tests in `tests/LL.Tests`.
   - Any architectural, token, or `LARP_*` mapping change must update `docs/*.md` in the same turn.
