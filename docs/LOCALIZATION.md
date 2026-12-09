# LL (Larp Launcher) — Multi-Language Localization (i18n) Specification

## 1. Core Design Goals

LL is built to accept new languages **gradually and without modifying, recompiling, or editing any existing C# or AXAML source files**:

1. **Zero-Code-Change Extensibility**: Adding a new language requires dropping a single UTF-8 JSON file (`locales/<bcp47>.json`) into the `locales/` directory. At runtime, LL discovers every valid locale file automatically and populates the language picker dynamically.
2. **Official Languages (`pt-BR` + `en-US`)**: **Português - Brasil (`locales/pt-BR.json`)** is the canonical baseline catalog and the default language. **English - United States (`locales/en-US.json`)** ships as the second official language with 100% key parity, enforced by `LocaleCatalogParityTests` (same keys, no empty values, same `{placeholders}`). Every new key goes into **both** files in the same change. Further languages (`es-ES`, etc.) can still be added gradually without changing existing code.
3. **Gradual / Partial Translation Support**: Incomplete translations never crash, throw, or leave blank buttons. Missing keys automatically fall back down a deterministic chain to the configured baseline (`pt-BR`).
3. **Instant Live Switching**: Changing the language in **Settings** updates every open View, header, tooltip, and dynamic status badge immediately via reactive Avalonia bindings — no restart required. ViewModels that compose status text keep the key and arguments (`SetStatus(key, args)`) and re-translate on `CurrentLocaleChanged`; raw error text from services is shown as-is.
4. **Community Override Support**: User-provided or community-tested locale files placed in `<LL_Workspace>/locales/` merge over bundled locales, allowing translators to preview edits live without rebuilding the app.

---

## 2. Directory & Precedence Model

LL loads locale catalogs from two locations in order:

```text
1. Bundled locales:  <AppDir>/locales/*.json           (shipped with LL releases)
2. User overrides:   <LL_Workspace>/locales/*.json     (optional custom/community files)
```

- If a file with the same BCP-47 code (e.g., `pt-BR.json`) exists in both locations, entries in `<LL_Workspace>/locales/pt-BR.json` override or fill in keys from the bundled file.
- If a brand-new locale file (e.g., `fr-FR.json` or `ja-JP.json`) exists only in `<LL_Workspace>/locales/`, it still appears natively in the **Settings → Language** dropdown.
- File discovery ignores malformed JSON files gracefully, logs a structured warning, and never blocks startup.

---

## 3. Canonical JSON Schema

Every locale file uses UTF-8 encoding (without BOM) and consists of a `_meta` header followed by a flat dictionary of dotted semantic keys (`"section.element.variant"`):

```json
{
  "_meta": {
    "code": "pt-BR",
    "nativeName": "Português (Brasil)",
    "englishName": "Portuguese (Brazil)",
    "direction": "ltr",
    "author": "Community Contributors"
  },
  "app.title": "LL — Larp Launcher",
  "nav.play": "Jogar",
  "nav.graphics": "Gráficos",
  "nav.controls": "Controles",
  "nav.updates": "Atualizações",
  "nav.diagnostics": "Diagnóstico",
  "nav.settings": "Configurações",
  "play.recommended_badge": "Recomendado para {vramGb} GB VRAM ({consoleProfile})",
  "updates.shader_recompile_warning": "A versão {version} recompilará os shaders na primeira execução (10–30 min)."
}
```

### Schema Rules
- **`_meta` fields**:
  - `code` *(required)*: BCP-47 tag matching the filename (e.g., `en-US`, `pt-BR`, `es-ES`, `de-DE`, `zh-CN`).
  - `nativeName` *(required)*: Display name shown in the language dropdown (e.g., `Português (Brasil)`).
  - `englishName` *(required)*: Secondary reference name for accessibility/search.
  - `direction` *(optional, default `"ltr"`)*: `"ltr"` or `"rtl"`.
  - `author` *(optional)*: Attribution string shown in Settings.
- **Flat Dotted Keys**: Avoid deeply nested JSON trees so diffs stay clean and partial overrides remain trivial.
- **Named Placeholders Only**: Always use named placeholders such as `{version}`, `{vramGb}`, `{consoleProfile}` — **never** positional `{0}`, `{1}` — so translators can reorder words freely to fit their language's grammar.

---

## 4. Deterministic Fallback Resolution

When resolving a key `K` for active locale `L` (e.g., `es-ES`):

