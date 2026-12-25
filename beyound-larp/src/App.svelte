<script lang="ts">
  import { onMount } from 'svelte'
  import { getCurrentWindow } from '@tauri-apps/api/window'
  import {
    getAppInfo,
    isRunningInTauri,
    listCatalogV2,
    type AppInfo,
    type LaunchModeV2,
    type RuntimeStatusV2,
    type RuntimeSummaryV2,
  } from './lib/ipc'
  import { listLocales, loadSavedLocale, saveLocale, translate } from './lib/i18n'
  import {
    applyTheme,
    loadSavedTheme,
    THEME_PRESETS,
    type ThemeId,
  } from './lib/theme'

  type TabId = 'play' | 'runtimes' | 'settings' | 'saves' | 'system' | 'logs'

  const tabs: { id: TabId; icon: string; labelKey: string }[] = [
    { id: 'play', icon: '▶', labelKey: 'nav.play' },
    { id: 'runtimes', icon: '◫', labelKey: 'nav.runtimes' },
    { id: 'saves', icon: '◈', labelKey: 'nav.saves' },
    { id: 'system', icon: '◎', labelKey: 'nav.system' },
    { id: 'logs', icon: '▤', labelKey: 'nav.logs' },
    { id: 'settings', icon: '⚙', labelKey: 'nav.settings' },
  ]

  const locales = listLocales()

  let activeTab = $state<TabId>('play')
  let sidebarCollapsed = $state(false)
  let themeId = $state<ThemeId>(loadSavedTheme())
  let locale = $state(loadSavedLocale())
  let appInfo = $state<AppInfo>({
    name: 'Beyound Larp',
    version: '0.1.0',
    platform: 'web',
    nativeBackend: false,
  })
  let runtimes = $state<RuntimeSummaryV2[]>([])
  let selectedRuntimeId = $state<string>('')
  let loadingCatalog = $state(true)
  let catalogError = $state<string | null>(null)

  const t = (key: string, params?: Record<string, string | number>) =>
    translate(locale, key, params)

  const selectedRuntime = $derived(
    runtimes.find((r) => r.id === selectedRuntimeId) ?? runtimes[0] ?? null,
  )

  function selectTheme(next: ThemeId) {
    themeId = next
    applyTheme(next)
  }

  function selectLocale(next: string) {
    locale = next
    saveLocale(next)
  }

  function statusClass(status: RuntimeStatusV2): string {
    switch (status) {
      case 'active':
        return 'ok'
      case 'down':
        return 'danger'
      case 'experimental':
      case 'deprecated':
        return 'warn'
    }
  }

  function statusLabel(status: RuntimeStatusV2): string {
    return t(`status.${status}`)
  }

  function launchModeLabel(mode: LaunchModeV2): string {
    switch (mode) {
      case 'delegate-launcher':
        return t('launch.delegate_launcher')
      case 'direct-cli':
        return t('launch.direct_cli')
      case 'script':
        return t('launch.script')
    }
  }

  async function windowMinimize() {
    if (isRunningInTauri()) await getCurrentWindow().minimize()
  }

  async function windowToggleMaximize() {
    if (isRunningInTauri()) await getCurrentWindow().toggleMaximize()
  }

  async function windowClose() {
    if (isRunningInTauri()) await getCurrentWindow().close()
  }

  onMount(async () => {
    applyTheme(themeId)
    saveLocale(locale)
    try {
      const [info, catalog] = await Promise.all([getAppInfo(), listCatalogV2()])
      appInfo = info
      runtimes = catalog
      const preferred = catalog.find((r) => r.status === 'active') ?? catalog[0]
      if (preferred) {
        selectedRuntimeId = preferred.id
      }
    } catch (err) {
      catalogError = err instanceof Error ? err.message : String(err)
    } finally {
      loadingCatalog = false
    }
  })
</script>

