<script lang="ts">
  import type {
    InstallMode,
    InstallProgress,
    LaunchModeV2,
    ReleaseInfo,
    RuntimeStatusV2,
    RuntimeSummaryV2,
    SaveMode,
    WorkspaceState,
  } from '../lib/ipc'
  import ComboBox from '../components/ComboBox.svelte'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    workspace: WorkspaceState
    runtimes: RuntimeSummaryV2[]
    syncing: boolean
    syncNotice: { kind: 'ok' | 'error'; text: string } | null
    installProgress: InstallProgress | null
    onSyncOnline: () => void
    onReloadCatalog: () => void
    onOpenUserCatalog: () => void
    onImportLocal: () => void
    onActivateInstall: (id: string) => void
    onRemoveInstall: (id: string) => void
    onUninstallManaged: (id: string) => void
    onChangeSaveMode: (runtimeId: string, mode: SaveMode) => void
    onOpenEnv: (runtimeId: string) => void
    onFetchReleases: (runtimeId: string) => Promise<ReleaseInfo[]>
    onInstallRelease: (
      runtimeId: string,
      channelId: string,
      release: ReleaseInfo,
      mode: InstallMode,
    ) => Promise<void>
  }

  let {
    t,
    workspace,
    runtimes,
    syncing,
    syncNotice,
    installProgress,
    onSyncOnline,
    onReloadCatalog,
    onOpenUserCatalog,
    onImportLocal,
    onActivateInstall,
    onRemoveInstall,
    onUninstallManaged,
    onChangeSaveMode,
    onOpenEnv,
    onFetchReleases,
    onInstallRelease,
  }: Props = $props()

  let openRuntimeId = $state<string | null>(null)
  let fetching = $state(false)
  let releases = $state<ReleaseInfo[]>([])
  let selectedChannel = $state('')
  let selectedMode = $state<InstallMode>('full')
  let releaseError = $state<string | null>(null)

  const openRuntime = $derived(
    openRuntimeId ? runtimes.find((r) => r.id === openRuntimeId) ?? null : null,
  )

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

  function impactBadgeClass(impact: ReleaseInfo['shaderImpact']): string {
    if (impact === 'full') return 'badge-danger'
    if (impact === 'partial') return 'badge-warn'
    if (impact === 'none') return 'badge-ok'
    return ''
  }

  async function openReleases(rt: RuntimeSummaryV2) {
    openRuntimeId = rt.id
    selectedChannel = rt.channelIds[0] ?? ''
    selectedMode = 'full'
    releases = []
    releaseError = null
    fetching = true
    try {
      releases = await onFetchReleases(rt.id)
    } catch (err) {
      releaseError = err instanceof Error ? err.message : String(err)
    } finally {
      fetching = false
    }
  }
</script>

<header class="page-header">
  <div>
    <h1 class="page-title">{t('runtimes.title')}</h1>
    <p class="page-subtitle">{t('runtimes.subtitle', { count: runtimes.length })}</p>
  </div>
  <div class="row-wrap">
    <button type="button" class="btn btn-sm" disabled={syncing} onclick={onSyncOnline}>
      {syncing ? t('runtimes.syncing') : t('runtimes.sync_online')}
    </button>
    <button type="button" class="btn btn-sm" onclick={onOpenUserCatalog}>
      {t('runtimes.open_user_dir')}
    </button>
    <button type="button" class="btn btn-sm" onclick={onReloadCatalog}>
      {t('runtimes.reload')}
    </button>
    <button type="button" class="btn btn-sm" onclick={onImportLocal}>
      {t('runtimes.import_local')}
    </button>
  </div>
</header>

