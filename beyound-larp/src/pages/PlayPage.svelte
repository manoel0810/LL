<script lang="ts">
  import type {
    LaunchModeV2,
    RuntimeSummaryV2,
    SaveMode,
    WorkspaceState,
  } from '../lib/ipc'
  import ComboBox from '../components/ComboBox.svelte'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    workspace: WorkspaceState
    runtimes: RuntimeSummaryV2[]
    gameWarning: string | null
    actionError: string | null
    onPickGameDir: () => void
    onImportRuntime: () => void
    onChangeSaveMode: (runtimeId: string, mode: SaveMode) => void
    onToggleFallback: (runtimeId: string, value: boolean) => void
    onOpenEnv: (runtimeId: string) => void
  }

  let {
    t,
    workspace,
    runtimes,
    gameWarning,
    actionError,
    onPickGameDir,
    onImportRuntime,
    onChangeSaveMode,
    onToggleFallback,
    onOpenEnv,
  }: Props = $props()

  const activeInstall = $derived(
    workspace.installations.find((i) => i.id === workspace.activeInstallationId) ?? null,
  )
  const activeManifest = $derived(
    activeInstall ? runtimes.find((r) => r.id === activeInstall.runtimeId) ?? null : null,
  )
  const saveMode = $derived<SaveMode>(
    activeManifest ? workspace.saveModeByRuntime[activeManifest.id] ?? 'vault' : 'vault',
  )
  const useFallback = $derived<boolean>(
    activeManifest ? Boolean(workspace.useFallbackByRuntime[activeManifest.id]) : false,
  )
  const effectiveLaunchMode = $derived<LaunchModeV2>(
    activeManifest
      ? useFallback && activeManifest.hasFallbackLaunch
        ? 'direct-cli'
        : activeManifest.launchMode
      : 'direct-cli',
  )
  const isReady = $derived(Boolean(workspace.gameDir && activeInstall))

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
    <h1 class="page-title">
      {#if workspace.session.active}
        {t('play.title_running')}
      {:else if isReady}
        {t('play.title')}
      {:else}
        {t('play.title_setup')}
      {/if}
    </h1>
    <p class="page-subtitle">
      {#if workspace.session.active && workspace.session.pid}
        {#if workspace.session.mode === 'delegate-launcher'}
          {t('play.subtitle_delegated', { pid: workspace.session.pid })}
        {:else}
          {t('play.subtitle_running', { pid: workspace.session.pid })}
        {/if}
      {:else if isReady}
        {t('play.subtitle')}
      {:else}
        {t('play.subtitle_setup')}
      {/if}
    </p>
  </div>

  {#if activeManifest}
    <span class={['badge', activeManifest.status === 'active' ? 'badge-ok' : activeManifest.status === 'down' ? 'badge-danger' : 'badge-warn']}>
      {t(`status.${activeManifest.status}`)}
    </span>
  {/if}
</header>

<div class="stack">
  {#if actionError}
    <div class="notice-bar error">{actionError}</div>
  {/if}

  <!-- Setup Steps -->
  <div class="step-list">
    <div class={['step-card', Boolean(workspace.gameDir) && 'done']}>
      <div class="step-copy">
        <span class="step-title">{t('play.step_game')}</span>
        {#if workspace.gameDir}
          <span class="step-path">{workspace.gameDir}</span>
          {#if gameWarning === 'no_executable_found'}
            <span class="runtime-meta">{t('play.game_missing_exe')}</span>
          {/if}
        {:else}
          <span class="runtime-meta">{t('play.step_game_hint')}</span>
        {/if}
      </div>
      <button type="button" class="btn btn-sm" onclick={onPickGameDir}>
        {workspace.gameDir ? t('play.change_game') : t('play.pick_game')}
      </button>
    </div>

    <div class={['step-card', Boolean(activeInstall) && 'done']}>
      <div class="step-copy">
        <span class="step-title">{t('play.step_runtime')}</span>
        {#if activeInstall}
          <span class="step-path">{activeInstall.displayName} — {activeInstall.rootPath}</span>
        {:else}
          <span class="runtime-meta">{t('play.step_runtime_hint')}</span>
        {/if}
      </div>
      <button type="button" class="btn btn-sm" onclick={onImportRuntime}>
        {t('play.import_runtime')}
      </button>
    </div>
  </div>

  <!-- Active Session Summary -->
  {#if activeInstall && activeManifest}
    <section class="card">
      <div class="row-between" style="margin-bottom: 6px;">
        <span class="section-heading">{t('play.active_install')}</span>
        <button type="button" class="btn btn-sm" onclick={() => onOpenEnv(activeManifest.id)}>
          {t('play.open_env')}
        </button>
      </div>
      <div class="kv-row">
        <span class="kv-label">{t('play.active_install')}</span>
        <span class="kv-value">{activeInstall.displayName} ({activeManifest.id})</span>
      </div>
      <div class="kv-row">
        <span class="kv-label">{t('play.launch_mode')}</span>
        <span class="kv-value">{launchModeLabel(effectiveLaunchMode)}</span>
      </div>
      <div class="kv-row">
        <span class="kv-label">{t('play.isolation_mode')}</span>
        <ComboBox
          maxWidth="260px"
          ariaLabel={t('play.isolation_mode')}
          value={saveMode}
          options={[
            { value: 'vault', label: t('save_mode.vault') },
            { value: 'isolated', label: t('save_mode.isolated') },
          ]}
          onchange={(next) => onChangeSaveMode(activeManifest.id, next as SaveMode)}
        />
      </div>
      {#if activeManifest.hasFallbackLaunch}
        <div class="kv-row">
          <label class="toggle-row">
            <input
              type="checkbox"
              checked={useFallback}
              onchange={(e) => onToggleFallback(activeManifest.id, (e.currentTarget as HTMLInputElement).checked)}
            />
            <span>{t('play.fallback_toggle')}</span>
          </label>
        </div>
      {/if}
    </section>
  {/if}
</div>
