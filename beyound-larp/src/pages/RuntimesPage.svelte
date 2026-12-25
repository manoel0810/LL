<script lang="ts">
  import type {
    LaunchModeV2,
    RuntimeStatusV2,
    RuntimeSummaryV2,
    SaveMode,
    WorkspaceState,
  } from '../lib/ipc'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    workspace: WorkspaceState
    runtimes: RuntimeSummaryV2[]
    syncing: boolean
    syncNotice: { kind: 'ok' | 'error'; text: string } | null
    onSyncOnline: () => void
    onReloadCatalog: () => void
    onOpenUserCatalog: () => void
    onImportLocal: () => void
    onActivateInstall: (id: string) => void
    onRemoveInstall: (id: string) => void
    onChangeSaveMode: (runtimeId: string, mode: SaveMode) => void
    onOpenEnv: (runtimeId: string) => void
  }

  let {
    t,
    workspace,
    runtimes,
    syncing,
    syncNotice,
    onSyncOnline,
    onReloadCatalog,
    onOpenUserCatalog,
    onImportLocal,
    onActivateInstall,
    onRemoveInstall,
    onChangeSaveMode,
    onOpenEnv,
  }: Props = $props()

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

  <!-- Local Installations -->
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
              <span class={['badge', inst.id === workspace.activeInstallationId && 'badge-ok']}>
                {inst.id === workspace.activeInstallationId ? t('runtimes.selected') : inst.runtimeId}
              </span>
            </div>
            <div class="step-path">{inst.rootPath}</div>
            <select
              class="select"
              value={workspace.saveModeByRuntime[inst.runtimeId] ?? 'vault'}
              onchange={(e) => onChangeSaveMode(inst.runtimeId, (e.currentTarget as HTMLSelectElement).value as SaveMode)}
            >
              <option value="vault">{t('save_mode.vault')}</option>
              <option value="isolated">{t('save_mode.isolated')}</option>
            </select>
            <div class="row-between">
              <div class="row-wrap">
                <button type="button" class="btn btn-sm" onclick={() => onOpenEnv(inst.runtimeId)}>
                  {t('play.open_env')}
                </button>
                <button type="button" class="btn btn-sm" onclick={() => onRemoveInstall(inst.id)}>
                  {t('runtimes.remove')}
                </button>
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
          <div class="runtime-meta" title={rt.sha256}>sha256:{rt.sha256.slice(0, 12)}</div>
        </article>
      {/each}
    </div>
  </section>
</div>
