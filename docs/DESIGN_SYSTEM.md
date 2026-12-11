# LL (Larp Launcher) — Visual Design System

## 1. Visual Inspiration & Aesthetic Direction

LL's visual identity is directly inspired by **[4lwayz/portwatch-vi](https://github.com/4lwayz/portwatch-vi)**:

- **Clean, High-Contrast Surfaces**: Uncluttered cards with crisp `1px` borders, generous whitespace, and clear visual hierarchy.
- **Vice / Sunset Signature Accent**: A vivid violet-to-magenta-to-tangerine gradient (`#7A5CFF` → `#FF2E7E` → `#FF8A3D`) reserved for primary CTAs, active progress bars, and hero status indicators.
- **Telemetry-First Clarity**: Hardware specs, VRAM budgets, driver versions, version tags, and download speeds always render in `tabular-nums` so columns never jitter.
- **Dual Theme Support**: Dark-first default (ideal for a game launcher) paired with a crisp Light mode inspired by PortWatch VI's signature white surface palette. Users can choose **System**, **Dark**, or **Light**.
- **Progressive Disclosure**: Essential actions (**Launch**, **Recommended Preset**, **Update Available**) sit up front; expert `LARP_*` toggles and shader hashes stay tucked cleanly in the **Problems / Expert** section.

---

## 2. Color Tokens (Exact Palette)

All colors must be defined in `LL.App/Styles/Tokens.axaml` using Avalonia `ThemeDictionaries` (`Dark` and `Light`) and referenced via `DynamicResource`.

### Surface, Border & Typography Tokens

| Semantic Token | Dark Theme (`Dark`) | Light Theme (`Light`) | Usage |
|---|---|---|---|
| `LlBgBrush` | `#0B0C12` | `#FFFFFF` | Main window background canvas |
| `LlSurfaceBrush` | `#12131C` | `#FFFFFF` | Primary cards, modals, panels |
| `LlSurfaceSoftBrush` | `#161722` | `#F6F7FA` | Secondary containers, recessed inputs, table rows |
| `LlSurfaceElevatedBrush` | `#1D1F2C` | `#EEF0F5` | Hover states, active chips, elevated popovers |
| `LlNavBgBrush` | `#CC0B0C12` | `#D1FFFFFF` | Top navigation bar glass fill (~80–82% opacity) |
| `LlBorderBrush` | `#262838` | `#EBECF1` | Default `1px` card and divider strokes |
| `LlBorderStrongBrush` | `#34374A` | `#DFE1E9` | Input borders, focused tracks, button outlines |
| `LlTrackBrush` | `#262838` | `#E3E5EC` | Progress bar / slider track background |
| `LlInkBrush` | `#ECEEF3` | `#0D0E14` | Primary headings and body text |
| `LlInkSecondaryBrush` | `#C9CCD6` | `#2B2D38` | Subheadings, secondary labels |
| `LlMutedBrush` | `#9297A7` | `#6B6F7E` | Helper text, timestamps, metadata captions |
| `LlFaintBrush` | `#6D7283` | `#9A9EAC` | Disabled labels, subtle placeholders |
| `LlModalScrimBrush` | `#B3050609` | `#730D0E14` | Dimmed backdrop behind modal dialogs (`Border.ll-modal-scrim`) |

### Brand Gradient & Accent Tokens

| Token | Value | Usage |
|---|---|---|
| `LlAccentViolet` | `#7A5CFF` | Focus ring (`45%` alpha), active nav pill border, violet accent |
| `LlAccentPink` | `#FF2E7E` | Gradient midpoint, highlight indicators |
| `LlAccentOrange` | `#FF8A3D` | Gradient endpoint, active release highlights |
| `LlAccentGold` | `#FFC24D` | Shader recompile notice / milestone badge |
| `LlGradientAccentBrush` | `LinearGradient(#7A5CFF 0%, #FF2E7E 55%, #FF8A3D 100%)` | Primary **Play / Launch** CTA, update progress bar, brand ring mark |
| `LlGradientSoftBrush` | `LinearGradient(#1F7A5CFF, #1FFF2E7E, #1FFF8A3D)` | Highlighted card banners (12% opacity wash) |

