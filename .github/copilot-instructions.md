# GitHub Copilot Instructions — LL (Larp Launcher)

Before generating or editing code in this repository, read `AGENTS.md`, `docs/ARCHITECTURE.md`, `docs/DESIGN_SYSTEM.md`, `docs/CODING_STANDARDS.md`, `docs/LARP_INTEGRATION.md`, and `docs/LOCALIZATION.md`.

## Core Rules
- **Cross-Platform .NET 10 + Avalonia UI 11**: Code must compile and run on Windows, macOS, and Linux (`net10.0`). Guard OS-specific calls behind `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()` inside `LL.Infrastructure`.
- **Strict 3-Layer Architecture**: `LL.Core` (pure domain & interfaces, zero UI/HTTP/OS packages) <- `LL.Infrastructure` (HTTP, GitHub Releases, hardware probes, filesystem, process runner) <- `LL.App` (Avalonia Views + `CommunityToolkit.Mvvm` ViewModels + DI root).
- **C# Conventions**: File-scoped namespaces, `sealed` concrete classes, `Result<T>` for expected failures, `CancellationToken` on all async methods, no `async void`, no `.Result`/`.Wait()`, no business logic in `.axaml.cs` code-behind.
- **Design System**: Inspired by `4lwayz/portwatch-vi`. Always bind View colors, radii, and typography to `{DynamicResource Ll...}` tokens from `LL.App/Styles/Tokens.axaml` (never hardcode hex colors in Views).
- **Localization (`docs/LOCALIZATION.md`)**: Never hardcode user-facing strings in Views or ViewModels. All UI text must use localization keys backed by external `locales/<bcp47>.json` catalogs (starting with `pt-BR` as initial baseline, `pt-BR` fallback, and named `{placeholders}`), enabling new languages to be added gradually without editing or recompiling source code.
- **Legal & Update Safety**: Never include or link to copyrighted game files/assets (BYOF). Preserve `data/` across `larp` runtime updates using versioned directories and SHA-256 verification.
- **Testing & Doc Sync**: Write `xUnit` + `NSubstitute` tests in `tests/LL.Tests` for `LL.Core` logic, and keep `docs/*.md` updated whenever architecture, tokens, or `LARP_*` mappings change.