<div class="stack">
  {#if syncNotice}
    <div class={['notice-bar', syncNotice.kind]}>{syncNotice.text}</div>
  {/if}

  {#if installProgress}
    <section class="card stack" style="gap: 6px;">
      <div class="row-between">
        <span class="check-title">{installProgress.message}</span>
        {#if installProgress.percent !== null}
          <span class="kv-value">{Math.round(installProgress.percent)}%</span>
        {/if}
      </div>
      <div class="progress-track">
        <div class="progress-fill" style={`width: ${(installProgress.percent ?? 25).toFixed(1)}%`}></div>
      </div>
    </section>
  {/if}

  {#if workspace.catalogIssues.length > 0}
    <section class="card">
      <div class="section-heading" style="margin-bottom: 8px;">{t('runtimes.issues_title')}</div>
      {#each workspace.catalogIssues as issue}
        <div class="kv-row">
          <span class="kv-value">{issue.file}</span>
          <span class="kv-label">{issue.message}</span>
        </div>
      {/each}
    </section>
  {/if}

  <!-- Local & Managed Installations -->
  <section class="stack">
    <h2 class="section-heading">{t('runtimes.installed_title')}</h2>
    {#if workspace.installations.length === 0}
      <div class="empty-box">{t('runtimes.installed_empty')}</div>
    {:else}
      <div class="grid-cards">
        {#each workspace.installations as inst}
          <article class={['runtime-card', inst.id === workspace.activeInstallationId && 'selected']}>
            <div class="row-between">
              <h3 class="runtime-title">{inst.displayName}</h3>
              <div class="row-wrap">
                {#if inst.managed}
                  <span class="badge">{t('runtimes.managed_badge')}</span>
                {/if}
                <span class={['badge', inst.id === workspace.activeInstallationId && 'badge-ok']}>
                  {inst.id === workspace.activeInstallationId ? t('runtimes.selected') : inst.runtimeId}
                </span>
              </div>
            </div>
            <div class="step-path">{inst.rootPath}</div>
            <ComboBox
              ariaLabel={t('play.isolation_mode')}
              value={workspace.saveModeByRuntime[inst.runtimeId] ?? 'vault'}
              options={[
                { value: 'vault', label: t('save_mode.vault') },
                { value: 'isolated', label: t('save_mode.isolated') },
              ]}
              onchange={(next) => onChangeSaveMode(inst.runtimeId, next as SaveMode)}
            />
            <div class="row-between">
              <div class="row-wrap">
                <button type="button" class="btn btn-sm" onclick={() => onOpenEnv(inst.runtimeId)}>
                  {t('play.open_env')}
                </button>
                {#if inst.managed}
                  <button type="button" class="btn btn-sm" onclick={() => onUninstallManaged(inst.id)}>
                    {t('runtimes.uninstall')}
                  </button>
                {:else}
                  <button type="button" class="btn btn-sm" onclick={() => onRemoveInstall(inst.id)}>
                    {t('runtimes.remove')}
                  </button>
                {/if}
              </div>
              {#if inst.id !== workspace.activeInstallationId}
                <button type="button" class="btn btn-sm" onclick={() => onActivateInstall(inst.id)}>
                  {t('runtimes.select')}
                </button>
              {/if}
            </div>
          </article>
        {/each}
      </div>
    {/if}
  </section>

  <!-- Releases Drawer/Panel -->
  {#if openRuntime}
    <section class="card stack">
      <div class="row-between">
        <h2 class="runtime-title">{t('runtimes.releases_title', { runtime: openRuntime.name })}</h2>
        <button type="button" class="btn btn-sm" onclick={() => (openRuntimeId = null)}>✕</button>
      </div>

      <div class="row-wrap">
        <ComboBox
          maxWidth="240px"
          ariaLabel={t('runtimes.channel_label')}
          value={selectedChannel}
          options={openRuntime.channelIds.map((ch) => ({ value: ch, label: ch }))}
          onchange={(next) => (selectedChannel = next)}
        />
        <ComboBox
          maxWidth="300px"
          value={selectedMode}
          options={[
            { value: 'full', label: t('runtimes.install_mode_full') },
            { value: 'replace', label: t('runtimes.install_mode_replace') },
            { value: 'incremental-update', label: t('runtimes.install_mode_update') },
          ]}
          onchange={(next) => (selectedMode = next as InstallMode)}
        />
      </div>

      {#if fetching}
        <div class="check-detail">{t('runtimes.fetching_releases')}</div>
      {:else if releaseError}
        <div class="notice-bar error">{releaseError}</div>
      {:else if releases.length === 0}
        <div class="check-detail">{t('runtimes.releases_empty')}</div>
      {:else}
        <div class="stack" style="gap: 0;">
          {#each releases as rel}
            <div class="check-row">
              <div class="check-copy">
                <div class="check-title-line">
                  <span class="check-title">{rel.tag}</span>
                  <span class={['badge', impactBadgeClass(rel.shaderImpact)]}>
                    {t('runtimes.shader_impact', { impact: rel.shaderImpact })}
                  </span>
                </div>
                <span class="check-detail">{rel.name}</span>
              </div>
              <button
                type="button"
                class="btn btn-sm"
                disabled={Boolean(installProgress) || !selectedChannel}
                onclick={() => onInstallRelease(openRuntime.id, selectedChannel, rel, selectedMode)}
              >
                {t('runtimes.install')}
              </button>
            </div>
          {/each}
        </div>
      {/if}
    </section>
  {/if}

  <!-- Catalog V2 Entries -->
  <section class="stack">
    <h2 class="section-heading">{t('runtimes.catalog_title')}</h2>
    <div class="grid-cards">
      {#each runtimes as rt}
        <article class="runtime-card">
          <div class="row-between">
            <h3 class="runtime-title">{rt.name}</h3>
            <span class={['badge', `badge-${statusClass(rt.status)}`]}>{t(`status.${rt.status}`)}</span>
          </div>
          <div class="runtime-meta">{rt.id} · {rt.provider}</div>
          <div class="row-wrap">
            <span class="badge">{t(`origin.${rt.origin}`)}</span>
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
          <div class="row-between">
            <span class="runtime-meta" title={rt.sha256}>sha256:{rt.sha256.slice(0, 12)}</span>
            {#if rt.status !== 'down'}
              <button type="button" class="btn btn-sm" onclick={() => openReleases(rt)}>
                {t('runtimes.fetch_releases')}
              </button>
            {/if}
          </div>
        </article>
      {/each}
    </div>
  </section>
</div>