### Semantic Status Tokens

| Status | Dark BG / Border / FG | Light BG / Border / FG | Usage |
|---|---|---|---|
| **Success / Ready** | `#0F2A1F` / `#1D5A3F` / `#4FD69A` | `#E8F8F0` / `#B7E7CF` / `#0D7A4E` | Ready to launch, SHA-256 verified, up-to-date |
| **Warning / Recompile** | `#2A1A0C` / `#5C3B1A` / `#FFA66B` | `#FFF3E8` / `#F5CFA8` / `#A14708` | Shader recompile expected, low page file warning |
| **Error / Crash** | `#2C1214` / `#5C2428` / `#FF8A8E` | `#FFF1F1` / `#F3C2C4` / `#B4262B` | Device removed, unsupported GPU, checksum mismatch |
| **Info / Advisory** | `#171530` / `#3B3363` / `#AD9BFF` | `#FAF9FF` / `#DDD7FF` / `#5136D6` | Smart preset explanation, release notes callout |

### Hardware & Platform Vendor Badges

| Vendor / Platform | Dark Foreground | Light Foreground | Usage |
|---|---|---|---|
| **AMD Radeon** | `#FF7B7B` | `#C8102E` | GPU badge (`RX 6000 / 7000 / 9000`) & AMD-specific fixes |
| **NVIDIA GeForce** | `#A3D94A` | `#4A7A00` | GPU badge (`RTX 2000–5000`) & DLSS-G / `nv-profile` |
| **Intel Arc** | `#6CB6FF` | `#0A5FB4` | GPU badge & XeSS 2x–4x indicators |
| **macOS / Apple** | `#C9CED8` | `#4B5160` | Host platform badge on macOS |

### Runtime & Channel Badges (multi-runtime, M4)

Pills that say which runtime (and channel) an installation, a settings screen or a wizard choice belongs to. Each runtime has a Bg / Border / Fg triple in `Tokens.axaml` (`LlRuntime<Name>BgBrush`, `...BorderBrush`, `...FgBrush`); the view picks it with a style class, never a colour.

| Token family | Dark Bg / Border / Fg | Light Bg / Border / Fg | Class |
|---|---|---|---|
| `LlRuntimeLarpAmd*` | `#2A1418` / `#6A2A33` / `#FF8A8A` | `#FDECEE` / `#F3B8C0` / `#A3132B` | `Border.ll-runtime-badge.larpamd` |
| `LlRuntimeLarpCity*` | `#1B1433` / `#43327A` / `#B3A1FF` | `#F0ECFF` / `#CFC3FF` / `#4B2FC2` | `Border.ll-runtime-badge.larpcity` |
| `LlRuntimeCustom*` | `#1A1C26` / `#363A4C` / `#C9CED8` | `#F1F2F6` / `#D5D8E2` / `#3D4252` | `Border.ll-runtime-badge.custom` (user forks) and `Border.ll-channel-badge` (channel, always neutral) |

An experimental runtime (manifest `"experimental": true`, e.g. LarpCity Neo) adds a third pill, `Border.ll-experimental-badge` (*Experimental*), in the Warning palette (`LlWarningBgBrush` / `LlWarningBorderBrush` / `LlWarningFgBrush`) — no new tokens.

Text inside uses `TextBlock.ll-origin-label` (11 px, SemiBold). The class comes from bindings (`Classes.larpcity="{Binding IsLarpCity}"`), so a fork added through `runtimes-catalog/*.json` gets the neutral pill without XAML changes.

---

## 3. Typography & Hierarchy

Bundled font assets in `LL.App/Assets/Fonts/` ensure identical rendering across Windows, macOS, and Linux:

