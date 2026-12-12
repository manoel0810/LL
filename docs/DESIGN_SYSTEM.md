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
| `LlHeroReadyBrush` / `LlHeroBlockedBrush` | `#3DDC97` / `#FFB547` | Play hero state dot and "what is missing" line (same in both themes: they sit on the dark cover scrim) |
| `LlHeroBottomScrimBrush` | `LinearGradient(top #000B0C12 35% → bottom #E60B0C12)` | Bottom fade that keeps the hero title and Play button readable over any cover |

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
  - Play Hero: `26px` (`LlRadiusHero`)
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

0. **Startup Splash** (`Views/SplashWindow.axaml`, 420×270, no system chrome, transparent window): one `LlSurfaceBrush` card with the `LlRadiusCard` radius and an `LlBorderBrush` border. It holds the gradient LL mark in a 64px `LlBgBrush` tile, **LL** in `LlFontDisplay` Black 30 with the version in an `ll-banner-info` mono pill, and the `LARP LAUNCHER` tagline in `LlMutedBrush`. Below them are a `ProgressBar.ll-progress` (Vice gradient on `LlTrackBrush`, indeterminate except while a reset deletes files) and the status line (`splash.loading`, or the reset steps with *Seus saves e backups estão preservados.* below). It follows the theme like the main window.

