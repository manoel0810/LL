<script lang="ts">
  import { onDestroy, onMount, tick } from 'svelte'
  import { open, save } from '@tauri-apps/plugin-dialog'
  import { getCurrentWindow } from '@tauri-apps/api/window'
  import {
    applyOptionProfile,
    applyRemediation,
    applySelfUpdate,
    applyVramPreset,
    cancelIntegrityCheck,
    checkSelfUpdate,
    createSaveBackup,
    createSaveProfile,
    deleteOptionProfile,
    deleteSaveProfile,
    detectLlV1Migration,
    exportDiagnosticBundle,
    exportOptionProfile,
    fetchRuntimeReleases,
    getAppInfo,
    getIntegrityStatus,
    getRuntimeOptionsSchema,
    getSaveVaultOverview,
    getSystemHealth,
    getWorkspaceState,
    importDependencyFile,
    importLocalInstallation,
    importOptionProfile,
    importSavesFolder,
    installDependency,
    installRuntimeRelease,
    isRunningInTauri,
    listCatalogV2,
    listRuntimeDependencies,
    onDependencyProgress,
    onInstallProgress,
    onIntegrityComplete,
    onIntegrityError,
    onIntegrityProgress,
    onSessionLog,
    onSessionState,
    onShaderProgress,
    reloadCatalogV2,
    removeInstallation,
    restoreSaveBackup,
    revealPath,
    runLlV1Migration,
    runPostInstallHook,
    saveOptionProfile,
    setActiveInstallation,
    setGameDir,
    setRuntimeOptionValues,
    setRuntimeSaveMode,
    setRuntimeUseFallback,
    stageSelfUpdate,
    startIntegrityCheck,
    startSession,
    startShaderPrep,
    stopSession,
    switchSaveProfile,
    syncCatalogV2,
    uninstallManagedInstallation,
    type AppInfo,
    type DependencyProgress,
    type InstallMode,
    type InstallProgress,
    type IntegrityProgress,
    type IntegrityStatusDto,
    type LaunchModeV2,
    type LlV1Preview,
    type LogEntry,
    type MigrationOptions,
    type ReleaseInfo,
    type RuntimeDependenciesDto,
    type RuntimeOptionsSchemaDto,
    type RuntimeStatusV2,
    type RuntimeSummaryV2,
    type SaveMode,
    type SaveVaultOverview,
    type SelfUpdateInfo,
    type ShaderProgress,
    type SystemHealthReport,
    type WorkspaceState,
  } from './lib/ipc'
  import { loadSavedLocale, saveLocale, translate } from './lib/i18n'
  import {
    applyThemeState,
    loadThemeState,
    resetThemeOverrides,
    THEME_PRESETS,
    type ThemeId,
    type ThemeState,
    type ThemeTokenKey,
  } from './lib/theme'
  import PlayPage from './pages/PlayPage.svelte'
  import RuntimesPage from './pages/RuntimesPage.svelte'
  import LogsPage from './pages/LogsPage.svelte'
  import SettingsPage, { type SettingsSubTab } from './pages/SettingsPage.svelte'
  import SystemPage, { type SystemSubTab } from './pages/SystemPage.svelte'
  import SavesPage from './pages/SavesPage.svelte'
  import ComboBox from './components/ComboBox.svelte'
  import appIcon from './assets/app-icon.png'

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

  const settingsSubTabs: { id: SettingsSubTab; labelKey: string }[] = [
    { id: 'runtime', labelKey: 'settings.tab.runtime' },
    { id: 'appearance', labelKey: 'settings.tab.appearance' },
    { id: 'general', labelKey: 'settings.tab.general' },
  ]

  let activeTab = $state<TabId>('play')
  let systemSubTab = $state<SystemSubTab>('health')
  let settingsSubTab = $state<SettingsSubTab>('runtime')
  let themeState = $state<ThemeState>(loadThemeState())
  const themeId = $derived(themeState.preset)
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
  let saveOverview = $state<SaveVaultOverview>({
    titleId: '7952987A',
    activeProfile: 'default',
    activeSummary: { exists: false, fileCount: 0, slotCount: 0, totalBytes: 0, newestUnix: null },
    profiles: [],
    backups: [],
    externalSources: [],
  })
  let llV1Preview = $state<LlV1Preview>({
    found: false,
    workspaceRoot: '',
    gameDir: null,
    hasSaves: false,
    savesSummary: { exists: false, fileCount: 0, slotCount: 0, totalBytes: 0, newestUnix: null },
    zipBackupCount: 0,
    detectedInstallations: [],
  })
  let undoBackupId = $state<string | null>(null)
  let savesBusy = $state<string | null>(null)
  let savesError = $state<string | null>(null)
  let installProgress = $state<InstallProgress | null>(null)
  let gameWarning = $state<string | null>(null)
  let actionError = $state<string | null>(null)
  let syncingCatalog = $state(false)
  let syncNotice = $state<{ kind: 'ok' | 'error'; text: string } | null>(null)
  let launchBusy = $state(false)
  let isMaximized = $state(false)
  let optionsSchema = $state<RuntimeOptionsSchemaDto | null>(null)
  let optionsBusy = $state(false)
  let optionsNotice = $state<{ kind: 'ok' | 'error'; text: string } | null>(null)
  let diagBusy = $state(false)
  let diagNotice = $state<{ kind: 'ok' | 'error'; text: string } | null>(null)
  let updateInfo = $state<SelfUpdateInfo | null>(null)
  let updateBusy = $state(false)
  let updateNotice = $state<{ kind: 'ok' | 'error'; text: string } | null>(null)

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
  const activeSupportsShaders = $derived(Boolean(activeRuntime?.supportsShaderPrep))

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
    themeState = { preset: next, overrides: {} }
    applyThemeState(themeState)
  }

  function changeThemeToken(key: ThemeTokenKey, hex: string) {
    themeState = {
      preset: themeState.preset,
      overrides: { ...themeState.overrides, [key]: hex },
    }
    applyThemeState(themeState)
  }

  function handleResetThemeOverrides() {
    themeState = resetThemeOverrides(themeState.preset)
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

  async function refreshOptionsSchema(gpuVendor?: string) {
    if (!activeRuntime) {
      optionsSchema = null
      return
    }
    try {
      optionsSchema = await getRuntimeOptionsSchema(activeRuntime.id, gpuVendor ?? health?.facts.gpuVendor)
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    }
  }

  async function refreshSystemState() {
    const [h, intStatus, sv, mig] = await Promise.all([
      getSystemHealth(),
      getIntegrityStatus(),
      getSaveVaultOverview(),
      detectLlV1Migration(),
    ])
    health = h
    integrity = intStatus
    saveOverview = sv
    llV1Preview = mig
    deps = await listRuntimeDependencies(h.facts.gpuVendor)
    await refreshOptionsSchema(h.facts.gpuVendor)
  }

  async function handleSaveOptionValues(values: Record<string, string>) {
    if (!activeRuntime) return
    optionsBusy = true
    optionsNotice = null
    try {
      optionsSchema = await setRuntimeOptionValues(activeRuntime.id, values, health?.facts.gpuVendor)
      optionsNotice = { kind: 'ok', text: t('options.saved_ok') }
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      optionsBusy = false
    }
  }

  async function handleApplyVramPreset() {
    if (!activeRuntime) return
    optionsBusy = true
    optionsNotice = null
    try {
      optionsSchema = await applyVramPreset(
        activeRuntime.id,
        health?.facts.vramGb ?? 0,
        health?.facts.gpuVendor,
      )
      optionsNotice = { kind: 'ok', text: t('options.vram_applied') }
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      optionsBusy = false
    }
  }

  async function handleSaveOptionProfile(name: string, values: Record<string, string>) {
    if (!activeRuntime) return
    optionsBusy = true
    optionsNotice = null
    try {
      await saveOptionProfile(activeRuntime.id, name, values)
      await refreshOptionsSchema()
      optionsNotice = { kind: 'ok', text: t('options.profile_saved', { name }) }
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      optionsBusy = false
    }
  }

  async function handleApplyOptionProfile(name: string) {
    if (!activeRuntime) return
    optionsBusy = true
    optionsNotice = null
    try {
      optionsSchema = await applyOptionProfile(activeRuntime.id, name, health?.facts.gpuVendor)
      optionsNotice = { kind: 'ok', text: t('options.profile_applied', { name }) }
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      optionsBusy = false
    }
  }

  async function handleDeleteOptionProfile(name: string) {
    if (!activeRuntime) return
    optionsBusy = true
    optionsNotice = null
    try {
      await deleteOptionProfile(activeRuntime.id, name)
      await refreshOptionsSchema()
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      optionsBusy = false
    }
  }

  async function handleExportOptionProfile(name: string): Promise<string | null> {
    if (!activeRuntime) return null
    try {
      return await exportOptionProfile(activeRuntime.id, name)
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
      return null
    }
  }

  async function handleImportOptionProfile(rawJson: string) {
    if (!activeRuntime) return
    optionsBusy = true
    optionsNotice = null
    try {
      const prof = await importOptionProfile(activeRuntime.id, rawJson)
      await refreshOptionsSchema()
      optionsNotice = { kind: 'ok', text: t('options.profile_saved', { name: prof.name }) }
    } catch (err) {
      optionsNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      optionsBusy = false
    }
  }

  async function handleExportDiagnostics() {
    if (!isRunningInTauri()) return
    diagBusy = true
    diagNotice = null
    try {
      const target = await save({
        defaultPath: 'beyound-larp-diagnostics.zip',
        filters: [{ name: 'ZIP', extensions: ['zip'] }],
      })
      if (!target) return
      const savedPath = await exportDiagnosticBundle(target)
      diagNotice = { kind: 'ok', text: t('diag.exported_ok', { path: savedPath }) }
    } catch (err) {
      diagNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      diagBusy = false
    }
  }

  async function handleCheckSelfUpdate() {
    if (!isRunningInTauri()) return
    updateBusy = true
    updateNotice = null
    try {
      const info = await checkSelfUpdate()
      updateInfo = info
      updateNotice = {
        kind: 'ok',
        text: info.hasUpdate
          ? t('updater.available', { version: info.latestVersion })
          : t('updater.up_to_date'),
      }
    } catch (err) {
      updateNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      updateBusy = false
    }
  }

  async function handleStageSelfUpdate() {
    if (!updateInfo) return
    updateBusy = true
    updateNotice = null
    try {
      const stagedPath = await stageSelfUpdate(updateInfo)
      updateNotice = { kind: 'ok', text: t('updater.staged_ok', { path: stagedPath }) }
    } catch (err) {
      updateNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
    } finally {
      updateBusy = false
    }
  }

  async function handleApplySelfUpdate() {
    if (!updateInfo) return
    updateBusy = true
    updateNotice = { kind: 'ok', text: t('updater.applying', { version: updateInfo.latestVersion }) }
    try {
      await applySelfUpdate(updateInfo)
    } catch (err) {
      updateNotice = { kind: 'error', text: err instanceof Error ? err.message : String(err) }
      updateBusy = false
    }
  }

  async function checkSelfUpdateSilently() {
    if (!isRunningInTauri()) return
    try {
      const info = await checkSelfUpdate()
      if (info.hasUpdate) {
        updateInfo = info
      }
    } catch {
      // Offline or rate-limited checks must never interrupt startup.
    }
  }

  async function handleUninstallManaged(id: string) {
    actionError = null
    try {
      workspace = await uninstallManagedInstallation(id)
      await refreshSystemState()
    } catch (err) {
      actionError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleInstallRelease(
    runtimeId: string,
    channelId: string,
    release: ReleaseInfo,
    mode: InstallMode,
  ) {
    syncNotice = null
    try {
      const outcome = await installRuntimeRelease(runtimeId, channelId, release, mode)
      installProgress = null
      workspace = await getWorkspaceState()
      await refreshSystemState()
      syncNotice = {
        kind: 'ok',
        text: t('runtimes.installed_ok', { name: outcome.installation.displayName }),
      }
    } catch (err) {
      installProgress = null
      syncNotice = {
        kind: 'error',
        text: err instanceof Error ? err.message : String(err),
      }
    }
  }

  async function handleCreateBackup() {
    savesError = null
    savesBusy = null
    try {
      await createSaveBackup()
      await refreshSystemState()
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleRestoreBackup(id: string) {
    savesError = null
    savesBusy = null
    try {
      const outcome = await restoreSaveBackup(id)
      undoBackupId = outcome.undoBackupId
      await refreshSystemState()
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleUndoRestore() {
    if (!undoBackupId) return
    const target = undoBackupId
    undoBackupId = null
    await handleRestoreBackup(target)
  }

  async function handleCreateProfile(name: string) {
    savesError = null
    try {
      saveOverview = await createSaveProfile(name)
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleSwitchProfile(name: string) {
    savesError = null
    try {
      saveOverview = await switchSaveProfile(name)
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleDeleteProfile(name: string) {
    savesError = null
    try {
      saveOverview = await deleteSaveProfile(name)
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleImportSaves(path: string) {
    savesError = null
    savesBusy = null
    try {
      undoBackupId = await importSavesFolder(path)
      await refreshSystemState()
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
    }
  }

  async function handleImportCustomSaves() {
    if (!isRunningInTauri()) return
    const picked = await open({ directory: true, multiple: false })
    if (typeof picked !== 'string') return
    await handleImportSaves(picked)
  }

  async function handleRunMigration(opts: MigrationOptions) {
    savesError = null
    savesBusy = null
    try {
      const res = await runLlV1Migration(llV1Preview.workspaceRoot, opts)
      undoBackupId = res.backupId
      workspace = await getWorkspaceState()
      await refreshSystemState()
      savesBusy = t('saves.migration_done', {
        files: res.importedSavesFiles,
        installs: res.importedInstallations,
      })
    } catch (err) {
      savesError = err instanceof Error ? err.message : String(err)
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
      const res = await applyRemediation(id)
      const localized = t(res.messageKey, res.params)
      systemBusy = localized.startsWith('[missing:') ? res.fallbackMessage : localized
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
    if (!isRunningInTauri()) return
    const win = getCurrentWindow()
    await win.toggleMaximize()
    isMaximized = await win.isMaximized()
  }
  async function windowClose() {
    if (isRunningInTauri()) await getCurrentWindow().close()
  }

  const onResize = () => updateSlab()

  onMount(async () => {
    applyThemeState(themeState)
    saveLocale(locale)
    window.addEventListener('resize', onResize)

    if (isRunningInTauri()) {
      const win = getCurrentWindow()
      isMaximized = await win.isMaximized()
      unlisteners.push(
        await win.onResized(async () => {
          isMaximized = await win.isMaximized()
        }),
      )
    }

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
    void checkSelfUpdateSilently()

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
      await onInstallProgress((p) => {
        installProgress = p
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
  <div class="titlebar" data-tauri-drag-region role="presentation" ondblclick={windowToggleMaximize}>
    <div class="window-controls" role="presentation" ondblclick={(e) => e.stopPropagation()}>
      <button
        type="button"
        class="win-btn"
        title={t('win.minimize')}
        aria-label={t('win.minimize')}
        onclick={windowMinimize}
      >
        <svg viewBox="0 0 12 12" width="12" height="12" fill="none" aria-hidden="true">
          <path d="M2 6h8" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" />
        </svg>
      </button>
      <button
        type="button"
        class="win-btn"
        title={isMaximized ? t('win.restore') : t('win.maximize')}
        aria-label={isMaximized ? t('win.restore') : t('win.maximize')}
        onclick={windowToggleMaximize}
      >
        {#if isMaximized}
          <svg viewBox="0 0 12 12" width="12" height="12" fill="none" aria-hidden="true">
            <rect x="2" y="4" width="6" height="6" rx="1" stroke="currentColor" stroke-width="1.4" />
            <path d="M4 4V2.8A.8.8 0 0 1 4.8 2h4.4a.8.8 0 0 1 .8.8v4.4a.8.8 0 0 1-.8.8H8" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
          </svg>
        {:else}
          <svg viewBox="0 0 12 12" width="12" height="12" fill="none" aria-hidden="true">
            <rect x="2" y="2" width="8" height="8" rx="1.4" stroke="currentColor" stroke-width="1.5" />
          </svg>
        {/if}
      </button>
      <button
        type="button"
        class="win-btn close"
        title={t('win.close')}
        aria-label={t('win.close')}
        onclick={windowClose}
      >
        <svg viewBox="0 0 12 12" width="12" height="12" fill="none" aria-hidden="true">
          <path d="M2.5 2.5l7 7m0-7l-7 7" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" />
        </svg>
      </button>
    </div>
  </div>

  <!-- VODKA-style Horizontal Top Navigation Bar -->
  <header class="top" data-tauri-drag-region>
    <div class="brand" data-tauri-drag-region>
      <img class="brand-icon" src={appIcon} alt="" aria-hidden="true" />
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
      {#if updateInfo?.hasUpdate}
        <button
          type="button"
          class="btn btn-sm"
          onclick={() => {
            activeTab = 'settings'
            settingsSubTab = 'general'
          }}
        >
          <span class="dot ok"></span>
          <span>{t('updater.topbar_available', { version: updateInfo.latestVersion })}</span>
        </button>
      {/if}
      {#if activeRuntime}
        <div class="runtime-pill">
          <span class={['dot', statusClass(activeRuntime.status)]}></span>
          <span>{activeRuntime.shortName}</span>
        </div>
      {/if}
      <ComboBox
        compact={true}
        maxWidth="148px"
        ariaLabel={t('theme.label')}
        value={themeId}
        options={THEME_PRESETS.map((preset) => ({
          value: preset.id,
          label: t(preset.labelKey),
          dotColor: preset.tokens.accent,
        }))}
        onchange={(next) => selectTheme(next as ThemeId)}
      />
    </div>
  </header>

  <!-- Sub-tabs row (shown for System & Settings sections, VODKA pattern) -->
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
  {:else if activeTab === 'settings'}
    <div class="subtabs" role="tablist">
      {#each settingsSubTabs as st}
        <button
          type="button"
          class={['subtab', settingsSubTab === st.id && 'active']}
          role="tab"
          aria-selected={settingsSubTab === st.id}
          onclick={() => (settingsSubTab = st.id)}
        >
          {t(st.labelKey)}
        </button>
      {/each}
    </div>
  {/if}

  <!-- Main Scrollable Page -->
  <main class="page-canvas">
    <div class="page-inner">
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
        {installProgress}
        onSyncOnline={syncOnline}
        onReloadCatalog={reloadCatalog}
        onOpenUserCatalog={() => revealPath(workspace.userCatalogDir)}
        onImportLocal={importRuntimeFolder}
        onActivateInstall={activateInstall}
        onRemoveInstall={deleteInstall}
        onUninstallManaged={handleUninstallManaged}
        onChangeSaveMode={changeSaveMode}
        onOpenEnv={openEnvDir}
        onFetchReleases={fetchRuntimeReleases}
        onInstallRelease={handleInstallRelease}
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
        subTab={settingsSubTab}
        {themeState}
        {locale}
        {appInfo}
        catalogCount={runtimes.length}
        {workspace}
        runtimeName={activeRuntime?.name ?? ''}
        vramGb={health?.facts.vramGb ?? 0}
        {optionsSchema}
        {optionsBusy}
        {optionsNotice}
        {diagBusy}
        {diagNotice}
        {updateInfo}
        {updateBusy}
        {updateNotice}
        onSelectPreset={selectTheme}
        onChangeToken={changeThemeToken}
        onResetOverrides={handleResetThemeOverrides}
        onSelectLocale={selectLocale}
        onRevealPath={revealPath}
        onSaveOptionValues={handleSaveOptionValues}
        onApplyVramPreset={handleApplyVramPreset}
        onSaveOptionProfile={handleSaveOptionProfile}
        onApplyOptionProfile={handleApplyOptionProfile}
        onDeleteOptionProfile={handleDeleteOptionProfile}
        onExportOptionProfile={handleExportOptionProfile}
        onImportOptionProfile={handleImportOptionProfile}
        onExportDiagnostics={handleExportDiagnostics}
        onCheckSelfUpdate={handleCheckSelfUpdate}
        onStageSelfUpdate={handleStageSelfUpdate}
        onApplySelfUpdate={handleApplySelfUpdate}
      />
    {:else if activeTab === 'saves'}
      <SavesPage
        {t}
        overview={saveOverview}
        {llV1Preview}
        {undoBackupId}
        busyMessage={savesBusy}
        errorMessage={savesError}
        onCreateBackup={handleCreateBackup}
        onRestoreBackup={handleRestoreBackup}
        onUndoRestore={handleUndoRestore}
        onCreateProfile={handleCreateProfile}
        onSwitchProfile={handleSwitchProfile}
        onDeleteProfile={handleDeleteProfile}
        onImportSource={handleImportSaves}
        onImportCustomFolder={handleImportCustomSaves}
        onRunMigration={handleRunMigration}
      />
    {/if}
    </div>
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
