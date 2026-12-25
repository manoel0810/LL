<script lang="ts">
  import { onDestroy, onMount, tick } from 'svelte'
  import { open } from '@tauri-apps/plugin-dialog'
  import { getCurrentWindow } from '@tauri-apps/api/window'
  import {
    applyRemediation,
    cancelIntegrityCheck,
    getAppInfo,
    getIntegrityStatus,
    getSystemHealth,
    getWorkspaceState,
    importDependencyFile,
    importLocalInstallation,
    installDependency,
    isRunningInTauri,
    listCatalogV2,
    listRuntimeDependencies,
    onDependencyProgress,
    onIntegrityComplete,
    onIntegrityError,
    onIntegrityProgress,
    onSessionLog,
    onSessionState,
    onShaderProgress,
    reloadCatalogV2,
    removeInstallation,
    revealPath,
    runPostInstallHook,
    setActiveInstallation,
    setGameDir,
    setRuntimeSaveMode,
    setRuntimeUseFallback,
    startIntegrityCheck,
    startSession,
    startShaderPrep,
    stopSession,
    syncCatalogV2,
    type AppInfo,
    type DependencyProgress,
    type IntegrityProgress,
    type IntegrityStatusDto,
    type LaunchModeV2,
    type LogEntry,
    type RuntimeDependenciesDto,
    type RuntimeStatusV2,
    type RuntimeSummaryV2,
    type SaveMode,
    type ShaderProgress,
    type SystemHealthReport,
    type WorkspaceState,
  } from './lib/ipc'
  import { loadSavedLocale, saveLocale, translate } from './lib/i18n'
  import { applyTheme, loadSavedTheme, THEME_PRESETS, type ThemeId } from './lib/theme'
  import PlayPage from './pages/PlayPage.svelte'
  import RuntimesPage from './pages/RuntimesPage.svelte'
  import LogsPage from './pages/LogsPage.svelte'
  import SettingsPage from './pages/SettingsPage.svelte'
  import SystemPage, { type SystemSubTab } from './pages/SystemPage.svelte'

  type TabId = 'play' | 'runtimes' | 'saves' | 'system' | 'logs' | 'settings'

  const MAX_LOG_LINES = 2000

  const tabs: { id: TabId; labelKey: string }[] = [
    { id: 'play', labelKey: 'nav.play' },
    { id: 'runtimes', labelKey: 'nav.runtimes' },
    { id: 'saves', labelKey: 'nav.saves' },
    { id: 'system', labelKey: 'nav.system' },
    { id: 'logs', labelKey: 'nav.logs' },
    { id: 'settings', labelKey: 'nav.settings' },
  ]

  const systemSubTabs: { id: SystemSubTab; labelKey: string }[] = [
    { id: 'health', labelKey: 'system.tab.health' },
    { id: 'deps', labelKey: 'system.tab.deps' },
    { id: 'integrity', labelKey: 'system.tab.integrity' },
    { id: 'shaders', labelKey: 'system.tab.shaders' },
  ]

  let activeTab = $state<TabId>('play')
  let systemSubTab = $state<SystemSubTab>('health')
  let themeId = $state<ThemeId>(loadSavedTheme())
  let locale = $state(loadSavedLocale())
  let navEl = $state<HTMLElement | null>(null)
  let slabX = $state(0)
  let slabW = $state(0)
  let slabReady = $state(false)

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
  let health = $state<SystemHealthReport | null>(null)
  let deps = $state<RuntimeDependenciesDto | null>(null)
  let depProgress = $state<DependencyProgress | null>(null)
  let integrity = $state<IntegrityStatusDto>({ manifest: null, lastReport: null, running: false })
  let integrityProgress = $state<IntegrityProgress | null>(null)
  let shaderProgress = $state<ShaderProgress | null>(null)
  let systemBusy = $state<string | null>(null)
  let systemError = $state<string | null>(null)
  let gameWarning = $state<string | null>(null)
  let actionError = $state<string | null>(null)
  let syncingCatalog = $state(false)
  let syncNotice = $state<{ kind: 'ok' | 'error'; text: string } | null>(null)
  let launchBusy = $state(false)

  const unlisteners: (() => void)[] = []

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
  const pendingDepCount = $derived(
    (deps?.dependencies ?? []).filter((d) => d.recommended && d.status !== 'verified').length,
  )
  const systemBadgeCount = $derived((health?.issueCount ?? 0) + pendingDepCount)
  const activeSupportsShaders = $derived(activeRuntime?.id === 'vodka')

  function updateSlab() {
    if (!navEl) return
    const btn = navEl.querySelector<HTMLButtonElement>(`[data-tab="${activeTab}"]`)
    if (!btn) return
    slabX = btn.offsetLeft
    slabW = btn.offsetWidth
    slabReady = true
  }

  $effect(() => {
    void activeTab
    void locale
    void tick().then(updateSlab)
  })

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

  async function refreshSystemState() {
    const [h, intStatus] = await Promise.all([getSystemHealth(), getIntegrityStatus()])
    health = h
    integrity = intStatus
    deps = await listRuntimeDependencies(h.facts.gpuVendor)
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
      await refreshSystemState()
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
      await refreshSystemState()
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function activateInstall(id: string) {
    actionError = null
    try {
      workspace = await setActiveInstallation(id)
      await refreshSystemState()
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function deleteInstall(id: string) {
    actionError = null
    try {
      workspace = await removeInstallation(id)
      await refreshSystemState()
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

  async function handleRemediation(id: string) {
    systemError = null
    systemBusy = null
    try {
      const msg = await applyRemediation(id)
      systemBusy = msg
      await refreshSystemState()
    } catch (err) {
      systemError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleInstallDep(id: string) {
    systemError = null
    systemBusy = null
    try {
      await installDependency(id)
      depProgress = null
      await refreshSystemState()
    } catch (err) {
      depProgress = null
      systemError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleImportDep(id: string) {
    if (!isRunningInTauri()) return
    systemError = null
    systemBusy = null
    try {
      const picked = await open({ directory: false, multiple: false })
      if (typeof picked !== 'string') return
      const name = await importDependencyFile(id, picked)
      systemBusy = name
      await refreshSystemState()
    } catch (err) {
      systemError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handlePostInstall() {
    systemError = null
    systemBusy = null
    try {
      await runPostInstallHook()
      await refreshSystemState()
    } catch (err) {
      systemError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleStartIntegrity() {
    systemError = null
    try {
      await startIntegrityCheck()
      integrity = { ...integrity, running: true }
    } catch (err) {
      systemError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleStartShaderPrep(mode: string, playWhenDone: boolean) {
    systemError = null
    try {
      const snap = await startShaderPrep(mode, playWhenDone)
      workspace = { ...workspace, session: snap }
    } catch (err) {
      systemError = err instanceof Error ? err.message : String(err)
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

  const onResize = () => updateSlab()

  onMount(async () => {
    applyTheme(themeId)
    saveLocale(locale)
    window.addEventListener('resize', onResize)

    const [info, ws, catalog] = await Promise.all([
      getAppInfo(),
      getWorkspaceState(),
      listCatalogV2(),
    ])
    appInfo = info
    workspace = ws
    runtimes = catalog
    await refreshSystemState()
    await tick()
    updateSlab()

    unlisteners.push(
      await onSessionLog((entry) => {
        logs =
          logs.length >= MAX_LOG_LINES
            ? [...logs.slice(logs.length - MAX_LOG_LINES + 1), entry]
            : [...logs, entry]
      }),
      await onSessionState((snap) => {
        workspace = { ...workspace, session: snap }
      }),
      await onIntegrityProgress((p) => {
        integrityProgress = p
      }),
      await onIntegrityComplete(async (report) => {
        integrityProgress = null
        integrity = { ...integrity, running: false, lastReport: report }
        await refreshSystemState()
      }),
      await onIntegrityError((err) => {
        integrityProgress = null
        integrity = { ...integrity, running: false }
        systemError = err
      }),
      await onDependencyProgress((p) => {
        depProgress = p
      }),
      await onShaderProgress((p) => {
        shaderProgress = p
      }),
    )
  })

  onDestroy(() => {
    window.removeEventListener('resize', onResize)
    for (const unlisten of unlisteners) unlisten()
  })
</script>

<div class="app-shell">
  <!-- Discrete frameless window controls -->
  <div class="titlebar" data-tauri-drag-region>
    <div class="window-controls">
      <button type="button" class="win-btn" title={t('win.minimize')} onclick={windowMinimize}>─</button>
      <button type="button" class="win-btn" title={t('win.maximize')} onclick={windowToggleMaximize}>□</button>
      <button type="button" class="win-btn close" title={t('win.close')} onclick={windowClose}>✕</button>
    </div>
  </div>

  <!-- VODKA-style Horizontal Top Navigation Bar -->
  <header class="top" data-tauri-drag-region>
    <div class="brand" data-tauri-drag-region>
      <span class="brand-mark" aria-hidden="true">BL</span>
      <span class="brand-name">{t('app.name')}</span>
      <span class="brand-version">v{appInfo.version}</span>
    </div>

    <div class="nav" role="tablist" aria-label={t('app.name')} bind:this={navEl}>
      <span
        class={['slab', !slabReady && 'hidden']}
        style={`--x:${slabX}px;--w:${slabW}px`}
        aria-hidden="true"
      ></span>
      {#each tabs as tab}
        <button
          type="button"
          class={['nv', activeTab === tab.id && 'active']}
          role="tab"
          data-tab={tab.id}
          aria-selected={activeTab === tab.id}
          onclick={() => (activeTab = tab.id)}
        >
          <span>{t(tab.labelKey)}</span>
          {#if tab.id === 'system' && systemBadgeCount > 0}
            <span class="nav-badge">{systemBadgeCount}</span>
          {/if}
        </button>
      {/each}
    </div>

    <div class="top-spacer" data-tauri-drag-region></div>

    <div class="top-right">
      {#if activeRuntime}
        <div class="runtime-pill">
          <span class={['dot', statusClass(activeRuntime.status)]}></span>
          <span>{activeRuntime.shortName}</span>
        </div>
      {/if}
      <select
        class="theme-select-top"
        aria-label={t('theme.label')}
        value={themeId}
        onchange={(e) => selectTheme((e.currentTarget as HTMLSelectElement).value as ThemeId)}
      >
        {#each THEME_PRESETS as preset}
          <option value={preset.id}>{t(preset.labelKey)}</option>
        {/each}
      </select>
    </div>
  </header>

  <!-- Sub-tabs row (shown for System sections, VODKA pattern) -->
  {#if activeTab === 'system'}
    <div class="subtabs" role="tablist">
      {#each systemSubTabs as st}
        <button
          type="button"
          class={['subtab', systemSubTab === st.id && 'active']}
          role="tab"
          aria-selected={systemSubTab === st.id}
          onclick={() => (systemSubTab = st.id)}
        >
          {t(st.labelKey)}
        </button>
      {/each}
    </div>
  {/if}

  <!-- Main Scrollable Page -->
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
    {:else if activeTab === 'system'}
      <SystemPage
        {t}
        subTab={systemSubTab}
        {workspace}
        {health}
        {deps}
        {depProgress}
        {integrity}
        {integrityProgress}
        {shaderProgress}
        {activeSupportsShaders}
        busyMessage={systemBusy}
        errorMessage={systemError}
        onRefreshHealth={refreshSystemState}
        onApplyRemediation={handleRemediation}
        onInstallDep={handleInstallDep}
        onImportDep={handleImportDep}
        onRunPostInstall={handlePostInstall}
        onStartIntegrity={handleStartIntegrity}
        onCancelIntegrity={() => cancelIntegrityCheck()}
        onStartShaderPrep={handleStartShaderPrep}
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
    {/if}
  </main>

  <!-- VODKA Persistent Action Footer with skewed CTA -->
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
        class="btn-launch"
        disabled={!workspace.session.active && !canLaunch}
        onclick={handlePrimaryAction}
      >
        <span>
          {#if workspace.session.active}
            {t('play.cta_stop')}
          {:else if activeRuntime && activeRuntime.launchMode === 'delegate-launcher' && !workspace.useFallbackByRuntime[activeRuntime.id]}
            {t('play.cta_delegate')}
          {:else}
            {t('play.cta')}
          {/if}
        </span>
      </button>
    </div>
  </footer>
</div>