<div class="app-shell">
  <!-- Top Titlebar -->
  <header class="titlebar" data-tauri-drag-region>
    <div class="titlebar-brand" data-tauri-drag-region>
      <span class="brand-mark" aria-hidden="true">BL</span>
      <span class="brand-name">{t('app.name')}</span>
      <span class="brand-version">v{appInfo.version}</span>
    </div>

    <div class="titlebar-center">
      {#if selectedRuntime}
        <div class="runtime-pill">
          <span class="dot {statusClass(selectedRuntime.status)}"></span>
          <span>{selectedRuntime.shortName}</span>
          <span class="badge">{launchModeLabel(selectedRuntime.launchMode)}</span>
        </div>
      {/if}
    </div>

    <div class="window-controls">
      <button type="button" class="win-btn" title={t('win.minimize')} onclick={windowMinimize}>─</button>
      <button type="button" class="win-btn" title={t('win.maximize')} onclick={windowToggleMaximize}>□</button>
      <button type="button" class="win-btn close" title={t('win.close')} onclick={windowClose}>✕</button>
    </div>
  </header>

  <!-- Rail + Scrollable Page -->
  <div class={['workspace', sidebarCollapsed && 'collapsed']}>
    <aside class="rail">
      <button
        type="button"
        class="rail-toggle"
        title={sidebarCollapsed ? t('nav.expand') : t('nav.collapse')}
        onclick={() => (sidebarCollapsed = !sidebarCollapsed)}
      >
        {sidebarCollapsed ? '»' : '«'}
      </button>

      <nav class="rail-nav" aria-label="Main navigation">
        {#each tabs as tab}
          <button
            type="button"
            class={['rail-item', activeTab === tab.id && 'active']}
            onclick={() => (activeTab = tab.id)}
            title={t(tab.labelKey)}
          >
            <span class="rail-icon" aria-hidden="true">{tab.icon}</span>
            {#if !sidebarCollapsed}
              <span>{t(tab.labelKey)}</span>
            {/if}
          </button>
        {/each}
      </nav>

      {#if !sidebarCollapsed}
        <div class="rail-footer">
          <label class="mini-label" for="rail-theme">{t('theme.label')}</label>
          <select
            id="rail-theme"
            class="select"
            value={themeId}
            onchange={(e) => selectTheme((e.currentTarget as HTMLSelectElement).value as ThemeId)}
          >
            {#each THEME_PRESETS as preset}
              <option value={preset.id}>{t(preset.labelKey)}</option>
            {/each}
          </select>
        </div>
      {/if}
    </aside>

    <main class="page-canvas">
      {#if activeTab === 'play'}
        <header class="page-header">
          <div>
            <h1 class="page-title">{t('play.title')}</h1>
            <p class="page-subtitle">{t('play.subtitle')}</p>
          </div>
          {#if selectedRuntime}
            <span class="badge badge-{statusClass(selectedRuntime.status)}">
              <span class="dot {statusClass(selectedRuntime.status)}"></span>
              {statusLabel(selectedRuntime.status)}
            </span>
          {/if}
        </header>

        <div class="stack">
          <section class="card">
            {#if selectedRuntime}
              <div class="kv-row">
                <span class="kv-label">{t('play.selected_runtime')}</span>
                <span class="kv-value">{selectedRuntime.name} ({selectedRuntime.id})</span>
              </div>
              <div class="kv-row">
                <span class="kv-label">{t('play.launch_mode')}</span>
                <span class="kv-value">{launchModeLabel(selectedRuntime.launchMode)}</span>
              </div>
              <div class="kv-row">
                <span class="kv-label">{t('play.isolation_mode')}</span>
                <span class="kv-value">{selectedRuntime.isolationMode} / {selectedRuntime.saveVaultMode}</span>
              </div>
              <div class="kv-row">
                <span class="kv-label">{t('runtimes.title')}</span>
                <span class="kv-value">
                  {t('runtimes.channels', { count: selectedRuntime.channelCount })} ·
                  {t('runtimes.options', { count: selectedRuntime.optionCount })}
                </span>
              </div>
            {:else}
              <p class="kv-label">{t('play.no_runtime')}</p>
            {/if}
          </section>

          <section class="card">
            <div class="row-between">
              <span class="mini-label">{t('runtimes.title')}</span>
              <span class="badge">{runtimes.length}</span>
            </div>
            <div class="grid-cards" style="margin-top: 12px;">
              {#each runtimes as rt}
                <button
                  type="button"
                  class={['runtime-card', rt.id === selectedRuntime?.id && 'selected']}
                  onclick={() => (selectedRuntimeId = rt.id)}
                >
                  <div class="row-between" style="width: 100%;">
                    <h3 class="runtime-title">{rt.shortName}</h3>
                    <span class="badge badge-{statusClass(rt.status)}">{statusLabel(rt.status)}</span>
                  </div>
                  <div class="runtime-meta">
                    {rt.provider} · {launchModeLabel(rt.launchMode)}
                  </div>
                </button>
              {/each}
            </div>
          </section>
        </div>

      {:else if activeTab === 'runtimes'}
        <header class="page-header">
          <div>
            <h1 class="page-title">{t('runtimes.title')}</h1>
            <p class="page-subtitle">{t('runtimes.subtitle', { count: runtimes.length })}</p>
          </div>
        </header>

        {#if loadingCatalog}
          <div class="empty-box">{t('runtimes.loading')}</div>
        {:else if catalogError}
          <div class="empty-box">{t('runtimes.error', { reason: catalogError })}</div>
        {:else}
          <div class="grid-cards">
            {#each runtimes as rt}
              <article class={['runtime-card', rt.id === selectedRuntime?.id && 'selected']}>
                <div class="row-between">
                  <h3 class="runtime-title">{rt.name}</h3>
                  <span class="badge badge-{statusClass(rt.status)}">{statusLabel(rt.status)}</span>
                </div>
                <div class="runtime-meta">{rt.id} · {rt.provider}</div>
                <div class="row-wrap">
                  <span class="badge">{launchModeLabel(rt.launchMode)}</span>
                  <span class="badge">{t('runtimes.channels', { count: rt.channelCount })}</span>
                  <span class="badge">{t('runtimes.options', { count: rt.optionCount })}</span>
                  {#if rt.managedByNativeLauncher}
                    <span class="badge badge-ok">{t('runtimes.native_launcher')}</span>
                  {/if}
                  {#if rt.hasFallbackLaunch}
                    <span class="badge">{t('runtimes.fallback_cli')}</span>
                  {/if}
                </div>
                <div class="row-between" style="margin-top: auto; padding-top: 6px;">
                  <span class="runtime-meta" title={rt.sha256}>sha256:{rt.sha256.slice(0, 10)}</span>
                  <button
                    type="button"
                    class="btn btn-sm"
                    onclick={() => (selectedRuntimeId = rt.id)}
                  >
                    {rt.id === selectedRuntime?.id ? t('runtimes.selected') : t('runtimes.select')}
                  </button>
                </div>
              </article>
            {/each}
          </div>
        {/if}

      {:else if activeTab === 'settings'}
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
                  onclick={() => selectTheme(preset.id)}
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
                onchange={(e) => selectLocale((e.currentTarget as HTMLSelectElement).value)}
              >
                {#each locales as loc}
                  <option value={loc.code}>{loc.nativeName}</option>
                {/each}
              </select>
            </div>
          </section>

          <section class="card">
            <h2 class="runtime-title" style="margin-bottom: 8px;">{t('settings.runtime_info')}</h2>
            <div class="kv-row">
              <span class="kv-label">{t('settings.version')}</span>
              <span class="kv-value">v{appInfo.version}</span>
            </div>
            <div class="kv-row">
              <span class="kv-label">{t('settings.catalog_count')}</span>
              <span class="kv-value">{runtimes.length}</span>
            </div>
            <div class="kv-row">
              <span class="kv-label">{t('settings.backend_mode')}</span>
              <span class="kv-value">
                {appInfo.nativeBackend ? `${t('settings.backend_tauri')} (${appInfo.platform})` : t('settings.backend_preview')}
              </span>
            </div>
          </section>
        </div>

      {:else if activeTab === 'saves'}
        <header class="page-header">
          <div>
            <h1 class="page-title">{t('saves.title')}</h1>
            <p class="page-subtitle">{t('saves.subtitle')}</p>
          </div>
        </header>
        <div class="empty-box">
          <h3>{t('saves.placeholder_title')}</h3>
          <p>{t('saves.placeholder_body')}</p>
        </div>

      {:else if activeTab === 'system'}
        <header class="page-header">
          <div>
            <h1 class="page-title">{t('system.title')}</h1>
            <p class="page-subtitle">{t('system.subtitle')}</p>
          </div>
        </header>
        <div class="empty-box">
          <h3>{t('system.placeholder_title')}</h3>
          <p>{t('system.placeholder_body')}</p>
        </div>

      {:else if activeTab === 'logs'}
        <header class="page-header">
          <div>
            <h1 class="page-title">{t('logs.title')}</h1>
            <p class="page-subtitle">{t('logs.subtitle')}</p>
          </div>
        </header>
        <div class="empty-box">
          <h3>{t('logs.placeholder_title')}</h3>
          <p>{t('logs.placeholder_body')}</p>
        </div>
      {/if}
    </main>
  </div>

  <!-- Persistent Action Footer -->
  <footer class="action-footer">
    <div class="footer-status">
      <span class="footer-status-title">{t('footer.ready')}</span>
      {#if selectedRuntime}
        <span class="footer-status-detail">
          {t('footer.detail', {
            runtime: selectedRuntime.shortName,
            mode: launchModeLabel(selectedRuntime.launchMode),
          })}
        </span>
      {/if}
    </div>

    <div class="footer-actions">
      <button type="button" class="btn btn-primary" disabled>
        {selectedRuntime?.launchMode === 'delegate-launcher' ? t('play.cta_delegate') : t('play.cta')}
      </button>
    </div>
  </footer>
</div>
