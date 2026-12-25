<script lang="ts">
  import type {
    LlV1Preview,
    MigrationOptions,
    SaveVaultOverview,
  } from '../lib/ipc'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    overview: SaveVaultOverview
    llV1Preview: LlV1Preview
    undoBackupId: string | null
    busyMessage: string | null
    errorMessage: string | null
    onCreateBackup: () => void
    onRestoreBackup: (id: string) => void
    onUndoRestore: () => void
    onCreateProfile: (name: string) => void
    onSwitchProfile: (name: string) => void
    onDeleteProfile: (name: string) => void
    onImportSource: (path: string) => void
    onImportCustomFolder: () => void
    onRunMigration: (opts: MigrationOptions) => void
  }

  let {
    t,
    overview,
    llV1Preview,
    undoBackupId,
    busyMessage,
    errorMessage,
    onCreateBackup,
    onRestoreBackup,
    onUndoRestore,
    onCreateProfile,
    onSwitchProfile,
    onDeleteProfile,
    onImportSource,
    onImportCustomFolder,
    onRunMigration,
  }: Props = $props()

  let newProfileName = $state('')
  let migGame = $state(true)
  let migSaves = $state(true)
  let migInstalls = $state(true)

  function submitProfile() {
    const clean = newProfileName.trim()
    if (!clean) return
    onCreateProfile(clean)
    newProfileName = ''
  }

  function formatUnix(secs: number): string {
    return new Date(secs * 1000).toLocaleString()
  }
</script>

<header class="page-header">
  <div>
    <h1 class="page-title">{t('saves.title')}</h1>
    <p class="page-subtitle">
      {t('saves.active_summary', {
        profile: overview.activeProfile,
        slots: overview.activeSummary.slotCount,
        files: overview.activeSummary.fileCount,
      })}
    </p>
  </div>
  <div class="row-wrap">
    <button type="button" class="btn btn-sm" onclick={onImportCustomFolder}>
      {t('saves.import_folder')}
    </button>
    <button
      type="button"
      class="btn btn-sm"
      disabled={overview.activeSummary.fileCount === 0}
      onclick={onCreateBackup}
    >
      {t('saves.create_backup')}
    </button>
  </div>
</header>

<div class="stack">
  {#if errorMessage}
    <div class="notice-bar error">{errorMessage}</div>
  {/if}
  {#if busyMessage}
    <div class="notice-bar ok">{busyMessage}</div>
  {/if}
  {#if undoBackupId}
    <div class="notice-bar ok row-between">
      <span>{t('saves.undo_banner')}</span>
      <button type="button" class="btn btn-sm" onclick={onUndoRestore}>
        {t('saves.undo_button')}
      </button>
    </div>
  {/if}

  <!-- LL v1 Migration Card -->
  {#if llV1Preview.found}
    <section class="card stack">
      <div class="row-between">
        <div>
          <h2 class="runtime-title">{t('saves.migration_title')}</h2>
          <p class="page-subtitle">{t('saves.migration_desc', { path: llV1Preview.workspaceRoot })}</p>
        </div>
        <button
          type="button"
          class="btn btn-primary"
          onclick={() =>
            onRunMigration({
              importGameDir: migGame,
              importSaves: migSaves,
              importInstallations: migInstalls,
              targetSaveProfile: overview.activeProfile,
            })}
        >
          {t('saves.migration_run')}
        </button>
      </div>
      <div class="stack" style="gap: 6px;">
        {#if llV1Preview.gameDir}
          <label class="toggle-row">
            <input type="checkbox" bind:checked={migGame} />
            <span>{t('saves.migration_game')} ({llV1Preview.gameDir})</span>
          </label>
        {/if}
        {#if llV1Preview.hasSaves}
          <label class="toggle-row">
            <input type="checkbox" bind:checked={migSaves} />
            <span>{t('saves.migration_saves', { files: llV1Preview.savesSummary.fileCount })}</span>
          </label>
        {/if}
        {#if llV1Preview.detectedInstallations.length > 0}
          <label class="toggle-row">
            <input type="checkbox" bind:checked={migInstalls} />
            <span>{t('saves.migration_installs', { count: llV1Preview.detectedInstallations.length })}</span>
          </label>
        {/if}
      </div>
    </section>
  {/if}

  <!-- Profiles -->
  <section class="card stack">
    <div class="row-between">
      <h2 class="section-heading">{t('saves.profiles_title')}</h2>
      <div class="row-wrap">
        <input
          type="text"
          class="input"
          placeholder={t('saves.new_profile_placeholder')}
          bind:value={newProfileName}
        />
        <button type="button" class="btn btn-sm" onclick={submitProfile}>
          {t('saves.create_profile')}
        </button>
      </div>
    </div>

    <div class="stack" style="gap: 0;">
      {#each overview.profiles as prof}
        <div class="check-row">
          <div class="check-copy">
            <div class="check-title-line">
              <span class="check-title">{prof.name}</span>
              {#if prof.active}
                <span class="badge badge-ok">{t('runtimes.selected')}</span>
              {/if}
            </div>
            <span class="check-detail">
              {prof.summary.slotCount} slot(s) · {prof.summary.fileCount} file(s)
            </span>
          </div>
          <div class="row-wrap">
            {#if !prof.active}
              <button type="button" class="btn btn-sm" onclick={() => onSwitchProfile(prof.name)}>
                {t('saves.switch_profile')}
              </button>
              {#if prof.name !== 'default'}
                <button type="button" class="btn btn-sm" onclick={() => onDeleteProfile(prof.name)}>
                  {t('saves.delete_profile')}
                </button>
              {/if}
            {/if}
          </div>
        </div>
      {/each}
    </div>
  </section>

  <!-- Immutable Backups -->
  <section class="card stack">
    <h2 class="section-heading">{t('saves.backups_title')}</h2>
    {#if overview.backups.length === 0}
      <div class="empty-box">{t('saves.backups_empty')}</div>
    {:else}
      <div class="stack" style="gap: 0;">
        {#each overview.backups as b}
          <div class="check-row">
            <div class="check-copy">
              <div class="check-title-line">
                <span class="step-path">{formatUnix(b.createdUnix)}</span>
                <span class="badge">{b.profile}</span>
              </div>
              <span class="check-detail">
                {t('saves.backup_meta', {
                  slots: b.slotCount,
                  files: b.fileCount,
                  reason: b.reason,
                })}
              </span>
            </div>
            <button type="button" class="btn btn-sm" onclick={() => onRestoreBackup(b.id)}>
              {t('saves.restore')}
            </button>
          </div>
        {/each}
      </div>
    {/if}
  </section>

  <!-- Discovered External Sources -->
  <section class="card stack">
    <h2 class="section-heading">{t('saves.sources_title')}</h2>
    {#if overview.externalSources.length === 0}
      <div class="empty-box">{t('saves.sources_empty')}</div>
    {:else}
      <div class="stack" style="gap: 0;">
        {#each overview.externalSources as src}
          <div class="check-row">
            <div class="check-copy">
              <div class="check-title-line">
                <span class="check-title">{src.label}</span>
                <span class={['badge', src.writable ? 'badge-ok' : 'badge-warn']}>
                  {src.writable ? t('saves.writable') : t('saves.readonly')}
                </span>
              </div>
              <span class="step-path">{src.path}</span>
              <span class="check-detail">{src.summary.slotCount} slot(s) · {src.summary.fileCount} file(s)</span>
            </div>
            <button type="button" class="btn btn-sm" onclick={() => onImportSource(src.path)}>
              {t('saves.import')}
            </button>
          </div>
        {/each}
      </div>
    {/if}
  </section>
</div>
