<script lang="ts">
  import type { AppInfo, WorkspaceState } from '../lib/ipc'
  import { listLocales } from '../lib/i18n'
  import { THEME_PRESETS, type ThemeId } from '../lib/theme'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    themeId: ThemeId
    locale: string
    appInfo: AppInfo
    catalogCount: number
    workspace: WorkspaceState
    onSelectTheme: (next: ThemeId) => void
    onSelectLocale: (next: string) => void
    onRevealPath: (path: string) => void
  }

  let {
    t,
    themeId,
    locale,
    appInfo,
    catalogCount,
    workspace,
    onSelectTheme,
    onSelectLocale,
    onRevealPath,
  }: Props = $props()

  const locales = listLocales()
</script>

<header class="page-header">
  <div>
    <h1 class="page-title">{t('settings.title')}</h1>
    <p class="page-subtitle">{t('settings.subtitle')}</p>
  </div>
</header>

<div class="stack">
  <section class="card">
    <h2 class="runtime-title">{t('settings.appearance')}</h2>
    <p class="page-subtitle" style="margin-bottom: 12px;">{t('settings.appearance_hint')}</p>
    <div class="theme-swatches">
      {#each THEME_PRESETS as preset}
        <button
          type="button"
          class={['swatch-chip', themeId === preset.id && 'active']}
          onclick={() => onSelectTheme(preset.id)}
        >
          <span class="swatch-dot" style="background: {preset.tokens.accent}"></span>
          <span>{t(preset.labelKey)}</span>
        </button>
      {/each}
    </div>
  </section>

  <section class="card">
    <div class="row-between">
      <div>
        <h2 class="runtime-title">{t('settings.language')}</h2>
        <p class="page-subtitle">{t('settings.language_hint')}</p>
      </div>
      <select
        class="select"
        style="max-width: 220px;"
        aria-label={t('lang.label')}
        value={locale}
        onchange={(e) => onSelectLocale((e.currentTarget as HTMLSelectElement).value)}
      >
        {#each locales as loc}
          <option value={loc.code}>{loc.nativeName}</option>
        {/each}
      </select>
    </div>
  </section>

  <section class="card">
    <h2 class="runtime-title" style="margin-bottom: 8px;">{t('settings.paths_title')}</h2>
    {#each [
      { label: t('settings.workspace_root'), path: workspace.workspaceRoot },
      { label: t('settings.envs_dir'), path: workspace.environmentsDir },
      { label: t('settings.vault_dir'), path: workspace.vaultDir },
      { label: t('settings.user_catalog_dir'), path: workspace.userCatalogDir },
    ] as row}
      <div class="kv-row">
        <div>
          <div class="kv-label">{row.label}</div>
          <div class="step-path">{row.path}</div>
        </div>
        <button type="button" class="btn btn-sm" onclick={() => onRevealPath(row.path)}>
          {t('settings.open_folder')}
        </button>
      </div>
    {/each}
  </section>

  <section class="card">
    <h2 class="runtime-title" style="margin-bottom: 8px;">{t('settings.runtime_info')}</h2>
    <div class="kv-row">
      <span class="kv-label">{t('settings.version')}</span>
      <span class="kv-value">v{appInfo.version}</span>
    </div>
    <div class="kv-row">
      <span class="kv-label">{t('settings.catalog_count')}</span>
      <span class="kv-value">{catalogCount}</span>
    </div>
    <div class="kv-row">
      <span class="kv-label">{t('settings.backend_mode')}</span>
      <span class="kv-value">
        {appInfo.nativeBackend ? `${t('settings.backend_tauri')} (${appInfo.platform})` : t('settings.backend_preview')}
      </span>
    </div>
  </section>
</div>