| Role | Font Family | Weights | Size / Line Height | Notes |
|---|---|---|---|---|
| **Hero / Page Title** | `Inter Tight` | `800` (ExtraBold) | `28px / 34px` | Tight tracking (`-0.02em`) |
| **Section Heading** | `Inter Tight` | `700` (Bold) | `18px / 24px` | Card titles and modal headers |
| **Card Subhead** | `Inter Tight` | `600` (SemiBold) | `15px / 20px` | Setting group headers |
| **Body / Description** | `Inter` | `400` / `500` | `14px / 21px` | Every setting carries a concise 1-line helper below it |
| **Caption / Micro** | `Inter` | `500` / `600` | `12px / 16px` | Badges, timestamps, hardware tags |
| **Telemetry / Code** | `JetBrains Mono` | `400` / `600` | `12px–13px` | Exit codes, shader hashes, `LARP_*` env vars, logs (`tabular-nums`) |

> **Script & i18n Typography Note**: Include OS system-UI fallbacks (`PingFang SC`, `Microsoft YaHei`, `Noto Sans CJK`, `Segoe UI`) after `Inter` / `Inter Tight` so CJK, Cyrillic, and accented Latin glyphs render cleanly, and reset tight `-0.02em` heading letter-spacing to `0` when active CJK locales are selected (matching `portwatch-vi`).

---

## 4. Layout, Spacing & Geometry

- **Base Spacing Grid**: `4px` increments (`8px`, `12px`, `16px`, `20px`, `24px`, `32px`).
- **Corner Radii**:
  - Hero Carousel Banner: `26px` (`LlRadiusHero`)
  - Primary Cards & Hero Panels: `22px` (`LlRadiusCard`)
  - Buttons, TextBoxes, ComboBoxes, Navigation Pills: `14px` (`LlRadiusControl`)
  - Status Badges & Chips: `999px` (pill) or `8px` (`LlRadiusChip`)
- **Card Framing**: `1px` solid `LlBorderBrush`, `20px–24px` inner padding, `16px` gap between sibling cards.
- **SPA Navigation Shell**:
  - Collapsible left SPA rail (`236px` expanded / `86px` collapsed with animated width transition) featuring the **original interlocking geometric `LL` monogram** (`Assets/ll-icon.png`), launcher version badge (`v0.2.2`), icon+label navigation pills, and active `larp` installation status card. The vector double-chevron toggle (`Button.ll-rail-toggle`) sits to the right of the brand when expanded and moves **below the centered logo** when collapsed (rotating 180°); collapsed pills become centered icon-only buttons with tooltips.
  - **Collapsible Cards** (`Button.ll-accordion-header`): full-width rounded header with a bare animated chevron (`Path.ll-chevron`, no circular chrome, muted → violet on hover, rotates `-90°` when collapsed), optional count pill (`Border.ll-accordion-count`), and a one-line muted summary (`TextBlock.ll-accordion-summary`, e.g. detected GPU or latest release tag) shown only while collapsed.
  - Top SPA header bar (`58px` height) displaying the active section title, version badge, **expandable Notifications drawer toggle** (clicking any alert navigates to its target screen), prominent **Quick Theme Toggle button**, and zero-clipping inner-bordered `ScrollViewer` (`CrossFade` `200ms`).
  - Responsive layout supporting minimum `1040×680` desktop windows cleanly with fluid grid wrapping.

---

## 5. Core Screen Anatomy

0. **Startup Splash** (`Views/SplashWindow.axaml`, 420×250, no system chrome, transparent window): one `LlSurfaceBrush` card with the `LlRadiusCard` radius and an `LlBorderBrush` border. It holds the gradient LL mark in a 64px `LlBgBrush` tile, **LL** in `LlFontDisplay` Black 30 with the version in an `ll-banner-info` mono pill, and the `LARP LAUNCHER` tagline in `LlMutedBrush`. Below them are an indeterminate `ProgressBar.ll-progress` (Vice gradient on `LlTrackBrush`) and `splash.loading`. It follows the theme like the main window.

