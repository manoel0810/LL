<script lang="ts">
  import type {
    CheckStatus,
    DependencyInfo,
    DependencyProgress,
    DependencyStatus,
    IntegrityProgress,
    IntegrityStatusDto,
    RemediationPlan,
    RuntimeDependenciesDto,
    ShaderProgress,
    SystemHealthReport,
    WorkspaceState,
  } from '../lib/ipc'
  import SetupReviewModal from '../components/SetupReviewModal.svelte'
  import ComboBox from '../components/ComboBox.svelte'

  export type SystemSubTab = 'health' | 'deps' | 'integrity' | 'shaders'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    subTab: SystemSubTab
    workspace: WorkspaceState
    health: SystemHealthReport | null
    deps: RuntimeDependenciesDto | null
    depProgress: DependencyProgress | null
    integrity: IntegrityStatusDto
    integrityProgress: IntegrityProgress | null
    shaderProgress: ShaderProgress | null
    activeSupportsShaders: boolean
    busyMessage: string | null
    errorMessage: string | null
    onRefreshHealth: () => void
    onApplyRemediation: (id: string) => void
    onInstallDep: (id: string) => void
    onImportDep: (id: string) => void
    onRunPostInstall: () => void
    onStartIntegrity: () => void
    onCancelIntegrity: () => void
    onStartShaderPrep: (mode: string, playWhenDone: boolean) => void
  }

  let {
    t,
    subTab,
    workspace,
    health,
    deps,
    depProgress,
    integrity,
    integrityProgress,
    shaderProgress,
    activeSupportsShaders,
    busyMessage,
    errorMessage,
    onRefreshHealth,
    onApplyRemediation,
    onInstallDep,
    onImportDep,
    onRunPostInstall,
    onStartIntegrity,
    onCancelIntegrity,
    onStartShaderPrep,
  }: Props = $props()

  let pendingRemediation = $state<RemediationPlan | null>(null)
  let applyingRemediation = $state(false)
  let shaderMode = $state<'fast' | 'balanced' | 'full'>('balanced')
  let playWhenDone = $state(false)

  const recommendedDeps = $derived((deps?.dependencies ?? []).filter((d) => d.recommended))
  const optionalDeps = $derived((deps?.dependencies ?? []).filter((d) => !d.recommended))

  function checkBadgeClass(status: CheckStatus): string {
    if (status === 'ok') return 'badge-ok'
    if (status === 'warn') return 'badge-warn'
    if (status === 'bad') return 'badge-danger'
    return ''
  }

  function depBadgeClass(status: DependencyStatus): string {
    if (status === 'verified') return 'badge-ok'
    if (status === 'needs-repair') return 'badge-warn'
    return 'badge-danger'
  }

  function depStatusLabel(status: DependencyStatus): string {
    if (status === 'verified') return t('system.deps.verified')
    if (status === 'needs-repair') return t('system.deps.needs_repair')
    return t('system.deps.missing')
  }

  function formatUnixDate(unixSecs: number): string {
    return new Date(unixSecs * 1000).toLocaleString()
  }

  function translateOrFallback(
    key: string,
    fallback: string,
    params?: Record<string, string>,
  ): string {
    const out = t(key, params)
    return out.startsWith('[missing:') ? fallback : out
  }

  async function confirmRemediation() {
    if (!pendingRemediation) return
    applyingRemediation = true
    try {
      await onApplyRemediation(pendingRemediation.id)
    } finally {
      applyingRemediation = false
      pendingRemediation = null
    }
  }

  function depPercent(dep: DependencyInfo): number | null {
    if (!depProgress || depProgress.id !== dep.id || !depProgress.total) return null
    return Math.min(100, Math.round((depProgress.bytes / depProgress.total) * 100))
  }
</script>

