# LL (Larp Launcher) — Coding Standards

All human contributors and AI agents must follow these rules without exception. Enforcement is backed by `.editorconfig` and compiler analyzers (`TreatWarningsAsErrors` in Release builds).

---

## 1. C# & .NET Conventions

1. **Target Framework**: `net10.0` with `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, and `<LangVersion>latest</LangVersion>`.
2. **File-Scoped Namespaces**: Always use `namespace LL.Core.Presets;` — never block-scoped namespaces.
3. **Sealed by Default**: Mark concrete classes `sealed` unless explicitly designed for inheritance.
4. **Immutability**: Prefer `record` / `record struct` and `IReadOnlyList<T>` / `IReadOnlyDictionary<TKey, TValue>` for domain models, presets, and parsed release data.
5. **Explicit Error Handling (`Result<T>`)**:
   - Use `Result<T>` (in `LL.Core.Common`) for expected operational failures (missing game folder, invalid INI syntax, GitHub rate limit, checksum mismatch, non-zero process exit).
   - Reserve exceptions for truly unrecoverable programmer bugs or cancellation (`OperationCanceledException`).
6. **Async & Cancellation**:
   - Every async method must end in `Async` and accept `CancellationToken cancellationToken = default`.
   - Never use `async void` (except top-level Avalonia event handlers if unavoidable; prefer `[RelayCommand]` tasks).
   - Never call `.Result`, `.Wait()`, or `.GetAwaiter().GetResult()`.
7. **Deterministic Dependency Injection**:
   - Register services via explicit extension methods (`AddCore()`, `AddInfrastructure()`, `AddAppViewModels()`).
   - Never use service locator anti-patterns (`App.Services.GetService(...)` inside business classes or ViewModels).

---

## 2. MVVM & Avalonia UI Rules

1. **CommunityToolkit.Mvvm**:
   - ViewModels inherit `ObservableObject` and use `[ObservableProperty]` and `[RelayCommand]`.
   - Never hand-write `INotifyPropertyChanged` boilerplate when source generators apply.
2. **Zero Logic in Code-Behind**:
   - `.axaml.cs` files may only contain `InitializeComponent()` and pure visual-tree hooks that cannot be expressed in XAML/behaviors.
3. **Design Token Discipline**:
   - Zero hardcoded colors, font sizes, or corner radii in View `.axaml` files. Always bind to `Tokens.axaml` via `{DynamicResource Ll...}`.
4. **UI Thread Safety**:
   - Offload file I/O, hashing, compression, and process waits off the UI thread; dispatch UI state mutations cleanly.
5. **Localization Discipline (`docs/LOCALIZATION.md`)**:
   - Never hardcode user-facing display strings in `.axaml` or C# files. Every UI text must map to a flat dotted key in `locales/pt-BR.json` (initial canonical baseline) using named placeholders (`{version}`, `{vramGb}` — never positional `{0}`) so new languages can be added externally without editing source code.

---

## 3. Simplicity & Anti-Bloat Rules

- **No Over-Engineering**: Do not introduce MediatR, AutoMapper, dynamic proxies, ORMs, or plugin loaders unless explicitly added to `docs/ARCHITECTURE.md`.
- **Small, Single-Purpose Functions**: Keep methods concise with shallow nesting and early returns.
- **No Duplicated Logic**: Extract shared helpers in `LL.Core` rather than copying logic across ViewModels or platform adapters.
- **Comment the *Why*, Not the *What***: Public interfaces and non-obvious workarounds (e.g., specific `larp-amd` shader/driver quirks) require concise XML doc comments or inline explanations.

---

## 4. Testing Rules

- Every parser (`IniParser`, `ChangelogParser`), smart preset rule (`SmartPresetEngine`), crash analyzer (`CrashAdvisor`), localization resolver (`LocalizationResolver`), and config mapper in `LL.Core` must have unit tests in `tests/LL.Tests`.
- Naming convention: `<MethodOrScenario>_<Condition>_<ExpectedOutcome>` (e.g., `RecommendPreset_EightGbAmdGpu_SelectsSeriesS`).
- Tests must run offline and deterministically across Windows, macOS, and Linux (`NSubstitute` for HTTP/OS interfaces; no live GitHub calls in unit tests).

---

## 5. Git & Documentation Sync

- **Conventional Commits**: `feat:`, `fix:`, `docs:`, `refactor:`, `test:`, `chore:`, `ci:`.
- **Doc Sync Invariant**: Any change to project dependencies, design tokens, `LARP_*` variables, or architecture must update the corresponding file in `docs/` in the same commit/PR.