1. **Play (Start)**
   - **Hero Game Carousel (Minecraft-Launcher-Inspired)**: Full-bleed `22px` hero showcase using horizontal `PageSlide` transitions, original Vice/Sunset banners (plus optional user-supplied BYOF custom covers), prev/next arrows, animated indicator dots, recommended profile badge, and gradient **Launch** CTA.
   - **Local Installation & BYOF Selector**: Switcher for managed runtimes or pre-configured external local `larp` folders (hydrating `options.ini`, `BUILD.txt`, `game-dir.txt`, `launcher.ini` non-destructively) + executable picker.
   - **Delete Installation** (`Button.ll-danger`, icon-only trash with tooltip, Danger palette): opens a centered modal (`Border.ll-modal-scrim` + `Border.ll-modal`, `22px` radius) explaining what will be removed, with a warning-tinted `CheckBox.ll-check` asking whether `data/` should be deleted too (unchecked by default), and Cancel / Delete actions.
   - **Title Authenticity Banners** (below the executable picker, shield icon): `Border.ll-banner-ok` *Executável autêntico* when the SHA-256 matches; `Border.ll-banner-error` *Executável de fonte desconhecida* with expected/found digests in mono when it does not (`.trusted` switches it to the Warning palette once the user trusted that digest). Launching an untrusted file opens a modal (same scrim/modal styles) whose primary gradient action is *Não confio, cancelar* and whose `ll-danger` action is *Confio, iniciar mesmo assim*, with an opt-in *Lembrar* checkbox.
   - **Hero Launch / Close Button**: while larp runs the gradient **Iniciar com larp** CTA is replaced by an `ll-danger` **Fechar jogo** button (stop-square icon) that reads *Fechando…* while waiting and *Forçar fechamento* when a forced close is offered.
   - **Saves Card** (collapsible, count pill, "last backup" summary): *Fazer backup agora* / *Abrir pasta* actions, a warning banner while the game runs, and one `ll-card-soft` row per backup (localized date, installation · files · size, `Automático` origin-style badge for safety backups) with *Restaurar* (`ll-secondary`) and an icon-only trash (`ll-danger`). Restore/delete use the shared modal.
   - **Running Tag** (`Border.ll-running-badge` + `Ellipse.ll-pulse-dot`): Success-palette pill *Em execução* with the larp PID in mono, shown next to the hero **Launch** CTA and in the output card header while `larp.exe` runs; the dot breathes `1 → 0.2` opacity (`1.4s`, sine, alternate, infinite).
   - **larp Output Card**: collapsible card (same accordion header, line-count pill, last line as collapsed summary) holding a `Border.ll-console` box with virtualized `SelectableTextBlock.ll-console-line` rows (mono `11.5`, no wrap, horizontal scroll, `300px` max height, auto-scroll pinned to the newest line unless the user scrolled up), plus **Copiar** / **Limpar** actions. Visible while running and after a session.
   - **Command Preview Card**: selectable monospace command line with a header **Copy** button (copy icon → *Copiado* for ~2 s).
   - **Runtime & Channel Pills** (`Border.ll-runtime-badge` + `Border.ll-channel-badge`): every installation entry starts with its runtime (`larp-amd`, `LarpCity`, fork) and, for multi-channel runtimes, its channel (`Windows · NVIDIA`). The same pills mark the runtime a Graphics/Controls screen is configuring (*Configurando para*), the Updates installed list and the wizard's runtime choice.
   - **Runtime Compatibility Banner** (`Border.ll-banner-warn`, below the picker): shown when the active installation's channel is not built for the detected OS/GPU (e.g. a LarpCity NVIDIA build on an AMD card), naming the channel that fits; launching stays allowed.
   - **Installation Origin Badges** (`Border.ll-origin-badge`): every picker entry shows its origin — `.managed` (Info palette + download icon, *Baixada pelo LL*) for runtimes under `runtimes/larp/<tag>/`, or `.local` (Warning palette + folder icon, *Pasta local*) for user-selected folders — followed by its trimmed root path (full path in tooltip).
   - **Releases & Notifications Cards**: Release highlights render through the same native Markdown renderer as Updates (`MarkdownDocumentParser.ParseBulletItem` + `MarkdownInlines`): bold, italic, inline code chips, and link labels — never raw `**` / `` ` `` tokens.
   - **Preflight Health Strip & Hardware Card**: Compact status pills checking Game Folder validity, RAM + Page File (`>= 11 GB`), GPU Mesh Shader support (`RX 6000+` / `RTX 2000+`), and installed `larp` version.
2. **Graphics & Smart Presets**
   - Display mode (`Windowed`, `Borderless`, `Fullscreen`), target refresh, HDR10 (`LARP_HDR`, paper white / max nits), FPS cap, Upscaler, Frame Generation (`XeSS 2x`, `FSR 2x`, `DLSS-G`), Low Latency (`Anti-Lag 2`, `Reflex`), Stream Budget.
   - Unsupported options for the detected GPU vendor are hidden or cleanly gated with an explanation tooltip.
   - **Capability-gated runtime section**: settings a runtime declares in its manifest (`capabilities`) appear only for it — DittoSR in the upscaler list, frame generation multiplier (2x–6x), NVIDIA Reflex (Off/On/Boost), output resolution and upscaler scale, GPU memory budget (`--card-budget`), game language (`--lang`). Every combo shows translated labels (`enum.*` keys), never enum names; "Padrão do runtime" stores nothing so the runtime (or its in-game menu) decides.
   - **Manifest `extraOptions`**: listed under *Gráficos avançados do runtime* / *Opções avançadas do runtime* (and *Controles avançados do runtime* on Controls) as `CheckBox` (bool), `ComboBox` (enum) or `TextBox.ll-input` (int/string), with the `LARP_*` key in mono on the right; filtered by the option's `os` / `gpuVendors`. Only values that differ from the manifest default are stored.
3. **Controls**
   - Input mode (`Auto`, `Mouse & Keyboard`, `Gamepad`), prompt icon style (`Auto`, `Xbox`, `PlayStation`, `Key Caps`), DualSense adaptive triggers/lightbar (`LARP_DS_*`), mouse sensitivity/invert, and `bindings.ini` keymap editor.
4. **Updates & Changelogs**
   - Automatically fetches the selected runtime's releases and `manoel0810/LL` upon opening the view.
   - **Runtime → channel → release** pickers: a runtime `ComboBox` (every catalog runtime), a channel `ComboBox` shown only for multi-channel runtimes whose first entry is *Automático (canal recomendado)*, and an *Incluir versões candidatas (RC)* checkbox (RC releases carry an `RC` pill). Choices are remembered per runtime, and picking another runtime loads its releases. A `ll-banner-warn` appears when the chosen channel is not built for the detected hardware. Experimental runtimes carry the *Experimental* pill in the runtime combo and, when selected, a `ll-banner-warn` explaining that they are test builds with their own folder that share the saves (back them up first). When a channel has only RCs (LarpCity Arc today), the status line says so and points at the RC checkbox instead of *Nenhuma versão encontrada*.
   - **Package card** (`ll-card-soft`): the asset that will be downloaded (mono, with size), where its SHA-256 comes from (GitHub digest, `SHA256SUMS.txt`, release notes) or, in the Warning colour, that none is published and LL will refuse it; and, when the release has an UPDATE package and an LL-managed installation of the same channel exists, a FULL / UPDATE `RadioButton` pair naming that base.
   - **LL self-update card**: never claims *atualizado* without an answer from GitHub — before the first check it says it has not looked yet, and a failed or rate-limited check says so (with the error). *Baixar atualização do LL* and *Reiniciar e instalar* are disabled while the screen is busy.
   - **Tri-state shader cache notice**: `ll-banner-ok` (cache kept), `ll-banner-warn` (partial recompile), `ll-banner-error` (full recompile, 10–30 min) or `ll-banner-info` when the notes do not say; the notes' own sentence follows untranslated.
   - Renders changelogs as rich structured Markdown typography (bold headings, bullet lists, italics, inline monospace code chips via `MarkdownDocumentParser`; brushes are bound to theme resources so Dark/Light switching repaints instantly) instead of raw Markdown text, with prominent **"Shader Recompile Required"** alerts, 1-click non-destructive installs (automatically syncing the Home installation list), and **Installed Versions / Rollback** list showing every runtime's installations with runtime/channel pills.
5. **First-Run Setup Wizard** (optional)
   - Shown once on a real first run (no game path, no active `larp` runtime, wizard never finished) as a `640px` modal (`Border.ll-modal.ll-wizard` over `Border.ll-modal-scrim`, `ZIndex 50`). Header: *Etapa N de 3* counter, title and a **Fechar** button; below it three `Border.ll-wizard-segment` bars (`LlTrackBrush`, `.reached` → `LlGradientAccentBrush`).
   - **Step 1 — Game folder**: `TextBox.ll-input` + *Procurar...* folder picker; `ll-banner-ok` when `game_scarlett_master.exe` is found, `ll-banner-warn` otherwise. *Continuar* stays disabled until the folder is valid.
   - **Step 2 — larp version**: a runtime `ComboBox` (runtime + channel pills and a *Recomendado* badge) ordered by `RuntimeCatalog.RecommendRuntimes` — NVIDIA on Windows → LarpCity `windows-nvidia`; AMD on Windows → LarpCity `windows-amd` and `larp-amd` both highlighted; Intel → LarpCity `windows-arc`; Linux → LarpCity `linux-proton` — with a one-line explanation; then a `ComboBox.ll-combo` of that runtime's stable releases for the channel (newest first) labelled *Recomendada* (latest stable) and *Instalada*; the primary action reads *Instalar e continuar* or *Usar esta versão* (activate only), with an `ll-progress` bar while fetching/installing and *Tentar novamente* when offline.
   - **Step 3 — Recommended settings**: mono hardware summary plus an `ll-card-soft` list of the active runtime adapter's recommendation (`SmartPresetEngine` for `larp-amd`, `LarpCityGuidance` for LarpCity) (console profile, display mode, upscaler, frame generation, low latency, stream budget, HDR10); *Aplicar e concluir* or *Concluir sem aplicar*.
   - Footer: *Voltar* (steps 2–3) and *Pular etapa* on every step; closing at any point keeps what was already applied and never reopens automatically. **Settings → Abrir assistente de configuração** runs it again.
6. **Diagnostics & Problems**
   - Symptom-to-fix cards (e.g., *Device Removed `-2005270523`*, *Shader Build Crash `-1073741819`*, *FSR Flicker*, *Blue Map on 8 GB VRAM*).
   - Expert overrides (`LARP_LEAVE_OUT`, `LARP_AMD_LEAVE_OUT`, `compile_threads`, `pipeline_hold`) separated clearly with a **Reset to Defaults** action.
   - **Export Sanitized Log Zip** button wrapping `larp.exe zip-logs` + launcher diagnostics with usernames stripped.
7. **Settings → Runtime Catalog**
   - Lists every catalog runtime as an `ll-card-soft` row (name, id in mono, its channels) with an origin badge: *Embutido* (`ll-origin-badge.managed`) or *Seu catálogo* (`ll-origin-badge.local`) for files in `<Workspace>/runtimes-catalog/`.
   - Files that failed to load appear in a `ll-banner-warn` with their path (mono) and the parser's message, as written.
   - The user catalog folder in mono, with *Abrir pasta de catálogos* and *Recarregar catálogos* (`ll-secondary`) and a one-line result (*N runtimes carregados*).

---

## 6. Strict Styling Rules for Contributors & AI Agents

1. **Never hardcode hex colors** (`#0B0C12`, `#FFFFFF`, etc.) inside any View `.axaml` or C# file. Only `Styles/Tokens.axaml` defines palette hex values.
2. **Always use `{DynamicResource Ll...}`** so Dark/Light theme switching applies instantaneously without restarting the app.
3. **Do not invent ad-hoc radii or shadows**; reuse `LlRadiusCard` (`22`) and `LlRadiusControl` (`14`) and shared button/card styles in `Styles/Controls.axaml`.
4. **Always enforce `FontFeature` tabular numbers** on FPS, VRAM, file size, percentage, and version strings.
5. **Zero hardcoded user-facing strings** in Views or ViewModels: bind all visible labels, tooltips, and dialogs to localization keys (`{loc:Tr ...}` / `ILocalizationService`), and keep button/tab widths flexible (`MinWidth` instead of fixed `Width`) to accommodate ~30% text expansion across languages.