1. **Play (Start)** — one hero, one setup card, one system card; everything else is collapsed or shown only when it applies. Notifications live only in the header bell drawer, and release notes only in Updates.
   - **Hero** (`340px`, `LlRadiusHero`, clipped): the title's cover (a *Seus títulos* entry's image, else `Assets/Banners/banner-horizon.jpg`) under `LlHeroScrimBrush` + `LlHeroBottomScrimBrush`. Bottom-left, in order: the **state pill** `Border.ll-hero-state` (`Ellipse.ll-state-dot`: `LlHeroReadyBrush` *Pronto para jogar*, `.blocked` → `LlHeroBlockedBrush` *Falta pouco*, `.running` → `LlAccentPinkBrush` *Iniciando… / Em execução*), the **title** (`TextBlock.ll-hero-game-title`, display 38 ExtraBold: library title, else the executable's folder name, else *Escolha seu título*), a meta line (`TextBlock.ll-hero-meta`: runtime · channel · version · console profile), then the actions: `Button.ll-primary.ll-play` (▶ **Jogar**, 17px, `34,13` padding), replaced while larp runs by `ll-danger` **Fechar jogo** (*Fechando…* / *Forçar fechamento*) + the PID `ll-running-badge`. When Play is not possible the hero says the **one** thing to fix (`LlHeroBlockedBrush` line) with one `ll-hero-secondary` action: *Baixar runtime* (no runtime) → Updates, or *Escolher executável* (no title) → file picker. *Trocar capa* (`ll-hero-secondary`, top-right) picks a cover for the current title.
   - **Last result banner** (below the hero, with a `Button.ll-status-close` ×): `ll-banner-ok` (session ended normally, folder imported, installation deleted), `ll-banner-error` (launch failed, crash with exit code/detail/log, title not found), `ll-banner-info` otherwise. Idle and in-progress texts are never shown (the state pill covers them), and it clears when the title changes.
   - **Seus títulos** (only after the user added one): a horizontal strip of `Button.ll-title-tile` covers (`Border.ll-title-cover`, 176×99, `.active` → violet border) plus an *Adicionar título* tile; clicking one makes it the title Play starts.
   - **Configuração card**: three rows with `TextBlock.ll-field-label` labels.
     - *Runtime*: the installation `ComboBox` (runtime/channel/experimental pills, version, size; only local folders get the `.local` origin badge) + two square `Button.ll-secondary.ll-icon` buttons: add a local larp folder (folder picker) and delete (`.danger`, red only on hover; opens the delete modal that asks about `data/`). The compatibility `ll-banner-warn` appears below when the channel does not fit this PC.
     - *Executável do título (BYOF)*: an `ll-row` with the file name (mono), an integrity `Border.ll-tag` (*Autêntico* green, *Fonte desconhecida* `.error`, *Verificando…*, *Não verificado*) and the folder (prefix-trimmed, full path as tooltip), with *Escolher… / Alterar…*. An unknown source adds the `ll-banner-error` with expected/found SHA-256 (`.trusted` → warning palette); launching it opens the trust modal (*Não confio, cancelar* / *Confio, iniciar mesmo assim*, optional *Lembrar*).
     - *Perfil recomendado para este PC*: `Xbox Series X · 16 GB de VRAM` with *Aplicar*, or an *Em uso* tag once the profile matches.
   - **Right column**: an `ll-banner-info` card *Nova versão do runtime: {tag}* + *Ver* (→ Updates) only when the active runtime's newest release is not installed; **Seu PC** card (GPU, CPU, RAM + page file, driver; square rescan button) ending in a green *Tudo certo para iniciar* tag or one `ll-banner-warn` per real PC problem.
   - **larp Output** (collapsible; visible while running and after a session): `Border.ll-console` with virtualized `SelectableTextBlock.ll-console-line` rows (mono `11.5`, no wrap, `300px` max, pinned to the newest line unless scrolled up), *Copiar* / *Limpar*.
   - **Saves** (collapsible, count pill, "last backup" summary): *Fazer backup agora* / *Abrir pasta*, a warning while the game runs, one `ll-row` per backup with *Restaurar* and a `.danger` icon trash; restore/delete use the shared modal.
   - **Avançado** (collapsed by default): the exact command line in an `ll-console` with *Copiar*.
   - **Runtime & Channel Pills** (`Border.ll-runtime-badge` + `Border.ll-channel-badge`) are shared with Graphics/Controls (*Configurando para*), the Updates installed list and the wizard.
2. **Graphics & Smart Presets** — one column of themed cards; the window header is the only "Gráficos" title and there is no save button.
   - **Context strip** (`ll-card-soft`): *Configurando para* + runtime/channel/experimental pills and *As mudanças são salvas na hora e valem a partir do próximo Jogar* (every change goes to the profile and autosaves; `options.ini` is written at launch). Right side, when hardware is known: `ll-secondary` *Usar recomendado* (same `RecommendProfile` as Play) or an *Recomendado em uso* `Border.ll-tag.active`, with the short summary (console · VRAM) under it.
   - **Settings rows** (`StackPanel.ll-settings` of `Grid.ll-setting-row`): name (`ll-setting-label`, SemiBold 13.5) with one short `ll-setting-hint` line on the left, the control on the right (`ll-setting-control`, 250px combo/text box, or a `ToggleSwitch.ll-toggle` with the violet accent instead of a check box). Text boxes that mean "runtime decides" show *Automático* / *Do jogo* as watermark. Env keys (`LARP_HDR`, `fg_hudless`, extras) are tooltips, never inline text.
   - **Cards**: *Tela* (console profile, display mode, output resolution¹, HDR10, game language¹), *Upscaling e geração de quadros* (upscaler, upscaler scale¹ only when an upscaler is on, frame generation, then multiplier¹, pacing and HUD-less frames only while frame generation is on), *Latência* (low latency² — Anti-Lag 2, NVIDIA Reflex¹ only on NVIDIA cards), *Memória de vídeo* (streaming budget, GPU memory limit¹), *Mais opções deste runtime* (manifest graphics `extraOptions`), and a collapsed **Avançado** accordion with a count pill for manifest advanced `extraOptions`. ¹ = capability-gated: shown only when the active runtime's manifest declares it (DittoSR also joins the upscaler list). ² = hidden when the manifest lists its variable in `unreadEnvironment` (as HUD-less frames, `LARP_FG_HUDLESS`).
   - Every combo shows translated labels (`enum.*` keys), never enum names; "Padrão do runtime" stores nothing so the runtime (or its in-game menu) decides. `extraOptions` are filtered by the option's `os` / `gpuVendors`, and only values that differ from the manifest default are stored.
3. **Controls** — same anatomy as Graphics (context strip with *Configurando para* and the autosave note, then `ll-card`s of `Grid.ll-setting-row`s; no title, no save button).
   - **Entrada**: input mode (`Auto`, `Mouse e teclado`, `Controle`) and button icons (`Auto`, `Xbox`, `PlayStation`, `Teclado`).
   - **Mouse e câmera**: sensitivity as a `Slider.ll-slider` (accent violet, 0.20–4.00 in 0.05 steps) with a tabular readout in the launcher's number format and a square ↺ reset (disabled at 1.00x); invert vertical axis, invert selection-wheel scrolling and center camera while driving as `ToggleSwitch.ll-toggle`.
   - **Mouse e câmera** is hidden on a runtime whose manifest lists `LARP_MOUSE_SENS` in `unreadEnvironment` (VODKA reads them from its `bindings.ini`).
   - **DualSense**: adaptive triggers; trigger strength¹ and trigger rumble only while the triggers are on; haptics¹ and touchpad¹. **Barra de LED** is a choice, not a free text box, the same on every runtime: *Segue o jogo* (default, passes nothing), *Desligada* (passes `off`) or *Cor personalizada*, which reveals a mono `RRGGBB` box next to a `Border.ll-color-swatch` live preview and an `.error` hint while the code is incomplete (the last valid colour stays stored). ¹ = capability-gated by the runtime manifest.
   - **Mais opções deste runtime**: manifest controls `extraOptions` as the same setting rows (env key as tooltip).
3b. **Opções do runtime** (`Views/RuntimeOptionsView.axaml`, sidebar after Controls, sliders icon) — the runtime's own options, with the runtime's own (untranslated) text.
   - **Context strip** (`ll-card-soft`): *Configurando para* pills, one line on where the options come from and that they save at once for this runtime and version only, *{count} opções ... ficam em Gráficos e Controles* when LL hides some, and a 260px *Buscar em todas as abas* `ll-input` with the save status (*Salvo* muted, errors in `LlErrorFgBrush`) under it.
   - **Tabs**: a wrap of `Button.ll-chip` (pill, `LlSurfaceSoftBrush`; `.selected` → `LlGradientAccentBrush` with `LlOnAccentBrush` text), one per runtime tab. A search lists matches across tabs, each card naming its tab in muted 11.5.
   - **Cards**: one `ll-card` per section (its title wraps), rows as `Grid.ll-setting-row` in a `StackPanel.ll-settings`: label + `Border.ll-tag.rc` *Vale no próximo início* (restart) + `Border.ll-tag` *Recomendado: x*, the runtime's text as `ll-setting-hint`, an idle reason in `LlWarningFgBrush`. Control on the right: `ll-combo` (choices; *Padrão do jogo (value)* for the game's default), `Slider.ll-slider` 240px with a tabular readout, or `ll-input` (keys, numbers, switches) with *Valor inválido* in `LlErrorFgBrush`. The key is the row's tooltip.
   - **Empty**: one `ll-card` *Nenhuma opção própria* when there is no installation or the runtime ships no `launcher-options.json`.