```text
1. Active exact locale:    L (e.g., "es-ES")
2. Base language prefix:   prefix(L) (e.g., "es", if an "es.json" catalog exists)
3. Canonical baseline:     "pt-BR" (initial supported baseline containing 100% of keys; secondary fallback to "en-US" if loaded)
4. Diagnostic fallback:    "[missing:<key>]" (never null, never empty, never throws)
```

In addition, `LocalizationResolver` exposes translation coverage metrics (`translatedCount / totalBaselineKeys`) so the **Settings → Language** dropdown can optionally display completeness (e.g., `100%` or `74%`) for partially translated community packs.

---

## 5. Layer Architecture & Contracts

| Layer | Types | Responsibility |
|---|---|---|
| `LL.Core` | `LocaleDescriptor`, `LocaleCatalog`, `ILocaleLoader`, `ILocalizationService`, `LocalizationResolver` | Pure fallback resolution, named placeholder formatting (`{key}`), coverage calculation, and reactive `CurrentLocaleChanged` event. Zero file-I/O or Avalonia dependencies. |
| `LL.Infrastructure` | `JsonLocaleLoader` | Scans `<AppDir>/locales/` and `<LL_Workspace>/locales/`, parses `_meta` and string entries via `System.Text.Json`, returns `Result<IReadOnlyList<LocaleCatalog>>`. |
| `LL.App` | `Loc` (reactive indexer + `{loc:Tr ...}` XAML markup extension), `SettingsViewModel` | Binds UI controls directly to `ILocalizationService` and notifies Avalonia `PropertyChanged("Item[]")` when the user switches languages. |

### Unit Testing (`tests/LL.Tests`)
`LocalizationResolver` must have deterministic unit tests covering:
- Exact locale hit (`pt-BR` → `pt-BR` string)
- Regional-to-prefix fallback (`pt-PT` → `pt` string)
- Partial locale fallback (`pt-BR` missing key → `en-US` string)
- Unknown key diagnostic marker (`[missing:foo.bar]`)
- Named placeholder interpolation and safe handling when an extra/missing placeholder appears in a community translation.

Catalog governance (`LocaleCatalogParityTests`, `AppViewModelsAndGovernanceTests`):
- `en-US.json` has exactly the keys of `pt-BR.json`, no empty values and the same `{placeholders}` per key.
- Every `{loc:Tr ...}` key used in a View exists in `pt-BR.json`.
- Every literal key passed to `Translate("...")` / `SetStatus("...")` in `src/LL.App` exists in `pt-BR.json` (the test also fails if the pattern stops matching the code).
- `CheckBox` labels are a child `<TextBlock Text="{loc:Tr ...}" />`, never `Content="{loc:Tr ...}"`: string content goes through an access-key presenter that hides `_` (`LARP_HDR` would render as `LARPHDR`).
- The headless render test captures every section and the wizard in `en-US` (`v10_en_*.png`).

### Key families for runtime data (multi-runtime, M4)

- `enum.<type>.<value>` — labels of LL's own enums in combo boxes (`enum.upscaler.dittosr`, `enum.reflex.boost`, `enum.upscaler_scale.ultra_quality`, `enum.trigger_strength.weak`...). Value names are lower-case; spaces become `_`. Never show `ToString()` of an enum.
- `option.*` — shared choices such as `option.runtime_default` (*Padrão do runtime*, stores nothing) and the game-language entries.
- `runtime_channel.*` and `opt.*` — keys named by catalog manifests (`labelKey` of a channel or an `extraOptions` entry). A user's fork may name keys LL does not ship: the UI then shows the channel id or the `LARP_*` key instead of `[missing:...]` (`RuntimeText.TranslateOr`).
- Runtime names (`displayName`, `badgeShort`), release tags, asset names, catalog file paths and parser messages are data and are shown as they are. Language names in the game-language combo come from .NET's `CultureInfo.NativeName`.

---

## 6. How to Add a New Language (Zero Code Required)

1. Copy `locales/pt-BR.json` (the canonical baseline) or `locales/en-US.json` to `locales/<your-bcp47-code>.json` (for example, `locales/es-ES.json`).
2. Update the `_meta` header (`code`, `nativeName`, `englishName`, `author`).
3. Translate as many keys as desired (you can leave untranslated keys out — they automatically fall back to `pt-BR`) and place the file in `locales/` or `<LL_Workspace>/locales/`. Restarting is not even required if reloaded from Settings.
