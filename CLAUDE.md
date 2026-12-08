# CLAUDE.md — Project Rules for Claude / Claude Code

Read `AGENTS.md` and `docs/ARCHITECTURE.md` before writing code. These invariants are mandatory on every turn:

1. **Architecture**: Strict 3-layer `.NET 10` + `Avalonia UI 11` solution (`LL.Core`, `LL.Infrastructure`, `LL.App`, `LL.Tests`).
   - `LL.Core` MUST remain pure .NET BCL with zero UI, HTTP, OS, or direct file-I/O dependencies.
   - `LL.Infrastructure` implements `LL.Core` abstractions and isolates Windows/macOS/Linux specifics behind `OperatingSystem.Is*()` guards.
   - `LL.App` uses `CommunityToolkit.Mvvm` (`[ObservableProperty]`, `[RelayCommand]`) with zero business logic in `.axaml.cs` code-behind.
2. **Simplicity**: No MediatR, AutoMapper, service locators, or speculative abstractions. Keep classes `sealed`, use file-scoped namespaces, `Nullable=enable`, `CancellationToken` on all `*Async` methods, and `Result<T>` for expected operational failures. Never use `async void` or `.Result`/`.Wait()`.
3. **Design System (`docs/DESIGN_SYSTEM.md`)**: PortWatch VI-inspired Dual Theme (Dark `#0B0C12` / `#12131C`, Light `#FFFFFF` / `#F6F7FA`, Vice gradient `#7A5CFF -> #FF2E7E -> #FF8A3D`, Card radius `22`, Control radius `14`, `Inter Tight` / `Inter` / `JetBrains Mono` with `tabular-nums`). **Never hardcode hex colors in Views** — always use `{DynamicResource Ll...}` from `Tokens.axaml`.
4. **Localization (`docs/LOCALIZATION.md`)**: Never hardcode user-facing strings in Views or ViewModels. All UI text must resolve via `ILocalizationService` / `{loc:Tr ...}` backed by external `locales/<bcp47>.json` files (starting with `locales/pt-BR.json` as initial baseline, named `{placeholders}`, and `pt-BR` fallback) so new languages can be added gradually without editing or recompiling source code.
5. **Larp Safety (`docs/LARP_INTEGRATION.md`)**: Strictly BYOF (zero game files, keys, or assets). Preserve `data/` across `larp` updates via versioned `runtimes/larp/<tag>/` folders and SHA-256 verification.
6. **Verification & Doc Sync**: Always run `dotnet build` and `dotnet test` after code edits, add unit tests in `LL.Tests` for `LL.Core` changes, and keep `docs/*.md` synchronized with any structural or token changes.