4. **Updates & Changelogs** — three cards, one job each; the window header is the only "Atualizações" title.
   - **Runtimes instalados**: one `Border.ll-row` per installation (runtime/channel/experimental pills, version, size, root path as tooltip). The installation Play starts has `.active` (Success border) and an *Em uso* `Border.ll-tag.active`; every other row has a single *Usar* `ll-secondary` button. There is no "activate" button for the version already in use.
   - **Baixar versões**: header with the title and a square refresh `Button.ll-secondary.ll-icon` (`↻`, tooltip *Procurar versões novas*; the screen also fetches on open). Filters in one row: runtime `ComboBox` (with the *Experimental* pill), channel `ComboBox` only for multi-channel runtimes (first entry *Automático*), *Incluir versões candidatas (RC)*. At most these banners, and only when relevant: experimental runtime, channel not built for this hardware, and a list problem (offline, rate limit) while older results stay visible. A thin indeterminate bar shows while fetching.
     - **Master/detail**: left, `ListBox.ll-release-list` with every version (tag, date and `Border.ll-tag` markers *Em uso* / *Instalada* / *Mais recente* / `RC`); an empty list says why (not loaded yet, nothing in this channel, only RCs, error). Right, the selected version: tag (display font), release title, date, then **one adaptive action**: `ll-primary` *Instalar {tag}* / *Atualizar para {tag}* (UPDATE package), or disabled *Já instalada* plus *Usar esta versão* when installed but not in use, or the *Esta é a versão que o Jogar usa* tag. Install is also disabled while busy, when the channel has no package or when no SHA-256 is published. Progress and the action's result (info / `ll-banner-ok` / `ll-banner-error`) appear right under the button; the idle "ready" status is never shown.
     - Package line (mono, with size) and checksum source in muted text; a missing checksum becomes an `ll-banner-warn`. FULL / UPDATE radios only when an UPDATE package and a same-channel managed base exist. Shader cache: one `ll-banner-ok` / `-warn` / `-error` title (the notes' own sentence as tooltip), or a muted line when the notes do not say. Filters, list and radios are locked while a version installs.
     - *Novidades*: the release notes as structured Markdown (`MarkdownDocumentParser` + `MarkdownInlines`, theme-bound brushes) in an `ll-card-soft` capped at 340 px.
   - **Launcher LL**: one row — title, current version chip and one status line on the left, at most one button on the right (*Baixar atualização do LL*, then *Reiniciar e instalar*). It never claims *atualizado* without an answer from GitHub, and a failed or rate-limited check says so.
5. **First-Run Setup Wizard** (optional)
   - Shown once on a real first run (no game path, no active `larp` runtime, wizard never finished) as a `640px` modal (`Border.ll-modal.ll-wizard` over `Border.ll-modal-scrim`, `ZIndex 50`). Header: *Etapa N de 3* counter, title and a **Fechar** button; below it three `Border.ll-wizard-segment` bars (`LlTrackBrush`, `.reached` → `LlGradientAccentBrush`).
   - **Step 1 — Game folder**: `TextBox.ll-input` + *Procurar...* folder picker; `ll-banner-ok` when `game_scarlett_master.exe` is found, `ll-banner-warn` otherwise. *Continuar* stays disabled until the folder is valid.
   - **Step 2 — larp version**: a runtime `ComboBox` (runtime + channel pills and a *Recomendado* badge) ordered by `RuntimeCatalog.RecommendRuntimes` — NVIDIA on Windows → LarpCity `windows-nvidia`; AMD on Windows → LarpCity `windows-amd` and `larp-amd` both highlighted; Intel → LarpCity `windows-arc`; Linux → LarpCity `linux-proton` — with a one-line explanation; then a `ComboBox.ll-combo` of that runtime's stable releases for the channel (newest first) labelled *Recomendada* (latest stable) and *Instalada*; the primary action reads *Instalar e continuar* or *Usar esta versão* (activate only), with an `ll-progress` bar while fetching/installing and *Tentar novamente* when offline.
   - **Step 3 — Recommended settings**: mono hardware summary plus an `ll-card-soft` list of the active runtime adapter's recommendation (`SmartPresetEngine` for `larp-amd`, `LarpCityGuidance` for LarpCity) (console profile, display mode, upscaler, frame generation, low latency, stream budget, HDR10); *Aplicar e concluir* (stores the profile and updates only the keys the installation's `options.ini` already declares; an unreadable file is left alone and the error shows in the step) or *Concluir sem aplicar*.
   - Footer: *Voltar* (steps 2–3) and *Pular etapa* on every step; closing at any point keeps what was already applied and never reopens automatically. **Settings → Abrir assistente de configuração** runs it again.
