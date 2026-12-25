<script lang="ts">
  import {
    THEME_PRESETS,
    THEME_TOKEN_KEYS,
    contrastRatio,
    formatCssSnippet,
    getPresetTokens,
    type ThemeId,
    type ThemeState,
    type ThemeTokenKey,
  } from '../lib/theme'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    themeState: ThemeState
    onSelectPreset: (preset: ThemeId) => void
    onChangeToken: (key: ThemeTokenKey, hex: string) => void
    onResetOverrides: () => void
  }

  let { t, themeState, onSelectPreset, onChangeToken, onResetOverrides }: Props = $props()

  let copied = $state(false)

  const effectiveTokens = $derived({
    ...getPresetTokens(themeState.preset),
    ...themeState.overrides,
  })
  const fgBgRatio = $derived(contrastRatio(effectiveTokens.fg, effectiveTokens.bg))
  const accentRatio = $derived(contrastRatio(effectiveTokens['accent-fg'], effectiveTokens.accent))
  const overrideCount = $derived(Object.keys(themeState.overrides).length)

  function handleHexInput(key: ThemeTokenKey, raw: string) {
    const trimmed = raw.trim()
    if (/^#[0-9a-fA-F]{6}$/.test(trimmed)) {
      onChangeToken(key, trimmed.toLowerCase())
    }
  }

  async function copyCss() {
    const snippet = formatCssSnippet(effectiveTokens)
    try {
      await navigator.clipboard.writeText(snippet)
      copied = true
      setTimeout(() => (copied = false), 1800)
    } catch {
      // Clipboard may be unavailable in restricted contexts.
    }
  }
</script>

<div class="stack">
  <section class="card">
    <div class="row-between" style="margin-bottom: 12px;">
      <div>
        <h2 class="runtime-title">{t('settings.appearance')}</h2>
        <p class="page-subtitle">{t('settings.appearance_hint')}</p>
      </div>
      <div class="row-wrap">
        <button type="button" class="btn btn-sm" onclick={copyCss}>
          {copied ? t('logs.copied') : t('palette.copy_css')}
        </button>
        <button
          type="button"
          class="btn btn-sm"
          disabled={overrideCount === 0}
          onclick={onResetOverrides}
        >
          {t('palette.reset')}
        </button>
      </div>
    </div>

    <div class="theme-swatches">
      {#each THEME_PRESETS as preset}
        <button
          type="button"
          class={['swatch-chip', themeState.preset === preset.id && 'active']}
          onclick={() => onSelectPreset(preset.id)}
        >
          <span class="swatch-dot" style={`background: ${preset.tokens.accent}`}></span>
          <span>{t(preset.labelKey)}</span>
        </button>
      {/each}
    </div>
  </section>

  <section class="card">
    <div class="row-between" style="margin-bottom: 10px;">
      <h2 class="runtime-title">{t('palette.contrast_title')}</h2>
      <div class="row-wrap">
        <span class={['badge', fgBgRatio >= 4.5 ? 'badge-ok' : 'badge-danger']}>
          {t('palette.contrast_fg_bg', { ratio: fgBgRatio.toFixed(2) })}
        </span>
        <span class={['badge', accentRatio >= 4.5 ? 'badge-ok' : 'badge-danger']}>
          {t('palette.contrast_accent', { ratio: accentRatio.toFixed(2) })}
        </span>
      </div>
    </div>
    <p class="page-subtitle">{t('palette.contrast_hint')}</p>
  </section>

  <section class="card">
    <div class="row-between" style="margin-bottom: 12px;">
      <h2 class="runtime-title">{t('palette.tokens_title')}</h2>
      {#if overrideCount > 0}
        <span class="badge badge-warn">
          {t('palette.override_count', { count: overrideCount })}
        </span>
      {/if}
    </div>

    <div class="grid-cards">
      {#each THEME_TOKEN_KEYS as key}
        <div
          class="row-between"
          style="padding: 8px 10px; border: 1px solid var(--border); border-radius: var(--r-in); background: var(--surface);"
        >
          <label for={`tok-${key}`} class="kv-label" style="font-family: var(--font-mono);">
            --{key}
          </label>
          <div class="row-wrap" style="gap: 6px; flex-wrap: nowrap;">
            <input
              id={`tok-${key}`}
              type="color"
              value={effectiveTokens[key]}
              aria-label={key}
              oninput={(e) => onChangeToken(key, (e.currentTarget as HTMLInputElement).value)}
              style="width: 32px; height: 28px; padding: 0; border: 1px solid var(--border-strong); border-radius: var(--r-in); background: transparent; cursor: pointer;"
            />
            <input
              type="text"
              class="input"
              style="width: 84px; height: 28px; font-family: var(--font-mono); font-size: 12px;"
              value={effectiveTokens[key]}
              aria-label={`${key} hex`}
              onchange={(e) => handleHexInput(key, (e.currentTarget as HTMLInputElement).value)}
            />
          </div>
        </div>
      {/each}
    </div>
  </section>
</div>
