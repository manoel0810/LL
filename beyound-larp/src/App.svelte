<script lang="ts">
  import { onDestroy, onMount } from 'svelte'
  import { open } from '@tauri-apps/plugin-dialog'
  import { getCurrentWindow } from '@tauri-apps/api/window'
  import {
    getAppInfo,
    getWorkspaceState,
    importLocalInstallation,
    isRunningInTauri,
    listCatalogV2,
    onSessionLog,
    onSessionState,
    reloadCatalogV2,
    removeInstallation,
    revealPath,
    setActiveInstallation,
    setGameDir,
    setRuntimeSaveMode,
    setRuntimeUseFallback,
    startSession,
    stopSession,
    syncCatalogV2,
    type AppInfo,
    type LaunchModeV2,
    type LogEntry,
    type RuntimeStatusV2,
    type RuntimeSummaryV2,
    type SaveMode,
    type WorkspaceState,
  } from './lib/ipc'
  import { loadSavedLocale, saveLocale, translate } from './lib/i18n'
  import { applyTheme, loadSavedTheme, THEME_PRESETS, type ThemeId } from './lib/theme'
  import PlayPage from './pages/PlayPage.svelte'
  import RuntimesPage from './pages/RuntimesPage.svelte'
  import LogsPage from './pages/LogsPage.svelte'
  import SettingsPage from './pages/SettingsPage.svelte'

  type TabId = 'play' | 'runtimes' | 'settings' | 'saves' | 'system' | 'logs'

  const MAX_LOG_LINES = 2000

  const tabs: { id: TabId; icon: string; labelKey: string }[] = [
    { id: 'play', icon: '▶', labelKey: 'nav.play' },
    { id: 'runtimes', icon: '◫', labelKey: 'nav.runtimes' },
    { id: 'saves', icon: '◈', labelKey: 'nav.saves' },
    { id: 'system', icon: '◎', labelKey: 'nav.system' },
    { id: 'logs', icon: '▤', labelKey: 'nav.logs' },
    { id: 'settings', icon: '⚙', labelKey: 'nav.settings' },
  ]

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
  let workspace = $state<WorkspaceState>({
    workspaceRoot: '',
    userCatalogDir: '',
    environmentsDir: '',
    vaultDir: '',
    gameDir: null,
    activeInstallationId: null,
    installations: [],
    saveModeByRuntime: {},
    useFallbackByRuntime: {},
    catalogIssues: [],
    session: {
      active: false,
      runtimeId: null,
      mode: null,
      pid: null,
      logPath: null,
      lastExitCode: null,
    },
  })
  let runtimes = $state<RuntimeSummaryV2[]>([])
  let logs = $state<LogEntry[]>([])
  let gameWarning = $state<string | null>(null)
  let actionError = $state<string | null>(null)
  let syncingCatalog = $state(false)
  let syncNotice = $state<{ kind: 'ok' | 'error'; text: string } | null>(null)
  let launchBusy = $state(false)
  let unlistenLog: (() => void) | null = null
  let unlistenState: (() => void) | null = null

  const t = (key: string, params?: Record<string, string | number>) =>
    translate(locale, key, params)

  const activeInstall = $derived(
    workspace.installations.find((i) => i.id === workspace.activeInstallationId) ?? null,
  )
  const activeRuntime = $derived(
    activeInstall ? runtimes.find((r) => r.id === activeInstall.runtimeId) ?? null : null,
  )
  const canLaunch = $derived(
    Boolean(isRunningInTauri() && workspace.gameDir && activeInstall && !launchBusy),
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
    if (status === 'active') return 'ok'
    if (status === 'down') return 'danger'
    return 'warn'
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

  async function pickGameDir() {
    if (!isRunningInTauri()) return
    actionError = null
    try {
      const picked = await open({ directory: true, multiple: false })
      if (typeof picked !== 'string') return
      const check = await setGameDir(picked)
      workspace = await getWorkspaceState()
      gameWarning = check.warning
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function importRuntimeFolder() {
    if (!isRunningInTauri()) return
    actionError = null
    try {
      const picked = await open({ directory: true, multiple: false })
      if (typeof picked !== 'string') return
      workspace = await importLocalInstallation(picked)
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function activateInstall(id: string) {
    actionError = null
    try {
      workspace = await setActiveInstallation(id)
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function deleteInstall(id: string) {
    actionError = null
    try {
      workspace = await removeInstallation(id)
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function changeSaveMode(runtimeId: string, mode: SaveMode) {
    actionError = null
    try {
      workspace = await setRuntimeSaveMode(runtimeId, mode)
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function toggleFallback(runtimeId: string, value: boolean) {
    actionError = null
    try {
      workspace = await setRuntimeUseFallback(runtimeId, value)
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function syncOnline() {
    if (!isRunningInTauri() || syncingCatalog) return
    syncingCatalog = true
    syncNotice = null
    try {
      const res = await syncCatalogV2()
      runtimes = res.runtimes
      workspace = { ...workspace, catalogIssues: res.issues }
      syncNotice = {
        kind: 'ok',
        text: res.report.notModified
          ? t('runtimes.sync_not_modified')
          : t('runtimes.sync_done', {
              updated: res.report.updated,
              unchanged: res.report.unchanged,
            }),
      }
    } catch (err) {
      syncNotice = {
        kind: 'error',
        text: t('runtimes.sync_failed', {
          reason: err instanceof Error ? err.message : String(err),
        }),
      }
    } finally {
      syncingCatalog = false
    }
  }

  async function reloadCatalog() {
    if (!isRunningInTauri()) return
    try {
      const res = await reloadCatalogV2()
      runtimes = res.runtimes
      workspace = { ...workspace, catalogIssues: res.issues }
    } catch (err) {
      syncNotice = {
        kind: 'error',
        text: t('runtimes.sync_failed', {
          reason: err instanceof Error ? err.message : String(err),
        }),
      }
    }
  }

  async function handlePrimaryAction() {
    if (!isRunningInTauri()) return
    actionError = null
    launchBusy = true
    try {
      if (workspace.session.active) {
        await stopSession()
      } else {
        const snap = await startSession()
        workspace = { ...workspace, session: snap }
      }
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
      activeTab = 'play'
    } finally {
      launchBusy = false
    }
  }

  async function openEnvDir(runtimeId: string) {
    if (!workspace.environmentsDir) return
    await revealPath(`${workspace.environmentsDir}/${runtimeId}`)
  }

  async function openLogsDir() {
    const p = workspace.session.logPath
    if (!p) return
    const idx = Math.max(p.lastIndexOf('/'), p.lastIndexOf('\\'))
    await revealPath(idx > 0 ? p.slice(0, idx) : p)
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
    const [info, ws, catalog] = await Promise.all([
      getAppInfo(),
      getWorkspaceState(),
      listCatalogV2(),
    ])
    appInfo = info
    workspace = ws
    runtimes = catalog

    unlistenLog = await onSessionLog((entry) => {
      logs = logs.length >= MAX_LOG_LINES ? [...logs.slice(logs.length - MAX_LOG_LINES + 1), entry] : [...logs, entry]
    })
    unlistenState = await onSessionState((snap) => {
      workspace = { ...workspace, session: snap }
    })
  })

  onDestroy(() => {
    unlistenLog?.()
    unlistenState?.()
  })
</script>

<div class="app-shell">
  <header class="titlebar" data-tauri-drag-region>
    <div class="titlebar-brand" data-tauri-drag-region>
      <span class="brand-mark" aria-hidden="true">BL</span>
      <span class="brand-name">{t('app.name')}</span>
      <span class="brand-version">v{appInfo.version}</span>
    </div>

    <div class="titlebar-center">
      {#if activeRuntime}
        <div class="runtime-pill">
          <span class={['dot', statusClass(activeRuntime.status)]}></span>
          <span>{activeRuntime.shortName}</span>
          <span class="badge">{launchModeLabel(activeRuntime.launchMode)}</span>
        </div>
      {/if}
    </div>

    <div class="window-controls">
      <button type="button" class="win-btn" title={t('win.minimize')} onclick={windowMinimize}>─</button>
      <button type="button" class="win-btn" title={t('win.maximize')} onclick={windowToggleMaximize}>□</button>
      <button type="button" class="win-btn close" title={t('win.close')} onclick={windowClose}>✕</button>
    </div>
  </header>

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
        <PlayPage
          {t}
          {workspace}
          {runtimes}
          {gameWarning}
          {actionError}
          onPickGameDir={pickGameDir}
          onImportRuntime={importRuntimeFolder}
          onChangeSaveMode={changeSaveMode}
          onToggleFallback={toggleFallback}
          onOpenEnv={openEnvDir}
        />
      {:else if activeTab === 'runtimes'}
        <RuntimesPage
          {t}
          {workspace}
          {runtimes}
          syncing={syncingCatalog}
          {syncNotice}
          onSyncOnline={syncOnline}
          onReloadCatalog={reloadCatalog}
          onOpenUserCatalog={() => revealPath(workspace.userCatalogDir)}
          onImportLocal={importRuntimeFolder}
          onActivateInstall={activateInstall}
          onRemoveInstall={deleteInstall}
          onChangeSaveMode={changeSaveMode}
          onOpenEnv={openEnvDir}
        />
      {:else if activeTab === 'logs'}
        <LogsPage
          {t}
          {logs}
          logPath={workspace.session.logPath}
          onClear={() => (logs = [])}
          onOpenLogsFolder={openLogsDir}
        />
      {:else if activeTab === 'settings'}
        <SettingsPage
          {t}
          {themeId}
          {locale}
          {appInfo}
          catalogCount={runtimes.length}
          {workspace}
          onSelectTheme={selectTheme}
          onSelectLocale={selectLocale}
          onRevealPath={revealPath}
        />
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
      {/if}
    </main>
  </div>

  <footer class="action-footer">
    <div class="footer-status">
      <span class="footer-status-title">
        {#if workspace.session.active && workspace.session.pid}
          {t('footer.running', { pid: workspace.session.pid })}
        {:else if workspace.gameDir && activeInstall}
          {t('footer.ready')}
        {:else}
          {t('footer.setup_needed')}
        {/if}
      </span>
      <span class="footer-status-detail">
        {#if activeRuntime}
          {t('footer.detail', {
            runtime: activeRuntime.shortName,
            mode: launchModeLabel(
              workspace.useFallbackByRuntime[activeRuntime.id] && activeRuntime.hasFallbackLaunch
                ? 'direct-cli'
                : activeRuntime.launchMode,
            ),
          })}
        {:else if workspace.session.lastExitCode !== null}
          {t('footer.last_exit', { code: workspace.session.lastExitCode })}
        {/if}
      </span>
    </div>

    <div class="footer-actions">
      <button
        type="button"
        class="btn btn-primary"
        disabled={!workspace.session.active && !canLaunch}
        onclick={handlePrimaryAction}
      >
        {#if workspace.session.active}
          {t('play.cta_stop')}
        {:else if activeRuntime && activeRuntime.launchMode === 'delegate-launcher' && !workspace.useFallbackByRuntime[activeRuntime.id]}
          {t('play.cta_delegate')}
        {:else}
          {t('play.cta')}
        {/if}
      </button>
    </div>
  </footer>
</div>