6. **Diagnostics & Problems** — no title; at most three blocks, the first only when it applies.
   - **Last session** (`ll-banner-warn`, only after a failed exit): *O último jogo fechou com erro*, the translated `CrashAdvice` text, and only the buttons its `RecommendedFixAction` points to — *Usar wave32* (larp-amd lineage, while not already set), *Ver atualizações* (→ Updates), *Gerar pacote de logs* — plus an `ll-status-close` ✕ that clears the advice.
   - **Pacote de logs** (`ll-card`): one line on what the ZIP holds (LL + runtime logs, user name removed) and an `ll-primary` *Gerar pacote de logs* on the right (disabled while running, thin indeterminate bar). Success is an `ll-banner-ok` with the file name in mono (full path as tooltip) and *Abrir pasta*; failure an `ll-banner-error`. The security reminder (never run `irm | iex` from issue comments) is a small muted line with a warning-coloured `!` inside this card, not a red banner over the screen.
   - **Solução de problemas** (`ll-card` of `Grid.ll-setting-row`s): header with *Configurando para* pills and *Tudo no padrão* / *{count} fora do padrão*, and *Restaurar padrões* enabled only when something changed. Rows: *Desativar mods* (`LARP_NO_MODS`, toggle) and *Shaders ignorados* (`LARP_LEAVE_OUT`, mono box, watermark *Nenhum*) for every runtime; *Largura de wave*, *Threads de compilação de shaders* and *Exclusões AMD* (watermark *Padrão* instead of the literal `default`) only for the larp-amd lineage, since LarpCity ignores them.