<header class="page-header">
  <div>
    <h1 class="page-title">{t('system.title')}</h1>
    <p class="page-subtitle">{t('system.subtitle')}</p>
  </div>
  {#if subTab === 'health'}
    <button type="button" class="btn btn-sm" onclick={onRefreshHealth}>
      {t('system.refresh')}
    </button>
  {/if}
</header>

<div class="stack">
  {#if errorMessage}
    <div class="notice-bar error">{errorMessage}</div>
  {/if}
  {#if busyMessage}
    <div class="notice-bar ok">{busyMessage}</div>
  {/if}

  {#if subTab === 'health'}
    {#if health}
      <div class="stats-grid">
        <div class="stat-tile">
          <span class="stat-label">{t('system.facts.gpu')}</span>
          <span class="stat-value">{health.facts.gpuName}</span>
        </div>
        <div class="stat-tile">
          <span class="stat-label">{t('system.facts.driver')}</span>
          <span class="stat-value">
            {health.facts.nvidiaDriver ?? health.facts.driverVersion ?? health.facts.gpuVendor}
          </span>
        </div>
        <div class="stat-tile">
          <span class="stat-label">{t('system.facts.ram')}</span>
          <span class="stat-value">{health.facts.ramGb > 0 ? `${health.facts.ramGb.toFixed(1)} GB` : '—'}</span>
        </div>
        <div class="stat-tile">
          <span class="stat-label">{t('system.facts.disk')}</span>
          <span class="stat-value">{health.facts.freeDiskGb > 0 ? `${health.facts.freeDiskGb.toFixed(1)} GB` : '—'}</span>
        </div>
      </div>

      <section class="card" style="padding: 4px 14px;">
        {#each health.checks as check}
          <div class="check-row">
            <div class="check-copy">
              <div class="check-title-line">
                <span class="check-title">{t(check.titleKey)}</span>
                <span class={['badge', checkBadgeClass(check.status)]}>
                  {t(`system.status.${check.status}`)}
                </span>
              </div>
              <div class="step-path">
                {translateOrFallback(check.summaryKey, check.summary, check.params)}
              </div>
              <div class="check-detail">
                {translateOrFallback(check.detailKey, check.detail, check.params)}
              </div>
            </div>
            {#if check.remediation}
              <button
                type="button"
                class="btn btn-sm"
                onclick={() => (pendingRemediation = check.remediation)}
              >
                {t('system.fix')}
              </button>
            {/if}
          </div>
        {/each}
      </section>
    {/if}

  {:else if subTab === 'deps'}
    {#if deps?.postInstall}
      <section class="card">
        <div class="row-between">
          <div>
            <h2 class="runtime-title">{t('system.deps.post_install')}</h2>
            <div class="step-path">{deps.postInstall.executable} {deps.postInstall.args.join(' ')}</div>
            {#if deps.postInstall.missingFiles.length > 0}
              <div class="check-detail">
                {t('system.deps.missing_files', { files: deps.postInstall.missingFiles.join(', ') })}
              </div>
            {/if}
          </div>
          <div class="row-wrap">
            <span class={['badge', deps.postInstall.completed ? 'badge-ok' : 'badge-warn']}>
              {deps.postInstall.completed ? t('system.deps.verified') : t('system.deps.missing')}
            </span>
            <button type="button" class="btn btn-sm" onclick={onRunPostInstall}>
              {t('system.deps.run_post_install')}
            </button>
          </div>
        </div>
      </section>
    {/if}

    {#if recommendedDeps.length === 0 && optionalDeps.length === 0 && !deps?.postInstall}
      <div class="empty-box">{t('system.deps.empty')}</div>
    {/if}

    {#if recommendedDeps.length > 0}
      <h2 class="section-heading">{t('system.deps.recommended')}</h2>
      <section class="card" style="padding: 4px 14px;">
        {#each recommendedDeps as dep}
          <div class="check-row">
            <div class="check-copy" style="flex: 1;">
              <div class="check-title-line">
                <span class="check-title">{dep.title}</span>
                <span class={['badge', depBadgeClass(dep.status)]}>{depStatusLabel(dep.status)}</span>
              </div>
              <div class="check-detail">{dep.detail}</div>
              {#if dep.missingFiles.length > 0}
                <div class="check-detail">{t('system.deps.missing_files', { files: dep.missingFiles.join(', ') })}</div>
              {/if}
              {#if dep.mismatchedFiles.length > 0}
                <div class="check-detail">{t('system.deps.mismatched_files', { files: dep.mismatchedFiles.join(', ') })}</div>
              {/if}
              {#if depProgress?.id === dep.id}
                <div class="progress-track" style="margin-top: 6px;">
                  <div class="progress-fill" style={`width: ${depPercent(dep) ?? 30}%`}></div>
                </div>
              {/if}
            </div>
            <div class="row-wrap">
              {#if dep.status !== 'verified' && dep.downloadable}
                <button type="button" class="btn btn-sm" onclick={() => onInstallDep(dep.id)}>
                  {dep.status === 'needs-repair' ? t('system.deps.repair') : t('system.deps.install')}
                </button>
              {/if}
              <button type="button" class="btn btn-sm" onclick={() => onImportDep(dep.id)}>
                {t('system.deps.import')}
              </button>
            </div>
          </div>
        {/each}
      </section>
    {/if}

    {#if optionalDeps.length > 0}
      <h2 class="section-heading">{t('system.deps.optional')}</h2>
      <section class="card" style="padding: 4px 14px;">
        {#each optionalDeps as dep}
          <div class="check-row">
            <div class="check-copy" style="flex: 1;">
              <div class="check-title-line">
                <span class="check-title">{dep.title}</span>
                <span class={['badge', depBadgeClass(dep.status)]}>{depStatusLabel(dep.status)}</span>
              </div>
              <div class="check-detail">{dep.detail}</div>
              {#if depProgress?.id === dep.id}
                <div class="progress-track" style="margin-top: 6px;">
                  <div class="progress-fill" style={`width: ${depPercent(dep) ?? 30}%`}></div>
                </div>
              {/if}
            </div>
            <div class="row-wrap">
              {#if dep.status !== 'verified' && dep.downloadable}
                <button type="button" class="btn btn-sm" onclick={() => onInstallDep(dep.id)}>
                  {dep.status === 'needs-repair' ? t('system.deps.repair') : t('system.deps.install')}
                </button>
              {/if}
              <button type="button" class="btn btn-sm" onclick={() => onImportDep(dep.id)}>
                {t('system.deps.import')}
              </button>
            </div>
          </div>
        {/each}
      </section>
    {/if}

  {:else if subTab === 'integrity'}
    <section class="card stack">
      <div class="row-between">
        <div class="row-wrap">
          <span class="badge badge-ok">{t('system.integrity.source_badge', { source: integrity.manifest?.sourceTag ?? 'CYBERLEEK' })}</span>
          {#if integrity.manifest}
            <span class="runtime-meta">{integrity.manifest.sourceFolderName} ({integrity.manifest.totalFiles} files)</span>
          {/if}
        </div>
        <div class="row-wrap">
          {#if integrityProgress?.active || integrity.running}
            <button type="button" class="btn btn-sm" onclick={onCancelIntegrity}>
              {t('system.integrity.cancel')}
            </button>
          {:else}
            <button
              type="button"
              class="btn btn-sm"
              disabled={!integrity.manifest || !workspace.gameDir}
              onclick={onStartIntegrity}
            >
              {t('system.integrity.start')}
            </button>
          {/if}
        </div>
      </div>

      {#if !integrity.manifest}
        <div class="notice-bar error">{t('system.integrity.no_manifest')}</div>
      {:else if !workspace.gameDir}
        <div class="notice-bar">{t('system.integrity.no_game')}</div>
      {/if}

      {#if integrityProgress?.active}
        <div class="stack" style="gap: 6px;">
          <div class="row-between">
            <span class="check-detail">
              {t('system.integrity.progress', {
                checked: integrityProgress.checkedFiles,
                total: integrityProgress.totalFiles,
                percent: Math.round(integrityProgress.percent),
              })}
            </span>
            <span class="step-path">{integrityProgress.currentFile}</span>
          </div>
          <div class="progress-track">
            <div class="progress-fill" style={`width: ${integrityProgress.percent.toFixed(1)}%`}></div>
          </div>
        </div>
      {/if}

      {#if integrity.lastReport}
        <div class="kv-row">
          <span class="kv-label">{t('system.integrity.last_checked', { date: formatUnixDate(integrity.lastReport.checkedAtUnix) })}</span>
          <span class={['badge', integrity.lastReport.passed ? 'badge-ok' : 'badge-danger']}>
            {integrity.lastReport.passed
              ? t('system.integrity.summary_ok', {
                  ok: integrity.lastReport.okFiles,
                  total: integrity.lastReport.totalFiles,
                })
              : t('system.integrity.summary_bad', {
                  count: integrity.lastReport.mismatches.length,
                  ok: integrity.lastReport.okFiles,
                  total: integrity.lastReport.totalFiles,
                })}
          </span>
        </div>

        {#if integrity.lastReport.mismatches.length > 0}
          <div class="mismatch-list">
            {#each integrity.lastReport.mismatches as item}
              <div class="mismatch-item">
                <div class="row-between">
                  <span class="step-path">{item.relativePath}</span>
                  <span class="badge badge-danger">{item.kind}</span>
                </div>
                <span class="check-detail">expected: {item.expectedSha256}</span>
                {#if item.actualSha256}
                  <span class="check-detail">actual: {item.actualSha256}</span>
                {/if}
              </div>
            {/each}
          </div>
        {/if}
      {:else}
        <div class="check-detail">{t('system.integrity.never')}</div>
      {/if}
    </section>

  {:else if subTab === 'shaders'}
    {#if !activeSupportsShaders}
      <div class="empty-box">{t('system.shaders.unsupported')}</div>
    {:else}
      <section class="card stack">
        <div class="row-between">
          <label class="kv-label" for="shader-mode">{t('system.shaders.mode')}</label>
          <ComboBox
            id="shader-mode"
            maxWidth="240px"
            value={shaderMode}
            options={[
              { value: 'fast', label: t('system.shaders.fast') },
              { value: 'balanced', label: t('system.shaders.balanced') },
              { value: 'full', label: t('system.shaders.full') },
            ]}
            onchange={(next) => (shaderMode = next as 'fast' | 'balanced' | 'full')}
          />
        </div>

        <label class="toggle-row">
          <input type="checkbox" bind:checked={playWhenDone} />
          <span>{t('system.shaders.play_when_done')}</span>
        </label>

        {#if shaderProgress}
          <div class="stack" style="gap: 6px;">
            <div class="row-between">
              <span class="check-detail">{shaderProgress.message}</span>
              {#if shaderProgress.percent !== null}
                <span class="kv-value">{Math.round(shaderProgress.percent)}%</span>
              {/if}
            </div>
            <div class="progress-track">
              <div class="progress-fill" style={`width: ${(shaderProgress.percent ?? 20).toFixed(1)}%`}></div>
            </div>
            <div class="row-wrap">
              {#if shaderProgress.cached !== null}
                <span class="badge">{t('system.shaders.cached', { count: shaderProgress.cached })}</span>
              {/if}
              {#if shaderProgress.translated !== null}
                <span class="badge">{t('system.shaders.translated', { count: shaderProgress.translated })}</span>
              {/if}
              {#if shaderProgress.pipelines !== null}
                <span class="badge">{t('system.shaders.pipelines', { count: shaderProgress.pipelines })}</span>
              {/if}
            </div>
            {#if shaderProgress.error}
              <div class="notice-bar error">{shaderProgress.error}</div>
            {/if}
          </div>
        {/if}

        <div class="row-between">
          <span></span>
          <button
            type="button"
            class="btn btn-primary"
            disabled={!workspace.gameDir || Boolean(workspace.session.active)}
            onclick={() => onStartShaderPrep(shaderMode, playWhenDone)}
          >
            {t('system.shaders.start')}
          </button>
        </div>
      </section>
    {/if}
  {/if}
</div>

{#if pendingRemediation}
  <SetupReviewModal
    {t}
    plan={pendingRemediation}
    busy={applyingRemediation}
    onCancel={() => (pendingRemediation = null)}
    onConfirm={confirmRemediation}
  />
{/if}