7. **Settings** — no title; four cards of `Grid.ll-setting-row`s. Every section opens at its top (the main `ScrollViewer` resets when the content changes).
   - **Aparência**: language `ComboBox` (250px; incomplete catalogs show *({percentage}% traduzido)*) with a square ↻ `ll-icon` that reloads `locales/*.json`; theme (*Seguir sistema* / *Escuro* / *Claro*).
   - **Configuração**: *Assistente de configuração* with *Abrir assistente*; the compatibility wrapper path (mono box, watermark *Nenhum*) only outside Windows.
   - **Armazenamento**: *Pasta do LL* (mono path, start-trimmed, full path as tooltip) with *Abrir pasta*, then two read-only notes: *Saves compartilhados* and *Cache de shaders por runtime*, and last *Redefinir o LL* with an `ll-danger` *Redefinir…*. It opens a modal (ZIndex 43): an `ll-banner-error` saying it cannot be undone and that saves are backed up first, *Fica* / *É apagado* lists, what happens next (LL restarts into the setup wizard), an `ll-banner-warn` while the game runs, and an acknowledgement `ll-check` that must be ticked before *Redefinir e reiniciar* (`ll-danger`) is enabled; a failure shows inline and nothing is deleted. LL then closes and reopens by itself; the startup splash carries the reset: status line (*esperando a janela anterior fechar* → *separando o que será apagado* → *apagando arquivos antigos ({percent}%)* → *Redefinição concluída*), a determinate `ll-progress` bar while files are deleted, and *Seus saves e backups estão preservados.*
   - **Privacidade**: *Enviar relatórios de erro anônimos* (`ll-toggle`) and *O que é enviado* with a *Ver* button that opens an `ll-card-soft` listing each report field and this computer's value (mono key column 150 px), plus what goes with it and what never does. The one-time question is a 420 px `ll-card` floating at the bottom right of the main viewport (ZIndex 15, below the notifications drawer) with *Não enviar* (`ll-secondary`) and *Permitir* (`ll-primary`).
   - **Runtimes**: header with *Pasta de catálogos* (user folder as tooltip) and a square ↻ reload. One `Border.ll-row` per catalog runtime: name (id as tooltip), *Experimental* pill, channels in muted text, origin badge *Embutido* (`ll-origin-badge.managed`) or *Seu catálogo* (`.local`, files in `<Workspace>/runtimes-catalog/`), and a square ↗ that opens that runtime's project page (`homepageUrl`, else its GitHub/Forgejo repository; `owner/repo` as tooltip). Files that failed to load appear in an `ll-banner-warn` with path (mono) and the parser's message; a one-line reload result follows.

---

## 6. Strict Styling Rules for Contributors & AI Agents

1. **Never hardcode hex colors** (`#0B0C12`, `#FFFFFF`, etc.) inside any View `.axaml` or C# file. Only `Styles/Tokens.axaml` defines palette hex values.
2. **Always use `{DynamicResource Ll...}`** so Dark/Light theme switching applies instantaneously without restarting the app.
3. **Do not invent ad-hoc radii or shadows**; reuse `LlRadiusCard` (`22`) and `LlRadiusControl` (`14`) and shared button/card styles in `Styles/Controls.axaml`.
4. **Always enforce `FontFeature` tabular numbers** on FPS, VRAM, file size, percentage, and version strings.
5. **Zero hardcoded user-facing strings** in Views or ViewModels: bind all visible labels, tooltips, and dialogs to localization keys (`{loc:Tr ...}` / `ILocalizationService`), and keep button/tab widths flexible (`MinWidth` instead of fixed `Width`) to accommodate ~30% text expansion across languages.
